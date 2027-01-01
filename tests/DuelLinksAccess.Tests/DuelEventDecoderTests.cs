using System.Text.RegularExpressions;
using Xunit;

namespace DuelLinksAccess.Tests;

/// <summary>
/// Event values marked "live" are copied from duel logs of game 11.2.
/// </summary>
public sealed class DuelEventDecoderTests
{
    private static int Pack(int player, int locate, int slot = 0, bool faceUp = false) =>
        player | (locate << 1) | (slot << 6) | (faceUp ? 0x4000 : 0);

    private static CardMoveKind Classify(int type, int from, int to) =>
        DuelEventDecoder.ClassifyMove((type << 16) | 8,
            DuelPosition.Decode(from), DuelPosition.Decode(to));

    [Fact]
    public void Decode_ReadsLiveFaceUpDefenseMonster()
    {
        var position = DuelPosition.Decode(49157);
        Assert.Equal(new DuelPosition(1, 2, 0, true, true), position);
        Assert.True(position.IsMonsterZone);
    }

    [Fact]
    public void Decode_ReadsHandSlot()
    {
        Assert.Equal(new DuelPosition(0, DuelPosition.Hand, 3, false, false),
            DuelPosition.Decode(218));
    }

    [Theory]
    [InlineData(589854, 30, 218, CardMoveKind.Draw)]          // live: own draw
    [InlineData(589831, 31, 283, CardMoveKind.Draw)]          // live: opponent draw
    [InlineData(327740, 26, 18, CardMoveKind.Set)]            // live: trap set
    [InlineData(131080, 154, 16388, CardMoveKind.None)]       // live: normal summon
    [InlineData(262171, 27, 16403, CardMoveKind.None)]        // live: spell activated
    [InlineData(458763, 49157, 16417, CardMoveKind.None)]     // live: destroyed in battle
    public void ClassifyMove_LiveEvents(int p1, int p2, int p3, CardMoveKind expected)
    {
        Assert.Equal(expected, DuelEventDecoder.ClassifyMove(
            p1, DuelPosition.Decode(p2), DuelPosition.Decode(p3)));
    }

    [Fact]
    public void ClassifyMove_CoversTheOtherPiles()
    {
        int field = Pack(0, 2, faceUp: true);
        int hand = Pack(0, DuelPosition.Hand);
        int deck = Pack(0, DuelPosition.Deck);
        int grave = Pack(0, DuelPosition.Grave);
        int banished = Pack(0, DuelPosition.Banished, faceUp: true);
        int extra = Pack(0, DuelPosition.ExtraDeck);

        Assert.Equal(CardMoveKind.AddedToHand, Classify(11, deck, hand));
        Assert.Equal(CardMoveKind.ReturnedToHand, Classify(0, field, hand));
        Assert.Equal(CardMoveKind.ReturnedToHand, Classify(0, grave, hand));
        Assert.Equal(CardMoveKind.ReturnedToDeck, Classify(0, grave, deck));
        Assert.Equal(CardMoveKind.ReturnedToDeck, Classify(0, field, extra));
        Assert.Equal(CardMoveKind.Discarded, Classify(10, hand, grave));
        Assert.Equal(CardMoveKind.SentFromDeck, Classify(0, deck, grave));
        Assert.Equal(CardMoveKind.SentToGrave, Classify(0, field, grave));
        Assert.Equal(CardMoveKind.Tributed, Classify(8, field, grave));
        Assert.Equal(CardMoveKind.None, Classify(12, field, grave));
        Assert.Equal(CardMoveKind.Banished, Classify(0, grave, banished));
        Assert.Equal(CardMoveKind.Banished, Classify(7, field, banished));
        Assert.Equal(CardMoveKind.ControlChanged,
            Classify(0, field, Pack(1, 3, faceUp: true)));
        Assert.Equal(CardMoveKind.None, Classify(0, hand, hand));
        // Cost and deck-position flags sit above the move type
        Assert.Equal(CardMoveKind.Discarded, Classify(256 | 10, hand, grave));
        Assert.Equal(CardMoveKind.Tributed, Classify(256 | 8, field, grave));
    }

