using System;
using MelonLoader;

namespace DuelLinksAccess
{
    /// <summary>
    /// Snapshot of one card at a moment in time. Backed by CardRoot for
    /// field cards, HandInfo + Content for hand cards. Returned by
    /// DuelState's per-card accessors. Null Name means the card-db id
    /// couldn't be resolved (e.g., face-down opponent card with mrk=0).
    /// </summary>
    public readonly record struct CardSnapshot(
        int UniqueId,
        int CardDbId,
        string Name,
        int Atk,
        int Def,
        int Level,
        bool IsAttack,
        bool IsFaceUp);

    /// <summary>
    /// Canonical read-only adapter for duel state. Backed by the visual
    /// layer (DuelGameObjectManager.cardRoots, HandCardManager) and
    /// event-tracked counters (phase, turn, LP) — both populated identically
    /// in single-player and PvP/Ranked.
    ///
    /// The motivation: the engine's DLL_Duel* state queries are HOLLOW in
    /// PvP because the server runs the duel logic — DLL_DuelGetCardNum,
    /// DLL_DuelGetCardUniqueID, DLL_DuelComGetCommandMask,
    /// DLL_DuelGetCurrentPhase, DLL_DuelGetMyPlayerNum, etc. all return 0
    /// or stale values. The visual layer (3D world cards) and the
    /// RunEffect event stream ARE the source of truth, and they're equally
    /// populated in single-player. So routing every read through this
    /// adapter gives us one code path that works in both modes.
    ///
    /// Consumers (DuelFieldNavigator, DuelEventAnnouncer, DuelHandler)
    /// query DuelState instead of calling Engine APIs directly. Action
    /// dispatch (TapHandCard, OnDoCardCommand, CardCommand.OnCommand, etc.)
    /// stays where it is — those are commands we issue, not reads.
    ///
    /// Wiring: DuelEventAnnouncer.OnRunEffect calls DuelState.OnRunEffect
    /// from its Harmony postfix entry, so DuelState's tracked counters
    /// always reflect the most recent server-pushed event.
    /// </summary>
    public static class DuelState
    {
        #region Engine locate constants

        private const int LocateHand = 13;
        private const int LocateExtra = 14;
        private const int LocateDeck = 15;
        private const int LocateGrave = 16;
        private const int LocateBanished = 17;

        // Field locates for monster / spell zones (Speed Duel: 3 slots each).
        // The engine fills monsters at 2 → 3 → 1 (middle, right, left) and
        // spells at 9 → 10 → 8. EMZ slots are loc=5 (left) and loc=6 (right);
        // shared between players, populated by Fusion/Synchro/Xyz/Link summons.
        private static readonly int[] MonsterLocates = { 2, 3, 1 };
        private static readonly int[] SpellLocates = { 9, 10, 8 };
        private static readonly int[] EMZLocates = { 5, 6 };

        #endregion

        #region Event-tracked state

        private static int _localSeat = -1;
        private static Il2CppYgomGame.Duel.Engine.Phase _currentPhase
            = Il2CppYgomGame.Duel.Engine.Phase.Null;
        private static readonly DuelTurnTracker _turnTracker = new();
        private static readonly int[] _lp = { -1, -1 };
        private static bool _inDuel;
        private static bool _duelEnded;
        // Cards banished face-down: their names stay hidden
        private static readonly System.Collections.Generic.HashSet<int>
            _faceDownBanished = new();
        // Field face-up/face-down tracker fed by RunEffect events — used in
        // hollow-engine PvP duels where DLL_DuelGetCardFace returns 0 and
        // CardRoot.isStatusVisible falsely reports set Spell/Traps as face-up.
        private static readonly DuelFaceTracker _faceTracker = new();
        // Stack-zone cache (Graveyard, Banished, Extra Deck) and uid->cardId
        // map fed by RunEffect events as a secondary source alongside
        // Engine.pvpWork.currentEngineData.
        private static readonly DuelPileTracker _pileTracker = new();
        // Sticky latch for PvP/hollow-engine detection so dropping to 0 cards
        // in hand never flips IsEngineHollow back to false mid-duel.
        private static bool _latchedHollow;
        // Incremented whenever a field-affecting RunEffect fires (activation,
        // flip, move, list/dialog prompt) so hollow-engine direct commands can
        // verify whether the server accepted them instead of blindly speaking.
        private static int _fieldActionVersion;
        // Tracks WaitInput events so rejected direct commands (server bounces
        // back to WaitInput(MainPhase) without firing a list/activation event)
        // can be detected immediately.
        private static int _waitInputVersion;
        private static Il2CppYgomGame.Duel.Engine.MenuActType _lastWaitInputType
            = Il2CppYgomGame.Duel.Engine.MenuActType.Null;
        // Deduplicates debug "PvP stack" log spam during pile navigation.
        private static readonly System.Collections.Generic.Dictionary<(int Player, int Locate), int>
            _lastLoggedPvpStackCount = new();

        #endregion

        #region Public state properties

        public static bool InDuel => _inDuel;
        public static bool DuelEnded => _duelEnded;
        public static Il2CppYgomGame.Duel.Engine.Phase CurrentPhase => _currentPhase;
        public static int CurrentTurnPlayer => _turnTracker.CurrentPlayer;
        public static int TurnNumber => _turnTracker.TurnNumber;
        public static int FieldActionVersion => _fieldActionVersion;
        public static int WaitInputVersion => _waitInputVersion;
        public static Il2CppYgomGame.Duel.Engine.MenuActType LastWaitInputType => _lastWaitInputType;

        /// <summary>Engine's current input-wait mode (BattlePhase, CheckChain, LockOn, etc.).</summary>
        public static Il2CppYgomGame.Duel.Engine.MenuActType InputType
        {
            get
            {
                try
                {
                    return Il2CppYgomGame.Duel.DuelClient.instance?.worker2d?.curInputType
                        ?? Il2CppYgomGame.Duel.Engine.MenuActType.Null;
                }
                catch { return Il2CppYgomGame.Duel.Engine.MenuActType.Null; }
            }
        }

        #endregion

        #region Seat resolution

