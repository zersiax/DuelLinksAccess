using System.Collections.Generic;

namespace DuelLinksAccess
{
    /// <summary>
    /// Card events: summons, activations, sets, attacks, targeting, card
    /// movement, coins and dice.
    ///
    /// Wording: the opponent's cards and actions are always marked as such,
    /// the player's own are not. Names of hidden opposing cards are never
    /// spoken, even when the client knows them.
    /// </summary>
    public static partial class DuelEventAnnouncer
    {
        #region State

        // Card names may not be loaded yet when the draw event arrives
        private const float DrawNameTimeout = 1.0f;
        private const float DrawCutinFallbackTimeout = 4.5f;
        private const float DrawCutinSuppressWindow = 6.0f;
        private const float OpeningSeatDetectTimeout = 1.5f;
        private const float OpponentDrawWindow = 0.30f;
        private const float AttackTargetTimeout = 0.5f;
        private const float AttackRepeatWindow = 2f;
        private const float ActivationRepeatWindow = 1f;
        private const float ActivationNameTimeout = 0.15f;

        private readonly record struct PreDuelDraw(int Player, int UniqueId);
        private readonly record struct PendingDraw(int UniqueId, float Deadline);
        private readonly record struct PendingActivation(int Player, int UniqueId, float Deadline);

        private static readonly List<PreDuelDraw> _preDuelStartDraws = new();
        private static bool _openingDrawsPending;
        private static float _openingDrawsDeadline = -1f;
        private static readonly List<PendingDraw> _pendingDraws = new();
        private static readonly List<PendingActivation> _pendingActivations = new();
        private static int _opponentDraws;
        private static float _opponentDrawDeadline;
        // CutinDraw is the draw animation; the CardMove that follows carries
        // the card. This only speaks when that CardMove never comes.
        private static readonly float[] _drawCutinDeadline = { -1f, -1f };
        private static readonly float[] _drawCutinAnnouncedAt = { -100f, -100f };

        private static SpecialSummonKind _nextSummonKind = SpecialSummonKind.Generic;
        private static readonly RecentCardEvents _recentActivations = new();
        private static readonly RecentCardEvents _recentCardEvents = new();

        private static int _setUniqueId;
        private static int _chainLinks;

        private static int _attackPlayer = -1;
        private static int _attackLocate = -1;
        private static int _attackTarget = DuelEventDecoder.AttackTargetPending;
        private static float _attackDeadline = -1f;
        private static float _attackSpokenAt = -100f;

        #endregion

        #region Per-frame work

        private static void BeginOpeningDrawFlush(float now)
        {
            if (_preDuelStartDraws.Count == 0) return;
            _openingDrawsPending = true;
            _openingDrawsDeadline = now + OpeningSeatDetectTimeout;
        }

        private static void UpdateCardEvents(float now)
        {
            if (_openingDrawsPending
                && (DuelState.TryConfirmLocalSeat() || now >= _openingDrawsDeadline))
            {
                _openingDrawsPending = false;
                _openingDrawsDeadline = -1f;
                for (int i = 0; i < _preDuelStartDraws.Count; i++)
                {
                    var entry = _preDuelStartDraws[i];
                    if (DuelState.IsMine(entry.Player))
                    {
                        _pendingDraws.Add(new PendingDraw(
                            entry.UniqueId, now + DrawNameTimeout));
                    }
                    else
                    {
                        _opponentDraws++;
                        _opponentDrawDeadline = now + OpponentDrawWindow;
                    }
                }
                _preDuelStartDraws.Clear();
            }

            for (int i = 0; i < _pendingDraws.Count; i++)
            {
                var draw = _pendingDraws[i];
                string name = DuelState.GetHandCardName(MyPlayerNum(), draw.UniqueId)
                    ?? TryGetCardName(draw.UniqueId);
                if (name == null && now < draw.Deadline) continue;

                _pendingDraws.RemoveAt(i--);
                Announce(name != null
                    ? Loc.Get("duel_drew_named", name)
                    : Loc.Get("duel_drew_card"),
                    allowDuplicate: true);
            }

            if (_opponentDraws > 0 && now >= _opponentDrawDeadline)
            {
                Announce(_opponentDraws == 1
                    ? Loc.Get("duel_opponent_drew")
                    : Loc.Get("duel_opponent_drew_count", _opponentDraws));
                _opponentDraws = 0;
            }

            for (int player = 0; player < 2; player++)
            {
                if (_drawCutinDeadline[player] < 0f || now < _drawCutinDeadline[player])
                    continue;
                _drawCutinDeadline[player] = -1f;
                _drawCutinAnnouncedAt[player] = now;
                Announce(Loc.Get(DuelState.IsMine(player)
                    ? "duel_drew_card" : "duel_opponent_drew"));
            }

            for (int i = 0; i < _pendingActivations.Count; i++)
            {
                var act = _pendingActivations[i];
                string name = TryGetCardName(act.UniqueId)
                    ?? DuelState.TryGetKnownCardName(act.UniqueId);
                if (name == null && now < act.Deadline) continue;

                _pendingActivations.RemoveAt(i--);
                Announce(Loc.Get(DuelState.IsMine(act.Player)
                    ? "duel_activated" : "duel_activated_opponent",
                    name ?? Loc.Get("duel_a_card")));
            }

            if (_attackDeadline >= 0f && now >= _attackDeadline)
            {
                _attackDeadline = -1f;
                SpeakAttack(DuelEventDecoder.AttackTargetPending);
            }
        }

