namespace DuelLinksAccess
{
    public static class DialogControlPolicy
    {
        public static bool ShouldInclude(
            bool hasSelectable,
            bool interactable,
            bool nameLooksInteractive,
            bool selectedTab)
        {
            if (hasSelectable) return interactable || selectedTab;
            return nameLooksInteractive;
        }

        public static bool CanActivate(
            bool hasSelectable, bool interactable)
        {
            return !hasSelectable || interactable;
        }

        /// <summary>
        /// Decides whether a generic control (<c>ButtonSet</c>, <c>btn</c>, or
        /// <c>card</c>) may borrow its display label from an adjacent sibling.
        /// Never borrows when the control already has its own label, or when
        /// the sibling is another interactive button rather than a paired
        /// Htjson <c>TextArea</c> or a passive text container.
        /// </summary>
        public static bool CanBorrowSiblingLabel(
            string selfName,
            bool selfHasOwnLabel,
            string siblingName,
            bool siblingHasSelectable)
        {
            if (selfHasOwnLabel)
                return false;

            if (selfName != "ButtonSet" && selfName != "btn" && selfName != "card")
                return false;

            if (string.IsNullOrEmpty(siblingName))
                return false;

            if (siblingName == selfName)
                return false;

            if (!siblingHasSelectable)
                return true;

            return selfName == "ButtonSet" && siblingName == "TextArea";
        }
    }
}
