namespace DuelLinksAccess
{
    public enum TraderListOpenAction
    {
        /// <summary>Invoke OnClickExchange() when the primary exchange button is active.</summary>
        OpenViaExchange,

        /// <summary>Invoke OnClickOpenList() when the list button is active.</summary>
        OpenViaConfirmList,

        /// <summary>Replay the carousel tile tap OnClickCard(itemId, rareId) as fallback.</summary>
        OpenViaCardTap,
    }

    public static class TradeExecutionPolicy
    {
        // Mirrors Il2CppYgomGame.Single.CardTraderInfoBase.Type values.
        public const int ItemTypeCard = 0;
        public const int ItemTypeList = 4;
        public const int ItemTypeChangeCard = 8;
        public const int ItemTypeBoxChip = 9;
        public const int ItemTypeRespectOrb = 13;

        public static bool CanClick(
            int expectedItemId,
            int actualItemId,
            bool buttonActive,
            bool buttonInteractable)
        {
            return expectedItemId > 0
                && actualItemId == expectedItemId
                && buttonActive
                && buttonInteractable;
        }

        /// <summary>
        /// Verifies that the Card Trader carousel's currently centered item matches
        /// the user's focused offer. Regular trades carry a positive itemId, while
        /// rarity-list entries (Type.List) share itemId == 0 and are identified by
        /// their (itemType, gId, rareId) tuple. Requiring itemType equality ensures
        /// a stale BoxChip or other item can never be dispatched in place of a list.
        /// </summary>
        public static bool IsMatchingSelection(
            int expectedType,
            int expectedItemId,
            int expectedGId,
            long expectedRareId,
            int actualType,
            int actualItemId,
            int actualGId,
            long actualRareId)
        {
            if (expectedType != actualType)
                return false;

            if (expectedItemId > 0)
                return actualItemId == expectedItemId;

            return actualGId == expectedGId && actualRareId == expectedRareId;
        }

        /// <summary>
        /// Chooses how to open a centered Card Trader rarity list (Type.List) based
        /// on the live button state after SetCurrent has settled. Prefers an active
        /// interactable exchange button over confirmListButton so a primary trade-list
        /// entry never falls back to a secondary preview when both exist, and falls
        /// back to the carousel cell tap when neither button is active.
        /// </summary>
        public static TraderListOpenAction ChooseListOpenAction(
            bool exchangeActive,
            bool exchangeInteractable,
            bool confirmListActive,
            bool confirmListInteractable)
        {
            if (exchangeActive && exchangeInteractable)
                return TraderListOpenAction.OpenViaExchange;

            if (confirmListActive && confirmListInteractable)
                return TraderListOpenAction.OpenViaConfirmList;

            if (exchangeActive)
                return TraderListOpenAction.OpenViaExchange;

            if (confirmListActive)
                return TraderListOpenAction.OpenViaConfirmList;

            return TraderListOpenAction.OpenViaCardTap;
        }

        /// <summary>
        /// Maps a Card Trader Type.List entry's rareId (Kirarity level, not R/SR/UR
        /// card rarity) to its localization key: 1 = Regular Inventory (CardTrader),
        /// 2 = Upgrade to Glossy (TrChgKira2), 3 = Upgrade to Prismatic (TrChgKira3).
        /// Returns null for unknown values so callers can fall back cleanly.
        /// </summary>
        public static string GetListLocKey(long rareId) => rareId switch
        {
            1 => "trader_list_regular",
            2 => "trader_list_glossy",
            3 => "trader_list_prismatic",
            _ => null,
        };

        /// <summary>
        /// True for Card Trader carousel offers that open a CardGetter card-selection
        /// screen via OnClickExchange() (Regular Inventory / Glossy / Prismatic lists,
        /// BOX Chip Exchange, and Respect Orb Exchange) rather than a single-item
        /// OpenExchangeConfirmDialog.
        /// </summary>
        public static bool OpensExchangeScreen(int itemType)
        {
            return itemType == ItemTypeList
                || itemType == ItemTypeBoxChip
                || itemType == ItemTypeRespectOrb;
        }

        /// <summary>
        /// True when a Card Trader carousel entry represents a card (Card or
        /// ChangeCard with a positive card mrk), so browsing announces compact
        /// card stats and C/I reads the full card description via CardFormatter.
        /// </summary>
        public static bool IsCardOffer(int itemType, int itemId)
        {
            return itemId > 0
                && (itemType == ItemTypeCard || itemType == ItemTypeChangeCard);
        }
    }
}
