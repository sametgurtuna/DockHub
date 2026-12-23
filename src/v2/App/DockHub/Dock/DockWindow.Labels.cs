using DockHub.Core.Design;
using System.Diagnostics;
using System.Numerics;
using DockHub.Core.Apps;
using DockHub.Core.Motion;
using DockHub.Core.Settings;
using DockHub.UI.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DockHub.Dock;

/// <summary>
/// The name of the item under the pointer, beyond the grown icons, as 1.x showed it. The window takes room for it
/// only while the pointer is on the dock, and the room doesn't take clicks or the pointer: it is never part of the
/// hit area. Shown with see-through glass; with glass over the whole window there is no room outside the bar for it.
/// </summary>
internal sealed partial class DockWindow
{
    private const double LabelGap = 6;
    private const double LabelMaxWidth = 220;

    private readonly TextBlock _labelText = new()
    {
        FontSize = 12,
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap,
        MaxWidth = LabelMaxWidth - 20,
    };

    private readonly Border _label = new()
    {
        IsHitTestVisible = false,
        Opacity = 0,
        Padding = new Thickness(9, 3, 9, 4),
        CornerRadius = new CornerRadius(7),
        BorderThickness = new Thickness(1),
    };

    private static readonly Dictionary<string, string?> Descriptions = new(StringComparer.OrdinalIgnoreCase);

    private DockItemView? _labelFor;
    private Size _labelSize;

    /// <summary>The name shown now (measurement), or null.</summary>
    public string? LabelText => _labelFor is null ? null : _labelText.Text;

    /// <summary>Room beyond the grown icons for the label, while the pointer is on the dock.</summary>
    private double LabelRoom => SeeThrough ? (Vertical ? LabelMaxWidth + LabelGap + 8 : 30 + LabelGap) : 0;

    private void HookLabel()
    {
        _label.Child = _labelText;
        _root.Children.Add(_label);
        RestyleLabel();
    }

    private void RestyleLabel()
    {
        _label.Background = Brushes.Of(_palette.Surface);
        _label.BorderBrush = Brushes.Of(_palette.Rim);
        _labelText.Foreground = Brushes.Of(_palette.Text);
        _label.OpacityTransition = Motion == MotionLevel.Off ? null : new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) };
    }

    /// <summary>The pointer is over this item (or none): its name shows, or the label goes.</summary>
    private void UpdateLabel(DockItemView? item)
    {
        string? text = item is not null && SeeThrough && !_hidden ? NameOf(item) : null;
        if (string.IsNullOrWhiteSpace(text))
        {
            HideLabel();
            return;
        }
        if (!ReferenceEquals(item, _labelFor) || _labelText.Text != text)
        {
            _labelText.Text = text;
            _label.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            _labelSize = new Size(_label.DesiredSize.Width, _label.DesiredSize.Height);
        }
        _labelFor = item;
        PlaceLabel();
        _label.Opacity = 1;
    }

    private void HideLabel()
    {
        if (_labelFor is null) return;
        _labelFor = null;
        _label.Opacity = 0;
    }

    /// <summary>Beyond the item as it is drawn now (grown), centered on it and kept inside the window.</summary>
    private void PlaceLabel()
    {
        if (_labelFor is not { } item) return;
        if (!_items.Contains(item) || double.IsNaN(item.Pos.Value))
        {
            HideLabel();
            return;
        }
        var m = Metrics;
        var (w, h) = WindowDip;
        var (ax, ay) = DockGeometry.Anchor(Edge, w, h);
        double far = BarCross + (m.Thickness + item.Depth) / 2 + (item.Scale - 1) * item.Depth + LabelGap;
        double center = item.Pos.Value + item.Offset + item.Length / 2;
        double length = Vertical ? _labelSize.Height : _labelSize.Width;
        double depth = Vertical ? _labelSize.Width : _labelSize.Height;
        // Kept inside the window along the bar: a long name on the first or last icon doesn't run off it.
        double half = (Vertical ? h : w) / 2;
        double main = Math.Clamp(center - length / 2, -half + 4, Math.Max(-half + 4, half - 4 - length));
        var box = DockGeometry.Place(Edge, main, length, far, depth);
        _label.Translation = new Vector3((float)Math.Round(ax + box.X), (float)Math.Round(ay + box.Y), 0);
    }

    /// <summary>What an item is called: its name in config.json, a group's name, or the app's own name.</summary>
    private string? NameOf(DockItemView item) => item.Kind switch
    {
        ItemKind.Start => Strings.Start,
        ItemKind.ControlCenter => Strings.ControlCenter,
        ItemKind.Clock => DateTime.Now.ToString("D", System.Globalization.CultureInfo.CurrentCulture),
        ItemKind.Tray => TrayName(item),
        ItemKind.TrayMore => Strings.TrayMore,
        ItemKind.Group => item.Node?.GroupName ?? item.Node?.Name,
        ItemKind.App or ItemKind.Running when item.Window != 0 && WindowTitle(item) is { Length: > 0 } title => title,
        ItemKind.Running when item.App is { } app => NameOf(app),
        ItemKind.App when item.Node is { } node => !string.IsNullOrWhiteSpace(node.Name) ? node.Name : NameOfPath(node.Path, RunningOf(item)),
        _ => null,
    };

    /// <summary>A desktop app by its file's description ("Character Map" for charmap.exe), a Store app by its window.</summary>
    internal static string NameOf(RunningApp app) =>
        app.AppId is null && app.Exe is { } exe ? Description(exe) ?? app.Title : app.Title;

    private static string? NameOfPath(string? path, RunningApp? running)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (path.StartsWith(AppKey.AppsFolderPrefix, StringComparison.OrdinalIgnoreCase))
        {
            if (running is not null && running.Title.Length > 0) return running.Title;
            string id = path[AppKey.AppsFolderPrefix.Length..];
            int bang = id.LastIndexOf('!');
            return bang >= 0 && bang < id.Length - 1 ? id[(bang + 1)..] : id;
        }
        if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Description(path) is { } description) return description;
        string name = AppPaths.FileNameWithoutExtension(path.TrimEnd('\\', '/'));
        return name.Length > 0 ? name : path;
    }

    /// <summary>An exe's description from its version resource, read once per file (only when its name is shown).</summary>
    private static string? Description(string exe)
    {
        if (Descriptions.TryGetValue(exe, out var known)) return known;
        string? description = null;
        try
        {
            if (File.Exists(exe))
            {
                string? text = FileVersionInfo.GetVersionInfo(exe).FileDescription?.Trim();
                if (!string.IsNullOrEmpty(text)) description = text;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
        Descriptions[exe] = description;
        return description;
    }

    private readonly record struct Size(double Width, double Height);
}
