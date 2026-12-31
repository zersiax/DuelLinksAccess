namespace DuelLinksAccess
{
    public enum TicketExchangeAction
    {
        /// <summary>No confirm control is currently valid — do nothing.</summary>
        Reject,

        /// <summary>Invoke exchangeButton.onClick (card-trader-style modes).</summary>
        InvokeExchangeButton,

        /// <summary>Call DecideClicked() (ticket / dream-ticket / choice flow).</summary>
        ConfirmViaDecide,
    }

    public enum TicketSelectionAction
    {
        /// <summary>Add the focused card to the reward selection.</summary>
        Add,

        /// <summary>Focused card is already selected — remove it from the selection.</summary>
        Deselect,

        /// <summary>Single-card picker already has another card chosen — clear and add the focused card.</summary>
        ReplaceSingle,

        /// <summary>Cannot add or replace (insufficient cost, max copies, or multi-select limit).</summary>
        Reject,
    }

    public static class TicketExchangePolicy
    {
        // Mirrors Il2CppYgomGame.CardList.CardGetterViewController.MODE values.
        public const int ModeCardTrader = 1;
        public const int ModeTrChgKira2 = 2;
        public const int ModeTrChgKira3 = 3;
        public const int ModeExChgKira2 = 4;
        public const int ModeExChgKira3 = 5;
        public const int ModeBoxChip = 10;
        public const int ModeRespectOrb = 12;
        /// <summary>
        /// Decides how — and whether — to submit a CardGetter confirmation.
        ///
        /// CardGetterViewController exposes two possible confirm controls:
        ///   - <c>decideButton</c>, driven by the game's <c>setDecideButton()</c>,
        ///     is the confirm for the ticket / dream-ticket / choice flow.
        ///     <c>exchangeButton</c> is null in those modes.
        ///   - <c>exchangeButton</c> is the confirm for card-trader-style modes.
        ///
        /// Whichever control the active mode uses, its <c>interactable</c> flag is
        /// the game's authoritative "a valid selection may be submitted now" gate.
        /// We must never submit while the active control is non-interactable:
        /// calling <c>DecideClicked()</c> with an empty or already-consumed
        /// selection makes the game hard-error to the title screen
        /// ("An error has occurred"). Blindly calling <c>DecideClicked()</c>
        /// whenever <c>exchangeButton</c> happened to be null was exactly that bug.
        /// </summary>
        public static TicketExchangeAction ChooseAction(
            bool decidePresent, bool decideInteractable,
            bool exchangePresent, bool exchangeInteractable)
        {
            return ChooseAction(
                decidePresent, decidePresent, decideInteractable,
                exchangePresent, exchangePresent, exchangeInteractable);
        }

        /// <summary>
        /// Overload that separates object presence from activeInHierarchy. A hidden
        /// prefab button (present == true, active == false) is not the active mode's
        /// confirm gate and must not block the visible confirm control (e.g. an
        /// inactive decideButton in CardTrader mode while exchangeButton is active).
        /// </summary>
        public static TicketExchangeAction ChooseAction(
            bool decidePresent, bool decideActive, bool decideInteractable,
            bool exchangePresent, bool exchangeActive, bool exchangeInteractable)
        {
            // decideButton, when present and active, is the mode's real confirm gate.
            if (decidePresent && decideActive)
                return decideInteractable
                    ? TicketExchangeAction.ConfirmViaDecide
                    : TicketExchangeAction.Reject;

            // Otherwise fall back to the card-trader exchange button when active.
            if (exchangePresent && exchangeActive)
                return exchangeInteractable
                    ? TicketExchangeAction.InvokeExchangeButton
                    : TicketExchangeAction.Reject;

            // No active confirm control available: nothing safe to trigger.
            return TicketExchangeAction.Reject;
        }

        /// <summary>
        /// Decides what Enter should do on a CardGetter card based on the game's
        /// addibility check and the picker's selection cap. Pressing Enter on an
        /// already-selected card toggles it off; pressing Enter on a different card
        /// in a single-card picker replaces the current pick instead of stranding
        /// the user at the selection limit. Multi-card pickers never auto-clear.
        /// </summary>
        public static TicketSelectionAction ChooseSelectionAction(
            bool canAdd,
            bool isSameSelected,
            bool atSelectionLimit,
            int maxSelectable)
        {
            if (canAdd)
                return TicketSelectionAction.Add;

            if (isSameSelected)
                return TicketSelectionAction.Deselect;

            if (atSelectionLimit && maxSelectable == 1)
                return TicketSelectionAction.ReplaceSingle;

            return TicketSelectionAction.Reject;
        }

        /// <summary>
        /// Returns the intro announcement localization key for the active
        /// CardGetterViewController.MODE.
        /// </summary>
        public static string GetModeIntroLocKey(int mode, bool isTraderMode) => mode switch
        {
            ModeCardTrader => "ticket_trader_regular_entered",
            ModeTrChgKira2 or ModeExChgKira2 => "ticket_trader_glossy_entered",
            ModeTrChgKira3 or ModeExChgKira3 => "ticket_trader_prismatic_entered",
            ModeBoxChip => "ticket_boxchip_entered",
            ModeRespectOrb => "ticket_respectorb_entered",
            _ => isTraderMode ? "ticket_trader_entered" : "ticket_entered",
        };

        /// <summary>
        /// Decides whether TicketExchangeHandler should trust an empty
        /// mainChoiceData list (0 cards) instead of falling back to unfiltered
        /// master lists (choiceList / exchangeList). When the screen already
        /// completed its initial scan and has filter/search UI active, 0 entries
        /// in mainChoiceData means the active filter or text search matched no cards.
        /// </summary>
        public static bool ShouldKeepEmptyFilteredResult(
            bool hasChoiceData,
            int choiceDataCount,
            bool initialScanDone,
            bool hasFilterBar)
        {
            return hasChoiceData
                && choiceDataCount == 0
                && initialScanDone
                && hasFilterBar;
        }
    }
}
