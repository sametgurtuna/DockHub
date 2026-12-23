using DockHub.Core.Design;
using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using DockHub.Platform;
using DockHub.UI.Design;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace DockHub.Tour;

/// <summary>
/// The first start's tour, for a new install and for people coming from 1.x: five short pages whose choices show on
/// the dock at once. Closing it at any page keeps everything as it is; it comes once, and again from the About page.
/// </summary>
internal sealed class TourWindow
{
    public const int PageCount = 5;

    private readonly AppHost _host;
    private readonly Window _window;
    private readonly Grid _root = new() { Padding = new Thickness(36, 28, 36, 24), RowSpacing = 16 };
    private int _page;

    private TourWindow(AppHost host)
    {
        _host = host;
        App.Current.EnsureControlResources();
        _window = new Window { Title = "DockHub" };
        _window.Content = _root;
        try
        {
            string icon = Path.Combine(AppContext.BaseDirectory, "Assets", "DockHub.ico");
            if (File.Exists(icon)) _window.AppWindow.SetIcon(icon);
            _window.SystemBackdrop = new MicaBackdrop();
        }
        catch (Exception e)
        {
            Log.Warn("tour window: " + e.Message);
        }
        if (_window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsResizable = false;
        }
        double scale = Win32.GetDpiForWindow(Win32Interop.GetWindowFromWindowId(_window.AppWindow.Id)) / 96.0;
        var area = host.Dock.Display.WorkArea;
        int width = Math.Min((int)(680 * scale), area.Width - 32), height = Math.Min((int)(560 * scale), area.Height - 32);
        _window.AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
        host.Dock.PaletteChanged += OnPaletteChanged;
        _window.Closed += (_, _) =>
        {
            host.Dock.PaletteChanged -= OnPaletteChanged;
            Current = null;
            if (!host.V2.TourDone) host.ChangeV2(v => v.TourDone = true);
        };
        Build();
    }

    public static TourWindow? Current { get; private set; }

    public Window Window => _window;

    public int Page => _page;

    public static TourWindow? Open(AppHost host)
    {
        // Without WinUI's control styles there is nothing to draw it with: the dock is fine without a tour.
        if (!App.Current.EnsureControlResources()) return null;
        Current ??= new TourWindow(host);
        Current._window.Activate();
        return Current;
    }

    public void Close() => _window.Close();

    public void Go(int page)
    {
        if (page >= PageCount)
        {
            Close();
            return;
        }
        _page = Math.Max(0, page);
        Build();
    }

    private void OnPaletteChanged() => _host.Ui.TryEnqueue(() =>
    {
        if (ReferenceEquals(Current, this)) Build();
    });

