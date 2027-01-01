using Xunit;

namespace DuelLinksAccess.Tests;

public sealed class DuelSkillPolicyTests
{
    [Fact]
    public void ChooseTrigger_ReturnsNoneWhileSkillAnimationIsRunning()
    {
        var source = DuelSkillPolicy.ChooseTrigger(
            isSkillNow: true,
            hudCanClick: true,
            emButtonReady: true,
            emMethodAvailable: true,
            availableSignal: true,
            engineActivatable: true,
            isEngineHollow: false);

        Assert.Equal(SkillTriggerSource.None, source);
    }

    [Fact]
    public void ChooseTrigger_PrefersHudSkillActivationOverOtherPaths()
    {
        var source = DuelSkillPolicy.ChooseTrigger(
            isSkillNow: false,
            hudCanClick: true,
            emButtonReady: true,
            emMethodAvailable: true,
            availableSignal: true,
            engineActivatable: true,
            isEngineHollow: true);

        Assert.Equal(SkillTriggerSource.HudSkillActivation, source);
    }

    [Fact]
    public void ChooseTrigger_UsesEmotionalCommandButtonWhenHudNotShowing()
    {
        var source = DuelSkillPolicy.ChooseTrigger(
            isSkillNow: false,
            hudCanClick: false,
            emButtonReady: true,
            emMethodAvailable: true,
            availableSignal: false,
            engineActivatable: false,
            isEngineHollow: true);

        Assert.Equal(SkillTriggerSource.EmotionalCommandButton, source);
    }

    [Fact]
    public void ChooseTrigger_UsesEmotionalCommandMethodInPvPWhenSignalIsActive()
    {
        var source = DuelSkillPolicy.ChooseTrigger(
            isSkillNow: false,
            hudCanClick: false,
            emButtonReady: false,
            emMethodAvailable: true,
            availableSignal: true,
            engineActivatable: false,
            isEngineHollow: true);

        Assert.Equal(SkillTriggerSource.EmotionalCommandMethod, source);
    }

    [Fact]
    public void ChooseTrigger_DoesNotUseEngineDirectWhenEngineIsHollow()
    {
        var source = DuelSkillPolicy.ChooseTrigger(
            isSkillNow: false,
            hudCanClick: false,
            emButtonReady: false,
            emMethodAvailable: false,
            availableSignal: false,
            engineActivatable: true,
            isEngineHollow: true);

        Assert.Equal(SkillTriggerSource.None, source);
    }

    [Fact]
    public void ChooseTrigger_FallsBackToEngineDirectInSoloWhenAvailable()
    {
        var source = DuelSkillPolicy.ChooseTrigger(
            isSkillNow: false,
            hudCanClick: false,
            emButtonReady: false,
            emMethodAvailable: false,
            availableSignal: false,
            engineActivatable: true,
            isEngineHollow: false);

        Assert.Equal(SkillTriggerSource.EngineDirect, source);
    }

    [Fact]
    public void ChooseTrigger_DoesNotCallEmotionalCommandMethodWithoutAvailabilitySignal()
    {
        var source = DuelSkillPolicy.ChooseTrigger(
            isSkillNow: false,
            hudCanClick: false,
            emButtonReady: false,
            emMethodAvailable: true,
            availableSignal: false,
            engineActivatable: false,
            isEngineHollow: false);

        Assert.Equal(SkillTriggerSource.None, source);
    }

    [Fact]
    public void Tracker_NeverRevealsOpponentSkillBeforeActivation()
    {
        var tracker = new DuelSkillStateTracker();
        tracker.OnAvailableSkill(player: 1, skillId: 901, localPlayer: 0);

        Assert.False(tracker.CanReadOpponentSkill);
        Assert.Equal(0, tracker.OpponentSkillId);
        Assert.False(tracker.LocalSkillAvailable);
    }

    [Fact]
    public void Tracker_RevealsOpponentSkillOnlyAfterOpponentActivation()
    {
        var tracker = new DuelSkillStateTracker();

        bool isLocal = tracker.OnSkillActivated(
            player: 1, skillId: 1005, localPlayer: 0);

        Assert.False(isLocal);
        Assert.True(tracker.CanReadOpponentSkill);
        Assert.Equal(1005, tracker.OpponentSkillId);
    }

    [Fact]
    public void Tracker_LocalActivationClearsAvailabilityAndStoresId()
    {
        var tracker = new DuelSkillStateTracker();
        tracker.OnAvailableSkill(player: 0, skillId: 888, localPlayer: 0);
        Assert.True(tracker.LocalSkillAvailable);
        Assert.Equal(888, tracker.LocalSkillId);

        bool isLocal = tracker.OnSkillActivated(
            player: 0, skillId: 888, localPlayer: 0);

        Assert.True(isLocal);
        Assert.False(tracker.LocalSkillAvailable);
        Assert.Equal(888, tracker.LocalSkillId);
    }

    [Fact]
    public void Tracker_ResetClearsAllState()
    {
        var tracker = new DuelSkillStateTracker();
        tracker.SetLocalSkillId(739);
        tracker.OnAvailableSkill(player: 0, skillId: 739, localPlayer: 0);
        tracker.OnSkillActivated(player: 1, skillId: 900, localPlayer: 0);

        tracker.Reset();

        Assert.Equal(0, tracker.LocalSkillId);
        Assert.False(tracker.LocalSkillAvailable);
        Assert.Equal(0, tracker.OpponentSkillId);
        Assert.False(tracker.CanReadOpponentSkill);
    }

