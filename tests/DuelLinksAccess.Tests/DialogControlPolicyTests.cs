using Xunit;

namespace DuelLinksAccess.Tests;

public sealed class DialogControlPolicyTests
{
    [Theory]
    [InlineData(true, true, false, false, true)]
    [InlineData(true, false, true, true, true)]
    [InlineData(true, false, true, false, false)]
    [InlineData(false, false, true, false, true)]
    [InlineData(false, false, false, false, false)]
    public void ShouldInclude_OnlyKeepsUsableControlsAndSelectedTabs(
        bool hasSelectable,
        bool interactable,
        bool nameLooksInteractive,
        bool selectedTab,
        bool expected)
    {
        Assert.Equal(expected, DialogControlPolicy.ShouldInclude(
            hasSelectable,
            interactable,
            nameLooksInteractive,
            selectedTab));
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    public void CanActivate_RejectsDisabledSelectable(
        bool hasSelectable, bool interactable, bool expected)
    {
        Assert.Equal(expected, DialogControlPolicy.CanActivate(
            hasSelectable, interactable));
    }

    [Theory]
    // ConfirmDialog has two sibling "btn" GOs (NO and TRADE): never borrow from each other
    [InlineData("btn", true, "btn", true, false)]
    [InlineData("btn", false, "btn", true, false)]
    [InlineData("btn", true, "TextArea", false, false)]
    // Label-less "btn" next to another interactive button must not steal its text
    [InlineData("btn", false, "Button1", true, false)]
    // Label-less "btn" next to a passive label container may borrow text
    [InlineData("btn", false, "div", false, true)]
    // Htjson rows pair a label-less ButtonSet with a clickable sibling TextArea
    [InlineData("ButtonSet", false, "TextArea", true, true)]
    [InlineData("ButtonSet", false, "TextArea", false, true)]
    [InlineData("ButtonSet", true, "TextArea", true, false)]
    [InlineData("ButtonSet", false, "ButtonSet", true, false)]
    [InlineData("ButtonSet", false, "btn", true, false)]
    // Cards may borrow from a passive caption sibling, never another card
    [InlineData("card", false, "div", false, true)]
    [InlineData("card", false, "card", true, false)]
    // Other control names do not use the ButtonSet sibling fallback
    [InlineData("ConfirmButton", false, "div", false, false)]
    [InlineData("btn", false, "", false, false)]
    public void CanBorrowSiblingLabel_PreventsPeerButtonLabelSwap(
        string selfName,
        bool selfHasOwnLabel,
        string siblingName,
        bool siblingHasSelectable,
        bool expected)
    {
        Assert.Equal(expected, DialogControlPolicy.CanBorrowSiblingLabel(
            selfName, selfHasOwnLabel, siblingName, siblingHasSelectable));
    }
}