    [Fact]
    public void IsMoveIdentityPublic_HidesOpposingHiddenCards()
    {
        static bool Public(int from, int to) => DuelEventDecoder.IsMoveIdentityPublic(
            DuelPosition.Decode(from), DuelPosition.Decode(to), localPlayer: 0);

        int oppHand = Pack(1, DuelPosition.Hand);
        Assert.True(Public(Pack(0, DuelPosition.Deck), Pack(0, DuelPosition.Hand)));
        Assert.False(Public(Pack(1, DuelPosition.Deck), oppHand));
        // A face-up flag on a card going into hand or deck reveals nothing
        Assert.False(Public(Pack(1, DuelPosition.Deck), oppHand | 0x4000));
        Assert.False(Public(Pack(1, 9), oppHand));
        Assert.False(Public(oppHand, Pack(1, DuelPosition.Banished)));
        Assert.True(Public(Pack(1, 2, faceUp: true), oppHand));
        Assert.True(Public(oppHand, Pack(1, DuelPosition.Grave, faceUp: true)));
        Assert.True(Public(Pack(1, DuelPosition.Grave), oppHand));
    }

    [Theory]
    [InlineData(0, SpecialSummonKind.Fusion)]
    [InlineData(6 << 16, SpecialSummonKind.Link)]
    [InlineData((2 << 16) | 77, SpecialSummonKind.Synchro)]
    [InlineData(100 << 16, SpecialSummonKind.ContactFusion)]
    [InlineData(42 << 16, SpecialSummonKind.Generic)]
    public void SummonKind_ReadsUpperHalf(int param3, SpecialSummonKind expected)
    {
        Assert.Equal(expected, DuelEventDecoder.SummonKind(param3));
    }

    [Theory]
    // Live face-up Defense (49156 = 0xC004)
    [InlineData(SpecialSummonKind.Generic, 49156, SpecialSummonPositionMode.Defense)]
    // Live face-up Attack (16389 = 0x4005)
    [InlineData(SpecialSummonKind.Generic, 16389, SpecialSummonPositionMode.Attack)]
    // Extra Deck / Ritual / Pendulum kinds with Attack & Defense
    [InlineData(SpecialSummonKind.Fusion, 16397, SpecialSummonPositionMode.Attack)]
    [InlineData(SpecialSummonKind.Fusion, 49156, SpecialSummonPositionMode.Defense)]
    [InlineData(SpecialSummonKind.Synchro, 16396, SpecialSummonPositionMode.Attack)]
    [InlineData(SpecialSummonKind.Synchro, 49156, SpecialSummonPositionMode.Defense)]
    [InlineData(SpecialSummonKind.Xyz, 16396, SpecialSummonPositionMode.Attack)]
    [InlineData(SpecialSummonKind.Xyz, 49156, SpecialSummonPositionMode.Defense)]
    [InlineData(SpecialSummonKind.Ritual, 16388, SpecialSummonPositionMode.Attack)]
    [InlineData(SpecialSummonKind.Pendulum, 49156, SpecialSummonPositionMode.Defense)]
    // Face-down Defense (bit 14 clear, bit 15 set: 0x8004 = 32772)
    [InlineData(SpecialSummonKind.Generic, 32772, SpecialSummonPositionMode.FaceDownDefense)]
    // Positionless summon kinds omit battle position
    [InlineData(SpecialSummonKind.Link, 16396, SpecialSummonPositionMode.None)]
    [InlineData(SpecialSummonKind.Maximum, 16388, SpecialSummonPositionMode.None)]
    public void ClassifySpecialSummonPosition_CoversAttackDefenseFaceDownAndPositionlessKinds(
        SpecialSummonKind kind,
        int packed,
        SpecialSummonPositionMode expected)
    {
        Assert.Equal(expected, DuelEventDecoder.ClassifySpecialSummonPosition(
            kind, DuelPosition.Decode(packed)));
    }

