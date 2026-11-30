using CIPHER.Core;
using Xunit;

namespace CIPHER.Tests;

public sealed class WindowPlacementTests
{
    [Theory]
    [InlineData(0, 0, 1920, 1040, 1.0)]
    [InlineData(0, 0, 1920, 1040, 1.25)]
    [InlineData(0, 0, 2560, 1400, 1.5)]
    [InlineData(0, 0, 3840, 2100, 2.0)]
    [InlineData(-1920, 0, 1920, 1040, 1.0)]
    [InlineData(1920, -420, 1366, 728, 1.25)]
    public void CalculateTopCenter_StaysFullyWithinMonitorWorkArea_AcrossDpiAndMultiMonitor(
        int pxLeft,
        int pxTop,
        int pxWidth,
        int pxHeight,
        double dpiScale)
    {
        var workArea = IslandWindowPlacement.FromPhysicalPixels(pxLeft, pxTop, pxWidth, pxHeight, dpiScale);

        foreach (var (expanded, settingsOpen) in new[] { (false, false), (true, false), (true, true) })
        {
            var rect = IslandWindowPlacement.CalculateTopCenter(workArea, expanded, settingsOpen);

            Assert.True(rect.Left >= workArea.Left + IslandWindowPlacement.EdgeMargin - 0.01);
            Assert.True(rect.Top >= workArea.Top + IslandWindowPlacement.EdgeMargin - 0.01);
            Assert.True(rect.Right <= workArea.Left + workArea.Width - IslandWindowPlacement.EdgeMargin + 0.01);
            Assert.True(rect.Bottom <= workArea.Top + workArea.Height - IslandWindowPlacement.EdgeMargin + 0.01);
        }
    }

    [Fact]
    public void ClampToWorkArea_BringsOffscreenWindowBackOntoSecondaryDisplay()
    {
        var secondaryMonitor = new WorkAreaBounds(-1536, 0, 1536, 824);
        var stranded = new WindowRect(-2400, 900, 780, 650);

        var clamped = IslandWindowPlacement.ClampToWorkArea(stranded, secondaryMonitor);

        Assert.Equal(-1524, clamped.Left);
        Assert.True(clamped.Bottom <= secondaryMonitor.Top + secondaryMonitor.Height - IslandWindowPlacement.EdgeMargin);
        Assert.Equal(650, clamped.Height);
    }
}
