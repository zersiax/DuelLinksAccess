using System;
using System.Collections.Generic;
using MelonLoader;

namespace DuelLinksAccess
{
    /// <summary>
    /// Processes duel events from DuelClient.RunEffect and generates announcements.
    /// Translates Engine.ViewType events into human-readable screen reader output.
    /// </summary>
    public static partial class DuelEventAnnouncer
    {
        #region Fields

        /// <summary>
        /// Fired when an event should be spoken and logged. Listeners must
        /// queue it behind current speech: duel events arrive in bursts, and
        /// interrupting loses all but the last one.
        /// </summary>
        public static event Action<string> OnAnnouncement;

        /// <summary>Whether a duel is currently in progress. Backed by DuelState.</summary>
        public static bool InDuel => DuelState.InDuel;

        /// <summary>Whether the duel has ended but we're still on the result screen.</summary>
        public static bool DuelEnded => DuelState.DuelEnded;

        // Throttle duplicate messages
        private static string _lastMessage = "";
        private static float _lastMessageTime;
        private const float ThrottleSeconds = 0.3f;

        // Last-announced state — used purely for de-duplication so we don't
        // re-announce the same phase/turn back-to-back. Actual state lives
        // in DuelState (LP, phase, turn player, etc.).
        private static readonly TurnAnnouncementTracker _turnAnnouncements = new();
        private static int _lastAnnouncedPhase = -1;

        // Phase announcements debounce so the rapid Draw → Standby → Main
        // burst at turn start collapses to a single "Main Phase" — Tolk's
        // interrupt=true would otherwise chop each one off.
        private static bool _pendingPhaseAnnouncement;
        private static float _pendingPhaseDeadline = -1f;
        private const float PhaseDebounceSeconds = 0.30f;

        private readonly record struct PendingPositionChange(
            int Player, int Locate, int UniqueId, float Deadline);

        private static readonly List<PendingPositionChange> _pendingPositionChanges = new();
        private const float PositionReadDelaySeconds = 0.10f;
        private static readonly Dictionary<(int Player, int Locate), float> _recentPositionTurns = new();
        private static readonly Dictionary<(int Player, int Locate), float> _recentFlipSummons = new();
        private const float FlipTurnDedupWindow = 0.75f;

        #endregion

        #region Public Methods

        /// <summary>
        /// Server seat of the local player. Delegates to DuelState, which
        /// detects from the visual layer (nearHandCard's CardPlace.team) —
        /// reliable in single-player and PvP/Ranked alike, and works at
        /// duel start before any user action.
        /// </summary>
        public static int MyPlayerNum() => DuelState.MyPlayerNum();

        /// <summary>
        /// Kept for compatibility with PvP hand-play / field-play coroutines
        /// that arm seat capture before firing OnCommand. DuelState detects
        /// the seat from the visual layer at duel start, so this is now a
        /// no-op — left in place so existing call sites don't need surgery.
        /// </summary>
        public static void ArmLocalSeatCapture()
        {
            // Intentionally empty — DuelState.MyPlayerNum() reads from the
            // visual layer and doesn't need an event-action capture trigger.
        }

