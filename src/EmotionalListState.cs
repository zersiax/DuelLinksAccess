namespace DuelLinksAccess
{
    /// <summary>
    /// Navigation state for the game's EmotionalList (scrollable card picker).
    /// </summary>
    public sealed class EmotionalListState
    {
        public bool IsActive { get; set; }
        public int Index { get; set; }
        public int Count { get; set; }
        public bool IsHandled { get; set; }
        public float HandledUntil { get; set; }

        /// <summary>
        /// True for view-style lists (selectMaxNum == 0 with an active
        /// Confirm button), e.g. "look at the top N cards of your deck".
        /// The user reviews the cards and confirms; nothing is selected.
        /// </summary>
        public bool ViewOnly { get; set; }

        /// <summary>
        /// True while a command-style list (Summon/Attack/Chain/Timing) is
        /// waiting for its action buttons to appear after the card was picked.
        /// Input is swallowed during these few frames.
        /// </summary>
        public bool CommandPending { get; set; }

        /// <summary>Focused entry in the action list the navigator holds for the picked card.</summary>
        public int CommandIndex { get; set; }

        /// <summary>Marks the list as handled so re-detection is suppressed briefly.</summary>
        public void MarkHandled(float now, float timeout)
        {
            IsHandled = true;
            HandledUntil = now + timeout;
        }

        /// <summary>Clears all state.</summary>
        public void Reset()
        {
            IsActive = false;
            Index = 0;
            Count = 0;
            IsHandled = false;
            HandledUntil = 0f;
            ViewOnly = false;
            CommandPending = false;
            CommandIndex = 0;
        }
    }
}