        private static void ResetCardEvents(bool preservePreDuelDraws = false)
        {
            if (!preservePreDuelDraws)
            {
                _preDuelStartDraws.Clear();
                _openingDrawsPending = false;
                _openingDrawsDeadline = -1f;
            }
            _pendingDraws.Clear();
            _pendingActivations.Clear();
            _opponentDraws = 0;
            _drawCutinDeadline[0] = _drawCutinDeadline[1] = -1f;
            _drawCutinAnnouncedAt[0] = _drawCutinAnnouncedAt[1] = -100f;
            _recentPositionTurns.Clear();
            _recentFlipSummons.Clear();
            _pendingPositionChanges.Clear();
            _nextSummonKind = SpecialSummonKind.Generic;
            _recentActivations.Clear();
            _recentCardEvents.Clear();
            _setUniqueId = 0;
            _chainLinks = 0;
            _attackPlayer = _attackLocate = -1;
            _attackTarget = DuelEventDecoder.AttackTargetPending;
            _attackDeadline = -1f;
            _attackSpokenAt = -100f;
        }

        #endregion

        #region Movement

        private static void HandleCardMove(int param1, int param2, int param3)
        {
            float now = UnityEngine.Time.unscaledTime;
            int uid = DuelEventDecoder.MoveUniqueId(param1);
            var from = DuelPosition.Decode(param2);
            var to = DuelPosition.Decode(param3);

            switch (DuelEventDecoder.ClassifyMove(param1, from, to))
            {
                case CardMoveKind.Draw:
                    _drawCutinDeadline[to.Player] = -1f;
                    if (!DuelState.InDuel)
                    {
                        _preDuelStartDraws.Add(new PreDuelDraw(to.Player, uid));
                        break;
                    }

                    bool isMine = DuelState.IsMine(to.Player);
                    if (DuelPvpStatePolicy.ShouldSuppressOpponentDrawAfterCutin(
                        !isMine,
                        _drawCutinAnnouncedAt[to.Player],
                        now,
                        DrawCutinSuppressWindow))
                    {
                        _drawCutinAnnouncedAt[to.Player] = -100f;
                        break;
                    }

                    if (isMine)
                    {
                        _drawCutinAnnouncedAt[to.Player] = -100f;
                        _pendingDraws.Add(new PendingDraw(uid, now + DrawNameTimeout));
                    }
                    else
                    {
                        _opponentDraws++;
                        _opponentDrawDeadline = now + OpponentDrawWindow;
                    }
                    break;

                case CardMoveKind.Set:
                    // The CardSet event follows and announces it
                    _setUniqueId = uid;
                    break;

                case CardMoveKind.AddedToHand:
                    AnnounceMove("duel_move_added", uid, from, to);
                    break;
                case CardMoveKind.ReturnedToHand:
                    AnnounceMove("duel_move_to_hand", uid, from, to);
                    break;
                case CardMoveKind.ReturnedToDeck:
                    AnnounceMove("duel_move_to_deck", uid, from, to);
                    break;
                case CardMoveKind.Discarded:
                    AnnounceMove("duel_move_discarded", uid, from, to);
                    break;
                case CardMoveKind.SentFromDeck:
                    AnnounceMove("duel_move_deck_to_grave", uid, from, to);
                    break;
                case CardMoveKind.SentToGrave:
                    AnnounceMove("duel_move_to_grave", uid, from, to);
                    break;
                case CardMoveKind.Tributed:
                    AnnounceMove("duel_move_tributed", uid, from, to);
                    break;
                case CardMoveKind.Banished:
                    AnnounceMove(to.IsFaceUp
                        ? "duel_move_banished" : "duel_move_banished_face_down",
                        uid, from, to);
                    break;

                case CardMoveKind.ControlChanged:
                    string moved = DuelEventDecoder.IsMoveIdentityPublic(
                        from, to, MyPlayerNum()) ? TryGetCardName(uid) : null;
                    Announce(Loc.Get(DuelState.IsMine(to.Player)
                        ? "duel_control_mine" : "duel_control_opponent",
                        moved ?? Loc.Get("duel_a_card")));
                    break;
            }
        }