        /// <summary>
        /// Server seat assigned to the local player (0 or 1). Detected from
        /// the visual layer: nearHandCard is always the local viewer's hand,
        /// so the CardPlace.team of its first card IS our server seat. This
        /// works at duel start once hands are dealt — well before any user
        /// action — and works identically in single-player and PvP.
        ///
        /// Engine APIs (DLL_DuelGetMyPlayerNum, DLL_DuelMyself) are kept as
        /// a last-resort fallback; they're correct in single-player and
        /// lie in PvP, so we only consult them when the visual layer hasn't
        /// initialized yet (very brief window at duel start).
        /// </summary>
        public static int MyPlayerNum()
        {
            if (_localSeat == 0 || _localSeat == 1) return _localSeat;

            // Primary: nearHandCard's first card → its CardPlace.team
            try
            {
                var client = Il2CppYgomGame.Duel.DuelClient.instance;
                var hcm = client?.worker3d?.handCardManager;
                var nearHand = hcm?.nearHandCard;
                var list = nearHand?.m_InfoList;
                if (list != null && list.Count > 0)
                {
                    int uid = list[0].m_UniqueId;
                    var root = client.worker3d.goManager?.FindCardInstance(uid);
                    var place = root?.toLocator?.cardPlace;
                    if (place != null)
                    {
                        int seat = place.team;
                        if (seat == 0 || seat == 1)
                        {
                            _localSeat = seat;
                            DebugLogger.Log(LogCategory.Game, "DuelState",
                                $"Local seat detected: {seat} (via nearHandCard)");
                            return seat;
                        }
                    }
                }
            }
            catch { }

            // Secondary: any CardRoot whose CardStatus.nearSide is true
            try
            {
                var roots = Il2CppYgomGame.Duel.DuelClient.instance?.worker3d?.goManager?.cardRoots;
                if (roots != null)
                {
                    for (int i = 0; i < roots.Count; i++)
                    {
                        var root = roots[i];
                        var status = root?.cardStatus;
                        if (status != null && status.nearSide)
                        {
                            var place = root.toLocator?.cardPlace;
                            if (place != null && (place.team == 0 || place.team == 1))
                            {
                                _localSeat = place.team;
                                DebugLogger.Log(LogCategory.Game, "DuelState",
                                    $"Local seat detected: {_localSeat} (via nearSide CardRoot)");
                                return _localSeat;
                            }
                        }
                    }
                }
            }
            catch { }

            // Last resort: engine API (correct in single-player, wrong in PvP)
            try
            {
                int p = Il2CppYgomGame.Duel.Engine.DLL_DuelGetMyPlayerNum();
                if (p == 0 || p == 1) return p;
            }
            catch { }

            return 0;
        }

        public static int OppPlayerNum() => 1 - MyPlayerNum();

        /// <summary>
        /// Attempts to confirm the local player's seat (0 or 1). In hollow PvP
        /// duels this waits for the visual layer (nearHandCard or nearSide
        /// CardRoot) rather than trusting DLL_DuelGetMyPlayerNum, which returns 0
        /// even when the server assigns seat 1.
        /// </summary>
        public static bool TryConfirmLocalSeat()
        {
            if (_localSeat == 0 || _localSeat == 1) return true;
            MyPlayerNum();
            if (_localSeat == 0 || _localSeat == 1) return true;
            return !IsEngineHollow;
        }

        /// <summary>True iff the given engine/event player number is the local player.</summary>
        public static bool IsMine(int eventPlayer) => eventPlayer == MyPlayerNum();

        #endregion

        #region Vitals

        /// <summary>
        /// Returns LP for the given player from event-tracked state.
        /// Falls back to DLL_DuelGetLP if events haven't initialized.
        /// </summary>
        public static int GetLP(int player)
        {
            if (player < 0 || player > 1) return -1;
            if (_lp[player] >= 0) return _lp[player];
            try { return Il2CppYgomGame.Duel.Engine.DLL_DuelGetLP(player); }
            catch { return -1; }
        }

        #endregion

        #region Card lookups

        /// <summary>
        /// Returns the card at the given field position, or null if empty.
        /// "player" is the engine/event server seat. "locate" is the
        /// engine locate value (1/2/3 monsters, 8/9/10 spells, 6 EMZ, etc.).
        /// "slot" is the within-zone index, always 0 for one-slot field zones.
        /// </summary>
        public static CardSnapshot? GetFieldCard(int player, int locate, int slot)
        {
            var card = ReadFieldCard(player, locate, slot);
            if (!card.HasValue) return null;

            // Piles have no battle position or face of their own: the
            // graveyard is always open, the banished pile open except for
            // cards that went there face-down.
            if (locate == LocateGrave) return card.Value with { IsFaceUp = true };
            if (locate != LocateBanished) return card;

            bool isFaceUp = !_faceDownBanished.Contains(card.Value.UniqueId);
            return isFaceUp || IsMine(player)
                ? card.Value with { IsFaceUp = isFaceUp }
                : card.Value with { IsFaceUp = false, CardDbId = 0, Name = null };
        }

        private static CardSnapshot? ReadFieldCard(int player, int locate, int slot)
        {
            // Handle stack zones (Extra Deck, Graveyard, Banished, Deck) BEFORE
            // FindFieldCardRoot so a single pooled top CardRoot whose
            // locator.index == count - 1 cannot duplicate the top card at both
            // slot 0 and slot N-1 while slots 1..N-2 report Empty.
            if (IsStackZone(locate))
            {
                if (locate == LocateExtra)
                {
                    if (TryGetLiveExtraDeckCard(
                        player, slot, out CardSnapshot? liveExtra))
                    {
                        return liveExtra;
                    }

                    bool isHollow = IsEngineHollow;
                    if (isHollow
                        && TryGetPvpStackCard(player, LocateExtra, slot, out CardSnapshot? pvpExtra))
                    {
                        return pvpExtra;
                    }

                    int extraUid = 0;
                    try { extraUid = Il2CppYgomGame.Duel.Engine
                        .DLL_DuelGetCardUniqueID(player, LocateExtra, slot); }
                    catch { }
                    if (extraUid > 0)
                    {
                        if (!ExtraDeckSourcePolicy.CanRevealIdentity(player, MyPlayerNum()))
                            return null;
                        var byUid = FindCardRootByUid(extraUid);
                        if (byUid != null) return MakeSnapshot(byUid, isFaceUp: true);
                        return MakeContentSnapshot(extraUid);
                    }

                    if (_pileTracker.TryGetSlot(player, LocateExtra, slot,
                            out int pileExtraUid, out int pileExtraCid))
                    {
                        if (!ExtraDeckSourcePolicy.CanRevealIdentity(player, MyPlayerNum()))
                            return null;
                        var byUid = FindCardRootByUid(pileExtraUid);
                        if (byUid != null) return MakeSnapshot(byUid, isFaceUp: true);
                        if (pileExtraCid > 0) return BuildContentSnapshot(pileExtraCid, pileExtraUid);
                    }

                    // Only fall back to the static registered-deck array offline;
                    // in PvP it stays frozen at the starting deck count.
                    if (!isHollow)
                    {
                        var fromDeck = GetRegisteredDeckCard(player, LocateExtra, slot);
                        if (fromDeck.HasValue) return fromDeck;
                    }

                    return null;
                }

                // Deck: keep registered-deck fallback before engine/innerCards.
                if (locate == LocateDeck)
                {
                    var fromDeck = GetRegisteredDeckCard(player, locate, slot);
                    if (fromDeck.HasValue) return fromDeck;
                }

                // Graveyard / Banished (and Deck fallback):
                // 1. Offline engine API is authoritative when populated.
                int uid = 0;
                try { uid = Il2CppYgomGame.Duel.Engine
                    .DLL_DuelGetCardUniqueID(player, locate, slot); }
                catch { }
                if (uid > 0)
                {
                    var byUid = FindCardRootByUid(uid);
                    if (byUid != null) return MakeSnapshot(byUid, isFaceUp: true);
                    return MakeContentSnapshot(uid);
                }

                // 2. PvP authoritative source: Engine.pvpWork.currentEngineData.
                if (TryGetPvpStackCard(player, locate, slot, out CardSnapshot? pvpPile))
                    return pvpPile;

                // 3. Visual DeckCardPlace.innerCards.
                var innerRoot = GetStackPlaceInnerCard(player, locate, slot);
                if (innerRoot != null) return MakeSnapshot(innerRoot, isFaceUp: true);

                // 4. Event-tracked pile cache (RunEffect CardMove / CardHappen).
                if (_pileTracker.TryGetSlot(player, locate, slot, out int pUid, out int pCid))
                {
                    var byUid = FindCardRootByUid(pUid);
                    if (byUid != null) return MakeSnapshot(byUid, isFaceUp: true);
                    if (pCid > 0) return BuildContentSnapshot(pCid, pUid);
                    return new CardSnapshot(pUid, 0, null, 0, 0, 0,
                        IsAttack: false, IsFaceUp: false);
                }

                // 5. Direct CardRoot match (if any).
                var stackRoot = FindFieldCardRoot(player, locate, slot);
                if (stackRoot != null) return MakeSnapshot(stackRoot, isFaceUp: true);

                // 6. Last resort: walk cardRoots ONLY when it won't duplicate a
                // single pooled top card across a multi-card pile.
                int localPileNum = 0;
                try { localPileNum = GetStackPlace(player, locate)?.localCardNum ?? 0; } catch { }
                if (slot == 0 && localPileNum <= 1)
                {
                    var nthRoot = FindNthStackCardRoot(player, locate, slot);
                    if (nthRoot != null) return MakeSnapshot(nthRoot, isFaceUp: true);
                }
                return null;
            }

            var root = FindFieldCardRoot(player, locate, slot);
            if (root == null)
            {
                // Non-stack field zone (monsters 1-3, EMZ 5-6, spells 8-12).
                // Each locate is single-occupancy, so slot is always 0 and
                // ANY CardRoot whose (team, position) matches is the right
                // card regardless of its locator.index. Fusion summons and
                // other special summons can produce a CardRoot whose
                // locator.index != 0 (overlay-material bookkeeping etc.),
                // causing the strict FindFieldCardRoot lookup to miss the
                // monster that's actually there. Fall through to a
                // position-only walk to recover that case.
                if (slot == 0)
                {
                    try
                    {
                        var roots = Il2CppYgomGame.Duel.DuelClient.instance?.worker3d?.goManager?.cardRoots;
                        if (roots != null)
                        {
                            for (int i = 0; i < roots.Count; i++)
                            {
                                var r = roots[i];
                                var place = r?.toLocator?.cardPlace;
                                if (place != null
                                    && place.team == player
                                    && place.position == locate)
                                {
                                    root = r;
                                    break;
                                }
                            }
                        }
                    }
                    catch { }
                    if (root == null) return null;
                }
                else
                {
                    return null;
                }
            }

            bool isFaceUp = IsCardRootFaceUp(root, player, locate, slot);
            return MakeSnapshot(root, isFaceUp);
        }

