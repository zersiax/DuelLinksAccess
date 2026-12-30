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
}
