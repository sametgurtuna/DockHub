using DockHub.Core.Desktop;

namespace DockHub.Core.Tests;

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

    [Theory]
    [InlineData(150, 170, true, DesktopSize.Small)]
    [InlineData(330, 150, true, DesktopSize.Medium)]
    [InlineData(340, 330, true, DesktopSize.Large)]
    [InlineData(340, 330, false, DesktopSize.Medium)]
    [InlineData(20, 20, true, DesktopSize.Small)]
    public void CornerDragPicksTheNearestSize(double width, double height, bool large, DesktopSize expected) =>
        Assert.Equal(expected, DesktopCells.Nearest(width, height, large));
}

public class NearestFreeTests
{
    [Fact]
    public void KeepsTheDropWhenNothingIsInTheWay() =>
        Assert.Equal((400.0, 200.0), DesktopLayout.NearestFree(400, 200, 160, 160, 1600, 900, new List<(double, double, double, double)> { (0, 0, 80, 90) }));

    [Fact]
    public void MovesOffAnIcon()
    {
        var icons = new List<(double, double, double, double)> { (0, 0, 80, 90), (0, 90, 80, 90) };
        var (x, y) = DesktopLayout.NearestFree(16, 16, 160, 160, 1600, 900, icons);
        Assert.True(x >= 80 || y >= 180);
        Assert.True(x <= 96, $"moved too far: {x},{y}");
    }

    [Fact]
    public void FullAreaKeepsTheDrop() =>
        Assert.Equal((32.0, 32.0), DesktopLayout.NearestFree(32, 32, 160, 160, 200, 200, new List<(double, double, double, double)> { (0, 0, 200, 200) }));
}