        /// <summary>
        /// Resolves whether a field CardRoot is face-up using the exact same
        /// offline-engine / PvP event-tracker + visual-fallback rules as
        /// ReadFieldCard.
        /// </summary>
        public static bool IsCardRootFaceUp(
            Il2CppYgomGame.Duel.CardRoot root,
            int player,
            int locate,
            int slot = 0)
        {
            if (root == null) return false;

            // Face-up determination: engine's DLL_DuelGetCardFace is authoritative
            // in single-player (1=face-up, 0=face-down). In PvP it returns 0
            // everywhere, so we fall back to the event tracker + visual layer
            // when the engine appears hollow.
            int engineFace = -1;
            try
            {
                engineFace = Il2CppYgomGame.Duel.Engine.DLL_DuelGetCardFace(player, locate, slot);
            }
            catch { }

            if (engineFace == 1)
                return true;

            if (engineFace == 0 && !IsEngineHollow)
            {
                // Single-player: trust the engine's face=0 answer.
                return false;
            }

            // PvP fallback: prefer event-tracked face state (CardMove,
            // CardSet, CardFlipTurn, CutinActivate) so face-down set
            // Spell/Traps aren't misread as face-up when CardRoot's
            // isStatusVisible stays true. Fall back to visual flags
            // (locates 1-7 monster, 8-12 spell/trap) only when no event
            // was observed for this card (e.g. resumed duel).
            try
            {
                int rootUid = 0;
                try { rootUid = root.uniqueId; } catch { }
                bool? trackedFace = _faceTracker.TryGetFaceUp(rootUid, player, locate);
                bool monsterVis = root.isMonsterVisible;
                bool statusVis = root.isStatusVisible;
                bool isFaceUp = DuelFaceTracker.ResolvePvpFaceUp(
                    trackedFace, locate, monsterVis, statusVis);

                DebugLogger.Log(LogCategory.Game, "DuelState",
                    $"PvP face fallback: locate={locate} slot={slot} uid={rootUid} " +
                    $"tracked={trackedFace} statusVis={statusVis} monsterVis={monsterVis} " +
                    $"flipFlag={root.getParamTypeOpponentIdxAct} " +
                    $"finishFlipTurn={root.finishFlipTurn} -> isFaceUp={isFaceUp}");
                return isFaceUp;
            }
            catch { return true; }
        }

        /// <summary>
        /// Returns the hand card at the given slot for the given player, or
        /// null if the slot is empty. "player" is engine/event server seat;
        /// the local player's hand reads through nearHandCard, opponent's
        /// through farHandCard.
        /// </summary>
        public static CardSnapshot? GetHandCard(int player, int slot)
        {
            try
            {
                var hand = GetHandCardsFor(player);
                var list = hand?.m_InfoList;
                if (list == null || slot < 0 || slot >= list.Count) return null;

                var info = list[slot];
                if (info == null) return null;

                int uid = info.m_UniqueId;
                int mrk = info.m_Mrk;
                if (uid <= 0 && mrk <= 0) return null;

                // HandInfo doesn't carry level/atk/def — pull from Content
                // database using the mrk. Spells/traps return 0s here, which
                // is fine; consumers should check the card kind before
                // announcing stats.
                int level = 0, atk = 0, def = 0;
                if (mrk > 0)
                {
                    try
                    {
                        var content = Il2CppYgomGame.Card.Content.Instance;
                        if (content != null)
                        {
                            level = content.GetLevel(mrk);
                            atk = content.GetAtk(mrk);
                            def = content.GetDef2(mrk);
                        }
                    }
                    catch { }
                }

                return new CardSnapshot(uid, mrk, ResolveCardName(mrk),
                    atk, def, level, IsAttack: false, IsFaceUp: false);
            }
            catch { return null; }
        }

        /// <summary>
        /// Name of the hand card with this unique id, or null when it is not
        /// in the hand (yet) or its identity is unknown.
        /// </summary>
        public static string GetHandCardName(int player, int uniqueId)
        {
            if (uniqueId <= 0) return null;
            int size = GetHandSize(player);
            for (int slot = 0; slot < size; slot++)
            {
                var card = GetHandCard(player, slot);
                if (card?.UniqueId == uniqueId) return card.Value.Name;
            }
            return null;
        }

        /// <summary>Number of cards in the given player's hand.</summary>
        public static int GetHandSize(int player)
        {
            try
            {
                var hand = GetHandCardsFor(player);
                return hand?.m_InfoList?.Count ?? 0;
            }
            catch { return 0; }
        }

