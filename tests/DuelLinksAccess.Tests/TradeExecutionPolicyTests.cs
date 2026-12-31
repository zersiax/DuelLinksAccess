using Xunit;

namespace DuelLinksAccess.Tests;

public sealed class TradeExecutionPolicyTests
{
    [Theory]
    [InlineData(42, 42, true, true, true)]
    [InlineData(42, 43, true, true, false)]
    [InlineData(42, -1, true, true, false)]
    [InlineData(42, 42, false, true, false)]
    [InlineData(42, 42, true, false, false)]
    public void CanClick_RequiresMatchingSelectionAndUsableButton(
        int expectedItemId,
        int actualItemId,
        bool buttonActive,
        bool buttonInteractable,
        bool expected)
    {
        Assert.Equal(expected, TradeExecutionPolicy.CanClick(
            expectedItemId,
            actualItemId,
            buttonActive,
            buttonInteractable));
    }

    [Theory]
    // Regular card trade (type=0, itemId>0): matches by type and itemId.
    [InlineData(0, 12345, 10, 0, 0, 12345, 10, 0, true)]
    [InlineData(0, 12345, 10, 0, 0, 99999, 11, 0, false)]
    // Rarity list (type=4, itemId=0): matches by (type, gId, rareId).
    [InlineData(4, 0, -3, 3, 4, 0, -3, 3, true)]
    [InlineData(4, 0, -2, 2, 4, 0, -2, 2, true)]
    [InlineData(4, 0, -3, 3, 4, 0, -2, 2, false)]
    // Stale BoxChip (type=9, itemId=207) must NEVER match Ultra Rare card list (type=4).
    [InlineData(4, 0, -3, 3, 9, 207, 0, 0, false)]
    // Stale Chroniclizer (type=12, itemId=0, gId=0, rareId=0) must NEVER match a rarity list.
    [InlineData(4, 0, -3, 3, 12, 0, 0, 0, false)]
    public void IsMatchingSelection_DistinguishesRarityListsAndStaleItems(
        int expectedType, int expectedItemId, int expectedGId, long expectedRareId,
        int actualType, int actualItemId, int actualGId, long actualRareId,
        bool expected)
    {
        Assert.Equal(expected, TradeExecutionPolicy.IsMatchingSelection(
            expectedType, expectedItemId, expectedGId, expectedRareId,
            actualType, actualItemId, actualGId, actualRareId));
    }

    [Theory]
    // Primary exchange button active + interactable wins (even if confirmList is also active).
    [InlineData(true, true, false, false, TraderListOpenAction.OpenViaExchange)]
    [InlineData(true, true, true, true, TraderListOpenAction.OpenViaExchange)]
    // Only confirmListButton active + interactable -> OnClickOpenList.
    [InlineData(false, false, true, true, TraderListOpenAction.OpenViaConfirmList)]
    [InlineData(true, false, true, true, TraderListOpenAction.OpenViaConfirmList)]
    // Neither interactable, prefer whichever is active in hierarchy.
    [InlineData(true, false, false, false, TraderListOpenAction.OpenViaExchange)]
    [InlineData(false, false, true, false, TraderListOpenAction.OpenViaConfirmList)]
    [InlineData(true, false, true, false, TraderListOpenAction.OpenViaExchange)]
    // Neither active -> replay carousel tile tap OnClickCard.
    [InlineData(false, false, false, false, TraderListOpenAction.OpenViaCardTap)]
    public void ChooseListOpenAction_SelectsExpectedControl(
        bool exchangeActive,
        bool exchangeInteractable,
        bool confirmListActive,
        bool confirmListInteractable,
        TraderListOpenAction expected)
    {
        Assert.Equal(expected, TradeExecutionPolicy.ChooseListOpenAction(
            exchangeActive, exchangeInteractable,
            confirmListActive, confirmListInteractable));
    }

    [Theory]
    [InlineData(1, "trader_list_regular")]
    [InlineData(2, "trader_list_glossy")]
    [InlineData(3, "trader_list_prismatic")]
    [InlineData(99, null)]
    public void GetListLocKey_MapsKirarityLevelToTraderList(long rareId, string expectedKey)
    {
        Assert.Equal(expectedKey, TradeExecutionPolicy.GetListLocKey(rareId));
    }

    [Theory]
    [InlineData(TradeExecutionPolicy.ItemTypeList, true)]
    [InlineData(TradeExecutionPolicy.ItemTypeBoxChip, true)]
    [InlineData(TradeExecutionPolicy.ItemTypeRespectOrb, true)]
    // Direct purchase offers (Card=0, Item=2, SoldOut=3, ChangeCard=8, Process=10) do not use this path.
    [InlineData(0, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(8, false)]
    [InlineData(10, false)]
    public void OpensExchangeScreen_MatchesCardGetterOffers(int itemType, bool expected)
    {
        Assert.Equal(expected, TradeExecutionPolicy.OpensExchangeScreen(itemType));
    }

    [Theory]
    [InlineData(TradeExecutionPolicy.ItemTypeCard, 4007, true)]
    [InlineData(TradeExecutionPolicy.ItemTypeChangeCard, 5546, true)]
    [InlineData(TradeExecutionPolicy.ItemTypeCard, 0, false)]
    [InlineData(TradeExecutionPolicy.ItemTypeChangeCard, -1, false)]
    [InlineData(TradeExecutionPolicy.ItemTypeList, 0, false)]
    [InlineData(TradeExecutionPolicy.ItemTypeBoxChip, 207, false)]
    [InlineData(TradeExecutionPolicy.ItemTypeRespectOrb, 212, false)]
    public void IsCardOffer_OnlyMatchesPositiveMrkCardOffers(int itemType, int itemId, bool expected)
    {
        Assert.Equal(expected, TradeExecutionPolicy.IsCardOffer(itemType, itemId));
    }
}
