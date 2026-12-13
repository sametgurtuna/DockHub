using CustomDock.Core;

namespace CustomDock.Tests;

public class DesktopCellsTests
{
    [Theory]
    [InlineData(DesktopSize.Small, 160, 160)]
    [InlineData(DesktopSize.Medium, 336, 160)]
    [InlineData(DesktopSize.Large, 336, 336)]
    public void SizesFollowTheCellGrid(DesktopSize size, double width, double height)
    {
        var (w, h) = DesktopCells.SizeOf(size);
        Assert.Equal(width, w);
        Assert.Equal(height, h);
        Assert.Equal(0, w % DesktopLayout.Grid);
        Assert.Equal(0, h % DesktopLayout.Grid);
    }

    [Fact]
    public void NaturalHasNoFixedSize() => Assert.True(double.IsNaN(DesktopCells.SizeOf(DesktopSize.Natural).Width));

    [Theory]
    [InlineData(null, DesktopSize.Natural)]
    [InlineData("small", DesktopSize.Small)]
    [InlineData("Medium", DesktopSize.Medium)]
    [InlineData("large", DesktopSize.Large)]
    [InlineData("huge", DesktopSize.Natural)]
    public void ParsesStoredSizes(string? stored, DesktopSize expected) => Assert.Equal(expected, DesktopCells.Parse(stored));

    [Fact]
    public void FormatRoundTrips()
    {
        Assert.Null(DesktopCells.Format(DesktopSize.Natural));
        foreach (var size in new[] { DesktopSize.Small, DesktopSize.Medium, DesktopSize.Large })
            Assert.Equal(size, DesktopCells.Parse(DesktopCells.Format(size)));
    }

    [Fact]
    public void FitScalesUpToTheLimit()
    {
        // A 200x46 dock widget in a medium card: width-bound, 1.68x.
        Assert.Equal(336.0 / 200, DesktopCells.Fit(200, 46, 336, 160), 3);
        // A tiny widget stops at the limit.
        Assert.Equal(DesktopCells.MaxScale, DesktopCells.Fit(40, 20, 336, 160));
        // Too big for the card: shrunk.
        Assert.Equal(0.5, DesktopCells.Fit(672, 100, 336, 160), 3);
    }
}