        /// <summary>
        /// Generic card count for a (player, locate) tuple. Hand routes
        /// through the visual layer; other locates try the engine first,
        /// then check the per-half-field DeckCardPlace for stack zones
        /// (extra deck, deck, grave, banished), and finally fall back to
        /// counting matching CardRoots if everything above is hollow.
        /// </summary>
        public static int GetCardCount(int player, int locate)
        {
            if (locate == LocateHand) return GetHandSize(player);

            if (locate == LocateExtra)
            {
                if (TryGetLiveExtraDeckCount(player, out int liveExtraCount))
                    return liveExtraCount;

                bool isHollow = IsEngineHollow;
                if (isHollow)
                {
                    if (TryGetPvpStackCount(player, LocateExtra, out int pvpExtraCount))
                    {
                        if (pvpExtraCount > 0) return pvpExtraCount;
                        int extraLocalNum = -1;
                        try { extraLocalNum = GetStackPlace(player, LocateExtra)?.localCardNum ?? -1; }
                        catch { }
                        if (extraLocalNum == 0) return 0;
                    }

                    try
                    {
                        int localNum = GetStackPlace(player, LocateExtra)?.localCardNum ?? 0;
                        if (localNum > 0) return localNum;
                    }
                    catch { }
                }

                int engineExtra = 0;
                try { engineExtra = Il2CppYgomGame.Duel.Engine.DLL_DuelGetCardNum(player, LocateExtra); }
                catch { }
                if (engineExtra > 0) return engineExtra;

                if (!isHollow)
                {
                    int registeredExtra = GetRegisteredDeckCount(player, LocateExtra);
                    if (registeredExtra > 0) return registeredExtra;
                }

                int trackedExtra = _pileTracker.GetCount(player, LocateExtra);
                if (trackedExtra > 0) return trackedExtra;

                return 0;
            }

            // Registered data is the initialization fallback for the local
            // Main Deck before a live stack is available.
            if (locate == LocateDeck)
            {
                int registered = GetRegisteredDeckCount(player, locate);
                if (registered > 0) return registered;
            }

            int engineCount = 0;
            try { engineCount = Il2CppYgomGame.Duel.Engine.DLL_DuelGetCardNum(player, locate); }
            catch { }
            if (engineCount > 0) return engineCount;

            if (IsStackZone(locate))
            {
                if (TryGetPvpStackCount(player, locate, out int pvpCount) && pvpCount > 0)
                    return pvpCount;

                var place = GetStackPlace(player, locate);
                if (place != null)
                {
                    try
                    {
                        int n = place.innerCards?.Count ?? 0;
                        if (n > 0) return n;
                        int alt = place.localCardNum;
                        if (alt > 0) return alt;
                    }
                    catch { }
                }

                int trackedCount = _pileTracker.GetCount(player, locate);
                if (trackedCount > 0) return trackedCount;
            }

            // Visual fallback — last resort. For non-stack zones this is the
            // primary PvP path.
            int count = 0;
            try
            {
                var roots = Il2CppYgomGame.Duel.DuelClient.instance?.worker3d?.goManager?.cardRoots;
                if (roots != null)
                {
                    for (int i = 0; i < roots.Count; i++)
                    {
                        var root = roots[i];
                        var place = root?.toLocator?.cardPlace;
                        if (place != null && place.team == player && place.position == locate)
                            count++;
                    }
                }
            }
            catch { }
            return count;
        }

