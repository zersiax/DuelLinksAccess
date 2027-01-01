namespace DuelLinksAccess
{
    /// <summary>
    /// Classifies how a hidden or unidentified card inside EmotionalList
    /// should be announced to the player, preserving privacy while still
    /// reporting its zone/mode instead of falling back to "Unknown card".
    /// </summary>
    public enum HiddenEmotionalCardKind
    {
        None,
        OpponentFaceDownMonster,
        OpponentFaceDownSpellTrap,
        OpponentFaceDownBanished,
        OpponentHandCard,
        OpponentFaceDownOther,
        GenericFaceDown,
    }

    /// <summary>
    /// Pure, unit-testable rules for PvP engine state detection,
    /// EmotionalList face-down classification, fallback dialog suppression,
    /// and discard counter filtering.
    /// </summary>
    public static class DuelPvpStatePolicy
    {
        private const int SpellTrapLocateMin = 8;
        private const int SpellTrapLocateMax = 12;

        /// <summary>
        /// Determines whether the local duel engine is hollow (online PvP
        /// where the server owns state and DLL_Duel* queries return 0 or
        /// stale values). Keeps a sticky latch for the duration of the duel
        /// so emptying the local player's hand (0 cards) never flips PvP
        /// detection back to false.
        /// </summary>
        public static bool ResolveIsEngineHollow(
            bool isOnline,
            bool hasPvpWork,
            bool previouslyLatchedHollow,
            int engineHandCount,
            int visualHandCount,
            out bool newLatchedHollow)
        {
            if (isOnline || hasPvpWork)
            {
                newLatchedHollow = true;
                return true;
            }

            if (engineHandCount > 0)
            {
                newLatchedHollow = false;
                return false;
            }

            if (visualHandCount > 0)
            {
                newLatchedHollow = true;
                return true;
            }

            newLatchedHollow = previouslyLatchedHollow;
            return previouslyLatchedHollow;
        }

        /// <summary>
        /// Classifies an EmotionalList entry that must be hidden or described
        /// by its face-down mode and zone/card type. Never gated on
        /// <paramref name="hasCardDbId"/> so it behaves identically in both
        /// online PvP (cardDbId == 0) and offline Solo/AI (cardDbId &gt; 0).
        /// </summary>
        public static HiddenEmotionalCardKind ClassifyHiddenEmotionalCard(
            bool isOpponent,
            bool isFaceUp,
            bool hasCardDbId,
            bool? listCardFace,
            int locate)
        {
            if (isOpponent)
            {
                if (!isFaceUp || !hasCardDbId || listCardFace == false)
                {
                    if (DuelPosition.IsMonsterLocate(locate))
                        return HiddenEmotionalCardKind.OpponentFaceDownMonster;
                    if (locate >= SpellTrapLocateMin && locate <= SpellTrapLocateMax)
                        return HiddenEmotionalCardKind.OpponentFaceDownSpellTrap;
                    if (locate == DuelPosition.Banished)
                        return HiddenEmotionalCardKind.OpponentFaceDownBanished;
                    if (locate == DuelPosition.Hand)
                        return HiddenEmotionalCardKind.OpponentHandCard;
                    return HiddenEmotionalCardKind.OpponentFaceDownOther;
                }

                return HiddenEmotionalCardKind.None;
            }

            if (!hasCardDbId && (listCardFace == false || !isFaceUp))
                return HiddenEmotionalCardKind.GenericFaceDown;

            return HiddenEmotionalCardKind.None;
        }

        /// <summary>
        /// Returns the localization key describing a hidden EmotionalList
        /// card, or null when the card identity can be announced normally.
        /// </summary>
        public static string GetHiddenEmotionalCardLocKey(HiddenEmotionalCardKind kind)
        {
            return kind switch
            {
                HiddenEmotionalCardKind.OpponentFaceDownMonster
                    => "duel_emo_opp_face_down_monster",
                HiddenEmotionalCardKind.OpponentFaceDownSpellTrap
                    => "duel_emo_opp_face_down_spell_trap",
                HiddenEmotionalCardKind.OpponentFaceDownBanished
                    => "duel_emo_opp_face_down_banished",
                HiddenEmotionalCardKind.OpponentHandCard
                    => "duel_emo_opp_hand_card",
                HiddenEmotionalCardKind.OpponentFaceDownOther
                    => "duel_emo_opp_face_down_card",
                HiddenEmotionalCardKind.GenericFaceDown
                    => "duel_face_down_card",
                _ => null,
            };
        }

        /// <summary>
        /// Decides whether a RunDialog event should speak the generic
        /// fallback "Duel prompt" when no DialogMix text is available.
        /// Suppressed in hollow PvP (where DialogGetMixNum always returns 0)
        /// and whenever an active UI prompt already announced itself.
        /// </summary>
        public static bool ShouldSpeakFallbackDialogPrompt(
            bool isEmptyText,
            bool isEngineHollow,
            int param3,
            bool hasActiveUiPrompt)
        {
            if (!isEmptyText) return true;
            if (param3 == 0) return false;
            if (isEngineHollow || hasActiveUiPrompt) return false;
            return true;
        }

        /// <summary>
        /// Returns false once the DiscardDialog remaining count hits 0
        /// (or is blank) so the closing frame does not speak "0 card(s)".
        /// </summary>
        public static bool ShouldAnnounceDiscardRemain(string remainText)
        {
            if (string.IsNullOrWhiteSpace(remainText))
                return false;

            int value = 0;
            bool foundDigit = false;
            foreach (char c in remainText)
            {
                if (c >= '0' && c <= '9')
                {
                    foundDigit = true;
                    if (value < 1000000)
                        value = value * 10 + (c - '0');
                }
                else if (foundDigit)
                {
                    break;
                }
            }

            if (foundDigit && value <= 0)
                return false;

            return true;
        }

        /// <summary>
        /// Suppresses a delayed opponent CardMove(Draw) announcement when the
        /// CutinDraw fallback already announced that draw within the window.
        /// Local player draws are never suppressed so the card name can still
        /// be spoken once it resolves.
        /// </summary>
        public static bool ShouldSuppressOpponentDrawAfterCutin(
            bool isOpponent,
            float lastCutinFallbackAnnouncedAt,
            float now,
            float suppressWindowSeconds)
        {
            return isOpponent
                && lastCutinFallbackAnnouncedAt >= 0f
                && (now - lastCutinFallbackAnnouncedAt) <= suppressWindowSeconds;
        }

        /// <summary>
        /// Returns true when an announcement matches the previous one within the
        /// dedup window and the caller did not opt out (for example, distinct
        /// consecutive draws of two copies of the same card in one frame).
        /// </summary>
        public static bool ShouldThrottleAnnouncement(
            string message,
            string lastMessage,
            float elapsedSeconds,
            float throttleSeconds,
            bool allowDuplicate)
        {
            return !allowDuplicate
                && message == lastMessage
                && elapsedSeconds < throttleSeconds;
        }
    }
}