    [Fact]
    public void DialogPolicy_AnnouncesOnceAndHonorsCooldownAfterCompletion()
    {
        var policy = new SkillDialogActionPolicy();

        Assert.True(policy.TryBeginAnnounce(dialogVisible: true, now: 10f));
        Assert.False(policy.TryBeginAnnounce(dialogVisible: true, now: 10.1f));

        policy.MarkCompleted(now: 11f);
        Assert.False(policy.ShouldHandle(dialogVisible: true, now: 11.2f));
        Assert.False(policy.TryBeginAnnounce(dialogVisible: true, now: 11.2f));

        float afterCooldown = 11f + SkillDialogActionPolicy.CooldownSeconds + 0.05f;
        Assert.True(policy.ShouldHandle(dialogVisible: true, now: afterCooldown));
        Assert.True(policy.TryBeginAnnounce(dialogVisible: true, now: afterCooldown));
    }

    [Fact]
    public void DialogPolicy_ResetsAnnouncedWhenDialogCloses()
    {
        var policy = new SkillDialogActionPolicy();

        Assert.True(policy.TryBeginAnnounce(dialogVisible: true, now: 10f));
        Assert.False(policy.TryBeginAnnounce(dialogVisible: false, now: 10.2f));
        Assert.True(policy.TryBeginAnnounce(dialogVisible: true, now: 10.3f));
    }

    [Theory]
    [InlineData(0, DuelSkillPolicy.RunCommandCutin, 1922, 0, 1922)]
    [InlineData(1, DuelSkillPolicy.RunCommandCutin, 0x00010785, 1, 1925)]
    [InlineData(1, DuelSkillPolicy.RunCommandCutin, unchecked((int)0x81210785), 1, 1925)]
    [InlineData(0, DuelSkillPolicy.RunCommandCutin2, 0x000003E8, 0, 1000)]
    [InlineData(1, DuelSkillPolicy.RunCommandShiningDraw, 0x00010255, 1, 597)]
    [InlineData(1, DuelSkillPolicy.RunCommandCutin3, 0x0001041E, 1, 1054)]
    public void TryDecodeRunCommandSkill_ExtractsLower16BitSkillIdForCutinCommands(
        int p1,
        int p2,
        int p3,
        int expectedPlayer,
        int expectedSkillId)
    {
        bool ok = DuelSkillPolicy.TryDecodeRunCommandSkill(
            p1, p2, p3, out int player, out int skillId);

        Assert.True(ok);
        Assert.Equal(expectedPlayer, player);
        Assert.Equal(expectedSkillId, skillId);
    }

    [Theory]
    [InlineData(1, 2, 1925)]        // RunCommandType.End
    [InlineData(0, 2, 1922)]        // RunCommandType.End
    [InlineData(0, 1, 1922)]        // RunCommandType.InputCard
    [InlineData(0, 4, 1922)]        // RunCommandType.UseItem
    [InlineData(2359296, 23, 1792)] // RunCommandType.SelectPos
    [InlineData(2, 0, 1925)]        // Invalid player seat
    [InlineData(-1, 0, 1925)]       // Negative player seat
    [InlineData(1, 0, 0)]           // Zero skill ID
    [InlineData(1, 0, 0x00010000)]  // Flags set but lower 16 bits are zero
    public void TryDecodeRunCommandSkill_RejectsNonSkillOrInvalidRunCommands(
        int p1,
        int p2,
        int p3)
    {
        bool ok = DuelSkillPolicy.TryDecodeRunCommandSkill(
            p1, p2, p3, out int player, out int skillId);

        Assert.False(ok);
        Assert.Equal(-1, player);
        Assert.Equal(0, skillId);
    }

    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, false, false, true)]
    [InlineData(true, true, true, false)]
    public void DialogPolicy_CanConfirmActivation_MatchesButtonAndActivatedState(
        bool hasButton,
        bool interactable,
        bool alreadyActivated,
        bool expected)
    {
        Assert.Equal(
            expected,
            SkillDialogActionPolicy.CanConfirmActivation(
                hasButton, interactable, alreadyActivated));
    }

    [Fact]
    public void ChooseTrigger_InDrawOperation_AllowsHudSkillActivationWhenNotDrawing()
    {
        var source = DuelSkillPolicy.ChooseTrigger(
            isSkillNow: false,
            hudCanClick: true,
            emButtonReady: true,
            emMethodAvailable: true,
            availableSignal: true,
            engineActivatable: true,
            isEngineHollow: false,
            inDrawOperation: true,
            drawInProgress: false);

        Assert.Equal(SkillTriggerSource.HudSkillActivation, source);
    }

    [Fact]
    public void ChooseTrigger_InDrawOperation_BlocksFallbackPathsWhenHudNotClickable()
    {
        var source = DuelSkillPolicy.ChooseTrigger(
            isSkillNow: false,
            hudCanClick: false,
            emButtonReady: true,
            emMethodAvailable: true,
            availableSignal: true,
            engineActivatable: true,
            isEngineHollow: false,
            inDrawOperation: true,
            drawInProgress: false);

        Assert.Equal(SkillTriggerSource.None, source);
    }

    [Fact]
    public void ChooseTrigger_BlocksAllTriggersWhenDrawAnimationInProgress()
    {
        var source = DuelSkillPolicy.ChooseTrigger(
            isSkillNow: false,
            hudCanClick: true,
            emButtonReady: true,
            emMethodAvailable: true,
            availableSignal: true,
            engineActivatable: true,
            isEngineHollow: false,
            inDrawOperation: true,
            drawInProgress: true);

        Assert.Equal(SkillTriggerSource.None, source);
    }
}
