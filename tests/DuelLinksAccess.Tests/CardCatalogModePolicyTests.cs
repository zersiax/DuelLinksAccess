using Xunit;

namespace DuelLinksAccess.Tests;

public sealed class CardCatalogModePolicyTests
{
    [Theory]
    [InlineData(CardCatalogModePolicy.ModeCard, false, true)]
    [InlineData(CardCatalogModePolicy.ModeBoxChip, false, true)]
    [InlineData(CardCatalogModePolicy.ModeLimit, false, true)]
    [InlineData(CardCatalogModePolicy.ModeLinked, false, true)]
    [InlineData(CardCatalogModePolicy.ModePopular, false, true)]
    // Interactive pickers and obtained/chronicle screens are NOT read-only browse lists.
    [InlineData(CardCatalogModePolicy.ModeList, false, false)]
    [InlineData(CardCatalogModePolicy.ModeSelProcess, false, false)]
    [InlineData(CardCatalogModePolicy.ModeSelProcessDetail, false, false)]
    [InlineData(CardCatalogModePolicy.ModeChronicle, false, false)]
    [InlineData(CardCatalogModePolicy.ModeOpenPack, false, false)]
    [InlineData(CardCatalogModePolicy.ModeOpenPackRare, false, false)]
    [InlineData(CardCatalogModePolicy.ModeOpenStructure, false, false)]
    [InlineData(CardCatalogModePolicy.ModePossDetail, false, false)]
    // Conversion catalog (goldButton present) is never read-only.
    [InlineData(CardCatalogModePolicy.ModeCard, true, false)]
    [InlineData(CardCatalogModePolicy.ModeBoxChip, true, false)]
    public void IsReadOnlyBrowseMode_ClassifiesViewOnlyModes(
        int mode,
        bool hasGoldButton,
        bool expected)
    {
        Assert.Equal(expected, CardCatalogModePolicy.IsReadOnlyBrowseMode(mode, hasGoldButton));
    }

    [Theory]
    // Only Special Processing source pickers should announce "can be used" / "cannot be used".
    [InlineData(CardCatalogModePolicy.ModeSelProcess, false, true)]
    [InlineData(CardCatalogModePolicy.ModeSelProcessDetail, false, true)]
    // View-only BoxChip and other modes must NOT announce "can be used".
    [InlineData(CardCatalogModePolicy.ModeBoxChip, false, false)]
    [InlineData(CardCatalogModePolicy.ModeCard, false, false)]
    [InlineData(CardCatalogModePolicy.ModeList, false, false)]
    [InlineData(CardCatalogModePolicy.ModeChronicle, false, false)]
    [InlineData(CardCatalogModePolicy.ModeOpenPack, false, false)]
    [InlineData(CardCatalogModePolicy.ModeSelProcess, true, false)]
    public void ShouldAnnounceSelectableState_OnlyForSpecialProcessPickers(
        int mode,
        bool hasGoldButton,
        bool expected)
    {
        Assert.Equal(expected, CardCatalogModePolicy.ShouldAnnounceSelectableState(mode, hasGoldButton));
    }
}