        /// <summary>Diagnostic: dumps engine seat / player-type info to the log once.</summary>
        public static void DumpPlayerSeats()
        {
            int rawGet = -99, rawMyself = -99, rawRival = -99;
            int type0 = -99, type1 = -99;
            int isMyself0 = -99, isMyself1 = -99, isRival0 = -99, isRival1 = -99;
            int battlePos = -99, tagFaced0 = -99, tagFaced1 = -99;
            try { rawGet = Il2CppYgomGame.Duel.Engine.DLL_DuelGetMyPlayerNum(); } catch { }
            try { rawMyself = Il2CppYgomGame.Duel.Engine.DLL_DuelMyself(); } catch { }
            try { rawRival = Il2CppYgomGame.Duel.Engine.DLL_DuelRival(); } catch { }
            try { type0 = Il2CppYgomGame.Duel.Engine.DLL_DuelGetPlayerType(0); } catch { }
            try { type1 = Il2CppYgomGame.Duel.Engine.DLL_DuelGetPlayerType(1); } catch { }
            try { isMyself0 = Il2CppYgomGame.Duel.Engine.DLL_DuelIsMyself(0); } catch { }
            try { isMyself1 = Il2CppYgomGame.Duel.Engine.DLL_DuelIsMyself(1); } catch { }
            try { isRival0 = Il2CppYgomGame.Duel.Engine.DLL_DuelIsRival(0); } catch { }
            try { isRival1 = Il2CppYgomGame.Duel.Engine.DLL_DuelIsRival(1); } catch { }
            try { battlePos = Il2CppYgomGame.Duel.Engine.DLL_DuelGetBattlePlayerPos(); } catch { }
            try { tagFaced0 = Il2CppYgomGame.Duel.Engine.DLL_DuelGetTagPlayerFaced(0); } catch { }
            try { tagFaced1 = Il2CppYgomGame.Duel.Engine.DLL_DuelGetTagPlayerFaced(1); } catch { }

            DebugLogger.Log(LogCategory.Game, "DuelPlayer",
                $"Seats: GetMyPlayerNum={rawGet}, Myself={rawMyself}, Rival={rawRival}, " +
                $"PlayerType(0)={type0}, PlayerType(1)={type1}, " +
                $"IsMyself(0)={isMyself0}, IsMyself(1)={isMyself1}, " +
                $"IsRival(0)={isRival0}, IsRival(1)={isRival1}, " +
                $"BattlePlayerPos={battlePos}, TagFaced(0)={tagFaced0}, TagFaced(1)={tagFaced1}");
        }

        /// <summary>
        /// Called each frame from Main.OnUpdate(). Handles deferred announcements
        /// that need the engine to finish updating before we read state.
        /// </summary>
        public static void Update()
        {
            float now = UnityEngine.Time.unscaledTime;

            // Phase announcements are debounced: wait until the deadline has
            // passed with no further PhaseChange events, so the rapid Draw →
            // Standby → Main burst at turn start collapses to "Main Phase".
            if (_pendingPhaseAnnouncement && now >= _pendingPhaseDeadline)
            {
                _pendingPhaseAnnouncement = false;
                _pendingPhaseDeadline = -1f;
                AnnouncePhaseChange();
            }

            UpdateCardEvents(now);
            ResolvePendingPositionChanges();
            UpdatePrompts(now);
            UpdateTurnCues(now);
        }

