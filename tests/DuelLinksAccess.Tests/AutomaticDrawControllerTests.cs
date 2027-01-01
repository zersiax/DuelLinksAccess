using System;
using Xunit;

namespace DuelLinksAccess.Tests;

public sealed class AutomaticDrawControllerTests
{
    private const float T0 = 100f;
    private const float AfterGestureWait =
        T0 + AutomaticDrawController.GestureWaitSeconds + 0.1f;

    [Fact]
    public void Update_DoesNotArmGestureOrFallbackAutomaticallyDuringDrawPhase()
    {
        var controller = new AutomaticDrawController();
        int dispatches = 0;
        int completions = 0;

        bool first = controller.Update(
            true, true, true, false, false, T0, () => dispatches++);
        bool late = controller.Update(
            true, true, true, false, false, T0 + 30f, () => dispatches++);
        bool swiped = controller.CompleteGesture(
            true, false, T0 + 30f, () => completions++);

        Assert.False(first);
        Assert.False(late);
        Assert.False(swiped);
        Assert.Equal(0, dispatches);
        Assert.Equal(0, completions);
    }

    [Fact]
    public void RequestDraw_ArmsGestureWithoutDispatchingCommand()
    {
        var controller = new AutomaticDrawController();
        int dispatches = 0;
        int completions = 0;

        controller.Update(true, true, true, false, false, T0, () => dispatches++);
        bool requested = controller.RequestDraw(
            true, true, true, false, false, T0, () => dispatches++);
        bool swiped = controller.CompleteGesture(
            true, false, T0 + 0.1f, () => completions++);

        Assert.True(requested);
        Assert.Equal(0, dispatches);
        Assert.True(swiped);
        Assert.Equal(1, completions);
    }

    [Theory]
    [InlineData(false, true, true, false, false)]
    [InlineData(true, false, true, false, false)]
    [InlineData(true, true, false, false, false)]
    [InlineData(true, true, true, true, false)]
    [InlineData(true, true, true, false, true)]
    public void RequestDraw_DoesNotArmWhenIneligibleOrBlocked(
        bool duelActive,
        bool localTurn,
        bool drawPhase,
        bool skillSequenceActive,
        bool drawAnimationRunning)
    {
        var controller = new AutomaticDrawController();
        int dispatches = 0;
        int completions = 0;

        bool requested = controller.RequestDraw(
            duelActive,
            localTurn,
            drawPhase,
            skillSequenceActive,
            drawAnimationRunning,
            T0,
            () => dispatches++);
        bool swiped = controller.CompleteGesture(
            true, false, T0, () => completions++);

        Assert.False(requested);
        Assert.False(swiped);
        Assert.Equal(0, dispatches);
        Assert.Equal(0, completions);
    }

    [Fact]
    public void Update_DispatchesFallbackWhenRequestedPromptNeverBecomesTouchable()
    {
        var controller = new AutomaticDrawController();
        int dispatches = 0;

        controller.RequestDraw(true, true, true, false, false, T0);
        bool early = controller.Update(
            true, true, true, false, false, T0 + 1f, () => dispatches++);
        bool late = controller.Update(
            true, true, true, false, false, AfterGestureWait, () => dispatches++);

        Assert.False(early);
        Assert.True(late);
        Assert.Equal(1, dispatches);
    }

    [Fact]
    public void Update_DispatchesFallbackWhenRequestedGestureDidNotAdvanceEngine()
    {
        var controller = new AutomaticDrawController();
        int dispatches = 0;

        controller.RequestDraw(true, true, true, false, false, T0);
        controller.CompleteGesture(true, false, T0 + 0.5f, () => { });

        float beforeDeadline = T0 + 0.5f
            + AutomaticDrawController.FallbackAfterGestureSeconds - 0.1f;
        float afterDeadline = T0 + 0.5f
            + AutomaticDrawController.FallbackAfterGestureSeconds + 0.1f;
        bool early = controller.Update(
            true, true, true, false, false, beforeDeadline, () => dispatches++);
        bool late = controller.Update(
            true, true, true, false, false, afterDeadline, () => dispatches++);

        Assert.False(early);
        Assert.True(late);
        Assert.Equal(1, dispatches);
    }

    [Fact]
    public void Update_DispatchesFallbackAtMostOncePerDrawPhase()
    {
        var controller = new AutomaticDrawController();
        int dispatches = 0;

        controller.RequestDraw(true, true, true, false, false, T0);
        controller.Update(
            true, true, true, false, false, AfterGestureWait, () => dispatches++);
        bool again = controller.Update(
            true, true, true, false, false, AfterGestureWait + 5f, () => dispatches++);

        Assert.False(again);
        Assert.Equal(1, dispatches);
    }

