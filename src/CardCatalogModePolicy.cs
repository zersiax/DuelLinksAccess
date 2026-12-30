namespace DuelLinksAccess
{
    /// <summary>
    /// Pure classification of CardListViewController modes so CardCatalogHandler
    /// distinguishes interactive pickers (conversion, ChangeCard, Special Processing)
    /// from view-only browse lists (such as the Box Chip preview list).
    /// Values mirror Il2CppYgomGame.CardList.CardListViewController.MODE.
    /// </summary>
    public static class CardCatalogModePolicy
    {
        public const int ModeCard = 0;
        public const int ModeList = 1;
        public const int ModeBoxChip = 2;
        public const int ModeLimit = 3;
        public const int ModeOpenPack = 4;
        public const int ModeOpenPackRare = 5;
        public const int ModeOpenStructure = 6;
        public const int ModeSelProcess = 7;
        public const int ModeChronicle = 8;
        public const int ModeLinked = 9;
        public const int ModePopular = 10;
        public const int ModePossDetail = 11;
        public const int ModeSelProcessDetail = 12;

        /// <summary>
        /// True when CardList_PC is showing a view-only card list (for example
        /// the Box Chip eligible-card preview opened via confirmListButton),
        /// where tapping a card only updates the visual detail pane and cannot
        /// submit a trade or conversion.
        /// </summary>
        public static bool IsReadOnlyBrowseMode(int mode, bool hasGoldButton)
        {
            if (hasGoldButton)
                return false;

            return mode == ModeCard
                || mode == ModeBoxChip
                || mode == ModeLimit
                || mode == ModeLinked
                || mode == ModePopular;
        }

        /// <summary>
        /// True only when IsCardSrcButtonActivate represents an interactive
        /// source-picker eligibility check (Special Processing). In view-only
        /// lists like BoxChip, IsCardSrcButtonActivate checks the "How to Obtain"
        /// button instead and must not be announced as "can be used".
        /// </summary>
        public static bool ShouldAnnounceSelectableState(int mode, bool hasGoldButton)
        {
            if (hasGoldButton)
                return false;

            return mode == ModeSelProcess || mode == ModeSelProcessDetail;
        }
    }
}