        /// <summary>
        /// Called from Harmony postfix on DuelClient.RunEffect.
        /// Translates the raw event into an announcement.
        /// </summary>
        public static void OnRunEffect(int id, int param1, int param2, int param3)
        {
            // Update the central duel-state adapter first so any consumer
            // that reads DuelState during this event cycle (announcer below,
            // field navigator, status hotkey) sees the fresh values.
            DuelState.OnRunEffect(id, param1, param2, param3);

            var viewType = (Il2CppYgomGame.Duel.Engine.ViewType)id;

            DebugLogger.Log(LogCategory.Game, "DuelEvent",
                $"{viewType} ({id}): p1={param1}, p2={param2}, p3={param3}");

            switch (viewType)
            {
                case Il2CppYgomGame.Duel.Engine.ViewType.DuelStart:
                    // DuelState handles InDuel/DuelEnded flags and clears its
                    // own state. We just reset our announcement-dedup vars
                    // and the position tracker, then announce.
                    _turnAnnouncements.Reset();
                    _lastAnnouncedPhase = -1;
                    DuelPositionTracker.Reset();
                    ResetCardEvents(preservePreDuelDraws: true);
                    ResetCues();
                    DumpPlayerSeats();
                    Announce(Loc.Get("duel_started"));
                    BeginOpeningDrawFlush(UnityEngine.Time.unscaledTime);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.DuelEnd:
                    Announce(Loc.Get("duel_ended"));
                    DuelPositionTracker.Reset();
                    ResetCardEvents(preservePreDuelDraws: false);
                    ResetCues();
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.TurnChange:
                    AnnounceTurnChange();
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.PhaseChange:
                    // DuelState already captured the phase value from p2.
                    // We only need to schedule the debounced announcement.
                    _pendingPhaseDeadline = UnityEngine.Time.unscaledTime + PhaseDebounceSeconds;
                    _pendingPhaseAnnouncement = true;
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.LifeDamage:
                    // LifeDamage fires twice per damage event (p3=257 then p3=256).
                    // Only announce on first fire (p3 bit 0 set). p2 carries the
                    // exact damage amount (negative = took damage, positive = gain).
                    // DuelState has already applied the delta when we get here.
                    if ((param3 & 1) == 1)
                        AnnounceLPDamage(param1, param2);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.LifeSet:
                    // DuelState tracks; nothing to do here for announcements
                    // (the initial 4000 isn't worth speaking).
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.WaitInput:
                    // Resumed duels never fire DuelStart; DuelState catches
                    // that and sets InDuel itself.
                    HandleWaitInput((Il2CppYgomGame.Duel.Engine.MenuActType)param1);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CpuThinking:
                    HandleThinking(started: param2 == 0);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CutinDraw:
                    if (param1 == 0 || param1 == 1)
                    {
                        _drawCutinDeadline[param1] =
                            UnityEngine.Time.unscaledTime + DrawCutinFallbackTimeout;
                        _drawCutinAnnouncedAt[param1] = -100f;
                    }
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CardMove:
                    HandleCardMove(param1, param2, param3);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.RunSummon:
                    HandleSummon(param1, param2);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.RunFusion:
                    // Names the method of the RunSpSummon that follows
                    _nextSummonKind = DuelEventDecoder.SummonKind(param3);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.RunSpSummon:
                    HandleSpecialSummon(param1, param2);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CutinActivate:
                    HandleActivate(param1, param2);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CardHappen:
                    HandleCardHappen(param1, param2, param3);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CardSet:
                    HandleCardSet(param1, param2);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CutinTurn:
                    // Battle position change (ATK ↔ DEF) animation. Update cache
                    // and announce — the user issued the command but the field
                    // readout would otherwise show the stale position until the
                    // next turn (when TurnAtk/TurnDef bits return to cmdMask).
                    HandlePositionChange(param1, param2, param3);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CutinReverse:
                    // Flip-summon (face-down DEF -> face-up ATK) animation.
                    {
                        var revPos = DuelPosition.Decode(param1);
                        if (revPos.IsMonsterZone)
                            _recentFlipSummons[(revPos.Player, revPos.Locate)] =
                                UnityEngine.Time.unscaledTime;
                        int revUid = TryResolveUniqueId(param2, param3);
                        if (revUid <= 0 && revPos.IsMonsterZone)
                        {
                            revUid = DuelState.GetFieldCard(
                                revPos.Player, revPos.Locate, 0)?.UniqueId ?? 0;
                        }
                        DuelPositionTracker.SetAttack(revUid);
                        AnnounceCardEvent("duel_flip_summoned", param1, param2, param3);
                    }
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CutinFlip:
                    // Forced face-down -> face-up flip (e.g. attacked face-down
                    // monster). Battle position remains DEF — only the face
                    // changes. Without this, ReadCurrentCard sees isFaceUp=true,
                    // misses the cache (resumed duels never recorded the initial
                    // CardSet), falls back to cmdMask, and reports ATK.
                    HandleFlip(param1, param2);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CardBreak:
                case Il2CppYgomGame.Duel.Engine.ViewType.CardExplosion:
                    HandleDestroyed(param1, param2, param3);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CardLockon:
                    HandleTargeted(param1, param2);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.BattleAttack:
                    HandleAttack(param1, param3);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.RunCoin:
                    HandleCoin(param1, param3);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.RunDice:
                    HandleDice(param1, param3);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.RunCommand:
                    // Suppressed — fires multiple times per turn and is noisy.
                    // WaitInput ("Your move") is the meaningful signal.
                    DebugLogger.Log(LogCategory.Game, "DuelEvent",
                        $"RunCommand: p2=0x{param2:X}, p3=0x{param3:X}");
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.RunDialog:
                    HandlePrompt((Il2CppYgomGame.Duel.Engine.DialogType)param1, param3);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.RunList:
                    AnnounceDialogText("duel_select_card");
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.ChainSet:
                    HandleChainSet(param3);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.ChainRun:
                    HandleChainRun(param3);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CardFlipTurn:
                    HandleFlipTurn(param1, param2, param3);
                    break;
            }
        }

