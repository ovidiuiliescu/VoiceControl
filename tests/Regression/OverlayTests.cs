using Avalonia;
using VoiceControl;
using Xunit;

namespace Regression;

public class OverlayTests
{
    [Fact]
    public void MissingDisplayPreferencesRetainOriginalAppearance()
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<Settings>("{}")!;
        Assert.Equal(100, old.OverlaySizePercent);
        Assert.Equal(4, old.OverlayDurationSeconds);
        old.OverlaySizePercent = -10;
        old.OverlayDurationSeconds = 120;
        Assert.Equal(75, old.OverlaySizePercent);
        Assert.Equal(15, old.OverlayDurationSeconds);
        old.OverlaySizePercent = 300;
        old.OverlayDurationSeconds = 0;
        Assert.Equal(200, old.OverlaySizePercent);
        Assert.Equal(1, old.OverlayDurationSeconds);
    }

    [Theory]
    [InlineData(75, 257, 79)]
    [InlineData(100, 342, 105)]
    [InlineData(150, 513, 158)]
    [InlineData(200, 684, 210)]
    public void CardScalesAtDisplayDpi(int percent, int width, int height)
    {
        var size = CommandOverlay.Fit(new Size(342, 105), new PixelRect(0, 0, 1920, 1080), 1.5, percent);
        Assert.Equal(new Size(width, height), size);
    }

    [Fact]
    public void LargeCardFitsSmallDisplay()
    {
        var area = new PixelRect(0, 0, 800, 480);
        var size = CommandOverlay.Fit(new Size(342, 210), area, 1.5, 200);
        var point = CommandOverlay.Corner(area, 1.5, size, OverlayCorner.BottomRight);
        Assert.True(point.X >= 32 && point.Y >= 32);
        Assert.InRange(size.Width / size.Height, 1.61, 1.65);
    }

    [Theory]
    [InlineData(OverlayCorner.TopLeft, -1887, 133)]
    [InlineData(OverlayCorner.TopRight, -546, 133)]
    [InlineData(OverlayCorner.BottomLeft, -1887, 949)]
    [InlineData(OverlayCorner.BottomRight, -546, 949)]
    public void CornerUsesWorkingAreaAndDisplayScale(OverlayCorner corner, int x, int y)
    {
        var anchor = CommandOverlay.Corner(new PixelRect(-1920, 100, 1920, 1040), 1.5, new Size(342, 105), corner);
        Assert.Equal(new PixelPoint(x, y), anchor);
    }

    [Fact]
    public void OverlayUsesOnlyMatchedWords()
    {
        var defaults = Settings.Defaults();
        Assert.False(defaults.ShowOverlay);
        var set = new CommandSet([Settings.SlotExample()]);
        var hit = set.Match("a private preamble save to slot 5.")!;
        Assert.Equal("save to slot five", hit.Phrase);
        Assert.Equal(5, hit.Arguments["slot"]);
        Assert.Null(set.Match("save to slot eleven"));
    }
}