        private static void AnnounceMove(
            string key, int uid, DuelPosition from, DuelPosition to)
        {
            string name = null;
            if (DuelEventDecoder.IsMoveIdentityPublic(from, to, MyPlayerNum()))
            {
                name = TryGetCardName(uid)
                    ?? DuelState.TryGetKnownCardName(uid)
                    ?? (to.Locate == DuelPosition.Hand
                        ? DuelState.GetHandCardName(to.Player, uid)
                        : null);
            }
            Announce(Loc.Get(key, Subject(from.Player, name)));
        }

        #endregion

        #region Summon, activate, set, destroy

        private static void HandleSummon(int packed, int uid)
        {
            DuelPositionTracker.SetAttack(uid);
            AnnounceSummon(Loc.Get("duel_summon_normal"),
                DuelPosition.Decode(packed), uid);
        }

        private static void HandleSpecialSummon(int packed, int uid)
        {
            var kind = _nextSummonKind;
            _nextSummonKind = SpecialSummonKind.Generic;

            var position = DuelPosition.Decode(packed);
            if (position.IsDefense) DuelPositionTracker.SetDefense(uid);
            else DuelPositionTracker.SetAttack(uid);

            string verb = Loc.Get(kind switch
            {
                SpecialSummonKind.Fusion => "duel_summon_fusion",
                SpecialSummonKind.ContactFusion => "duel_summon_fusion",
                SpecialSummonKind.Synchro => "duel_summon_synchro",
                SpecialSummonKind.Ritual => "duel_summon_ritual",
                SpecialSummonKind.Xyz => "duel_summon_xyz",
                SpecialSummonKind.Pendulum => "duel_summon_pendulum",
                SpecialSummonKind.Link => "duel_summon_link",
                SpecialSummonKind.Maximum => "duel_summon_maximum",
                _ => "duel_summon_special",
            });
            AnnounceSummon(verb, position, uid);
        }

        private static void AnnounceSummon(
            string verb, DuelPosition position, int uid)
        {
            NoteCardEvent(uid);
            string name = ResolveName(uid, position.Player, position.Locate)
                ?? Loc.Get("duel_a_monster");
            Announce(Loc.Get(DuelState.IsMine(position.Player)
                ? "duel_summoned_mine" : "duel_summoned_opponent", name, verb));
        }

        private static void HandleActivate(int player, int uid)
        {
            // Fires once per animation step for the same activation
            float now = UnityEngine.Time.unscaledTime;
            if (_recentActivations.WasAnnounced(uid, now, ActivationRepeatWindow))
                return;
            _recentActivations.Note(uid, now);
            NoteCardEvent(uid);

            string name = TryGetCardName(uid)
                ?? DuelState.TryGetKnownCardName(uid);

            // Some lingering effects (e.g. End Phase triggers) pass the
            // cardDbId (mrk) directly in p2 instead of a runtime uniqueId.
            if (name == null && uid >= 1000 && uid < 100000)
            {
                try { name = Il2CppYgomGame.Card.Content.Instance?.GetName(uid); }
                catch { }
                if (string.IsNullOrEmpty(name)) name = null;
            }

            // Opponent hand activations sometimes fire CutinActivate one frame
            // before CardHappen supplies the real cardDbId. Wait briefly.
            if (name == null && uid > 0 && uid < 1000)
            {
                _pendingActivations.Add(new PendingActivation(
                    player, uid, now + ActivationNameTimeout));
                return;
            }

            Announce(Loc.Get(DuelState.IsMine(player)
                ? "duel_activated" : "duel_activated_opponent",
                name ?? Loc.Get("duel_a_card")));
        }