        /// <summary>
        /// Gets current duel status as a readable string.
        /// </summary>
        public static string GetStatusText()
        {
            if (!InDuel) return Loc.Get("duel_not_in_duel");

            try
            {
                int me = DuelState.MyPlayerNum();
                int myLP = DuelState.GetLP(me);
                int oppLP = DuelState.GetLP(1 - me);
                int turnNum = DuelState.TurnNumber;
                int turnPlayer = DuelState.CurrentTurnPlayer;
                var phaseEnum = DuelState.CurrentPhase;

                string phase = phaseEnum == Il2CppYgomGame.Duel.Engine.Phase.Null
                    ? Loc.Get("duel_phase_cutscene")
                    : GetPhaseName(phaseEnum);
                string whose = turnPlayer == me
                    ? Loc.Get("duel_your_turn")
                    : Loc.Get("duel_opponent_turn");

                return Loc.Get("duel_status", turnNum, whose, phase, myLP, oppLP);
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelStatus", $"Error: {ex.Message}");
                return Loc.Get("duel_status_error");
            }
        }

        /// <summary>Resets announcement-side state. DuelState resets itself.</summary>
        public static void Reset()
        {
            _lastMessage = "";
            _turnAnnouncements.Reset();
            _lastAnnouncedPhase = -1;
            _pendingPhaseAnnouncement = false;
            _pendingPhaseDeadline = -1f;
            _pendingPositionChanges.Clear();
            ResetCardEvents(preservePreDuelDraws: false);
            ResetCues();
            DuelPositionTracker.Reset();
            DuelState.Reset();
        }

        #endregion

        #region Private Methods

        private static void Announce(string message, bool allowDuplicate = false)
        {
            if (string.IsNullOrEmpty(message)) return;

            float time = UnityEngine.Time.unscaledTime;
            if (DuelPvpStatePolicy.ShouldThrottleAnnouncement(
                message,
                _lastMessage,
                time - _lastMessageTime,
                ThrottleSeconds,
                allowDuplicate))
                return;

            _lastMessage = message;
            _lastMessageTime = time;
            _thinkingAnnounced = false;

            OnAnnouncement?.Invoke(message);
        }

        private static void AnnounceTurnChange()
        {
            try
            {
                int turnPlayer = DuelState.CurrentTurnPlayer;
                int turnNum = DuelState.TurnNumber;

                if (!_turnAnnouncements.ShouldAnnounce(
                    turnNum, turnPlayer)) return;

                string whose = turnPlayer == DuelState.MyPlayerNum()
                    ? Loc.Get("duel_your_turn")
                    : Loc.Get("duel_opponent_turn");

                Announce(Loc.Get("duel_turn", turnNum, whose));
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelTurn", $"Error: {ex.Message}");
            }
        }

        private static void AnnouncePhaseChange()
        {
            try
            {
                int phaseVal = (int)DuelState.CurrentPhase;
                if (phaseVal == _lastAnnouncedPhase) return;
                _lastAnnouncedPhase = phaseVal;

                var phase = (Il2CppYgomGame.Duel.Engine.Phase)phaseVal;

                // Skip announcing Null/unknown phases (cutscenes, automated sequences)
                if (phase == Il2CppYgomGame.Duel.Engine.Phase.Null) return;

                bool wasRequested = phaseVal == _requestedPhase
                    && UnityEngine.Time.unscaledTime < _requestedPhaseExpiry;
                _requestedPhase = -1;
                if (wasRequested) return;

                Announce(GetPhaseName(phase));
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelPhase", $"Error: {ex.Message}");
            }
        }

        /// <summary>
        /// Announces LP change. DuelState has already applied the delta to
        /// its tracked LP by the time we get here, so we just read the new
        /// value and announce it with the damage/recovery amount.
        /// </summary>
        private static void AnnounceLPDamage(int player, int damageAmount)
        {
            try
            {
                bool isMe = DuelState.IsMine(player);
                string who = isMe ? Loc.Get("duel_you") : Loc.Get("duel_opponent");
                int absDamage = Math.Abs(damageAmount);
                int newLP = DuelState.GetLP(player);

                if (damageAmount < 0)
                    Announce(Loc.Get("duel_lp_damage", who, absDamage, newLP));
                else if (damageAmount > 0)
                    Announce(Loc.Get("duel_lp_recover", who, absDamage, newLP));
                else
                    Announce(Loc.Get("duel_lp_update", who, newLP));
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelLP", $"Error: {ex.Message}");
            }
        }

