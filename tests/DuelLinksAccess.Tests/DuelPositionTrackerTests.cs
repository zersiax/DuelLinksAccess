using Xunit;

namespace DuelLinksAccess.Tests;

public sealed class DuelPositionTrackerTests
{
    public DuelPositionTrackerTests()
    {
        DuelPositionTracker.Reset();
    }

    [Fact]
    public void Reset_ClearsTrackedPositions()
    {
        DuelPositionTracker.SetDefense(42);

        DuelPositionTracker.Reset();

        Assert.Null(DuelPositionTracker.IsDefense(42));
    }

    [Fact]
    public void SetAndToggle_UpdateKnownPosition()
    {
        DuelPositionTracker.SetAttack(42);
        Assert.False(DuelPositionTracker.IsDefense(42));

        DuelPositionTracker.Toggle(42);

        Assert.True(DuelPositionTracker.IsDefense(42));
    }

    [Fact]
    public void ApplyPositionChange_UsesObservedLivePosition()
    {
        bool? result = DuelPositionTracker.ApplyPositionChange(
            42, observedIsDefense: false);

        Assert.False(result);
        Assert.False(DuelPositionTracker.IsDefense(42));
    }

    [Fact]
    public void ApplyPositionChange_TogglesKnownPositionWithoutObservation()
    {
        DuelPositionTracker.SetDefense(42);

        bool? result = DuelPositionTracker.ApplyPositionChange(
            42, observedIsDefense: null);

        Assert.False(result);
    }

    [Fact]
    public void ApplyPositionChange_DoesNotGuessUnknownPosition()
    {
        bool? result = DuelPositionTracker.ApplyPositionChange(
            42, observedIsDefense: null);

        Assert.Null(result);
        Assert.Null(DuelPositionTracker.IsDefense(42));
    }

    [Fact]
    public void InvalidUniqueId_IsNeverTracked()
    {
        DuelPositionTracker.SetDefense(0);

        Assert.Null(DuelPositionTracker.IsDefense(0));
    }

    [Fact]
    public void SetPosition_TracksDefenseFromPackedRunSummonAndTogglesToAttack()
    {
        var position = DuelPosition.Decode(49156); // 0xC004: face-up Defense

        DuelPositionTracker.SetPosition(44, position);

        Assert.True(DuelPositionTracker.IsDefense(44));
        Assert.False(DuelPositionTracker.ApplyPositionChange(44, observedIsDefense: null));
    }

    [Fact]
    public void SetPosition_TracksAttackFromPackedRunSummonAndTogglesToDefense()
    {
        var position = DuelPosition.Decode(16386); // 0x4002: face-up Attack

        DuelPositionTracker.SetPosition(22, position);

        Assert.False(DuelPositionTracker.IsDefense(22));
        Assert.True(DuelPositionTracker.ApplyPositionChange(22, observedIsDefense: null));
    }
}