        /// <summary>
        /// Returns the per-team DeckCardPlace for the given stack-zone locate
        /// (extra deck, deck, grave, banished). DuelFieldBase exposes a 2-
        /// element halfFields array — one HalfField per player — and each
        /// HalfField holds its side's extraPlace/deckPlace/gravePlace/
        /// excludePlace. Index 0 corresponds to server seat 0 and index 1 to
        /// server seat 1, matching CardPlace.team.
        /// </summary>
        private static Il2CppYgomGame.Duel.DeckCardPlace GetStackPlace(int player, int locate)
        {
            if (player != 0 && player != 1) return null;
            try
            {
                var field = Il2CppYgomGame.Duel.DuelClient.instance?.worker3d?.goManager?.duelField;
                var halves = field?.halfFields;
                if (halves == null || player >= halves.Count) return null;
                var half = halves[player];
                if (half == null) return null;
                switch (locate)
                {
                    case LocateExtra: return half.extraPlace;
                    case LocateDeck:  return half.deckPlace;
                    case LocateGrave: return half.gravePlace;
                    case LocateBanished: return half.excludePlace;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Returns the slot-th CardRoot stacked inside a half-field pile
        /// (grave/deck/extra) via DeckCardPlace.innerCards. The pile keeps
        /// its stacked roots here after they leave goManager.cardRoots, so
        /// this is the hollow-PvP content source for the graveyard. Logs the
        /// pile shape (innerCards vs localCardNum) on slot-0 reads so debug
        /// logs prove which source carries grave contents.
        /// </summary>
        private static Il2CppYgomGame.Duel.CardRoot GetStackPlaceInnerCard(
            int player, int locate, int slot)
        {
            try
            {
                var place = GetStackPlace(player, locate);
                if (place == null) return null;
                var inner = place.innerCards;
                int innerCount = inner?.Count ?? 0;

                if (slot == 0)
                {
                    int localNum = -1;
                    try { localNum = place.localCardNum; } catch { }
                    DebugLogger.Log(LogCategory.Game, "DuelState",
                        $"Pile shape p={player} l={locate}: " +
                        $"innerCards={innerCount} localCardNum={localNum}");
                }

                if (inner == null || slot < 0 || slot >= innerCount) return null;
                return inner[slot];
            }
            catch { return null; }
        }

        private static bool TryGetLiveExtraDeckCount(
            int player, out int count)
        {
            count = 0;
            try
            {
                var place = GetStackPlace(player, LocateExtra);
                var cards = place?.innerCards;
                if (!ExtraDeckSourcePolicy.UseLiveStack(
                    place != null,
                    place?.isLoaded == true,
                    cards?.Count ?? 0)) return false;

                count = cards.Count;
                return true;
            }
            catch { return false; }
        }

        private static bool TryGetLiveExtraDeckCard(
            int player, int slot, out CardSnapshot? card)
        {
            card = null;
            if (slot < 0) return false;
            try
            {
                var place = GetStackPlace(player, LocateExtra);
                var cards = place?.innerCards;
                if (!ExtraDeckSourcePolicy.UseLiveStack(
                    place != null,
                    place?.isLoaded == true,
                    cards?.Count ?? 0)) return false;

                // A populated stack is authoritative for slot existence, but
                // the opponent's Extra Deck identities remain hidden.
                if (!ExtraDeckSourcePolicy.CanRevealIdentity(
                    player, MyPlayerNum())) return true;

                if (slot < cards.Count && cards[slot] != null)
                    card = MakeSnapshot(cards[slot], isFaceUp: true);
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// Counts monsters / spells on the given player's field. Folds BOTH
        /// Extra Monster Zone slots (loc=5 left, loc=6 right) into the monster
        /// count so Synchro/Xyz/Link/Fusion summons appear in the F-key summary.
        /// </summary>
        public static void CountFieldCards(int player, out int monsters, out int spells)
        {
            monsters = 0;
            spells = 0;
            foreach (int loc in MonsterLocates)
                if (GetFieldCard(player, loc, 0) != null) monsters++;
            foreach (int emzLoc in EMZLocates)
                if (GetFieldCard(player, emzLoc, 0) != null) monsters++;
            foreach (int loc in SpellLocates)
                if (GetFieldCard(player, loc, 0) != null) spells++;
        }

        #endregion

        #region Commands (engine direct — these still work in PvP)

        public static uint GetCommandMask(int player, int locate, int slot)
        {
            try
            {
                uint mask = Il2CppYgomGame.Duel.Engine.DLL_DuelComGetCommandMask(player, locate, slot);
                if (mask != 0) return mask;
            }
            catch { }

            if (TryGetPvpEngineData(out var data))
            {
                try
                {
                    var bits = data.duelInfo?.Bits;
                    if (bits != null)
                    {
                        const byte comBitType = (byte)Il2CppYgomGame.Duel.Engine.Bits.Type.ComBit;
                        uint extraPileMask = 0;
                        for (int i = 0; i < bits.Length; i++)
                        {
                            var b = bits[i];
                            if (b == null
                                || b.Player != player
                                || b.Position != locate
                                || b.Types != comBitType
                                || b.Bit == 0)
                            {
                                continue;
                            }

                            if (b.Index == slot)
                            {
                                DebugLogger.Log(LogCategory.Game, "DuelState",
                                    $"PvP ComBit: p={player} loc={locate} slot={slot} mask=0x{b.Bit:X}");
                                return b.Bit;
                            }

                            if (locate == LocateExtra && slot > 0 && b.Index == 0)
                                extraPileMask = b.Bit;
                        }

                        if (extraPileMask != 0)
                        {
                            DebugLogger.Log(LogCategory.Game, "DuelState",
                                $"PvP ComBit: p={player} loc={locate} slot={slot} (pile slot 0) mask=0x{extraPileMask:X}");
                            return extraPileMask;
                        }
                    }
                }
                catch { }
            }

            return 0;
        }

        /// <summary>Records a known uniqueId -&gt; cardDbId mapping from duel events.</summary>
        public static void RememberCardId(int uniqueId, int cardDbId)
        {
            _pileTracker.RememberCardId(uniqueId, cardDbId);
        }

        /// <summary>
        /// Resolves a card name from PvP engine data or the event-tracked
        /// uid-&gt;cardId cache when CardRoot does not yet carry it.
        /// </summary>
        public static string TryGetKnownCardName(int uniqueId)
        {
            if (uniqueId <= 0) return null;

            int cardId = 0;
            if (TryFindPvpUidBaseByUid(uniqueId, out var uidBase))
            {
                try
                {
                    cardId = uidBase.stProp.CardID;
                    if (cardId > 0) _pileTracker.RememberCardId(uniqueId, cardId);
                }
                catch { }
            }

            if (cardId <= 0)
                cardId = _pileTracker.TryGetCardId(uniqueId);

            return cardId > 0 ? ResolveCardName(cardId) : null;
        }

        public static int GetAttackTargetMask(int player, int locate)
        {
            try { return Il2CppYgomGame.Duel.Engine.DLL_DuelGetAttackTargetMask(player, locate); }
            catch { return 0; }
        }

        #endregion

        #region Event hook (called from DuelEventAnnouncer.OnRunEffect)

        /// <summary>
        /// Updates DuelState's tracked counters from the RunEffect event
        /// stream. Called at the top of DuelEventAnnouncer.OnRunEffect so
        /// every consumer that reads DuelState during the same event cycle
        /// sees the fresh values.
        /// </summary>
        public static void OnRunEffect(int id, int p1, int p2, int p3)
        {
            var viewType = (Il2CppYgomGame.Duel.Engine.ViewType)id;
            switch (viewType)
            {
                case Il2CppYgomGame.Duel.Engine.ViewType.DuelStart:
                    _inDuel = true;
                    _duelEnded = false;
                    _localSeat = -1; // matchmaking may have assigned a new seat
                    _latchedHollow = false;
                    _currentPhase = Il2CppYgomGame.Duel.Engine.Phase.Null;
                    _turnTracker.Reset();
                    _faceDownBanished.Clear();
                    _faceTracker.Reset();
                    _pileTracker.Reset();
                    _fieldActionVersion = 0;
                    _waitInputVersion = 0;
                    _lastWaitInputType = Il2CppYgomGame.Duel.Engine.MenuActType.Null;
                    _lastLoggedPvpStackCount.Clear();
                    // Don't reset _lp — LifeSet fires BEFORE DuelStart with
                    // the starting values, and we want to keep them.
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.DuelEnd:
                    _duelEnded = true;
                    _inDuel = false;
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CardMove:
                    int movedUid = DuelEventDecoder.MoveUniqueId(p1);
                    var origin = DuelPosition.Decode(p2);
                    var destination = DuelPosition.Decode(p3);
                    _faceTracker.ObserveCardMove(movedUid, origin, destination);
                    int movedCardId = TryResolveMovedCardId(movedUid, origin, destination);
                    _pileTracker.ObserveCardMove(movedUid, origin, destination, movedCardId);
                    if (destination.Locate == LocateBanished && !destination.IsFaceUp)
                        _faceDownBanished.Add(movedUid);
                    else
                        _faceDownBanished.Remove(movedUid);
                    _fieldActionVersion++;
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CardCheat:
                    _pileTracker.RememberCardId(p3, p2);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CardHappen:
                    _pileTracker.RememberCardId(p3 & 0xFFFF, p2);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CardSet:
                    _faceTracker.ObserveCardSet(p1, p2);
                    _fieldActionVersion++;
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CardFlipTurn:
                    // p1 encodes the post-flip/turn DuelPosition (bit 14 is
                    // IsFaceUp). p2 is 0 on ATK<->DEF turns without a flip, so
                    // always read face state from flippedPos.IsFaceUp.
                    var flippedPos = DuelPosition.Decode(p1);
                    _faceTracker.ObserveFlipTurn(
                        flippedPos.Player, flippedPos.Locate, flippedPos.IsFaceUp);
                    _fieldActionVersion++;
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CutinFlip:
                    _faceTracker.ObserveFlipTurn(p1, p2, isFaceUp: true);
                    _fieldActionVersion++;
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CutinReverse:
                    var reversedPos = DuelPosition.Decode(p1);
                    _faceTracker.ObserveFlipTurn(
                        reversedPos.Player, reversedPos.Locate, isFaceUp: true);
                    _fieldActionVersion++;
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CutinActivate:
                    _faceTracker.ObserveActivated(p2);
                    _fieldActionVersion++;
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.CardBreak:
                case Il2CppYgomGame.Duel.Engine.ViewType.CardExplosion:
                    _faceTracker.ObserveRemoved(p3, p1, p2);
                    _fieldActionVersion++;
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.RunDialog:
                case Il2CppYgomGame.Duel.Engine.ViewType.RunList:
                case Il2CppYgomGame.Duel.Engine.ViewType.ChainSet:
                    _fieldActionVersion++;
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.PhaseChange:
                    _currentPhase = (Il2CppYgomGame.Duel.Engine.Phase)p2;
                    _turnTracker.ObservePhase(p1);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.TurnChange:
                    _turnTracker.ObserveTurnChange(p1);
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.LifeSet:
                    if (p1 == 0 || p1 == 1) _lp[p1] = p2;
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.LifeDamage:
                    // LifeDamage fires twice per damage event (p3 bit 0 set
                    // on first fire only). p2 is the delta (negative for
                    // damage, positive for recovery).
                    if ((p3 & 1) == 1 && (p1 == 0 || p1 == 1) && _lp[p1] >= 0)
                    {
                        _lp[p1] = Math.Max(0, _lp[p1] + p2);
                    }
                    break;

                case Il2CppYgomGame.Duel.Engine.ViewType.WaitInput:
                    // Resumed duels never fire DuelStart, so set InDuel here too
                    if (!_inDuel) _inDuel = true;
                    _lastWaitInputType = (Il2CppYgomGame.Duel.Engine.MenuActType)p1;
                    _waitInputVersion++;
                    break;
            }
        }

        /// <summary>Reset to a clean pre-duel state.</summary>
        public static void Reset()
        {
            _inDuel = false;
            _duelEnded = false;
            _localSeat = -1;
            _latchedHollow = false;
            _currentPhase = Il2CppYgomGame.Duel.Engine.Phase.Null;
            _turnTracker.Reset();
            _faceDownBanished.Clear();
            _faceTracker.Reset();
            _pileTracker.Reset();
            _fieldActionVersion = 0;
            _waitInputVersion = 0;
            _lastWaitInputType = Il2CppYgomGame.Duel.Engine.MenuActType.Null;
            _lastLoggedPvpStackCount.Clear();
            _lp[0] = -1;
            _lp[1] = -1;
        }

        #endregion

        #region Private helpers

        private static Il2CppYgomGame.Duel.HandCards GetHandCardsFor(int player)
        {
            try
            {
                var hcm = Il2CppYgomGame.Duel.DuelClient.instance?.worker3d?.handCardManager;
                if (hcm == null) return null;
                // "near" is always the local viewer's hand, "far" is opponent's.
                return player == MyPlayerNum() ? hcm.nearHandCard : hcm.farHandCard;
            }
            catch { return null; }
        }

        private static Il2CppYgomGame.Duel.CardRoot FindFieldCardRoot(
            int player, int locate, int slot)
        {
            try
            {
                var roots = Il2CppYgomGame.Duel.DuelClient.instance?.worker3d?.goManager?.cardRoots;
                if (roots == null) return null;

                for (int i = 0; i < roots.Count; i++)
                {
                    var root = roots[i];
                    if (root == null) continue;
                    var locator = root.toLocator;
                    var place = locator?.cardPlace;
                    if (place == null) continue;

                    if (place.team == player
                        && place.position == locate
                        && locator.index == slot)
                    {
                        return root;
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// True for multi-card zones (extra deck, grave, deck) where the
        /// visual layer's locator.index assignment may not match our
        /// 0-based slot enumeration — engine API is the authority.
        /// </summary>
        private static bool IsStackZone(int locate)
        {
            return locate == LocateExtra
                || locate == LocateGrave
                || locate == LocateBanished
                || locate == LocateDeck;
        }

        /// <summary>
        /// Finds the CardRoot whose uniqueId matches, regardless of its
        /// locator.index or position. Used for stack zones where engine
        /// gives us a uid but FindFieldCardRoot's index match misses.
        /// </summary>
        private static Il2CppYgomGame.Duel.CardRoot FindCardRootByUid(int uid)
        {
            if (uid <= 0) return null;
            try
            {
                var gom = Il2CppYgomGame.Duel.DuelClient.instance?.worker3d?.goManager;
                return gom?.FindCardInstance(uid);
            }
            catch { return null; }
        }

        /// <summary>
        /// PvP-safe stack-zone slot lookup. Walks cardRoots, collects every
        /// entry whose (team, position) matches, orders by locator.index for
        /// a stable mapping, returns the slot-th match. Used as the fallback
        /// when DLL_DuelGetCardUniqueID is hollow (PvP). Without this, Extra
        /// Deck cards whose locator.index is non-zero (notably when XYZ
        /// monsters are present) read as Empty even though the count is
        /// non-zero.
        ///
        /// Diagnostic: logs the per-call match count and locator.index list
        /// so a debug-mode log session can prove (or disprove) whether the
        /// CardRoots actually exist in PvP. If matchCount=0 the visual layer
        /// doesn't store extra-deck cards in cardRoots at all, and we need a
        /// different strategy (probably reading from a per-player extra-deck
        /// manager). If matchCount > 0 and the user still hears "Empty"
        /// then something downstream of MakeSnapshot is rejecting the
        /// result.
        /// </summary>
        private static Il2CppYgomGame.Duel.CardRoot FindNthStackCardRoot(
            int player, int locate, int slot)
        {
            if (slot < 0) return null;
            try
            {
                var roots = Il2CppYgomGame.Duel.DuelClient.instance?.worker3d?.goManager?.cardRoots;
                if (roots == null)
                {
                    DebugLogger.Log(LogCategory.Game, "DuelState",
                        $"FindNthStackCardRoot(p={player}, l={locate}, slot={slot}): cardRoots is null");
                    return null;
                }

                // Collect matching locator.index values for diagnostic logging.
                // Also remember the first matching CardRoot's cardId AND
                // cardPlane.cardModel.cardId — the latter is the privacy-
                // gated fallback used by MakeSnapshot; if BOTH are 0 then the
                // visual layer simply doesn't carry the cardId at this point
                // and we need a different data source.
                var indices = new System.Collections.Generic.List<int>();
                int firstCardId = -1, firstModelId = -1, firstUid = -1;
                for (int i = 0; i < roots.Count; i++)
                {
                    var root = roots[i];
                    var locator = root?.toLocator;
                    var place = locator?.cardPlace;
                    if (place != null && place.team == player && place.position == locate)
                    {
                        indices.Add(locator.index);
                        if (firstCardId < 0)
                        {
                            try { firstCardId = root.cardId; } catch { }
                            try { firstUid = root.uniqueId; } catch { }
                            try
                            {
                                var model = root.cardPlane?.cardModel;
                                firstModelId = model?.cardId ?? -1;
                            }
                            catch { }
                        }
                    }
                }

                DebugLogger.Log(LogCategory.Game, "DuelState",
                    $"FindNthStackCardRoot(p={player}, l={locate}, slot={slot}): " +
                    $"matches={indices.Count} indices=[{string.Join(",", indices)}] " +
                    $"firstCardId={firstCardId} firstModelId={firstModelId} firstUid={firstUid}");

                if (slot >= indices.Count) return null;

                // Pick the Nth match ordered by locator.index. Iterate
                // matchCount times, each pass selecting the smallest index
                // greater than what we've already chosen. O(n*k) where k is
                // matchCount, fine for tiny n.
                int chosenIndex = int.MinValue;
                Il2CppYgomGame.Duel.CardRoot chosenRoot = null;
                for (int pick = 0; pick <= slot; pick++)
                {
                    int bestIdx = int.MaxValue;
                    Il2CppYgomGame.Duel.CardRoot bestRoot = null;
                    for (int i = 0; i < roots.Count; i++)
                    {
                        var root = roots[i];
                        var locator = root?.toLocator;
                        var place = locator?.cardPlace;
                        if (place == null) continue;
                        if (place.team != player || place.position != locate) continue;

                        int idx = locator.index;
                        if (idx <= chosenIndex) continue; // already picked
                        if (idx < bestIdx)
                        {
                            bestIdx = idx;
                            bestRoot = root;
                        }
                    }
                    if (bestRoot == null) return null;
                    chosenIndex = bestIdx;
                    chosenRoot = bestRoot;
                }
                return chosenRoot;
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelState",
                    $"FindNthStackCardRoot threw: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Builds a CardSnapshot from the Content database for a uniqueId
        /// when no CardRoot exists in the visual layer (extra deck cards
        /// the engine knows about but hasn't materialized as 3D objects).
        /// Returns null if the cardId can't be resolved.
        /// </summary>
        private static CardSnapshot? MakeContentSnapshot(int uid)
        {
            int cardId = 0;
            try
            {
                uint resolved = Il2CppYgomGame.Duel.Engine
                    .DLL_DuelGetCardIDByUniqueID2(uid);
                if (resolved > 0 && resolved < 100000) cardId = (int)resolved;
            }
            catch { }
            return BuildContentSnapshot(cardId, uid);
        }

        /// <summary>
        /// Builds a CardSnapshot for a card identified only by its Content
        /// database id (cardDbId / mrk). Used when reading from the
        /// EngineInitializer's registered deck arrays, where each entry IS
        /// the cardDbId directly — no uniqueId, no CardRoot, no engine
        /// resolver needed. Returns null if cardId is out of range.
        /// </summary>
        private static CardSnapshot? BuildContentSnapshot(int cardId, int uid = 0)
        {
            if (cardId <= 0 || cardId >= 100000) return null;

            int atk = 0, def = 0, level = 0;
            try
            {
                var content = Il2CppYgomGame.Card.Content.Instance;
                if (content != null)
                {
                    atk = content.GetAtk(cardId);
                    def = content.GetDef2(cardId);
                    level = content.GetLevel(cardId);
                }
            }
            catch { }

            return new CardSnapshot(uid, cardId, ResolveCardName(cardId),
                atk, def, level, IsAttack: false, IsFaceUp: true);
        }

        /// <summary>
        /// Returns the inner Il2CppStructArray for the given player's
        /// (main / extra / side) deck from the EngineInitializer's cached
        /// registered-deck data. Outer index convention: 0=main, 1=extra,
        /// 2=side. Returns null when the engineInitializer isn't available,
        /// when the player slot is out of range (we only handle 0/1),
        /// when the deckType is out of range, or when the requested player
        /// isn't the local seat (opponent's deck is server-withheld and the
        /// array is empty client-side anyway — explicit gate keeps us safe
        /// if that ever changes).
        /// </summary>
        private static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<int>
            GetRegisteredDeckArray(int player, int deckType)
        {
            if (player != 0 && player != 1) return null;
            if (deckType < 0 || deckType > 2) return null;
            try
            {
                var init = Il2CppYgomGame.Duel.DuelClient.GetEngineInitializer();
                if (init == null) return null;
                // Privacy gate — only ever serve the local player's deck.
                if (player != init.myPlayerNum) return null;
                var deck = player switch
                {
                    0 => init.deck0,
                    1 => init.deck1,
                    _ => null
                };
                if (deck == null || deck.Length <= deckType) return null;
                return deck[deckType];
            }
            catch { return null; }
        }

        /// <summary>
        /// Snapshot for a card identified only by its position in the
        /// registered-deck array. Locate maps to deck type: Extra (14) →
        /// outer[1], Deck (15) → outer[0]. Used for stack zones in PvP
        /// where the visual layer doesn't materialize all cards and the
        /// engine's DLL_Duel queries are hollow.
        /// </summary>
        private static CardSnapshot? GetRegisteredDeckCard(int player, int locate, int slot)
        {
            if (slot < 0) return null;
            int deckType = locate switch
            {
                LocateExtra => 1,
                LocateDeck => 0,
                _ => -1
            };
            if (deckType < 0) return null;
            var inner = GetRegisteredDeckArray(player, deckType);
            if (inner == null || slot >= inner.Length) return null;
            int cardId = inner[slot];
            return BuildContentSnapshot(cardId);
        }

        /// <summary>
        /// Count of cards in the registered deck array for the given stack
        /// zone. Returns 0 for opponents / non-stack locates / when the
        /// engine cache isn't ready. Used by GetCardCount as the primary
        /// source for the local player's extra deck and main deck in PvP.
        /// </summary>
        private static int GetRegisteredDeckCount(int player, int locate)
        {
            int deckType = locate switch
            {
                LocateExtra => 1,
                LocateDeck => 0,
                _ => -1
            };
            if (deckType < 0) return 0;
            var inner = GetRegisteredDeckArray(player, deckType);
            return inner?.Length ?? 0;
        }

        private static CardSnapshot MakeSnapshot(Il2CppYgomGame.Duel.CardRoot root,
            bool isFaceUp)
        {
            int cardId = 0, uniqueId = 0, atk = 0, def = 0, level = 0;
            bool isAttack = false;
            try { cardId = root.cardId; } catch { }
            try { uniqueId = root.uniqueId; } catch { }
            try { atk = root.atk; } catch { }
            try { def = root.def; } catch { }
            try { level = root.level; } catch { }
            try { isAttack = root.isAttack; } catch { }

            // Fall back to CardModel.cardId when the root reports 0. The visual
            // layer renders face-down stack cards (extra deck, deck) with
            // root.cardId=0 — but the underlying CardPlane/CardModel had to
            // load the actual card texture and still carries the real id.
            // This recovers names for extra-deck CardRoots in PvP where the
            // engine uid path is hollow.
            //
            // Privacy gate: only apply when the card is face-up (public info)
            // OR owned by the local player (you may see your own set cards'
            // identities). Without this gate the fallback would leak the
            // opponent's set monsters / face-down spells if the client
            // happens to know them (e.g., AI duels where the engine has full
            // visibility).
            if (cardId == 0)
            {
                bool localOwned = false;
                try
                {
                    var team = root.toLocator?.cardPlace?.team ?? -1;
                    localOwned = team >= 0 && team == MyPlayerNum();
                }
                catch { }

                if (isFaceUp || localOwned)
                {
                    try
                    {
                        var model = root.cardPlane?.cardModel;
                        if (model != null) cardId = model.cardId;
                    }
                    catch { }
                }
            }

            return new CardSnapshot(uniqueId, cardId, ResolveCardName(cardId),
                atk, def, level, isAttack, isFaceUp);
        }

        /// <summary>
        /// True when the local duel engine is hollow (online PvP where the
        /// server runs duel logic and the client engine is a renderer).
        /// Uses Engine.IsOnline and Engine.pvpWork first, plus a sticky latch
        /// so emptying the local player's hand never flips this back to false.
        /// </summary>
        public static bool IsEngineHollow
        {
            get
            {
                bool isOnline = false;
                bool hasPvpWork = false;
                int engineHand = 0;
                int visualHand = 0;

                try { isOnline = Il2CppYgomGame.Duel.Engine.IsOnline; } catch { }
                try { hasPvpWork = Il2CppYgomGame.Duel.Engine.s_instance?.pvpWork != null; } catch { }
                try
                {
                    int my = MyPlayerNum();
                    try { engineHand = Il2CppYgomGame.Duel.Engine
                        .DLL_DuelGetCardNum(my, LocateHand); }
                    catch { }
                    var hand = GetHandCardsFor(my);
                    visualHand = hand?.m_InfoList?.Count ?? 0;
                }
                catch { }

                return DuelPvpStatePolicy.ResolveIsEngineHollow(
                    isOnline,
                    hasPvpWork,
                    _latchedHollow,
                    engineHand,
                    visualHand,
                    out _latchedHollow);
            }
        }

        private static bool TryGetPvpEngineData(
            out Il2CppYgomGame.Duel.Engine.PvpEngineData data)
        {
            data = null;
            try
            {
                data = Il2CppYgomGame.Duel.Engine.s_instance?.pvpWork?.currentEngineData;
                return data != null;
            }
            catch
            {
                data = null;
                return false;
            }
        }

        private static bool TryFindPvpUidBase(
            Il2CppYgomGame.Duel.Engine.PvpEngineData data,
            int player,
            int locate,
            int slot,
            out Il2CppYgomGame.Duel.Engine.PvpUIDBase uidBase)
        {
            uidBase = null;
            if (data == null) return false;
            try
            {
                uint key = Il2CppYgomGame.Duel.Engine._PosKey(player, locate, slot);
                var uidBases = data.uidBases;
                if (uidBases == null) return false;

                var posTbl = data.posTbl;
                if (posTbl != null && posTbl.TryGetValue(key, out ushort rawVal))
                {
                    var uidTbl = data.uidTbl;
                    if (uidTbl != null && uidTbl.TryGetValue(rawVal, out ushort idx)
                        && idx < uidBases.Length)
                    {
                        var candidate = uidBases[idx];
                        if (candidate != null && candidate.wUid == rawVal)
                        {
                            uidBase = candidate;
                            RememberPvpUidBase(uidBase);
                            return true;
                        }
                    }

                    if (rawVal < uidBases.Length)
                    {
                        var candidate = uidBases[rawVal];
                        if (candidate != null
                            && (candidate.nPos == key || candidate.wUid == rawVal))
                        {
                            uidBase = candidate;
                            RememberPvpUidBase(uidBase);
                            return true;
                        }
                    }

                    for (int i = 0; i < uidBases.Length; i++)
                    {
                        var candidate = uidBases[i];
                        if (candidate != null && candidate.wUid == rawVal)
                        {
                            uidBase = candidate;
                            RememberPvpUidBase(uidBase);
                            return true;
                        }
                    }
                }

                for (int i = 0; i < uidBases.Length; i++)
                {
                    var candidate = uidBases[i];
                    if (candidate != null && candidate.nPos == key)
                    {
                        uidBase = candidate;
                        RememberPvpUidBase(uidBase);
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool TryFindPvpUidBaseByUid(
            int uid,
            out Il2CppYgomGame.Duel.Engine.PvpUIDBase uidBase)
        {
            uidBase = null;
            if (uid <= 0 || uid > ushort.MaxValue) return false;
            if (!TryGetPvpEngineData(out var data)) return false;

            try
            {
                var uidBases = data.uidBases;
                if (uidBases == null) return false;

                ushort key = (ushort)uid;
                var uidTbl = data.uidTbl;
                if (uidTbl != null && uidTbl.TryGetValue(key, out ushort idx)
                    && idx < uidBases.Length)
                {
                    var candidate = uidBases[idx];
                    if (candidate != null && candidate.wUid == key)
                    {
                        uidBase = candidate;
                        RememberPvpUidBase(uidBase);
                        return true;
                    }
                }

                for (int i = 0; i < uidBases.Length; i++)
                {
                    var candidate = uidBases[i];
                    if (candidate != null && candidate.wUid == key)
                    {
                        uidBase = candidate;
                        RememberPvpUidBase(uidBase);
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static void RememberPvpUidBase(
            Il2CppYgomGame.Duel.Engine.PvpUIDBase uidBase)
        {
            try
            {
                int cardId = uidBase.stProp.CardID;
                if (cardId > 0)
                    _pileTracker.RememberCardId(uidBase.wUid, cardId);
            }
            catch { }
        }

        private static bool TryGetPvpStackCount(
            int player,
            int locate,
            out int count)
        {
            count = 0;
            if (!TryGetPvpEngineData(out var data)) return false;
            try
            {
                var posTbl = data.posTbl;
                if (posTbl == null) return false;

                for (int i = 0; i < 200; i++)
                {
                    uint key = Il2CppYgomGame.Duel.Engine._PosKey(player, locate, i);
                    if (!posTbl.ContainsKey(key)) break;
                    count++;
                }

                if (Main.DebugMode && count > 0)
                {
                    var key = (player, locate);
                    if (!_lastLoggedPvpStackCount.TryGetValue(key, out int prev)
                        || prev != count)
                    {
                        _lastLoggedPvpStackCount[key] = count;
                        int uidBaseLen = data.uidBases?.Length ?? 0;
                        int bitsLen = data.duelInfo?.Bits?.Length ?? 0;
                        DebugLogger.Log(LogCategory.Game, "DuelState",
                            $"PvP stack p={player} l={locate}: posTblCount={count} " +
                            $"uidBases={uidBaseLen} bits={bitsLen}");
                    }
                }
                return true;
            }
            catch
            {
                count = 0;
                return false;
            }
        }

        private static bool TryGetPvpStackCard(
            int player,
            int locate,
            int slot,
            out CardSnapshot? card)
        {
            card = null;
            if (slot < 0) return false;
            if (!TryGetPvpEngineData(out var data)) return false;

            if (locate == LocateExtra
                && !ExtraDeckSourcePolicy.CanRevealIdentity(player, MyPlayerNum()))
            {
                return true;
            }

            if (!TryFindPvpUidBase(data, player, locate, slot, out var uidBase))
                return false;

            try
            {
                int uid = uidBase.wUid;
                int cardId = 0;
                try { cardId = uidBase.stProp.CardID; } catch { }
                if (cardId <= 0) cardId = _pileTracker.TryGetCardId(uid);
                if (cardId <= 0)
                {
                    var byUid = FindCardRootByUid(uid);
                    if (byUid != null) return (card = MakeSnapshot(byUid, isFaceUp: locate == LocateGrave)).HasValue;
                }

                if (cardId > 0)
                {
                    card = BuildContentSnapshot(cardId, uid);
                    return card.HasValue;
                }

                card = new CardSnapshot(uid, 0, null, 0, 0, 0,
                    IsAttack: false, IsFaceUp: false);
                return true;
            }
            catch
            {
                card = null;
                return false;
            }
        }

        private static int TryResolveMovedCardId(
            int uid,
            DuelPosition from,
            DuelPosition to)
        {
            if (uid <= 0) return 0;

            bool allowHiddenModel = IsMine(from.Player) || from.IsFaceUp || to.IsFaceUp;
            try
            {
                var root = FindCardRootByUid(uid);
                if (root != null)
                {
                    int id = 0;
                    try { id = root.cardId; } catch { }
                    if (id > 0 && id < 100000) return id;
                    if (allowHiddenModel)
                    {
                        try
                        {
                            var model = root.cardPlane?.cardModel;
                            if (model != null && model.cardId > 0 && model.cardId < 100000)
                                return model.cardId;
                        }
                        catch { }
                    }
                }
            }
            catch { }

            if (from.Locate == LocateHand)
            {
                try
                {
                    var hand = GetHandCardsFor(from.Player);
                    var list = hand?.m_InfoList;
                    if (list != null)
                    {
                        for (int i = 0; i < list.Count; i++)
                        {
                            var info = list[i];
                            if (info != null && info.m_UniqueId == uid && info.m_Mrk > 0)
                                return info.m_Mrk;
                        }
                    }
                }
                catch { }
            }

            if (TryFindPvpUidBaseByUid(uid, out var uidBase))
            {
                try
                {
                    int id = uidBase.stProp.CardID;
                    if (id > 0 && id < 100000) return id;
                }
                catch { }
            }

            return _pileTracker.TryGetCardId(uid);
        }

        private static string ResolveCardName(int cardDbId)
        {
            if (cardDbId <= 0 || cardDbId > 100000) return null;
            try
            {
                var content = Il2CppYgomGame.Card.Content.Instance;
                if (content == null) return null;
                string name = content.GetName(cardDbId);
                return string.IsNullOrEmpty(name) ? null : name;
            }
            catch { return null; }
        }

        #endregion
    }
}
