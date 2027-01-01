using System;
using System.Collections.Generic;

namespace DuelLinksAccess
{
    /// <summary>
    /// A field position as the duel engine packs it into event parameters:
    /// bit 0 player, bits 1-5 locate, bits 6-13 slot, bit 14 face up,
    /// bit 15 turned (defense position).
    /// </summary>
    public readonly record struct DuelPosition(
        int Player, int Locate, int Slot, bool IsFaceUp, bool IsDefense)
    {
        /// <summary>Locate of the hand.</summary>
        public const int Hand = 13;
        /// <summary>Locate of the Extra Deck.</summary>
        public const int ExtraDeck = 14;
        /// <summary>Locate of the main deck.</summary>
        public const int Deck = 15;
        /// <summary>Locate of the graveyard.</summary>
        public const int Grave = 16;
        /// <summary>Locate of the banished pile.</summary>
        public const int Banished = 17;

        /// <summary>Unpacks an engine position.</summary>
        public static DuelPosition Decode(int packed) => new(
            packed & 1,
            (packed >> 1) & 0x1F,
            (packed >> 6) & 0xFF,
            (packed & 0x4000) != 0,
            (packed & 0x8000) != 0);

        /// <summary>Main monster zones (1-3) and Extra Monster Zones (5-6).</summary>
        public bool IsMonsterZone => IsMonsterLocate(Locate);

        /// <summary>Any zone on the field: monsters, spells, field spell.</summary>
        public bool IsField => Locate >= 1 && Locate <= 12;

        /// <summary>Whether a locate is a monster zone.</summary>
        public static bool IsMonsterLocate(int locate) => locate >= 1 && locate <= 7;
    }

    /// <summary>What a card movement means to the player.</summary>
    public enum CardMoveKind
    {
        /// <summary>Covered by another event, or not worth speaking.</summary>
        None,
        /// <summary>Deck to hand as a draw.</summary>
        Draw,
        /// <summary>Deck or Extra Deck to hand, not a draw.</summary>
        AddedToHand,
        /// <summary>Graveyard, banished pile or field to hand.</summary>
        ReturnedToHand,
        /// <summary>Anywhere to the deck or Extra Deck.</summary>
        ReturnedToDeck,
        /// <summary>Hand to graveyard.</summary>
        Discarded,
        /// <summary>Deck or Extra Deck to graveyard.</summary>
        SentFromDeck,
        /// <summary>Field to graveyard without being destroyed.</summary>
        SentToGrave,
        /// <summary>Tributed.</summary>
        Tributed,
        /// <summary>Anywhere to the banished pile.</summary>
        Banished,
        /// <summary>Field to the other player's field.</summary>
        ControlChanged,
        /// <summary>Set face down; the CardSet event announces it.</summary>
        Set,
    }

    /// <summary>How a monster CardFlipTurn event should be announced.</summary>
    public enum MonsterFlipTurnAnnouncement
    {
        None,
        FlippedFaceUp,
        TurnedFaceDown,
        SwitchedToAttack,
        SwitchedToDefense,
    }

    /// <summary>How a monster was special summoned (engine SpSummonType).</summary>
    public enum SpecialSummonKind
    {
        /// <summary>Fusion.</summary>
        Fusion = 0,
        /// <summary>No particular method.</summary>
        Generic = 1,
        /// <summary>Synchro.</summary>
        Synchro = 2,
        /// <summary>Ritual.</summary>
        Ritual = 3,
        /// <summary>Xyz.</summary>
        Xyz = 4,
        /// <summary>Pendulum.</summary>
        Pendulum = 5,
        /// <summary>Link.</summary>
        Link = 6,
        /// <summary>Maximum (Rush Duel).</summary>
        Maximum = 7,
        /// <summary>Contact fusion (Rush Duel).</summary>
        ContactFusion = 100,
    }

    /// <summary>
    /// Decodes the integer parameters of DuelClient.RunEffect events. Layouts
    /// were read from live logs and from the game's own duel-log writer
    /// (RunEffectWorkerLog); see docs/game-api.md.
    /// </summary>
    public static class DuelEventDecoder
    {
        // Engine CardMoveType, low byte of the upper half of CardMove p1.
        // The upper bits are flags (cost, deck top, deck bottom).
        private const int MoveSet = 5;
        private const int MoveBreak = 6;
        private const int MoveExplosion = 7;
        private const int MoveSacrifice = 8;
        private const int MoveDraw = 9;
        private const int MoveUsed = 12;

        /// <summary>Unique id of the moved card (CardMove p1).</summary>
        public static int MoveUniqueId(int param1) => param1 & 0xFFFF;