        /// <summary>
        /// Announces a card-related event, attempting to resolve the card name
        /// from the event parameters.
        /// </summary>
        private static void AnnounceCardEvent(string locKey, int param1, int param2, int param3)
        {
            // Path 1 — single-player convention: p2 (or sometimes p3) is the
            // raw uniqueId. Resolve via DLL_DuelGetCardIDByUniqueID2.
            string cardName = TryGetCardName(param2) ?? TryGetCardName(param3);

            // Path 2 — PvP fallback: opponent's uniqueIds aren't in the local
            // engine's uid->cardId table, so p2/p3 lookups return 0. Decode
            // p1 as a packed field position ((uniqueId << 8) | (slot << 6) |
            // (locate << 1) | player), look up the LIVE uid at that field
            // slot, then resolve that.
            if (cardName == null && param1 != 0)
            {
                cardName = TryGetCardNameFromPackedPosition(param1);
            }

            // Diagnostic: when we still fall back to "a card", log everything
            // we probed so we can see which path needs additional fallbacks.
            if (cardName == null)
            {
                int id2 = -1, id3 = -1;
                try { id2 = (int)Il2CppYgomGame.Duel.Engine.DLL_DuelGetCardIDByUniqueID2(param2); } catch { }
                try { id3 = (int)Il2CppYgomGame.Duel.Engine.DLL_DuelGetCardIDByUniqueID2(param3); } catch { }

                int p1Player = param1 & 1;
                int p1Locate = (param1 >> 1) & 0x1F;
                int p1Slot = (param1 >> 6) & 0x3;
                int p1Uid = param1 >> 8;
                int fieldUid = 0, fieldCardId = 0;
                try
                {
                    fieldUid = Il2CppYgomGame.Duel.Engine.DLL_DuelGetCardUniqueID(p1Player, p1Locate, p1Slot);
                    if (fieldUid > 0)
                        fieldCardId = (int)Il2CppYgomGame.Duel.Engine.DLL_DuelGetCardIDByUniqueID2(fieldUid);
                }
                catch { }

                DebugLogger.Log(LogCategory.Game, "DuelEvent",
                    $"Card resolve FAIL for {locKey}: " +
                    $"p1={param1} (player={p1Player} locate={p1Locate} slot={p1Slot} uidHi={p1Uid}), " +
                    $"p2={param2}, p3={param3}, " +
                    $"DLL_GetCardIDByUniqueID2(p2)={id2}, (p3)={id3}, " +
                    $"fieldUid@({p1Player},{p1Locate},{p1Slot})={fieldUid}, fieldCardId={fieldCardId}");
            }

            string name = cardName ?? Loc.Get("duel_a_card");
            Announce(Loc.Get(locKey, name));
        }

        /// <summary>
        /// PvP-aware fallback for opponent card names: decodes p1 as a packed
        /// field position ((uidHi &lt;&lt; 8) | (slot &lt;&lt; 6) | (locate &lt;&lt; 1) | player),
        /// queries the LIVE uniqueId at that field slot, then resolves it.
        /// Works for RunSummon, RunSpSummon, etc. where p1 encodes destination.
        /// </summary>
        private static string TryGetCardNameFromPackedPosition(int packed)
        {
            try
            {
                int player = packed & 1;
                int locate = (packed >> 1) & 0x1F;
                int slot = (packed >> 6) & 0x3;

                int uid = Il2CppYgomGame.Duel.Engine.DLL_DuelGetCardUniqueID(player, locate, slot);
                if (uid <= 0) return null;
                return TryGetCardName(uid);
            }
            catch { return null; }
        }

        /// <summary>
        /// Picks the first of two candidate ints that resolves to a valid card
        /// via DLL_DuelGetCardIDByUniqueID2. Used to extract the uniqueId from
        /// an event's p2/p3 — different events use different slots.
        /// Returns 0 if neither resolves.
        /// </summary>
        private static int TryResolveUniqueId(int candidateA, int candidateB)
        {
            // Same guard as TryGetCardName: validate against FindCardInstance
            // so we don't accept locate values (1/2/3) that happen to be in
            // the engine's uid->card table as deck cards.
            var goMgr = Il2CppYgomGame.Duel.DuelClient.instance?.worker3d?.goManager;
            foreach (int candidate in new[] { candidateA, candidateB })
            {
                if (candidate <= 0) continue;
                try
                {
                    if (goMgr?.FindCardInstance(candidate) != null) return candidate;
                }
                catch { }
            }
            return 0;
        }

