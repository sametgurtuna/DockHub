using System.Numerics;
using DockHub.Core.Design;
using DockHub.Core.Diagnostics;
using DockHub.Core.Motion;
using DockHub.Core.Settings;
using DockHub.Platform;
using DockHub.UI.Design;
using DockHub.UI.Glass;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace DockHub.Dock;

/// <summary>The bar's look: glass behind it, its tint and rim, the theme's colors, and the window's clickable region.</summary>
internal sealed partial class DockWindow
{
    private ShapedGlassBackdrop? _shaped;
    private AlwaysOnAcrylicBackdrop? _acrylic;
    private ShapeVisual? _tintVisual;
    private CompositionRoundedRectangleGeometry? _tintGeometry;
    private CompositionSpriteShape? _tintShape;
    private CompositionSpriteShape? _sheenShape;
    private Palette _palette = Palette.Dark;
    private bool _regionSet;

    public Palette Palette => _palette;
    public bool IsDark { get; private set; } = true;

    /// <summary>The glass this window has: the dock's, or the top bar's own.</summary>
    public GlassKind Glass => _surface.GlassOf(_host.Glass, _host.GlassForced);

    /// <summary>See-through window, glass only behind the bar (Shaped, Color); otherwise the glass covers the whole window.</summary>
    private bool SeeThrough => Glass is GlassKind.Shaped or GlassKind.Color;

    /// <summary>The bar's distance from the window's edge side: the margin, when the window reaches the screen edge.</summary>
    private double BarCross => (SeeThrough ? Metrics.Margin : 0) - HideShift;

    public string GlassStatus => Glass switch
    {
        GlassKind.Shaped => _shaped?.Status ?? "-",
        GlassKind.Acrylic => _acrylic?.Status ?? "-",
        _ => "ok",
    };

    // ---------------------------------------------------------------- Glass

    private void ApplyGlass()
    {
        if (Hwnd == 0) return;
        var glass = Glass;
        WindowStyles.SetAccent(Hwnd, 0, 0);
        _shaped = null;
        _acrylic = null;
        WindowStyles.SetCorners(Hwnd, rounded: !SeeThrough && _surface.Layout == DockLayout.Floating);
        if (glass == GlassKind.Acrylic) WindowStyles.ResetSeeThrough(Hwnd);
        else WindowStyles.MakeSeeThrough(Hwnd);
        switch (glass)
        {
            case GlassKind.Shaped:
                Window.SystemBackdrop = _shaped = new ShapedGlassBackdrop();
                break;
            case GlassKind.Acrylic:
                Window.SystemBackdrop = _acrylic = new AlwaysOnAcrylicBackdrop();
                break;
            case GlassKind.Accent:
                Window.SystemBackdrop = new ClearBackdrop();
                WindowStyles.SetAccent(Hwnd, 4, WindowStyles.ToAbgr(_palette.TintWith(Shared.TintOpacity, solid: false)));
                break;
            default:
                Window.SystemBackdrop = new ClearBackdrop();
                break;
        }
        ApplyTint();
        _grown = false;
        _factor.Target = 0;
        _factor.Snap();
        ClearRegion();
        Relayout(snap: true);
        WindowStyles.HideBorder(Hwnd);
        Log.Info($"glass: {glass} ({GlassStatus})");
        UpdateRefraction();
    }

    // ---------------------------------------------------------------- Theme

    private void ApplyTheme()
    {
        bool dark = Shared.Theme switch
        {
            ThemePreference.Light => false,
            ThemePreference.Dark => true,
            _ => !WindowsUsesLightTheme(),
        };
        uint accent = Accents.Parse(Shared.ThemeAccent) is { } chosen ? Accents.ForTheme(chosen, dark) : WindowsAccent(dark) ?? Palette.For(dark).Accent;
        var palette = Palette.For(dark).WithAccent(accent).WithTint(Accents.Parse(Shared.ThemeTint));
        if (palette == _palette && dark == IsDark && _tintShape is not null && _items.Count > 0) return;
        _palette = palette;
        IsDark = dark;
        _root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        ApplyTint();
        foreach (var item in _items)
        {
            if (item.TitleText is not null || item.Kind is ItemKind.Start or ItemKind.Separator or ItemKind.Group or ItemKind.Clock or ItemKind.ControlCenter or ItemKind.TrayMore) SizeItem(item);
            item.Widget?.Restyle(_palette);
            StyleCard(item);
            item.Web?.Restyle();
        }
        UpdateIndicators();
        RestyleLabel();
        if (Glass == GlassKind.Accent && Hwnd != 0)
            WindowStyles.SetAccent(Hwnd, 4, WindowStyles.ToAbgr(_palette.TintWith(Shared.TintOpacity, solid: false)));
        PaletteChanged?.Invoke();
    }

