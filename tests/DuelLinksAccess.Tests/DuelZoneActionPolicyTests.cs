using Xunit;

namespace DuelLinksAccess.Tests;

public sealed class DuelZoneActionPolicyTests
{
    [Theory]
    [InlineData(true, false, 1, 0, true)]
    [InlineData(false, true, 0, 0, true)]
    [InlineData(false, true, 1, 0, false)]
    [InlineData(false, false, 0, 0, false)]
    public void IsLocalMonster_ResolvesSharedExtraMonsterOwner(
        bool mainMonsterZone,
        bool sharedExtraMonsterZone,
        int owner,
        int localPlayer,
        bool expected)
    {
        Assert.Equal(expected, DuelZoneActionPolicy.IsLocalMonster(
            mainMonsterZone,
            sharedExtraMonsterZone,
            owner,
            localPlayer));
    }

    [Theory]
    // Battle Phase + face-up ATK + non-zero mask in hollow PvP -> inject attack
    [InlineData(true, true, true, true, true, 0x04, true)]
    [InlineData(true, true, true, true, true, 0x80, true)]
    // Main Phase (not Battle Phase) -> never inject attack even if mask != 0
    [InlineData(true, true, false, true, true, 0x04, false)]
    [InlineData(true, true, false, true, true, 0x80, false)]
    // Defense position in Battle Phase -> do not inject attack
    [InlineData(true, true, true, true, false, 0x04, false)]
    // Face-down monster -> do not inject attack
    [InlineData(true, true, true, false, false, 0x80, false)]
    // Non-hollow (Solo) -> never inject
    [InlineData(true, false, true, true, true, 0x04, false)]
    // Not a local monster -> never inject
    [InlineData(false, true, true, true, true, 0x04, false)]
    // Zero attack mask -> never inject
    [InlineData(true, true, true, true, true, 0, false)]
    public void ShouldInjectPvpAttack_RequiresBattlePhaseAndFaceUpAttack(
        bool isLocalMonster,
        bool isEngineHollow,
        bool isBattlePhaseInput,
        bool isFaceUp,
        bool isAttackPosition,
        int attackTargetMask,
        bool expected)
    {
        Assert.Equal(expected, DuelZoneActionPolicy.ShouldInjectPvpAttack(
            isLocalMonster,
            isEngineHollow,
            isBattlePhaseInput,
            isFaceUp,
            isAttackPosition,
            attackTargetMask));
    }

    [Theory]
    // Own Spell/Trap in hollow PvP -> allowed
    [InlineData(true, false, true, true, false, true)]
    [InlineData(true, false, true, false, false, true)]
    // Local face-up monster in Main Phase in hollow PvP -> allowed
    [InlineData(false, true, true, true, true, true)]
    // Local face-down monster in Main Phase -> do not auto-fire Action
    [InlineData(false, true, true, true, false, false)]
    // Local monster outside Main Phase -> do not auto-fire Action
    [InlineData(false, true, true, false, true, false)]
    // Non-hollow engine -> never use hollow fallback
    [InlineData(true, false, false, true, true, false)]
    [InlineData(false, true, false, true, true, false)]
    public void ShouldTryHollowDirectAction_RespectsZonePhaseAndFace(
        bool isOwnSpellZone,
        bool isLocalMonster,
        bool isEngineHollow,
        bool isMainPhaseInput,
        bool isFaceUp,
        bool expected)
    {
        Assert.Equal(expected, DuelZoneActionPolicy.ShouldTryHollowDirectAction(
            isOwnSpellZone,
            isLocalMonster,
            isEngineHollow,
            isMainPhaseInput,
            isFaceUp));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void ShouldTryHollowDirectPileAction_RequiresOwnPileAndHollowEngine(
        bool isOwnPileZone,
        bool isEngineHollow,
        bool expected)
    {
        Assert.Equal(expected, DuelZoneActionPolicy.ShouldTryHollowDirectPileAction(
            isOwnPileZone,
            isEngineHollow));
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(6, true)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(9, false)]
    public void IsExtraMonsterLocate_MatchesLeftAndRightEmz(
        int locate, bool expected)
    {
        Assert.Equal(expected, DuelZoneActionPolicy.IsExtraMonsterLocate(locate));
    }

    [Theory]
    // Server bounced back to the same idle WaitInput (e.g. MainPhase -> MainPhase) -> Rejected
    [InlineData(false, false, true, true, false, DirectCommandOutcome.Rejected)]
    // Server opened a different WaitInput (e.g. Selection / LockOn) -> Accepted
    [InlineData(false, false, true, false, false, DirectCommandOutcome.Accepted)]
    // Duel event fired (RunList, CutinActivate, CardMove, etc.) -> Accepted
    [InlineData(true, false, false, false, false, DirectCommandOutcome.Accepted)]
    // Interactive prompt opened (EmotionalList, SelectEffectDialog, etc.) -> Accepted
    [InlineData(false, true, false, false, false, DirectCommandOutcome.Accepted)]
    // Input mode transitioned to a non-idle mode -> Accepted
    [InlineData(false, false, false, false, true, DirectCommandOutcome.Accepted)]
    // Event fired even if WaitInput also arrived -> Accepted wins
    [InlineData(true, false, true, true, false, DirectCommandOutcome.Accepted)]
    // Nothing observed yet -> Pending
    [InlineData(false, false, false, false, false, DirectCommandOutcome.Pending)]
    public void EvaluateDirectCommandOutcome_ClassifiesServerResponses(
        bool fieldActionEventFired,
        bool promptOpened,
        bool waitInputReceived,
        bool waitInputMatchesBefore,
        bool inputChangedToNonIdle,
        DirectCommandOutcome expected)
    {
        Assert.Equal(expected, DuelZoneActionPolicy.EvaluateDirectCommandOutcome(
            fieldActionEventFired,
            promptOpened,
            waitInputReceived,
            waitInputMatchesBefore,
            inputChangedToNonIdle));
    }

    [Theory]
    [InlineData(0, true, 0)]
    [InlineData(2, true, 0)]
    [InlineData(7, true, 0)]
    [InlineData(0, false, 0)]
    [InlineData(2, false, 2)]
    [InlineData(7, false, 7)]
    public void ResolveExtraDeckCommandSlot_NormalizesToZeroInHollowPvp(
        int slotIndex,
        bool isEngineHollow,
        int expected)
    {
        Assert.Equal(expected, DuelZoneActionPolicy.ResolveExtraDeckCommandSlot(
            slotIndex,
            isEngineHollow));
    }

    [Theory]
    // Hollow PvP requires MainPhase or BattlePhase input
    [InlineData(true, false, false, false)]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, true, true)]
    // Offline allows advancing regardless of input type
    [InlineData(false, false, false, true)]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, true, true)]
    public void CanAdvancePhaseDirect_GuardsTransitionInputInHollowPvp(
        bool isEngineHollow,
        bool isMainPhaseInput,
        bool isBattlePhaseInput,
        bool expected)
    {
        Assert.Equal(expected, DuelZoneActionPolicy.CanAdvancePhaseDirect(
            isEngineHollow,
            isMainPhaseInput,
            isBattlePhaseInput));
    }
}