        /// <summary>
        /// Handles a CutinTurn event: resolves the affected monster's new position
        /// and announces it. Without this, ReadCurrentCard
        /// reports the wrong position from the moment of the change until the next
        /// turn (when TurnAtk/TurnDef bits return to the command mask).
        ///
        /// Empirically, CutinTurn uses p1=player, p2=field locate, p3=unknown
        /// (1 in observed cases). Earlier code assumed p2=uniqueId, which by
        /// coincidence resolved to a real *but wrong* card whenever the locate
        /// happened to match a low uniqueId in the duel — we'd announce the
        /// position change against the wrong card name AND seed the position
        /// cache under the wrong uniqueId, so ReadCurrentCard's tracker lookup
        /// would never hit and the field readout stayed stale.
        /// </summary>
        private static void HandlePositionChange(int param1, int param2, int param3)
        {
            int player = param1;
            int locate = param2;

            int uid = 0;
            try
            {
                uid = Il2CppYgomGame.Duel.Engine.DLL_DuelGetCardUniqueID(
                    player, locate, 0);
            }
            catch { }
            if (uid <= 0 && locate > 0)
            {
                uid = DuelState.GetFieldCard(player, locate, 0)?.UniqueId ?? 0;
            }

            DebugLogger.Log(LogCategory.Game, "DuelEvent",
                $"CutinTurn: p1={param1}, p2={param2}, p3={param3}, " +
                $"player={player}, locate={locate}, uid={uid}");

            if (uid <= 0) return;

            bool? isDef = DuelPositionTracker.ApplyPositionChange(
                uid, observedIsDefense: null);

            if (!isDef.HasValue)
            {
                _pendingPositionChanges.Add(new PendingPositionChange(
                    player,
                    locate,
                    uid,
                    UnityEngine.Time.unscaledTime + PositionReadDelaySeconds));
                return;
            }

            _recentPositionTurns[(player, locate)] = UnityEngine.Time.unscaledTime;
            AnnouncePositionChange(player, locate, uid, isDef);
        }

        private static void ResolvePendingPositionChanges()
        {
            float now = UnityEngine.Time.unscaledTime;
            for (int i = _pendingPositionChanges.Count - 1; i >= 0; i--)
            {
                PendingPositionChange pending = _pendingPositionChanges[i];
                if (now < pending.Deadline) continue;
                _pendingPositionChanges.RemoveAt(i);

                bool? observedIsDefense = null;
                try
                {
                    CardSnapshot? snapshot = DuelState.GetFieldCard(
                        pending.Player, pending.Locate, 0);
                    if (snapshot?.UniqueId == pending.UniqueId)
                        observedIsDefense = !snapshot.Value.IsAttack;
                }
                catch { }

                bool? isDefense = DuelPositionTracker.ApplyPositionChange(
                    pending.UniqueId, observedIsDefense);
                _recentPositionTurns[(pending.Player, pending.Locate)] = now;
                AnnouncePositionChange(
                    pending.Player, pending.Locate, pending.UniqueId, isDefense);
            }
        }

        private static void AnnouncePositionChange(
            int player, int locate, int uid, bool? isDef)
        {
            string cardName = TryGetCardName(uid)
                ?? (locate > 0
                    ? DuelState.GetFieldCard(player, locate, 0)?.Name
                    : null)
                ?? Loc.Get("duel_a_card");
            if (!isDef.HasValue)
            {
                string genericKey = player == MyPlayerNum()
                    ? "duel_position_changed_generic"
                    : "duel_position_changed_opponent_generic";
                Announce(Loc.Get(genericKey, cardName));
                return;
            }

            string position = isDef.Value
                ? Loc.Get("duel_defense_position")
                : Loc.Get("duel_attack_position");

            string locKey = player == MyPlayerNum()
                ? "duel_position_changed"
                : "duel_position_changed_opponent";
            Announce(Loc.Get(locKey, position, cardName));
        }

