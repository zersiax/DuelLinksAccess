using Xunit;

namespace DuelLinksAccess.Tests;

public sealed class DuelPileTrackerTests
{
    private static DuelPosition Pos(int player, int locate, bool faceUp = true) =>
        new(player, locate, 0, faceUp, false);

    [Fact]
    public void ObserveCardMove_TracksGraveBanishedAndExtraDeckTransitions()
    {
        var tracker = new DuelPileTracker();

        tracker.ObserveCardMove(10, Pos(1, DuelPosition.Hand), Pos(1, DuelPosition.Grave), 4007);
        tracker.ObserveCardMove(11, Pos(1, DuelPosition.Deck), Pos(1, DuelPosition.Grave), 12294);
        Assert.Equal(2, tracker.GetCount(1, DuelPosition.Grave));
        Assert.True(tracker.TryGetSlot(1, DuelPosition.Grave, 0, out int u0, out int c0));
        Assert.Equal((10, 4007), (u0, c0));
        Assert.True(tracker.TryGetSlot(1, DuelPosition.Grave, 1, out int u1, out int c1));
        Assert.Equal((11, 12294), (u1, c1));

        // Move from grave to banished
        tracker.ObserveCardMove(10, Pos(1, DuelPosition.Grave), Pos(1, DuelPosition.Banished), 0);
        Assert.Equal(1, tracker.GetCount(1, DuelPosition.Grave));
        Assert.Equal(1, tracker.GetCount(1, DuelPosition.Banished));
        Assert.True(tracker.TryGetSlot(1, DuelPosition.Banished, 0, out int bu, out int bc));
        Assert.Equal((10, 4007), (bu, bc));

        // Move from extra deck to field
        tracker.ObserveCardMove(20, Pos(1, DuelPosition.Deck), Pos(1, DuelPosition.ExtraDeck), 12324);
        Assert.Equal(1, tracker.GetCount(1, DuelPosition.ExtraDeck));
        tracker.ObserveCardMove(20, Pos(1, DuelPosition.ExtraDeck), Pos(1, 6), 12324);
        Assert.Equal(0, tracker.GetCount(1, DuelPosition.ExtraDeck));
    }

    [Fact]
    public void RememberCardId_BackfillsExistingPileEntries()
    {
        var tracker = new DuelPileTracker();

        tracker.ObserveCardMove(15, Pos(0, DuelPosition.Hand), Pos(0, DuelPosition.Grave), 0);
        Assert.True(tracker.TryGetSlot(0, DuelPosition.Grave, 0, out _, out int beforeId));
        Assert.Equal(0, beforeId);

        tracker.RememberCardId(15, 12292);
        Assert.True(tracker.TryGetSlot(0, DuelPosition.Grave, 0, out _, out int afterId));
        Assert.Equal(12292, afterId);
        Assert.Equal(12292, tracker.TryGetCardId(15));
    }

    [Fact]
    public void ObserveCardMove_DeduplicatesSameUniqueIdInDestinationPile()
    {
        var tracker = new DuelPileTracker();

        tracker.ObserveCardMove(30, Pos(1, DuelPosition.Hand), Pos(1, DuelPosition.Grave), 4837);
        tracker.ObserveCardMove(30, Pos(1, DuelPosition.Hand), Pos(1, DuelPosition.Grave), 4837);

        Assert.Equal(1, tracker.GetCount(1, DuelPosition.Grave));
    }

    [Fact]
    public void Reset_ClearsAllPilesAndCardIds()
    {
        var tracker = new DuelPileTracker();
        tracker.ObserveCardMove(10, Pos(1, DuelPosition.Hand), Pos(1, DuelPosition.Grave), 4007);

        tracker.Reset();

        Assert.Equal(0, tracker.GetCount(1, DuelPosition.Grave));
        Assert.Equal(0, tracker.TryGetCardId(10));
    }
}
