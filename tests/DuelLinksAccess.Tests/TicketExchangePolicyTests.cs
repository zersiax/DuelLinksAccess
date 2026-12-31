using Xunit;

namespace DuelLinksAccess.Tests;

public sealed class TicketExchangePolicyTests
{
    [Theory]
    // decideButton present: it is the mode's real gate and wins outright.
    [InlineData(true, true, false, false, TicketExchangeAction.ConfirmViaDecide)]
    [InlineData(true, false, false, false, TicketExchangeAction.Reject)]
    // decideButton present-but-disabled is rejected even if exchangeButton
    // would be interactable — never confirm against the wrong control.
    [InlineData(true, false, true, true, TicketExchangeAction.Reject)]
    // decideButton absent: fall back to exchangeButton's own gate.
    [InlineData(false, false, true, true, TicketExchangeAction.InvokeExchangeButton)]
    [InlineData(false, false, true, false, TicketExchangeAction.Reject)]
    // Neither control available: refuse rather than blindly calling
    // DecideClicked() (the old bug that hard-errored the game).
    [InlineData(false, false, false, false, TicketExchangeAction.Reject)]
    public void ChooseAction_GatesOnActiveConfirmButton(
        bool decidePresent,
        bool decideInteractable,
        bool exchangePresent,
        bool exchangeInteractable,
        TicketExchangeAction expected)
    {
        Assert.Equal(expected, TicketExchangePolicy.ChooseAction(
            decidePresent, decideInteractable,
            exchangePresent, exchangeInteractable));
    }

    [Theory]
    // Hidden decideButton (present=true, active=false) must NOT block an active
    // interactable exchangeButton (CardTrader Regular Inventory mode).
    [InlineData(true, false, false, true, true, true, TicketExchangeAction.InvokeExchangeButton)]
    [InlineData(true, false, true, true, true, true, TicketExchangeAction.InvokeExchangeButton)]
    // Active but non-interactable decideButton still rejects.
    [InlineData(true, true, false, true, true, true, TicketExchangeAction.Reject)]
    // Active interactable decideButton confirms via DecideClicked.
    [InlineData(true, true, true, true, false, false, TicketExchangeAction.ConfirmViaDecide)]
    // Hidden exchangeButton (present=true, active=false, interactable=true) must reject.
    [InlineData(false, false, false, true, false, true, TicketExchangeAction.Reject)]
    public void ChooseAction_IgnoresInactivePrefabButtons(
        bool decidePresent,
        bool decideActive,
        bool decideInteractable,
        bool exchangePresent,
        bool exchangeActive,
        bool exchangeInteractable,
        TicketExchangeAction expected)
    {
        Assert.Equal(expected, TicketExchangePolicy.ChooseAction(
            decidePresent, decideActive, decideInteractable,
            exchangePresent, exchangeActive, exchangeInteractable));
    }

    [Theory]
    [InlineData(true, false, false, 1, TicketSelectionAction.Add)]
    [InlineData(false, true, false, 1, TicketSelectionAction.Deselect)]
    [InlineData(false, true, true, 3, TicketSelectionAction.Deselect)]
    // Single-card picker replaces current choice cleanly when user picks another card.
    [InlineData(false, false, true, 1, TicketSelectionAction.ReplaceSingle)]
    // Multi-card picker must never silently clear previous choices.
    [InlineData(false, false, true, 3, TicketSelectionAction.Reject)]
    // Cost / possession failures reject even in single-card mode.
    [InlineData(false, false, false, 1, TicketSelectionAction.Reject)]
    public void ChooseSelectionAction_SupportsToggleAndSingleReplace(
        bool canAdd,
        bool isSameSelected,
        bool atSelectionLimit,
        int maxSelectable,
        TicketSelectionAction expected)
    {
        Assert.Equal(expected, TicketExchangePolicy.ChooseSelectionAction(
            canAdd, isSameSelected, atSelectionLimit, maxSelectable));
    }

    [Theory]
    [InlineData(TicketExchangePolicy.ModeCardTrader, true, "ticket_trader_regular_entered")]
    [InlineData(TicketExchangePolicy.ModeTrChgKira2, true, "ticket_trader_glossy_entered")]
    [InlineData(TicketExchangePolicy.ModeTrChgKira3, true, "ticket_trader_prismatic_entered")]
    [InlineData(TicketExchangePolicy.ModeBoxChip, true, "ticket_boxchip_entered")]
    [InlineData(TicketExchangePolicy.ModeRespectOrb, true, "ticket_respectorb_entered")]
    [InlineData(99, true, "ticket_trader_entered")]
    [InlineData(0, false, "ticket_entered")]
    public void GetModeIntroLocKey_MatchesCardGetterMode(int mode, bool isTraderMode, string expected)
    {
        Assert.Equal(expected, TicketExchangePolicy.GetModeIntroLocKey(mode, isTraderMode));
    }

    [Theory]
    // After initial scan with a filter bar present, 0 cards in mainChoiceData means 0 search/filter matches.
    [InlineData(true, 0, true, true, true)]
    // During initial scan (not yet done), allow fallback while choiceData finishes loading.
    [InlineData(true, 0, false, true, false)]
    // Non-empty choiceData does not trigger the empty-filter guard.
    [InlineData(true, 5, true, true, false)]
    // Without choiceData or without a filter bar, allow legacy list fallbacks.
    [InlineData(false, 0, true, true, false)]
    [InlineData(true, 0, true, false, false)]
    public void ShouldKeepEmptyFilteredResult_PreservesZeroMatchSearches(
        bool hasChoiceData,
        int choiceDataCount,
        bool initialScanDone,
        bool hasFilterBar,
        bool expected)
    {
        Assert.Equal(expected, TicketExchangePolicy.ShouldKeepEmptyFilteredResult(
            hasChoiceData, choiceDataCount, initialScanDone, hasFilterBar));
    }
}