    [Fact]
    public void RequestDraw_SecondPressBeforeRetryDelay_DoesNotDoubleDispatch()
    {
        var controller = new AutomaticDrawController();
        int dispatches = 0;

        bool first = controller.RequestDraw(
            true, true, true, false, false, T0, () => dispatches++);
        bool second = controller.RequestDraw(
            true,
            true,
            true,
            false,
            false,
            T0 + AutomaticDrawController.ManualRetrySeconds - 0.1f,
            () => dispatches++);

        Assert.True(first);
        Assert.False(second);
        Assert.Equal(0, dispatches);
    }

    [Fact]
    public void RequestDraw_SecondPressAfterRetryDelay_DispatchesImmediateRetry()
    {
        var controller = new AutomaticDrawController();
        int dispatches = 0;
        int completions = 0;

        controller.RequestDraw(
            true, true, true, false, false, T0, () => dispatches++);
        bool retried = controller.RequestDraw(
            true,
            true,
            true,
            false,
            false,
            T0 + AutomaticDrawController.ManualRetrySeconds + 0.1f,
            () => dispatches++);
        bool swiped = controller.CompleteGesture(
            true, false, T0 + 2f, () => completions++);

        Assert.True(retried);
        Assert.Equal(1, dispatches);
        Assert.False(swiped);
        Assert.Equal(0, completions);
    }

    [Fact]
    public void SkillSequenceActive_CancelsPendingRequestAndBlocksGestureAndFallback()
    {
        // Regression test for the Draw-Phase skill softlock: once the player
        // opens SkillDialog (or reqEnterSkillSequence is set), no swipe or
        // direct Engine.CommandType.Draw fallback may run until the skill ends.
        var controller = new AutomaticDrawController();
        int dispatches = 0;
        int swipeCompletions = 0;
        int detailCompletions = 0;

        controller.RequestDraw(true, true, true, false, false, T0);
        bool blockedUpdate = controller.Update(
            true, true, true, true, false, AfterGestureWait, () => dispatches++);
        bool blockedSwipe = controller.CompleteGesture(
            true, true, AfterGestureWait, () => swipeCompletions++);
        bool blockedDetail = controller.CompleteDetail(
            true, true, () => detailCompletions++);

        // Even after skill ends, the cancelled request must NOT auto-dispatch.
        bool postSkillUpdate = controller.Update(
            true, true, true, false, false, AfterGestureWait + 5f, () => dispatches++);
        bool postSkillSwipe = controller.CompleteGesture(
            true, false, AfterGestureWait + 5f, () => swipeCompletions++);

        Assert.False(blockedUpdate);
        Assert.False(blockedSwipe);
        Assert.False(blockedDetail);
        Assert.False(postSkillUpdate);
        Assert.False(postSkillSwipe);
        Assert.Equal(0, dispatches);
        Assert.Equal(0, swipeCompletions);
        Assert.Equal(0, detailCompletions);
    }

    [Fact]
    public void SkillSequenceFinished_AllowsManualDrawRequestAndDetailAdvance()
    {
        var controller = new AutomaticDrawController();
        int swipeCompletions = 0;
        int detailCompletions = 0;

        controller.Update(true, true, true, true, false, T0, () => { });
        controller.Update(true, true, true, false, false, T0 + 5f, () => { });

        bool requested = controller.RequestDraw(
            true, true, true, false, false, T0 + 6f);
        bool swiped = controller.CompleteGesture(
            true, false, T0 + 6f, () => swipeCompletions++);
        bool detail = controller.CompleteDetail(
            true, false, () => detailCompletions++);

        Assert.True(requested);
        Assert.True(swiped);
        Assert.True(detail);
        Assert.Equal(1, swipeCompletions);
        Assert.Equal(1, detailCompletions);
    }

    [Fact]
    public void NativeAutoDrawWithoutSpace_StillAdvancesWaitDetail()
    {
        var controller = new AutomaticDrawController();
        int dispatches = 0;
        int detailCompletions = 0;

        controller.Update(true, true, true, false, false, T0, () => dispatches++);
        controller.Update(true, true, true, false, true, T0 + 10f, () => dispatches++);
        bool detail = controller.CompleteDetail(
            true, false, () => detailCompletions++);

        Assert.Equal(0, dispatches);
        Assert.True(detail);
        Assert.Equal(1, detailCompletions);
    }

    [Fact]
    public void FallbackDispatch_CancelsPendingGesture()
    {
        var controller = new AutomaticDrawController();
        int completions = 0;

        controller.RequestDraw(true, true, true, false, false, T0);
        controller.Update(true, true, true, false, false, AfterGestureWait, () => { });
        bool swiped = controller.CompleteGesture(
            true, false, AfterGestureWait, () => completions++);

        Assert.False(swiped);
        Assert.Equal(0, completions);
    }

    [Fact]
    public void LeavingDrawPhase_CancelsPendingGestureAndPreservesDetailCompletion()
    {
        var controller = new AutomaticDrawController();
        int swipeCompletions = 0;
        int detailCompletions = 0;

        controller.RequestDraw(true, true, true, false, false, T0);
        controller.Update(true, true, false, false, false, T0 + 1f, () => { });
        bool swiped = controller.CompleteGesture(
            true, false, T0 + 1f, () => swipeCompletions++);
        bool detail = controller.CompleteDetail(
            true, false, () => detailCompletions++);

        Assert.False(swiped);
        Assert.Equal(0, swipeCompletions);
        Assert.True(detail);
        Assert.Equal(1, detailCompletions);
    }

