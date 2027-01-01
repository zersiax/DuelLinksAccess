using Xunit;

namespace DuelLinksAccess.Tests;

public sealed class DuelFaceTrackerTests
{
    private static DuelPosition Pos(int player, int locate, bool faceUp, bool defense = false) =>
        new(player, locate, 0, faceUp, defense);

    [Fact]
    public void SetTrap_TracksFaceDownEvenWhenVisualStatusVisibleIsTrue()
    {
        var tracker = new DuelFaceTracker();

        tracker.ObserveCardMove(
            uniqueId: 36,
            from: Pos(0, DuelPosition.Hand, faceUp: false),
            to: Pos(0, 9, faceUp: false));
        tracker.ObserveCardSet(player: 0, locate: 9);

        bool? tracked = tracker.TryGetFaceUp(uniqueId: 36, player: 0, locate: 9);
        Assert.False(tracked);
        Assert.False(DuelFaceTracker.ResolvePvpFaceUp(
            tracked, locate: 9, isMonsterVisible: false, isStatusVisible: true));
    }

    [Fact]
    public void TrapFlipAndActivate_UpdatesToFaceUpAndClearsOnLeaveField()
    {
        var tracker = new DuelFaceTracker();

        tracker.ObserveCardMove(36, Pos(0, DuelPosition.Hand, false), Pos(0, 9, false));
        Assert.False(tracker.TryGetFaceUp(36, 0, 9));

        tracker.ObserveFlipTurn(0, 9, isFaceUp: true);
        Assert.True(tracker.TryGetFaceUp(36, 0, 9));

        tracker.ObserveCardMove(36, Pos(0, 9, true), Pos(0, DuelPosition.Grave, true));
        Assert.Null(tracker.TryGetFaceUp(36, 0, 9));
    }

    [Fact]
    public void CutinActivate_FlipsTrackedFieldCardFaceUp_WithoutAddingHandCards()
    {
        var tracker = new DuelFaceTracker();

        tracker.ObserveCardMove(40, Pos(0, DuelPosition.Hand, false), Pos(0, 10, false));
        tracker.ObserveActivated(40);
        Assert.True(tracker.TryGetFaceUp(40, 0, 10));

        // Hand or graveyard card not on field should not pollute tracker
        tracker.ObserveActivated(99);
        Assert.Null(tracker.TryGetFaceUp(99, 0, 9));
    }

    [Fact]
    public void SlotLookup_DoesNotLeakPreviousCardStateToDifferentUniqueId()
    {
        var tracker = new DuelFaceTracker();

        tracker.ObserveCardSet(player: 0, locate: 9);
        // Unknown uid (0) matches slot fallback
        Assert.False(tracker.TryGetFaceUp(uniqueId: 0, player: 0, locate: 9));

        // Move a tracked card in face-down, then probe with a different uid
        tracker.ObserveCardMove(36, Pos(0, DuelPosition.Hand, false), Pos(0, 9, false));
        Assert.Null(tracker.TryGetFaceUp(uniqueId: 50, player: 0, locate: 9));
    }

    [Fact]
    public void ObserveRemoved_ClearsDestroyedCard()
    {
        var tracker = new DuelFaceTracker();

        tracker.ObserveCardMove(12, Pos(0, DuelPosition.Hand, true), Pos(0, 6, true));
        Assert.True(tracker.TryGetFaceUp(12, 0, 6));

        tracker.ObserveRemoved(12, 0, 6);
        Assert.Null(tracker.TryGetFaceUp(12, 0, 6));
    }

    [Fact]
    public void Reset_ClearsAllTrackedState()
    {
        var tracker = new DuelFaceTracker();
        tracker.ObserveCardMove(12, Pos(0, DuelPosition.Hand, false), Pos(0, 8, false));

        tracker.Reset();

        Assert.Null(tracker.TryGetFaceUp(12, 0, 8));
    }

    [Theory]
    // Monster zones 1-3 and EMZ 5-6 use isMonsterVisible
    [InlineData(1, true, false, true)]
    [InlineData(2, false, true, false)]
    [InlineData(5, true, false, true)]
    [InlineData(6, false, true, false)]
    // Spell/Trap zones 8-10 and Field Spell 12 use isStatusVisible (fixes locate 8 bug)
    [InlineData(8, false, true, true)]
    [InlineData(8, true, false, false)]
    [InlineData(9, false, true, true)]
    [InlineData(10, false, false, false)]
    [InlineData(12, false, true, true)]
    public void ResolveFallbackFaceUp_UsesMonsterFlagFor1To7AndStatusFlagFor8To12(
        int locate, bool monsterVis, bool statusVis, bool expected)
    {
        Assert.Equal(expected, DuelFaceTracker.ResolveFallbackFaceUp(
            locate, monsterVis, statusVis));
    }
}