    /// <summary>The theme changed (light or dark): what takes its colors from the dock recolors.</summary>
    public event Action? PaletteChanged;

    /// <summary>Windows' accent color, in the shade it uses on a dark or a light background; null when Windows doesn't say.</summary>
    private static uint? WindowsAccent(bool dark)
    {
        try
        {
            var c = new Windows.UI.ViewManagement.UISettings().GetColorValue(dark ? Windows.UI.ViewManagement.UIColorType.AccentLight1 : Windows.UI.ViewManagement.UIColorType.AccentDark1);
            return 0xFF000000u | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        }
        catch (Exception e)
        {
            Log.Warn($"windows accent: {e.Message}");
            return null;
        }
    }

    /// <summary>The theme Windows gives the taskbar and Start (System), which the dock replaces.</summary>
    private static bool WindowsUsesLightTheme()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int value && value != 0;
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // ---------------------------------------------------------------- The bar

    private Compositor Compositor => ElementCompositionPreview.GetElementVisual(_tintHost).Compositor;

    /// <summary>The bar's tint and rim: a composition shape under the items, in the window's coordinates.</summary>
    private void CreateTint()
    {
        var c = Compositor;
        _tintGeometry = c.CreateRoundedRectangleGeometry();
        _tintShape = c.CreateSpriteShape(_tintGeometry);
        _tintVisual = c.CreateShapeVisual();
        _sheenShape = c.CreateSpriteShape(_tintGeometry);
        _tintVisual.Shapes.Add(_tintShape);
        _tintVisual.Shapes.Add(_sheenShape);
        ElementCompositionPreview.SetElementChildVisual(_tintHost, _tintVisual);
    }

    private void ApplyTint()
    {
        if (_tintShape is null) return;
        var c = Compositor;
        uint fill = Glass switch
        {
            GlassKind.Color => _palette.TintWith(Shared.TintOpacity, solid: true),
            // The 1.x blur carries its own tint.
            GlassKind.Accent => 0x00000000,
            _ => _palette.TintWith(Shared.TintOpacity, solid: false),
        };
        _tintShape.FillBrush = c.CreateColorBrush(Brushes.ToColor(fill));
        if (_sheenShape is null) return;
        // The light on the glass, as in 1.x: a sheen on its upper half and a rim that is brightest at the top. The
        // liquid glass has more of both, and a little shade below.
        var light = GlassLight.For(IsDark, liquid: Glass == GlassKind.Shaped);
        _sheenShape.FillBrush = Fade(c, light.Sheen, Vector2.UnitY);
        _sheenShape.StrokeThickness = SeeThrough ? 1 : 0;
        _sheenShape.StrokeBrush = SeeThrough ? Fade(c, light.Rim, new Vector2(light.Slant, 1)) : null;
    }

    private static CompositionLinearGradientBrush Fade(Compositor c, IEnumerable<LightStop> stops, Vector2 end)
    {
        var brush = c.CreateLinearGradientBrush();
        brush.StartPoint = Vector2.Zero;
        brush.EndPoint = end;
        foreach (var stop in stops) brush.ColorStops.Add(c.CreateColorGradientStop(stop.Offset, Brushes.ToColor(stop.Color)));
        return brush;
    }

