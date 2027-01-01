using Xunit;

namespace DuelLinksAccess.Tests;

public sealed class DuelPvpStatePolicyTests
{
    [Theory]
    // Online or PvpWork always returns true and latches true, even with 0 cards in hand
    [InlineData(true, false, false, 0, 0, true, true)]
    [InlineData(false, true, false, 0, 0, true, true)]
    [InlineData(true, true, false, 0, 0, true, true)]
    [InlineData(true, false, false, 5, 0, true, true)]
    // Offline with engine hand populated -> false and latch false
    [InlineData(false, false, false, 4, 4, false, false)]
    [InlineData(false, false, true, 4, 4, false, false)]
    // Offline/hollow heuristic when engine hand is 0 and visual hand > 0 -> latches true
    [InlineData(false, false, false, 0, 4, true, true)]
    // Sticky latch: hand drops from 1 -> 0 mid-duel -> stays true!
    [InlineData(false, false, true, 0, 0, true, true)]
    // Fresh/offline duel with 0 cards in hand and no latch -> stays false
    [InlineData(false, false, false, 0, 0, false, false)]
    public void ResolveIsEngineHollow_UsesOnlineSignalAndStickyLatch(
        bool isOnline,
        bool hasPvpWork,
        bool previouslyLatched,
        int engineHand,
        int visualHand,
        bool expected,
        bool expectedLatch)
    {
        bool actual = DuelPvpStatePolicy.ResolveIsEngineHollow(
            isOnline,
            hasPvpWork,
            previouslyLatched,
            engineHand,
            visualHand,
            out bool newLatch);

        Assert.Equal(expected, actual);
        Assert.Equal(expectedLatch, newLatch);
    }

    [Theory]
    // Opponent face-down monster in BOTH PvP (hasCardDbId=false) and Offline (hasCardDbId=true)
    [InlineData(true, false, false, null, 2, HiddenEmotionalCardKind.OpponentFaceDownMonster)]
    [InlineData(true, false, true, null, 2, HiddenEmotionalCardKind.OpponentFaceDownMonster)]
    [InlineData(true, false, true, false, 5, HiddenEmotionalCardKind.OpponentFaceDownMonster)]
    [InlineData(true, true, true, false, 3, HiddenEmotionalCardKind.OpponentFaceDownMonster)]
    // Opponent face-down spell/trap in BOTH PvP and Offline
    [InlineData(true, false, false, null, 9, HiddenEmotionalCardKind.OpponentFaceDownSpellTrap)]
    [InlineData(true, false, true, null, 8, HiddenEmotionalCardKind.OpponentFaceDownSpellTrap)]
    [InlineData(true, false, true, false, 12, HiddenEmotionalCardKind.OpponentFaceDownSpellTrap)]
    // Opponent face-down banished
    [InlineData(true, false, false, null, DuelPosition.Banished, HiddenEmotionalCardKind.OpponentFaceDownBanished)]
    [InlineData(true, false, true, null, DuelPosition.Banished, HiddenEmotionalCardKind.OpponentFaceDownBanished)]
    // Opponent hand card
    [InlineData(true, false, false, null, DuelPosition.Hand, HiddenEmotionalCardKind.OpponentHandCard)]
    // Opponent unknown face-down location
    [InlineData(true, false, false, null, -1, HiddenEmotionalCardKind.OpponentFaceDownOther)]
    // Opponent face-up card with known ID -> NOT hidden
    [InlineData(true, true, true, true, 2, HiddenEmotionalCardKind.None)]
    [InlineData(true, true, true, null, 9, HiddenEmotionalCardKind.None)]
    // Opponent card with unknown ID even if face-up flag defaulted true -> hidden by zone
    [InlineData(true, true, false, null, 2, HiddenEmotionalCardKind.OpponentFaceDownMonster)]
    // Own face-down card with known ID -> NOT hidden (owner knows their own set cards)
    [InlineData(false, false, true, false, 2, HiddenEmotionalCardKind.None)]
    [InlineData(false, false, true, false, 9, HiddenEmotionalCardKind.None)]
    // Own face-down card with unknown ID -> GenericFaceDown
    [InlineData(false, false, false, false, 2, HiddenEmotionalCardKind.GenericFaceDown)]
    [InlineData(false, true, false, false, 9, HiddenEmotionalCardKind.GenericFaceDown)]
    // Own face-up card with unknown ID -> None (caller falls back to Unknown card)
    [InlineData(false, true, false, true, 16, HiddenEmotionalCardKind.None)]
    public void ClassifyHiddenEmotionalCard_WorksInBothPvpAndOffline(
        bool isOpponent,
        bool isFaceUp,
        bool hasCardDbId,
        bool? listCardFace,
        int locate,
        HiddenEmotionalCardKind expected)
    {
        Assert.Equal(expected, DuelPvpStatePolicy.ClassifyHiddenEmotionalCard(
            isOpponent,
            isFaceUp,
            hasCardDbId,
            listCardFace,
            locate));
    }