        /// <summary>
        /// Handles a CutinFlip event: a face-down monster has been turned
        /// face-up (typically because it was attacked). Position stays in
        /// defense; only the face changes. Empirically p1=player, p2=locate.
        /// </summary>
        private static void HandleFlip(int player, int locate)
        {
            int uid = 0;
            try
            {
                uid = Il2CppYgomGame.Duel.Engine.DLL_DuelGetCardUniqueID(
                    player, locate, 0);
            }
            catch { }
            if (uid <= 0 && DuelPosition.IsMonsterLocate(locate))
            {
                uid = DuelState.GetFieldCard(player, locate, 0)?.UniqueId ?? 0;
            }

            DebugLogger.Log(LogCategory.Game, "DuelEvent",
                $"CutinFlip: player={player}, locate={locate}, uid={uid}");

            if (uid > 0 && DuelPosition.IsMonsterLocate(locate))
                DuelPositionTracker.SetDefense(uid);
        }

        /// <summary>
        /// Attempts to resolve a card name from a possible unique ID.
        /// Returns null if the ID is invalid or card cannot be resolved.
        /// </summary>
        private static string TryGetCardName(int possibleUniqueId)
        {
            // Validate the uniqueId against the visual layer first. Locate
            // values (low integers like 1, 2, 3) collide with deck-card
            // uniqueIds in DLL_DuelGetCardIDByUniqueID2 and would resolve to
            // whatever card the engine happens to have at that uid (commonly
            // a deck card like Blue-Eyes White Dragon that was never played).
            // FindCardInstance returns the active CardRoot for that uid or
            // null — locate values won't have one.
            if (possibleUniqueId <= 0) return null;
            try
            {
                var root = Il2CppYgomGame.Duel.DuelClient.instance?.worker3d?.goManager
                    ?.FindCardInstance(possibleUniqueId);
                int cardId = 0;
                if (root != null)
                {
                    try { cardId = root.cardId; } catch { }
                }
                if (cardId <= 0)
                {
                    // Fall back to engine lookup, but only when we've already
                    // confirmed a CardRoot exists for this uid — that filters
                    // out spurious locate-as-uid hits.
                    if (root == null) return DuelState.TryGetKnownCardName(possibleUniqueId);
                    try
                    {
                        cardId = (int)Il2CppYgomGame.Duel.Engine
                            .DLL_DuelGetCardIDByUniqueID2(possibleUniqueId);
                    }
                    catch { return DuelState.TryGetKnownCardName(possibleUniqueId); }
                }
                if (cardId <= 0 || cardId > 100000)
                    return DuelState.TryGetKnownCardName(possibleUniqueId);

                var content = Il2CppYgomGame.Card.Content.Instance;
                if (content == null) return null;
                string name = content.GetName(cardId);
                return string.IsNullOrEmpty(name) ? null : name;
            }
            catch { return null; }
        }

        /// <summary>
        /// Composes and announces duel dialog/selection text from the Engine's
        /// DialogMix API. Falls back to the given Loc key.
        /// </summary>
        private static void AnnounceDialogText(string fallbackKey)
        {
            try
            {
                string text = ComposeDialogText();
                if (!string.IsNullOrEmpty(text))
                {
                    Announce(text);
                    return;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelDialog",
                    $"ComposeDialogText error: {ex.Message}");
            }
            Announce(Loc.Get(fallbackKey));
        }

