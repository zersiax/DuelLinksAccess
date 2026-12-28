using Xunit;

namespace DuelLinksAccess.Tests;

public sealed class SelectEffectPolicyTests
{
    [Fact]
    public void CanConfirm_UsesOk1WhenBtnSet1IsActive()
    {
        Assert.True(SelectEffectPolicy.CanConfirm(
            ok1Active: true, ok1Interactable: true,
            ok2Active: false, ok2Interactable: false,
            hasAnyOkButton: true));

        Assert.False(SelectEffectPolicy.CanConfirm(
            ok1Active: true, ok1Interactable: false,
            ok2Active: false, ok2Interactable: true,
            hasAnyOkButton: true));
    }

    [Fact]
    public void CanConfirm_UsesOk2WhenBtnSet2IsActive()
    {
        Assert.True(SelectEffectPolicy.CanConfirm(
            ok1Active: false, ok1Interactable: false,
            ok2Active: true, ok2Interactable: true,
            hasAnyOkButton: true));

        Assert.False(SelectEffectPolicy.CanConfirm(
            ok1Active: true, ok1Interactable: true,
            ok2Active: true, ok2Interactable: false,
            hasAnyOkButton: true));
    }

    [Fact]
    public void CanConfirm_BlocksWhenBothButtonsExistAndNeitherIsInteractable()
    {
        Assert.False(SelectEffectPolicy.CanConfirm(
            ok1Active: false, ok1Interactable: false,
            ok2Active: false, ok2Interactable: false,
            hasAnyOkButton: true));
    }

    [Fact]
    public void CanConfirm_AllowsFallbackWhenNoOkButtonsAreFound()
    {
        Assert.True(SelectEffectPolicy.CanConfirm(
            ok1Active: false, ok1Interactable: false,
            ok2Active: false, ok2Interactable: false,
            hasAnyOkButton: false));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(2, true)]
    public void CanCancel_MatchesCancelIndex(int cancelIdx, bool expected)
    {
        Assert.Equal(expected, SelectEffectPolicy.CanCancel(cancelIdx));
    }

    [Theory]
    [InlineData(0, 2, 1, 1)]
    [InlineData(1, 2, 1, 0)]
    [InlineData(0, 2, -1, 1)]
    [InlineData(1, 3, -1, 0)]
    [InlineData(0, 0, 1, 0)]
    public void StepIndex_WrapsWithinRange(
        int current, int count, int delta, int expected)
    {
        Assert.Equal(expected, SelectEffectPolicy.StepIndex(current, count, delta));
    }
}