    [Fact]
    public void DrawAnimationRunning_ClearsPendingGestureAndBlocksFallbackPromptStall()
    {
        var controller = new AutomaticDrawController();
        int dispatches = 0;
        int swipeCompletions = 0;

        controller.RequestDraw(true, true, true, false, false, T0);
        bool updated = controller.Update(
            true, true, true, false, true, AfterGestureWait, () => dispatches++);
        bool swiped = controller.CompleteGesture(
            true, false, AfterGestureWait, () => swipeCompletions++);

        Assert.False(updated);
        Assert.False(swiped);
        Assert.Equal(0, dispatches);
        Assert.Equal(0, swipeCompletions);
    }

    [Fact]
    public void ReenteringDrawPhase_AllowsANewManualRequest()
    {
        var controller = new AutomaticDrawController();
        int completions = 0;

        controller.RequestDraw(true, true, true, false, false, T0);
        controller.CompleteGesture(true, false, T0 + 0.5f, () => completions++);
        controller.Update(true, true, false, false, false, T0 + 1f, () => { });

        bool requested = controller.RequestDraw(
            true, true, true, false, false, T0 + 30f);
        bool swiped = controller.CompleteGesture(
            true, false, T0 + 30.5f, () => completions++);

        Assert.True(requested);
        Assert.True(swiped);
        Assert.Equal(2, completions);
    }

    [Fact]
    public void FailedFallbackDispatch_CanBeAttemptedAgain()
    {
        var controller = new AutomaticDrawController();
        int dispatches = 0;

        controller.RequestDraw(true, true, true, false, false, T0);
        Assert.Throws<InvalidOperationException>(() =>
            controller.Update(true, true, true, false, false, AfterGestureWait, () =>
            {
                dispatches++;
                throw new InvalidOperationException("not ready");
            }));

        bool retry = controller.Update(
            true, true, true, false, false, AfterGestureWait + 1f, () => dispatches++);

        Assert.True(retry);
        Assert.Equal(2, dispatches);
    }

    [Fact]
    public void GestureCompletion_WaitsUntilReadyAndRunsAtMostOnce()
    {
        var controller = new AutomaticDrawController();
        int completions = 0;

        controller.RequestDraw(true, true, true, false, false, T0);
        bool early = controller.CompleteGesture(
            false, false, T0, () => completions++);
        bool first = controller.CompleteGesture(
            true, false, T0 + 0.5f, () => completions++);
        bool second = controller.CompleteGesture(
            true, false, T0 + 0.6f, () => completions++);

        Assert.False(early);
        Assert.True(first);
        Assert.False(second);
        Assert.Equal(1, completions);
    }

    [Fact]
    public void FailedGestureCompletion_CanBeAttemptedAgain()
    {
        var controller = new AutomaticDrawController();
        int completions = 0;

        controller.RequestDraw(true, true, true, false, false, T0);
        Assert.Throws<InvalidOperationException>(() =>
            controller.CompleteGesture(true, false, T0 + 0.5f, () =>
            {
                completions++;
                throw new InvalidOperationException("not ready");
            }));

        bool retry = controller.CompleteGesture(
            true, false, T0 + 0.6f, () => completions++);

        Assert.True(retry);
        Assert.Equal(2, completions);
    }

    [Fact]
    public void DetailCompletion_WaitsUntilReadyAndRunsAtMostOnce()
    {
        var controller = new AutomaticDrawController();
        int completions = 0;

        controller.Update(true, true, true, false, false, T0, () => { });
        bool early = controller.CompleteDetail(false, false, () => completions++);
        bool first = controller.CompleteDetail(true, false, () => completions++);
        bool second = controller.CompleteDetail(true, false, () => completions++);

        Assert.False(early);
        Assert.True(first);
        Assert.False(second);
        Assert.Equal(1, completions);
    }

    [Fact]
    public void Reset_And_LeavingLocalTurn_ClearAllPendingCompletions()
    {
        var controller = new AutomaticDrawController();
        int completions = 0;

        controller.RequestDraw(true, true, true, false, false, T0);
        controller.Reset();
        Assert.False(controller.CompleteGesture(
            true, false, T0 + 0.5f, () => completions++));
        Assert.False(controller.CompleteDetail(
            true, false, () => completions++));

        controller.RequestDraw(true, true, true, false, false, T0 + 2f);
        controller.Update(true, false, false, false, false, T0 + 3f, () => { });
        Assert.False(controller.CompleteGesture(
            true, false, T0 + 3f, () => completions++));
        Assert.False(controller.CompleteDetail(
            true, false, () => completions++));
        Assert.Equal(0, completions);
    }
}