        /// <summary>
        /// Reads Engine.DialogGetMixNum/Type/Data to compose the actual dialog text.
        /// Returns null if no mix data is available or composition fails.
        /// </summary>
        private static string ComposeDialogText()
        {
            int count = Il2CppYgomGame.Duel.Engine.DialogGetMixNum();
            if (count <= 0) return null;

            DebugLogger.Log(LogCategory.Game, "DuelDialog",
                $"DialogMix entries: {count}");

            var content = Il2CppYgomGame.Card.Content.Instance;

            // First pass: resolve all fragments into strings
            var fragments = new string[count];
            var types = new Il2CppYgomGame.Duel.Engine.DialogMixTextType[count];
            for (int i = 0; i < count; i++)
            {
                types[i] = Il2CppYgomGame.Duel.Engine.DialogGetMixType(i);
                int data = Il2CppYgomGame.Duel.Engine.DialogGetMixData(i);

                DebugLogger.Log(LogCategory.Game, "DuelDialog",
                    $"  [{i}] type={types[i]}, data={data}");

                fragments[i] = ResolveFragment(types[i], data, content);
            }

            var mix = new DialogMixFragment[count];
            for (int i = 0; i < count; i++)
            {
                DialogMixFragmentKind kind = types[i] switch
                {
                    Il2CppYgomGame.Duel.Engine.DialogMixTextType.AddString
                        => DialogMixFragmentKind.Text,
                    Il2CppYgomGame.Duel.Engine.DialogMixTextType.AddCr
                        => DialogMixFragmentKind.Break,
                    _ when IsInsertFragment(types[i])
                        => DialogMixFragmentKind.Insert,
                    _ => DialogMixFragmentKind.Ignore,
                };
                mix[i] = new DialogMixFragment(kind, fragments[i]);
            }

            string result = DialogMixComposer.Compose(mix);
            if (result == null) return null;

            DebugLogger.Log(LogCategory.Game, "DuelDialog",
                $"Composed: {result}");
            return result;
        }

        /// <summary>Resolves a single DialogMix fragment to its text value.</summary>
        private static string ResolveFragment(
            Il2CppYgomGame.Duel.Engine.DialogMixTextType type, int data,
            Il2CppYgomGame.Card.Content content)
        {
            switch (type)
            {
                case Il2CppYgomGame.Duel.Engine.DialogMixTextType.AddString:
                case Il2CppYgomGame.Duel.Engine.DialogMixTextType.InsString:
                case Il2CppYgomGame.Duel.Engine.DialogMixTextType.InsStringNoColor:
                case Il2CppYgomGame.Duel.Engine.DialogMixTextType.InsStringIfable:
                    return content?.GetDialogText(data);

                case Il2CppYgomGame.Duel.Engine.DialogMixTextType.InsCard:
                    return content?.GetName(data);

                case Il2CppYgomGame.Duel.Engine.DialogMixTextType.InsNum:
                    return data.ToString();

                case Il2CppYgomGame.Duel.Engine.DialogMixTextType.InsType:
                    return content?.GetTypeText(
                        (Il2CppYgomGame.Card.Content.Type)data);

                case Il2CppYgomGame.Duel.Engine.DialogMixTextType.InsAttr:
                    return content?.GetAttributeText(
                        (Il2CppYgomGame.Card.Content.Attribute)data);

                default:
                    return null;
            }
        }

        /// <summary>Whether a DialogMixTextType is an Ins* (insertion) fragment.</summary>
        private static bool IsInsertFragment(
            Il2CppYgomGame.Duel.Engine.DialogMixTextType type)
        {
            return type == Il2CppYgomGame.Duel.Engine.DialogMixTextType.InsCard
                || type == Il2CppYgomGame.Duel.Engine.DialogMixTextType.InsNum
                || type == Il2CppYgomGame.Duel.Engine.DialogMixTextType.InsType
                || type == Il2CppYgomGame.Duel.Engine.DialogMixTextType.InsAttr
                || type == Il2CppYgomGame.Duel.Engine.DialogMixTextType.InsString
                || type == Il2CppYgomGame.Duel.Engine.DialogMixTextType.InsStringNoColor
                || type == Il2CppYgomGame.Duel.Engine.DialogMixTextType.InsStringIfable;
        }

        /// <summary>Converts a Phase enum to a localized display name.</summary>
        internal static string GetPhaseName(Il2CppYgomGame.Duel.Engine.Phase phase)
        {
            return phase switch
            {
                Il2CppYgomGame.Duel.Engine.Phase.Draw => Loc.Get("duel_phase_draw"),
                Il2CppYgomGame.Duel.Engine.Phase.Standby => Loc.Get("duel_phase_standby"),
                Il2CppYgomGame.Duel.Engine.Phase.Main1 => Loc.Get("duel_phase_main1"),
                Il2CppYgomGame.Duel.Engine.Phase.Battle => Loc.Get("duel_phase_battle"),
                Il2CppYgomGame.Duel.Engine.Phase.Main2 => Loc.Get("duel_phase_main2"),
                Il2CppYgomGame.Duel.Engine.Phase.End => Loc.Get("duel_phase_end"),
                _ => Loc.Get("duel_phase_unknown")
            };
        }

        #endregion
    }
}
