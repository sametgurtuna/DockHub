namespace CustomDock.Core;

/// <summary>What decides whether the pet may go for a walk along its dock.</summary>
public readonly record struct PetWalkState(
    bool IsPreview,
    bool IsDesktop,
    bool WalksOn,
    bool ReducedMotion,
    bool AlreadyWalking,
    bool PanelOpen,
    DockEdge Edge,
    bool DockShown,
    bool Fullscreen,
    bool TileVisible);

/// <summary>The pet's walking rules, kept free of WPF so they can be tested.</summary>
public static class PetMath
{
    /// <summary>
    /// Walks happen only on a horizontal dock that is on screen, never in the gallery or on the desktop, never with
    /// reduced motion and never while a full-screen app (a game, a video) is on the dock's display.
    /// </summary>
    public static bool CanWalk(PetWalkState s) =>
        !s.IsPreview && !s.IsDesktop && s.WalksOn && !s.ReducedMotion && !s.AlreadyWalking && !s.PanelOpen
        && s.Edge is DockEdge.Bottom or DockEdge.Top
        && s.DockShown && !s.Fullscreen && s.TileVisible;

    /// <summary>A walk under way ends at once when the dock hides, a full-screen app starts or motion is reduced.</summary>
    public static bool MustStop(bool dockShown, bool fullscreen, bool reducedMotion) => !dockShown || fullscreen || reducedMotion;

    /// <summary>
    /// The icon to sit on: the one whose center is nearest to <paramref name="x"/> and whose center lies between
    /// <paramref name="min"/> and <paramref name="max"/>, if it is no farther than <paramref name="reach"/>. Returns that
    /// center, or null.
    /// </summary>
    public static double? SitSpot(double x, IEnumerable<(double Left, double Right)> icons, double min, double max, double reach)
    {
        double? best = null;
        foreach (var (left, right) in icons)
        {
            if (right <= left) continue;
            double center = (left + right) / 2;
            if (center < min || center > max) continue;
            if (Math.Abs(center - x) > reach) continue;
            if (best is null || Math.Abs(center - x) < Math.Abs(best.Value - x)) best = center;
        }
        return best;
    }
}
