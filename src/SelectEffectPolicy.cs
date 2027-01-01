namespace DuelLinksAccess
{
    /// <summary>
    /// Pure decision logic for SelectEffectDialog — the multi-effect picker
    /// shared by cards and duelist skills that offer more than one effect.
    /// </summary>
    public static class SelectEffectPolicy
    {
        /// <summary>
        /// Whether the currently selected effect can be confirmed.
        /// SelectEffectDialog uses okButton (btnSet1) for mandatory choices and
        /// okButton2 (btnSet2) for cancellable choices; disabled/already-used
        /// effects set the active OK button's interactable flag to false.
        /// </summary>
        public static bool CanConfirm(
            bool ok1Active,
            bool ok1Interactable,
            bool ok2Active,
            bool ok2Interactable,
            bool hasAnyOkButton)
        {
            if (ok2Active)
                return ok2Interactable;

            if (ok1Active)
                return ok1Interactable;

            if (hasAnyOkButton)
                return ok1Interactable || ok2Interactable;

            return true;
        }

        /// <summary>
        /// Whether the dialog allows cancelling. The game sets cancelIdx to -1
        /// when choosing an effect is mandatory (e.g. after activating a skill).
        /// </summary>
        public static bool CanCancel(int cancelIdx) => cancelIdx >= 0;

        /// <summary>
        /// Moves the focused effect index by <paramref name="delta"/> with
        /// wrap-around. Returns 0 when <paramref name="count"/> is non-positive.
        /// </summary>
        public static int StepIndex(int currentIndex, int count, int delta)
        {
            if (count <= 0)
                return 0;

            int normalized = ((currentIndex % count) + count) % count;
            return ((normalized + delta) % count + count) % count;
        }
    }
}