        private static void HandleCardHappen(int packed, int cardId, int param3)
        {
            int uid = param3 & 0xFFFF;
            if (cardId > 0 && cardId < 100000)
                DuelState.RememberCardId(uid, cardId);

            if (_pendingActivations.Count == 0) return;

            string cardName = null;
            if (cardId > 0 && cardId < 100000)
            {
                try { cardName = Il2CppYgomGame.Card.Content.Instance?.GetName(cardId); }
                catch { }
                if (string.IsNullOrEmpty(cardName)) cardName = null;
            }
            if (cardName == null) return;

            int happenPlayer = DuelPosition.Decode(packed).Player;
            for (int i = 0; i < _pendingActivations.Count; i++)
            {
                var act = _pendingActivations[i];
                bool match = (uid > 0 && act.UniqueId == uid)
                    || (uid == 0 && act.Player == happenPlayer);
                if (!match) continue;

                _pendingActivations.RemoveAt(i);
                Announce(Loc.Get(DuelState.IsMine(act.Player)
                    ? "duel_activated" : "duel_activated_opponent", cardName));
                return;
            }
        }

        private static void HandleCardSet(int player, int locate)
        {
            int uid = _setUniqueId;
            _setUniqueId = 0;
            bool isMonster = DuelPosition.IsMonsterLocate(locate);
            if (isMonster && uid > 0) DuelPositionTracker.SetDefense(uid);

            if (!DuelState.IsMine(player))
            {
                Announce(Loc.Get(isMonster
                    ? "duel_opponent_set_monster" : "duel_opponent_set_spell"));
                return;
            }
            string name = ResolveName(uid, player, locate);
            Announce(name != null
                ? Loc.Get("duel_set_named", name) : Loc.Get("duel_card_set"));
        }

        private static void HandleDestroyed(int player, int locate, int uid)
        {
            DuelPositionTracker.Forget(uid);
            Announce(Loc.Get("duel_destroyed",
                Subject(player, ResolveName(uid, player, locate))));
        }

        private static void HandleFlipTurn(int packed, int param2, int param3)
        {
            var position = DuelPosition.Decode(packed);
            // A spell or trap turning over is followed by "activated"
            if (!position.IsMonsterZone) return;

            var card = DuelState.GetFieldCard(position.Player, position.Locate, 0);
            int uid = card?.UniqueId ?? 0;
            if (uid > 0)
            {
                if (position.IsDefense) DuelPositionTracker.SetDefense(uid);
                else DuelPositionTracker.SetAttack(uid);
            }

            float now = UnityEngine.Time.unscaledTime;
            var key = (position.Player, position.Locate);

            for (int i = _pendingPositionChanges.Count - 1; i >= 0; i--)
            {
                var pending = _pendingPositionChanges[i];
                if (pending.Player != position.Player || pending.Locate != position.Locate)
                    continue;
                _pendingPositionChanges.RemoveAt(i);
                _recentPositionTurns[key] = now;
                AnnouncePositionChange(
                    position.Player,
                    position.Locate,
                    uid > 0 ? uid : pending.UniqueId,
                    position.IsDefense);
                return;
            }

            bool wasRecentlyTurnedByCutin =
                _recentPositionTurns.TryGetValue(key, out float turnAt)
                && (now - turnAt) <= FlipTurnDedupWindow;
            bool wasRecentlyFlipSummoned =
                _recentFlipSummons.TryGetValue(key, out float flipSummonAt)
                && (now - flipSummonAt) <= FlipTurnDedupWindow;

            switch (DuelEventDecoder.ClassifyMonsterFlipTurn(
                position,
                param2,
                param3,
                wasRecentlyTurnedByCutin,
                wasRecentlyFlipSummoned))
            {
                case MonsterFlipTurnAnnouncement.TurnedFaceDown:
                    Announce(Loc.Get("duel_flipped_down",
                        Subject(position.Player, card?.Name)));
                    break;
                case MonsterFlipTurnAnnouncement.FlippedFaceUp:
                    Announce(Loc.Get("duel_flipped",
                        Subject(position.Player, card?.Name)));
                    break;
                case MonsterFlipTurnAnnouncement.SwitchedToAttack:
                    AnnouncePositionChange(
                        position.Player, position.Locate, uid, isDef: false);
                    break;
                case MonsterFlipTurnAnnouncement.SwitchedToDefense:
                    AnnouncePositionChange(
                        position.Player, position.Locate, uid, isDef: true);
                    break;
            }
        }