    [Theory]
    [InlineData(HiddenEmotionalCardKind.OpponentFaceDownMonster, "duel_emo_opp_face_down_monster")]
    [InlineData(HiddenEmotionalCardKind.OpponentFaceDownSpellTrap, "duel_emo_opp_face_down_spell_trap")]
    [InlineData(HiddenEmotionalCardKind.OpponentFaceDownBanished, "duel_emo_opp_face_down_banished")]
    [InlineData(HiddenEmotionalCardKind.OpponentHandCard, "duel_emo_opp_hand_card")]
    [InlineData(HiddenEmotionalCardKind.OpponentFaceDownOther, "duel_emo_opp_face_down_card")]
    [InlineData(HiddenEmotionalCardKind.GenericFaceDown, "duel_face_down_card")]
    [InlineData(HiddenEmotionalCardKind.None, null)]
    public void GetHiddenEmotionalCardLocKey_MapsEveryKind(
        HiddenEmotionalCardKind kind,
        string expectedKey)
    {
        Assert.Equal(expectedKey, DuelPvpStatePolicy.GetHiddenEmotionalCardLocKey(kind));
    }

    [Theory]
    // Non-empty text always speaks
    [InlineData(false, true, 0, true, true)]
    [InlineData(false, false, 1, false, true)]
    // param3 == 0 never speaks fallback
    [InlineData(true, false, 0, false, false)]
    // Hollow PvP suppresses generic empty "Duel prompt"
    [InlineData(true, true, 1, false, false)]
    // Active UI prompt suppresses generic empty "Duel prompt" offline
    [InlineData(true, false, 2, true, false)]
    // Genuine unknown offline prompt still allowed
    [InlineData(true, false, 2, false, true)]
    public void ShouldSpeakFallbackDialogPrompt_FiltersHollowAndDuplicatePrompts(
        bool isEmptyText,
        bool isEngineHollow,
        int param3,
        bool hasActiveUiPrompt,
        bool expected)
    {
        Assert.Equal(expected, DuelPvpStatePolicy.ShouldSpeakFallbackDialogPrompt(
            isEmptyText,
            isEngineHollow,
            param3,
            hasActiveUiPrompt));
    }

    [Theory]
    [InlineData("1 card(s)", true)]
    [InlineData("2 card(s)", true)]
    [InlineData("1", true)]
    [InlineData("0 card(s)", false)]
    [InlineData("0", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("card(s)", true)]
    public void ShouldAnnounceDiscardRemain_SuppressesZeroAndEmpty(
        string remainText,
        bool expected)
    {
        Assert.Equal(expected, DuelPvpStatePolicy.ShouldAnnounceDiscardRemain(remainText));
    }

    [Theory]
    // Opponent within suppress window -> suppress duplicate draw announcement
    [InlineData(true, 10.0f, 12.5f, 6.0f, true)]
    [InlineData(true, 10.0f, 16.0f, 6.0f, true)]
    // Opponent outside suppress window -> announce normally
    [InlineData(true, 10.0f, 16.1f, 6.0f, false)]
    // Fallback never announced (-100f) -> announce normally
    [InlineData(true, -100.0f, 12.0f, 6.0f, false)]
    // Local player even within window -> never suppress (so card name is spoken)
    [InlineData(false, 10.0f, 12.5f, 6.0f, false)]
    public void ShouldSuppressOpponentDrawAfterCutin_SuppressesLateOpponentDuplicateOnly(
        bool isOpponent,
        float lastCutinFallbackAnnouncedAt,
        float now,
        float suppressWindowSeconds,
        bool expected)
    {
        Assert.Equal(expected, DuelPvpStatePolicy.ShouldSuppressOpponentDrawAfterCutin(
            isOpponent,
            lastCutinFallbackAnnouncedAt,
            now,
            suppressWindowSeconds));
    }

    [Theory]
    // Identical message within window -> throttled unless caller allows duplicates
    [InlineData("Drew Dark Magician", "Drew Dark Magician", 0.0f, 0.3f, false, true)]
    [InlineData("Drew Dark Magician", "Drew Dark Magician", 0.1f, 0.3f, false, true)]
    [InlineData("Drew Dark Magician", "Drew Dark Magician", 0.0f, 0.3f, true, false)]
    [InlineData("Drew Dark Magician", "Drew Dark Magician", 0.1f, 0.3f, true, false)]
    // Identical message at/after window -> allowed
    [InlineData("Drew Dark Magician", "Drew Dark Magician", 0.3f, 0.3f, false, false)]
    // Different message within window -> allowed
    [InlineData("Drew Eternal Soul", "Drew Dark Magician", 0.0f, 0.3f, false, false)]
    public void ShouldThrottleAnnouncement_RespectsAllowDuplicateForConsecutiveDraws(
        string message,
        string lastMessage,
        float elapsedSeconds,
        float throttleSeconds,
        bool allowDuplicate,
        bool expected)
    {
        Assert.Equal(expected, DuelPvpStatePolicy.ShouldThrottleAnnouncement(
            message,
            lastMessage,
            elapsedSeconds,
            throttleSeconds,
            allowDuplicate));
    }
}