    /// <summary>The bar where it is now (with the magnification's extra length), in the window's DIP.</summary>
    private Box BarBox(bool withHeadroom)
    {
        var m = Metrics;
        var (w, h) = WindowDip;
        var (ax, ay) = DockGeometry.Anchor(Edge, w, h);
        double length;
        if (!SeeThrough) length = Vertical ? h : w;
        else if (FullWidth) length = Math.Max(_barLength.Value, ContentLength + _extra);
        else length = (double.IsNaN(_barLength.Value) ? ContentLength : _barLength.Value) + _extra;
        double depth = m.Thickness + (withHeadroom && _grown ? GrowRoom : 0);
        return DockGeometry.Place(Edge, -length / 2, length, BarCross, depth).Offset(ax, ay);
    }

    /// <summary>Moves the tint, the hit area and the shaped glass to the bar's current place and length.</summary>
    private void PlaceBar()
    {
        var bar = BarBox(withHeadroom: false);
        double corner = SeeThrough ? Metrics.Corner : 0;
        var (w, h) = WindowDip;
        if (_tintGeometry is not null && _tintVisual is not null)
        {
            _tintVisual.Size = new Vector2((float)w, (float)h);
            _tintGeometry.Offset = new Vector2((float)bar.X + 0.5f, (float)bar.Y + 0.5f);
            _tintGeometry.Size = new Vector2((float)Math.Max(0, bar.Width - 1), (float)Math.Max(0, bar.Height - 1));
            _tintGeometry.CornerRadius = new Vector2((float)corner, (float)corner);
        }

        if (_hidden) PlaceTrigger();
        var hit = BarBox(withHeadroom: true);
        Canvas.SetLeft(_hitArea, hit.X);
        Canvas.SetTop(_hitArea, hit.Y);
        _hitArea.Width = Math.Max(0, hit.Width);
        _hitArea.Height = Math.Max(0, hit.Height);

        if (_shaped is not null && WindowRect.Width > 0)
        {
            var px = bar.Scaled(DpiScale);
            _shaped.SetShape((float)px.X, (float)px.Y, (float)px.Width, (float)px.Height, (float)(corner * DpiScale), WindowRect.Width, WindowRect.Height);
        }
    }

    // ---------------------------------------------------------------- Clicks through the empty parts

    /// <summary>Set DOCKHUB_FULL_WINDOW=1 to keep the whole window clickable (if a driver draws the region wrong).</summary>
    private static readonly bool RegionOff = Environment.GetEnvironmentVariable("DOCKHUB_FULL_WINDOW") == "1";

    /// <summary>
    /// At rest, only the bar takes clicks: the see-through room beside it (kept for magnified icons) lets them through
    /// to the windows below. While something moves or the pointer is on the dock, the whole window is the dock.
    /// </summary>
    private void UpdateRegion(bool still)
    {
        if (Hwnd == 0) return;
        if (_hidden && SeeThrough && still && !RegionOff)
        {
            // Hidden: only the strip at the screen edge takes the pointer.
            var strip = TriggerBox().Scaled(DpiScale);
            nint stripRegion = Win32.CreateRectRgn((int)Math.Floor(strip.X), (int)Math.Floor(strip.Y), (int)Math.Ceiling(strip.Right), (int)Math.Ceiling(strip.Bottom));
            if (Win32.SetWindowRgn(Hwnd, stripRegion, true) != 0) _regionSet = true;
            else Win32.DeleteObject(stripRegion);
            return;
        }
        if (!SeeThrough || RegionOff || !still || _grown)
        {
            ClearRegion();
            return;
        }
        var px = BarBox(withHeadroom: false).Scaled(DpiScale);
        int round = (int)Math.Round(2 * Metrics.Corner * DpiScale);
        nint region = round > 0
            ? Win32.CreateRoundRectRgn((int)Math.Floor(px.X), (int)Math.Floor(px.Y), (int)Math.Ceiling(px.Right) + 1, (int)Math.Ceiling(px.Bottom) + 1, round, round)
            : Win32.CreateRectRgn((int)Math.Floor(px.X), (int)Math.Floor(px.Y), (int)Math.Ceiling(px.Right), (int)Math.Ceiling(px.Bottom));
        if (Win32.SetWindowRgn(Hwnd, region, true) != 0) _regionSet = true;
        else Win32.DeleteObject(region);
    }

    private void ClearRegion()
    {
        if (!_regionSet || Hwnd == 0) return;
        Win32.SetWindowRgn(Hwnd, 0, true);
        _regionSet = false;
    }
}