    private void Build()
    {
        var kit = new Kit(_host.Dock.Palette);
        bool dark = _host.Dock.IsDark;
        _root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        kit.TintControls(_root);
        try { _window.AppWindow.TitleBar.PreferredTheme = dark ? TitleBarTheme.Dark : TitleBarTheme.Light; }
        catch (Exception e) { Log.Warn("tour title bar: " + e.Message); }
        _root.Children.Clear();
        _root.RowDefinitions.Clear();
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var body = new StackPanel { Spacing = 10 };
        string glyph, title, text;
        var shared = _host.Shared;
        switch (_page)
        {
            case 0:
                (glyph, title) = (Glyphs.Dock, Strings.TourWelcome);
                text = _host.V2.Migration is null ? Strings.TourWelcomeNew : Strings.TourWelcomeFrom1x;
                break;
            case 1:
                (glyph, title, text) = (Glyphs.Items, Strings.TourDock, Strings.TourDockText);
                body.Children.Add(Line(kit, Strings.Edge, Choice(shared.Edge, [
                    (DockEdge.Bottom, Strings.Bottom), (DockEdge.Top, Strings.Top), (DockEdge.Left, Strings.Left), (DockEdge.Right, Strings.Right)], v => shared.Edge = v)));
                body.Children.Add(Line(kit, Strings.ReplaceTaskbar, Switch(shared.TaskbarMode == TaskbarMode.Replace, on => shared.TaskbarMode = on ? TaskbarMode.Replace : TaskbarMode.ShowBoth)));
                body.Children.Add(Line(kit, Strings.AutoHide, Switch(shared.AutoHide, on => shared.AutoHide = on)));
                break;
            case 2:
                (glyph, title, text) = (Glyphs.Look, Strings.TourLook, Strings.TourLookText);
                body.Children.Add(Line(kit, Strings.Theme, Choice(shared.Theme is ThemePreference.Auto ? ThemePreference.System : shared.Theme, [
                    (ThemePreference.System, Strings.FollowWindows), (ThemePreference.Dark, Strings.Dark), (ThemePreference.Light, Strings.Light)], v => shared.Theme = v)));
                body.Children.Add(Line(kit, Strings.Glass, Choice(_host.Glass, [
                    (GlassKind.Shaped, Strings.GlassShaped), (GlassKind.Acrylic, Strings.GlassAcrylic),
                    (GlassKind.Accent, Strings.GlassAccent), (GlassKind.Color, Strings.GlassColor)], _host.SetGlass)));
                body.Children.Add(Line(kit, Strings.MediaNotch, Switch(shared.MediaNotch, on => shared.MediaNotch = on)));
                break;
            case 3:
                (glyph, title, text) = (Glyphs.Start, Strings.TourStart, Strings.TourStartText);
                body.Children.Add(Line(kit, Strings.StartButtonOpens, Choice(_host.V2.StartMenu, [
                    (StartMenuChoice.DockHub, Strings.DockHubStart), (StartMenuChoice.Windows, Strings.WindowsStart)], v => _host.ChangeV2(s => s.StartMenu = v))));
                break;
            default:
                (glyph, title, text) = (Glyphs.Assistant, Strings.TourMore, Strings.TourMoreText);
                foreach (var (name, page) in new[] { (Strings.PageAssistant, "assistant"), (Strings.PagePhone, "phone"), (Strings.PageWorkspaces, "workspaces"), (Strings.PageDesigner, "designer") })
                    body.Children.Add(Line(kit, name, kit.Pill(Strings.TourOpen, () => DockHub.Settings.SettingsWindow.Open(_host, page))));
                break;
        }

        var head = new StackPanel { Spacing = 10 };
        var icon = kit.Icon(glyph, 34, _host.Dock.Palette.Accent);
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        head.Children.Add(icon);
        head.Children.Add(kit.Title(title));
        head.Children.Add(kit.Paragraph(text));
        _root.Children.Add(head);

        var scroll = new ScrollViewer { Content = body, HorizontalScrollMode = ScrollMode.Disabled };
        Grid.SetRow(scroll, 1);
        _root.Children.Add(scroll);

        var foot = new Grid { ColumnSpacing = 8 };
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foot.Children.Add(new TextBlock { Text = $"{_page + 1} / {PageCount}", Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center });
        if (_page > 0)
        {
            var back = kit.Pill(Strings.TourBack, () => Go(_page - 1));
            Grid.SetColumn(back, 1);
            foot.Children.Add(back);
        }
        var next = kit.Pill(_page == PageCount - 1 ? Strings.TourDone : Strings.TourNext, () => Go(_page + 1), accent: true);
        Grid.SetColumn(next, 2);
        foot.Children.Add(next);
        Grid.SetRow(foot, 2);
        _root.Children.Add(foot);
    }

    private static Border Line(Kit kit, string text, FrameworkElement control)
    {
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(control, text);
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return kit.Row(grid);
    }

    private static ToggleSwitch Switch(bool on, Action<bool> set)
    {
        var toggle = new ToggleSwitch { IsOn = on, OnContent = "", OffContent = "", MinWidth = 0 };
        toggle.Toggled += (_, _) => set(toggle.IsOn);
        return toggle;
    }

    private static ComboBox Choice<T>(T current, (T Value, string Label)[] options, Action<T> set)
    {
        var box = new ComboBox { MinWidth = 200 };
        foreach (var (_, label) in options) box.Items.Add(label);
        box.SelectedIndex = Array.FindIndex(options, o => EqualityComparer<T>.Default.Equals(o.Value, current));
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex >= 0) set(options[box.SelectedIndex].Value);
        };
        return box;
    }
}