        private static void HandleTargeted(int player, int zone)
        {
            int locate = zone & 0xFF;
            // Hand CardLockon is a reveal/search spotlight, not targeting.
            if (locate == DuelPosition.Hand) return;

            int slot = (zone >> 8) & 0xFF;
            var card = DuelState.GetFieldCard(player, locate, slot);
            bool isPublic = DuelState.IsMine(player) || card?.IsFaceUp == true;
            Announce(Loc.Get("duel_targeted",
                Subject(player, isPublic ? card?.Name : null)));
        }

        #endregion

        #region Chains

        private static void HandleChainSet(int param3)
        {
            _chainLinks = DuelEventDecoder.ChainNumber(param3);
            // A single activation is not worth calling a chain
            if (_chainLinks >= 2)
                Announce(Loc.Get("duel_chain_link", _chainLinks));
        }

        private static void HandleChainRun(int param3)
        {
            if (_chainLinks < 2) return;
            string name = TryGetCardName(DuelEventDecoder.ChainUniqueId(param3));
            int number = DuelEventDecoder.ChainNumber(param3);
            Announce(name != null
                ? Loc.Get("duel_chain_resolving_named", number, name)
                : Loc.Get("duel_chain_resolving", number));
        }

        #endregion

        #region Attacks

        private static void HandleAttack(int attacker, int target)
        {
            int player = attacker & 0xFF;
            int locate = (attacker >> 8) & 0xFF;
            float now = UnityEngine.Time.unscaledTime;
            bool sameAttack = player == _attackPlayer && locate == _attackLocate
                && target == _attackTarget
                && now - _attackSpokenAt < AttackRepeatWindow;
            if (sameAttack) return;

            _attackPlayer = player;
            _attackLocate = locate;

            // The declaration fires first without a target; wait for the
            // target so one sentence covers both.
            if (target == DuelEventDecoder.AttackTargetPending)
            {
                _attackDeadline = now + AttackTargetTimeout;
                return;
            }
            _attackDeadline = -1f;
            SpeakAttack(target);
        }

        private static void SpeakAttack(int target)
        {
            _attackTarget = target;
            _attackSpokenAt = UnityEngine.Time.unscaledTime;

            string attacker = Subject(_attackPlayer,
                DuelState.GetFieldCard(_attackPlayer, _attackLocate, 0)?.Name);

            if (target == DuelEventDecoder.AttackTargetPending)
            {
                Announce(Loc.Get("duel_attack_declared", attacker));
                return;
            }
            if (target == DuelEventDecoder.AttackTargetDirect)
            {
                Announce(Loc.Get("duel_attack_direct", attacker));
                return;
            }

            int defender = 1 - _attackPlayer;
            var card = DuelState.GetFieldCard(defender, target, 0);
            string name = card?.IsFaceUp == true || DuelState.IsMine(defender)
                ? card?.Name : null;
            Announce(Loc.Get("duel_attack_target", attacker,
                name ?? Loc.Get("duel_attack_face_down")));
        }

        #endregion

        #region Coins and dice

        private static void HandleCoin(int status, int faces)
        {
            var results = DuelEventDecoder.CoinResults(status, faces);
            if (results.Count == 0)
            {
                DebugLogger.Log(LogCategory.Game, "DuelEvent",
                    $"RunCoin without coins: status={status}, faces={faces}");
                return;
            }
            var words = new List<string>();
            foreach (bool heads in results)
                words.Add(Loc.Get(heads ? "duel_coin_heads" : "duel_coin_tails"));
            Announce(Loc.Get("duel_coin_toss", string.Join(", ", words)));
        }

        private static void HandleDice(int player, int param3)
        {
            int roll = DuelEventDecoder.DiceResult(param3);
            Announce(Loc.Get(DuelState.IsMine(player)
                ? "duel_dice_mine" : "duel_dice_opponent", roll));
        }

        #endregion

        #region Names

        /// <summary>The card as a sentence subject, marked when it is the opponent's.</summary>
        private static string Subject(int player, string name)
        {
            if (DuelState.IsMine(player)) return name ?? Loc.Get("duel_a_card");
            return name != null
                ? Loc.Get("duel_subject_opponent", name)
                : Loc.Get("duel_subject_opponent_unknown");
        }

        /// <summary>Name by unique id, else whatever lies in that zone.</summary>
        private static string ResolveName(int uid, int player, int locate) =>
            TryGetCardName(uid) ?? DuelState.GetFieldCard(player, locate, 0)?.Name;

        private static void NoteCardEvent(int uid) =>
            _recentCardEvents.Note(uid, UnityEngine.Time.unscaledTime);

        #endregion
    }
}