        /// <summary>Classifies a CardMove event.</summary>
        public static CardMoveKind ClassifyMove(
            int param1, DuelPosition from, DuelPosition to)
        {
            int type = (param1 >> 16) & 0xFF;

            switch (to.Locate)
            {
                case DuelPosition.Hand:
                    if (from.Locate == DuelPosition.Hand) return CardMoveKind.None;
                    if (from.Locate == DuelPosition.Deck)
                        return type == MoveDraw
                            ? CardMoveKind.Draw : CardMoveKind.AddedToHand;
                    if (from.Locate == DuelPosition.ExtraDeck)
                        return CardMoveKind.AddedToHand;
                    return CardMoveKind.ReturnedToHand;

                case DuelPosition.Deck:
                case DuelPosition.ExtraDeck:
                    return from.Locate == DuelPosition.Deck
                        || from.Locate == DuelPosition.ExtraDeck
                            ? CardMoveKind.None : CardMoveKind.ReturnedToDeck;

                case DuelPosition.Banished:
                    return from.Locate == DuelPosition.Banished
                        ? CardMoveKind.None : CardMoveKind.Banished;

                case DuelPosition.Grave:
                    if (type == MoveSacrifice) return CardMoveKind.Tributed;
                    // Destruction has its own event; a spent spell going to
                    // the graveyard is expected.
                    if (type == MoveBreak || type == MoveExplosion || type == MoveUsed)
                        return CardMoveKind.None;
                    if (from.Locate == DuelPosition.Hand) return CardMoveKind.Discarded;
                    if (from.Locate == DuelPosition.Deck
                        || from.Locate == DuelPosition.ExtraDeck)
                        return CardMoveKind.SentFromDeck;
                    return from.Locate == DuelPosition.Grave
                        ? CardMoveKind.None : CardMoveKind.SentToGrave;
            }

            if (to.IsField && from.IsField && to.Player != from.Player)
                return CardMoveKind.ControlChanged;
            return to.IsField && type == MoveSet ? CardMoveKind.Set : CardMoveKind.None;
        }

        /// <summary>
        /// Whether the local player is allowed to hear the moved card's name:
        /// their own cards, and opposing cards that were or become visible.
        /// </summary>
        public static bool IsMoveIdentityPublic(
            DuelPosition from, DuelPosition to, int localPlayer)
        {
            if (from.Player == localPlayer) return true;
            if (from.Locate == DuelPosition.Grave) return true;
            if ((from.IsField || from.Locate == DuelPosition.Banished)
                && from.IsFaceUp) return true;
            return to.IsFaceUp && to.Locate != DuelPosition.Hand
                && to.Locate != DuelPosition.Deck
                && to.Locate != DuelPosition.ExtraDeck;
        }

        /// <summary>Summon method announced by RunFusion for the next RunSpSummon.</summary>
        public static SpecialSummonKind SummonKind(int runFusionParam3)
        {
            int kind = runFusionParam3 >> 16;
            return Enum.IsDefined(typeof(SpecialSummonKind), kind)
                ? (SpecialSummonKind)kind : SpecialSummonKind.Generic;
        }

        /// <summary>Position of the link in its chain (ChainSet / ChainRun p3).</summary>
        public static int ChainNumber(int param3) => param3 & 0xFFFF;

        /// <summary>Unique id of the chained card (ChainSet / ChainRun p3).</summary>
        public static int ChainUniqueId(int param3) => (param3 >> 16) & 0xFFFF;

        /// <summary>
        /// Results of a RunCoin event, true for heads. The slot bits of the
        /// status word hold the number of coins; each set face bit is a coin
        /// that landed face up.
        /// </summary>
        public static IReadOnlyList<bool> CoinResults(int status, int faces)
        {
            int count = DuelPosition.Decode(status).Slot;
            var results = new List<bool>();
            for (int i = 0; i < count && i < 16; i++)
                results.Add((faces & (1 << i)) != 0);
            return results;
        }

        /// <summary>Number rolled in a RunDice event (p3).</summary>
        public static int DiceResult(int param3) => param3 & 0xFFFF;

        /// <summary>
        /// Classifies a CardFlipTurn event on a monster zone, distinguishing
        /// face-up/face-down flips from battle position turns (ATK &lt;-&gt; DEF)
        /// and suppressing duplicates already announced by CutinTurn or
        /// CutinReverse.
        /// </summary>
        public static MonsterFlipTurnAnnouncement ClassifyMonsterFlipTurn(
            DuelPosition postState,
            int param2,
            int param3,
            bool wasRecentlyTurnedByCutin,
            bool wasRecentlyFlipSummoned)
        {
            if (!postState.IsMonsterZone) return MonsterFlipTurnAnnouncement.None;
            if (!postState.IsFaceUp) return MonsterFlipTurnAnnouncement.TurnedFaceDown;
            if (wasRecentlyFlipSummoned) return MonsterFlipTurnAnnouncement.None;
            if (wasRecentlyTurnedByCutin) return MonsterFlipTurnAnnouncement.None;
            if (param2 == 0 && param3 == 2)
            {
                return postState.IsDefense
                    ? MonsterFlipTurnAnnouncement.SwitchedToDefense
                    : MonsterFlipTurnAnnouncement.SwitchedToAttack;
            }
            return MonsterFlipTurnAnnouncement.FlippedFaceUp;
        }

        /// <summary>Attack target of a BattleAttack event (p3).</summary>
        public const int AttackTargetPending = -1;
        /// <summary>BattleAttack p3 for an attack on the player.</summary>
        public const int AttackTargetDirect = 7;
    }
}
