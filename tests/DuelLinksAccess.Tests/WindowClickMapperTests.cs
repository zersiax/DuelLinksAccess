using Xunit;

namespace DuelLinksAccess.Tests;

public sealed class WindowClickMapperTests
{
    [Theory]
    // Window as large as the picture: only the origin changes
    [InlineData(613, 115, 1600, 900, 1600, 900, 613, 785)]
    // Same shape, scaled
    [InlineData(800, 450, 1600, 900, 3840, 2160, 1920, 1080)]
    // 16:9 picture in a 16:10 window: bars above and below
    [InlineData(800, 450, 1600, 900, 3840, 2400, 1920, 1200)]
    [InlineData(613, 115, 1600, 900, 3840, 2400, 1471, 2004)]
    [InlineData(0, 900, 1600, 900, 3840, 2400, 0, 120)]
    // 16:9 picture in an ultrawide window: bars left and right
    [InlineData(0, 900, 1600, 900, 3440, 1440, 440, 0)]
    // Unknown window size: no scaling
    [InlineData(613, 115, 1600, 900, 0, 0, 613, 785)]
    public void ToClient_ScalesAndAddsBars(float x, float y, int renderWidth,
        int renderHeight, int clientWidth, int clientHeight, int expectedX, int expectedY)
    {
        Assert.Equal((expectedX, expectedY), WindowClickMapper.ToClient(
            x, y, renderWidth, renderHeight, clientWidth, clientHeight));
    }
}
