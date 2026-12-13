using CustomDock.Core;

namespace CustomDock.Tests;

public class PetMathTests
{
    private static readonly PetWalkState Ready = new(
        IsPreview: false, IsDesktop: false, WalksOn: true, ReducedMotion: false, AlreadyWalking: false, PanelOpen: false,
        Edge: DockEdge.Bottom, DockShown: true, Fullscreen: false, TileVisible: true);

    [Fact]
    public void Walks_on_a_shown_horizontal_dock()
    {
        Assert.True(PetMath.CanWalk(Ready));
        Assert.True(PetMath.CanWalk(Ready with { Edge = DockEdge.Top }));
    }

    [Theory]
    [InlineData(DockEdge.Left)]
    [InlineData(DockEdge.Right)]
    public void Never_walks_on_a_vertical_dock(DockEdge edge) => Assert.False(PetMath.CanWalk(Ready with { Edge = edge }));

    [Fact]
    public void Never_walks_while_a_full_screen_app_is_open() => Assert.False(PetMath.CanWalk(Ready with { Fullscreen = true }));

    [Fact]
    public void Never_walks_while_the_dock_is_hidden() => Assert.False(PetMath.CanWalk(Ready with { DockShown = false }));

    [Fact]
    public void Never_walks_on_the_desktop_or_in_the_gallery()
    {
        Assert.False(PetMath.CanWalk(Ready with { IsDesktop = true }));
        Assert.False(PetMath.CanWalk(Ready with { IsPreview = true }));
    }

    [Fact]
    public void Never_walks_with_reduced_motion_walks_off_or_twice()
    {
        Assert.False(PetMath.CanWalk(Ready with { ReducedMotion = true }));
        Assert.False(PetMath.CanWalk(Ready with { WalksOn = false }));
        Assert.False(PetMath.CanWalk(Ready with { AlreadyWalking = true }));
        Assert.False(PetMath.CanWalk(Ready with { PanelOpen = true }));
        Assert.False(PetMath.CanWalk(Ready with { TileVisible = false }));
    }

    [Fact]
    public void A_walk_stops_when_the_dock_hides_or_a_game_starts()
    {
        Assert.False(PetMath.MustStop(dockShown: true, fullscreen: false, reducedMotion: false));
        Assert.True(PetMath.MustStop(dockShown: false, fullscreen: false, reducedMotion: false));
        Assert.True(PetMath.MustStop(dockShown: true, fullscreen: true, reducedMotion: false));
        Assert.True(PetMath.MustStop(dockShown: true, fullscreen: false, reducedMotion: true));
    }

    [Fact]
    public void Sits_on_the_nearest_icon_within_reach()
    {
        var icons = new[] { (100.0, 148.0), (156.0, 204.0), (212.0, 260.0) };
        Assert.Equal(180, PetMath.SitSpot(190, icons, 0, 1000, 120));
        Assert.Equal(124, PetMath.SitSpot(90, icons, 0, 1000, 120));
        // Too far from every icon, or the icon is past the dock's ends.
        Assert.Null(PetMath.SitSpot(600, icons, 0, 1000, 120));
        Assert.Null(PetMath.SitSpot(124, icons, 130, 1000, 10));
        Assert.Null(PetMath.SitSpot(100, Array.Empty<(double, double)>(), 0, 1000, 120));
    }
}