    [Theory]
    [InlineData(0, true, 0, true)]
    [InlineData(0, false, 0, true)]
    [InlineData(1, true, 0, true)]
    [InlineData(1, false, 0, false)]
    public void CanRevealSpecialSummonName_HidesOpponentFaceDownOnly(
        int player,
        bool isFaceUp,
        int localPlayer,
        bool expected)
    {
        var position = new DuelPosition(player, 2, 0, isFaceUp, !isFaceUp);
        Assert.Equal(expected, DuelEventDecoder.CanRevealSpecialSummonName(
            position, localPlayer));
    }

    [Fact]
    public void Chain_SplitsLiveValue()
    {
        Assert.Equal(1, DuelEventDecoder.ChainNumber(1769473));
        Assert.Equal(27, DuelEventDecoder.ChainUniqueId(1769473));
    }

    [Fact]
    public void CoinResults_OneEntryPerCoin()
    {
        Assert.Equal(new[] { true, false, true },
            DuelEventDecoder.CoinResults(Pack(0, 9, slot: 3), 0b101));
        Assert.Empty(DuelEventDecoder.CoinResults(0, 1));
    }

    [Fact]
    public void ClassifyPrompt_UsesTextIds()
    {
        Assert.Equal(DuelPromptSpeech.Drop, DuelSpeechPolicy.ClassifyPrompt([63, 206]));
        Assert.Equal(DuelPromptSpeech.HoldForInput, DuelSpeechPolicy.ClassifyPrompt([269]));
        Assert.Equal(DuelPromptSpeech.HoldForInput, DuelSpeechPolicy.ClassifyPrompt([62, 269]));
        Assert.Equal(DuelPromptSpeech.Echo, DuelSpeechPolicy.ClassifyPrompt([581]));
        Assert.Equal(DuelPromptSpeech.Echo, DuelSpeechPolicy.ClassifyPrompt([597]));
        Assert.Equal(DuelPromptSpeech.Speak, DuelSpeechPolicy.ClassifyPrompt([581, 12]));
        Assert.Equal(DuelPromptSpeech.Speak, DuelSpeechPolicy.ClassifyPrompt([264]));
        Assert.Equal(DuelPromptSpeech.Speak, DuelSpeechPolicy.ClassifyPrompt([]));
    }

    [Theory]
    [InlineData("............", false)]
    [InlineData("!?", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("It's my turn!", true)]
    [InlineData("ドロー！", true)]
    public void HasSpeakableContent_SkipsPunctuation(string text, bool expected)
    {
        Assert.Equal(expected, DuelSpeechPolicy.HasSpeakableContent(text));
    }

    [Fact]
    public void RecentCardEvents_ForgetsAfterWindow()
    {
        var recent = new RecentCardEvents();
        recent.Note(27, 10f);
        recent.Note(0, 10f);
        Assert.True(recent.WasAnnounced(27, 13f, 15f));
        Assert.False(recent.WasAnnounced(27, 26f, 15f));
        Assert.False(recent.WasAnnounced(0, 10f, 15f));
    }

    /// <summary>
    /// The catalog test only sees keys passed directly to Loc.Get; duel code
    /// often picks one of two keys first.
    /// </summary>
    [Fact]
    public void DuelSources_UseOnlyDefinedKeys()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "src", "Loc.cs")))
            root = Directory.GetParent(root)!.FullName;
        string src = Path.Combine(root, "src");
        string catalog = File.ReadAllText(Path.Combine(src, "Loc.cs"));

        string[] missing = Directory.GetFiles(src, "Duel*.cs")
            .SelectMany(path => Regex.Matches(File.ReadAllText(path), "\"(duel_[a-z0-9_]+)\""))
            .Select(match => match.Groups[1].Value)
            .Distinct()
            .Where(key => !catalog.Contains($"_english[\"{key}\"]"))
            .ToArray();
        Assert.Empty(missing);
    }
}
