using DockHub.Core.Design;
using DockHub.Core.Diagnostics;
using DockHub.Core.Media;
using DockHub.Assistant;
using DockHub.Core.Assistant;
using DockHub.Core.Settings;
using DockHub.Core.Windowing;
using DockHub.Platform;
using DockHub.UI.Design;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace DockHub.Settings;

/// <summary>
/// DockHub's settings: the dock, its look, how it behaves, and about. Every setting here is the one in config.json that
/// 1.x shares (or config.v2.json for 2.0's own), so a change shows on the dock at once, as from the dock's menu.
/// Code-only WinUI, built when it opens and dropped when it closes: it costs nothing while it is shut.
/// </summary>
internal sealed partial class SettingsWindow
{
    private readonly AppHost _host;
    private readonly Window _window;
    private readonly NavigationView _nav;
    private readonly ScrollViewer _scroll = new() { HorizontalScrollMode = ScrollMode.Disabled };
    private string _page = "dock";
    private bool _writing;
    private bool _rebuildQueued;
    private Kit _kit = new(Palette.Dark);

    private SettingsWindow(AppHost host)
    {
        _host = host;
        App.Current.EnsureControlResources();
        _window = new Window { Title = "DockHub " + Strings.Settings };
        try
        {
            string icon = Path.Combine(AppContext.BaseDirectory, "Assets", "DockHub.ico");
            if (File.Exists(icon)) _window.AppWindow.SetIcon(icon);
        }
        catch (Exception e)
        {
            Log.Warn($"settings icon: {e.Message}");
        }
        try
        {
            _window.SystemBackdrop = new MicaBackdrop();
        }
        catch (Exception e)
        {
            Log.Warn("settings backdrop: " + e.Message);
        }

        _nav = new NavigationView
        {
            PaneDisplayMode = NavigationViewPaneDisplayMode.Left,
            IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
            IsSettingsVisible = false,
            IsPaneToggleButtonVisible = false,
            // Room for the longest title: German's "Fokus und Bildschirmzeit", Spanish's screen time.
            OpenPaneLength = 300,
            Content = _scroll,
        };
        foreach (var (tag, text, glyph) in new[]
        {
            ("dock", Strings.PageDock, Glyphs.Dock),
            ("items", Strings.PageItems, Glyphs.Items),
            ("look", Strings.PageLook, Glyphs.Look),
            ("behavior", Strings.PageBehavior, Glyphs.Settings),
            ("keyboard", Strings.PageKeyboard, Glyphs.Keyboard),
            ("assistant", Strings.PageAssistant, Glyphs.Assistant),
            ("workspaces", Strings.PageWorkspaces, Glyphs.Dock),
            ("windows", Strings.L("Windows and scenes"), Glyphs.Windows),
            ("automations", Strings.L("Automations"), Glyphs.Automation),
            ("focus", Strings.L("Focus and screen time"), Glyphs.Focus),
            ("plugins", Strings.L("Plugins"), Glyphs.Command),
            ("webwidgets", Strings.L("Web widgets"), Glyphs.Web),
            ("phone", Strings.PagePhone, Glyphs.Phone),
            ("designer", Strings.PageDesigner, Glyphs.Look),
            ("about", Strings.PageAbout, Glyphs.Info),
        })
            _nav.MenuItems.Add(new NavigationViewItem { Content = text, Tag = tag, Icon = new FontIcon { Glyph = glyph } });
        _nav.SelectionChanged += (_, e) =>
        {
            if (e.SelectedItem is NavigationViewItem { Tag: string tag })
            {
                _page = tag;
                Build();
            }
        };
        ApplyTheme();
        _window.Content = _nav;

        double scale = Win32.GetDpiForWindow(Win32Interop.GetWindowFromWindowId(_window.AppWindow.Id)) / 96.0;
        // Centered in the work area of the dock's display, and never larger than it.
        var area = _host.Dock.WorkArea;
        int width = Math.Min((int)(1120 * scale), area.Width - 32), height = Math.Min((int)(760 * scale), area.Height - 32);
        _window.AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
        _host.Shared.Changed += OnSettingChanged;
        _host.Dock.PaletteChanged += OnPaletteChanged;
        _host.Phone.Changed += OnPhoneChanged;
        _host.Updates.Changed += OnUpdateChanged;
        _host.Tray.Changed += OnTrayChanged;
        _window.Closed += (_, _) =>
        {
            CloseRoutines();
            CloseLook();
            ClosePlugins();
            CloseWebWidgets();
            _host.Phone.Changed -= OnPhoneChanged;
            _host.Updates.Changed -= OnUpdateChanged;
            _host.Tray.Changed -= OnTrayChanged;
            _host.Shared.Changed -= OnSettingChanged;
            _host.Dock.PaletteChanged -= OnPaletteChanged;
            if (ReferenceEquals(Current, this)) Current = null;
        };
        _nav.SelectedItem = _nav.MenuItems[0];
    }

    /// <summary>The window open now, if any.</summary>
    public static SettingsWindow? Current { get; private set; }

    public Window Window => _window;

    /// <summary>Opens the settings (or brings them forward), on a page if given.</summary>
    /// <summary>
    /// Opens the window, or brings it forward. Null when WinUI's control styles didn't load: its controls would
    /// fail while drawing, so the settings folder opens instead and the dock stays up.
    /// </summary>
    public static SettingsWindow? Open(AppHost host, string? page = null)
    {
        if (!App.Current.EnsureControlResources())
        {
            ShellLaunch.Start(host.Store.Paths.Root);
            return null;
        }
        Current ??= new SettingsWindow(host);
        if (page is not null) Current.Show(page);
        Current._window.Activate();
        return Current;
    }

    public void Show(string page)
    {
        foreach (var item in _nav.MenuItems.OfType<NavigationViewItem>())
            if (item.Tag as string == page) _nav.SelectedItem = item;
    }

    public void Close() => _window.Close();

    /// <summary>A change made elsewhere (the dock's menu, 1.x) shows here too; this window's own don't rebuild it.</summary>
    private void OnSettingChanged(string name)
    {
        // A new language rebuilds even when chosen here: every word changes. The notch's and the bar's switches show or hide their rows.
        // The items page lists them: a change from the dock (a pin, a drag) shows there.
        if ((_writing && name is not ("language" or "mediaNotch" or "topBar.enabled" or "assistantEnabled" or "assistantProvider" or "taskbarMode" or "showTray")) || _rebuildQueued || (_draft is not null && _page == "automations") || name == "trayIcons" || (name == "items" && _page != "items")) return;
        _rebuildQueued = true;
        _host.Ui.TryEnqueue(() =>
        {
            _rebuildQueued = false;
            ApplyTheme();
            Build();
        });
    }

    /// <summary>The theme or the accent changed (here, from 1.x or from Windows): the page is drawn again in it.</summary>
    private void OnPaletteChanged()
    {
        if (_rebuildQueued) return;
        _rebuildQueued = true;
        _host.Ui.TryEnqueue(() =>
        {
            _rebuildQueued = false;
            ApplyTheme();
            Build();
        });
    }

    /// <summary>The dock's theme, title bar included.</summary>
    private void ApplyTheme()
    {
        bool dark = _host.Dock.IsDark;
        _nav.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        // DockHub's accent for the switches, sliders and boxes: set before a page is built, which reads it.
        _kit = new Kit(_host.Dock.Palette);
        _kit.TintControls(_nav);
        try
        {
            _window.AppWindow.TitleBar.PreferredTheme = dark ? Microsoft.UI.Windowing.TitleBarTheme.Dark : Microsoft.UI.Windowing.TitleBarTheme.Light;
        }
        catch (Exception e)
        {
            Log.Warn($"settings title bar theme: {e.Message}");
        }
    }

    private void Write(Action change)
    {
        _writing = true;
        try
        {
            change();
        }
        finally
        {
            _writing = false;
        }
    }

    // ---------------------------------------------------------------- Pages

    private SharedConfig Shared => _host.Shared;

    private void Build()
    {
        foreach (var item in _nav.MenuItems.OfType<NavigationViewItem>())
            item.Content = item.Tag switch
            {
                "look" => Strings.PageLook,
                "items" => Strings.PageItems,
                "behavior" => Strings.PageBehavior,
                "keyboard" => Strings.PageKeyboard,
                "assistant" => Strings.PageAssistant,
                "designer" => Strings.PageDesigner,
                "workspaces" => Strings.PageWorkspaces,
                "windows" => Strings.L("Windows and scenes"),
                "automations" => Strings.L("Automations"),
                "focus" => Strings.L("Focus and screen time"),
                "plugins" => Strings.L("Plugins"),
                "webwidgets" => Strings.L("Web widgets"),
                "phone" => Strings.PagePhone,
                "about" => Strings.PageAbout,
                _ => Strings.PageDock,
            };
        _window.Title = "DockHub " + Strings.Settings;
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(32, 24, 32, 32), MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Stretch };
        switch (_page)
        {
            case "look":
                Look(panel);
                break;
            case "items":
                Items(panel);
                break;
            case "behavior":
                Behavior(panel);
                break;
            case "keyboard":
                Keyboard(panel);
                break;
            case "assistant":
                AssistantPage(panel);
                break;
            case "workspaces":
                WorkspacesPage(panel);
                break;
            case "plugins":
                PluginsPage(panel);
                break;
            case "webwidgets":
                WebWidgetsPage(panel);
                break;
            case "windows":
                WindowsPage(panel);
                break;
            case "automations":
                AutomationsPage(panel);
                break;
            case "focus":
                FocusPage(panel);
                break;
            case "phone":
                PhonePage(panel);
                break;
            case "designer":
                Designer(panel);
                break;
            case "about":
                About(panel);
                break;
            default:
                Dock(panel);
                break;
        }
        double offset = _scroll.VerticalOffset;
        _scroll.Content = panel;
        _scroll.ChangeView(null, offset, null, disableAnimation: true);
    }

    private void Dock(StackPanel p)
    {
        p.Children.Add(Header(Strings.PageDock));
        p.Children.Add(Row(Strings.Edge, Strings.EdgeHint, Choice(Shared.Edge, [
            (DockEdge.Bottom, Strings.Bottom), (DockEdge.Top, Strings.Top), (DockEdge.Left, Strings.Left), (DockEdge.Right, Strings.Right)], v => Shared.Edge = v)));
        var displays = Displays.All();
        if (displays.Count > 1)
        {
            var options = displays.Select((d, i) => (d.Primary ? "" : d.Device, Strings.DisplayNumber(i + 1, d.Primary))).ToArray();
            string current = _host.Dock.DisplayDevice ?? "";
            p.Children.Add(Row(Strings.Display, Strings.DisplayHint, Choice(current, options, v => Shared.MonitorDevice = v.Length == 0 ? null : v)));
        }
        // 1.x's docks on every display: the same items, each display's own widgets and running apps.
        p.Children.Add(Row(Strings.ShowOnAllDisplays, Strings.ShowOnAllDisplaysHint, Toggle(Shared.ShowOnAllDisplays, on => Shared.ShowOnAllDisplays = on)));
        if (Shared.ShowOnAllDisplays)
            p.Children.Add(Row(Strings.RunningOnOwnDisplay, Strings.RunningOnOwnDisplayHint,
                Toggle(Shared.RunningAppsOnOwnDisplay, on => Shared.RunningAppsOnOwnDisplay = on)));
        p.Children.Add(Row(Strings.Size, Strings.SizeHint, Choice(Shared.Size, [
            (DockSize.Small, Strings.Small), (DockSize.Medium, Strings.Medium), (DockSize.Large, Strings.Large)], v => Shared.Size = v)));
        p.Children.Add(Row(Strings.Layout, Strings.LayoutHint, Choice(Shared.Layout, [
            (DockLayout.Floating, Strings.Floating), (DockLayout.Attached, Strings.Attached)], v => Shared.Layout = v)));
        p.Children.Add(Row(Strings.FullWidth, Strings.FullWidthHint, Toggle(Shared.WidthMode == DockWidthMode.Full,
            on => Shared.WidthMode = on ? DockWidthMode.Full : DockWidthMode.Fit)));
        if (Shared.WidthMode == DockWidthMode.Full)
            p.Children.Add(Row(Strings.Alignment, null, Choice(Shared.Alignment, [
                (DockAlignment.Start, Strings.AlignStart), (DockAlignment.Center, Strings.AlignCenter)], v => Shared.Alignment = v)));
        if (Shared.Layout == DockLayout.Floating)
            p.Children.Add(Row(Strings.EdgeMargin, null, Slider(Shared.EdgeMargin, 0, 32, 1, v => $"{v:0} px", v => Shared.EdgeMargin = v)));
        p.Children.Add(Row(Strings.Magnification, Strings.MagnificationHint, Slider(Shared.Magnification, 0, 40, 1, v => $"{v:0}%", v => Shared.Magnification = v)));
        p.Children.Add(Row(Strings.AutoHide, Strings.AutoHideHint, Toggle(Shared.AutoHide, on => Shared.AutoHide = on)));
        p.Children.Add(Row(Strings.HideOnFullscreen, null, Toggle(Shared.HideOnFullscreen, on => Shared.HideOnFullscreen = on)));
    }

    /// <summary>
    /// What the dock holds, in order, as config.json has it (1.x's Settings › Dock items): each item moves up or down
    /// or goes; widgets choose their look and their place (the dock, the top bar, another display's dock). Apps,
    /// widgets and separators are added here.
    /// </summary>
    private void Items(StackPanel p)
    {
        p.Children.Add(Header(Strings.PageItems));
        var add = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        add.Children.Add(Button(Strings.AddApp, () => _ = AddAppAsync()));
        var widgets = new MenuFlyout();
        foreach (string type in _host.WidgetTypes.Order())
        {
            var item = new MenuFlyoutItem { Text = _host.WidgetName(type) };
            item.Click += (_, _) => Change(() => Shared.AddItem(DockItemNode.NewWidget(type, _host.WidgetVariantsOf(type).FirstOrDefault())));
            widgets.Items.Add(item);
        }
        if (widgets.Items.Count > 0) add.Children.Add(new DropDownButton { Content = Strings.AddWidget, Flyout = widgets });
        add.Children.Add(Button(Strings.AddSeparator, () => Change(() => Shared.AddItem(DockItemNode.Separator()))));
        p.Children.Add(add);

        var items = Shared.Items;
        if (items.Count == 0) p.Children.Add(new TextBlock { Text = Strings.NoItems, Opacity = 0.7, Margin = new Thickness(2, 8, 0, 0) });
        for (int i = 0; i < items.Count; i++)
        {
            var node = items[i];
            string? before = i > 0 ? items[i - 1].Id : null, after = i < items.Count - 1 ? items[i + 1].Id : null;
            var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            if (node.Kind == DockItemKind.Widget && node.Widget is { } type)
            {
                var variants = _host.WidgetVariantsOf(type);
                if (variants.Count > 1)
                    tools.Children.Add(Choice(node.Variant ?? variants[0], variants.Select(v => (v, _host.WidgetVariantName(type, v))).ToArray(), v => Change(() =>
                    {
                        node.Variant = v;
                        Shared.NotifyItemsChanged();
                    })));
                if (Places() is { Length: > 1 } places)
                    tools.Children.Add(Choice(PlaceOf(node), places, v => Change(() =>
                    {
                        if (v == "desktop")
                        {
                            DockHub.Core.Desktop.DesktopStacks.ToDesktop(node, null);
                            Shared.NotifyItemsChanged();
                            return;
                        }
                        DockHub.Core.Desktop.DesktopStacks.Leave(Shared.Items, node);
                        node.Surface = v == "bar" ? WidgetPlacement.BarSurface : null;
                        node.Display = v.StartsWith('\\') ? v : null;
                        Shared.NotifyItemsChanged();
                    })));
            }
            tools.Children.Add(IconButton(Glyphs.Up, Strings.MoveUp, before is not null, () => Change(() => Shared.MoveItem(node.Id, before))));
            tools.Children.Add(IconButton(Glyphs.Down, Strings.MoveDown, after is not null, () => Change(() => Shared.MoveItem(node.Id, null, after))));
            tools.Children.Add(IconButton(Glyphs.Remove, Strings.Remove, true, () => Change(() => Shared.RemoveItem(node.Id))));
            p.Children.Add(Row(ItemName(node), ItemDetail(node), tools));
        }
    }

    /// <summary>A change made on the items page, which then lists the items again.</summary>
    private void Change(Action change)
    {
        Write(change);
        Build();
    }

    private string ItemName(DockItemNode node) => node.Kind switch
    {
        DockItemKind.App => node.Name is { Length: > 0 } name ? name : System.IO.Path.GetFileNameWithoutExtension(node.Path ?? "") is { Length: > 0 } file ? file : Strings.App,
        DockItemKind.Widget => _host.WidgetName(node.Widget ?? "?"),
        DockItemKind.Group => node.GroupName is { Length: > 0 } group ? group : Strings.Group,
        DockItemKind.Separator => Strings.Separator,
        _ => node.Kind.ToString(),
    };

    private string? ItemDetail(DockItemNode node) => node.Kind switch
    {
        DockItemKind.App => node.Path,
        DockItemKind.Group => Strings.GroupOf(node.Children.Count),
        DockItemKind.Widget when node.Widget is { } type && !_host.WidgetTypes.Contains(type) => Strings.WidgetNotIn2,
        DockItemKind.Widget when string.Equals(node.Surface, WidgetPlacement.DesktopSurface, StringComparison.OrdinalIgnoreCase) => Strings.OnTheDesktop,
        _ => null,
    };

    /// <summary>Where a widget can go: the dock, the top bar while it is on, the other displays' docks.</summary>
    private (string Value, string Label)[] Places()
    {
        var places = new List<(string, string)> { ("", Strings.MainDock) };
        if (_host.Bar is not null) places.Add(("bar", Strings.TopBar));
        places.Add(("desktop", Strings.Desktop));
        var all = Displays.All();
        foreach (var dock in _host.SecondaryDocks)
        {
            int number = all.ToList().FindIndex(d => string.Equals(d.Device, dock.SecondaryDevice, StringComparison.OrdinalIgnoreCase)) + 1;
            places.Add((dock.SecondaryDevice!, Strings.DisplayNumber(number, false)));
        }
        return places.ToArray();
    }

    private string PlaceOf(DockItemNode node)
    {
        if (DockHub.Core.Desktop.DesktopStacks.IsOnDesktop(node)) return "desktop";
        if (WidgetPlacement.OnBar(node) && _host.Bar is not null) return "bar";
        return node.Display is { } display && _host.SecondaryDisplays.Contains(display) ? display : "";
    }

    private async Task AddAppAsync()
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, Win32Interop.GetWindowFromWindowId(_window.AppWindow.Id));
            picker.FileTypeFilter.Add(".exe");
            picker.FileTypeFilter.Add(".lnk");
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder;
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            Change(() => Shared.AddItem(DockItemNode.App(file.Path, System.IO.Path.GetFileNameWithoutExtension(file.Path))));
        }
        catch (Exception e)
        {
            Log.Warn("add app: " + e.Message);
        }
    }

    private static Button IconButton(string glyph, string tip, bool enabled, Action click)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 13 }, IsEnabled = enabled, Padding = new Thickness(8, 6, 8, 6) };
        ToolTipService.SetToolTip(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    private void Look(StackPanel p)
    {
        p.Children.Add(Header(Strings.PageLook));
        p.Children.Add(Row(Strings.Glass, Strings.GlassHint, Choice(_host.Glass, [
            (GlassKind.Shaped, Strings.GlassShaped), (GlassKind.Acrylic, Strings.GlassAcrylic),
            (GlassKind.Accent, Strings.GlassAccent), (GlassKind.Color, Strings.GlassColor)], _host.SetGlass)));
        if (_host.Glass == GlassKind.Shaped)
            p.Children.Add(Row(Strings.L("Real refraction"), Strings.L("The dock bends what is behind it at its edges, like the edge of a lens, with the colors coming apart a little. It copies the screen under the dock about 30 times a second, so it uses more of the graphics card and pauses on battery. While it is on, the dock doesn't appear in screenshots."),
                Toggle(Shared.LiquidRefraction, on => Shared.LiquidRefraction = on)));
        p.Children.Add(Row(Strings.Theme, null, Choice(Shared.Theme is ThemePreference.Auto ? ThemePreference.System : Shared.Theme, [
            (ThemePreference.Dark, Strings.Dark), (ThemePreference.Light, Strings.Light), (ThemePreference.System, Strings.FollowWindows)], v => Shared.Theme = v)));
        p.Children.Add(Row(Strings.AccentColor, Strings.AccentHint, AccentPicker()));
        p.Children.Add(Row(Strings.TintOpacity, null, Slider(Shared.TintOpacity * 100, 0, 100, 5, v => $"{v:0}%", v => Shared.TintOpacity = v / 100)));
        p.Children.Add(Row(Strings.L("Widget style"), Strings.L("Cards puts every widget on a card of its own. Seamless sets them right on the dock, with a thin line between two widgets."), Choice(Shared.SeamlessWidgets, [
            (false, Strings.L("Cards")), (true, Strings.L("Seamless"))], v => Shared.SeamlessWidgets = v)));
        p.Children.Add(Row(Strings.L("Even widget widths"), Strings.L("Widget cards use a few standard widths and round up to a common grid, so the dock keeps an even rhythm."), Toggle(Shared.AlignWidgetWidths, on => Shared.AlignWidgetWidths = on)));
        p.Children.Add(Row(Strings.L("Card hover"), Strings.L("Widget card gently lights up when hovered."), Toggle(Shared.HoverEffect, on => Shared.HoverEffect = on)));
        p.Children.Add(Row(Strings.RunningMark, null, Choice(Shared.RunningIndicator, [
            (RunningIndicatorStyle.Line, Strings.MarkLine), (RunningIndicatorStyle.Dots, Strings.MarkDots), (RunningIndicatorStyle.Off, Strings.MarkOff)], v => Shared.RunningIndicator = v)));
        p.Children.Add(Row(Strings.Motion, null, Choice(Shared.Motion, [
            (MotionPreference.System, Strings.MotionSystem), (MotionPreference.Full, Strings.MotionFull),
            (MotionPreference.Reduced, Strings.MotionReduced), (MotionPreference.Off, Strings.MotionOff)], v => Shared.Motion = v)));

        IconsAndSounds(p);
        ThemesSection(p);

        p.Children.Add(_kit.Heading(Strings.DesktopWidgets));
        p.Children.Add(Row(Strings.DesktopLook, Strings.DesktopHint, Choice(Shared.DesktopWidgetLook, [
            (DesktopWidgetLook.Glass, Strings.DesktopLookGlass), (DesktopWidgetLook.Solid, Strings.DesktopLookSolid), (DesktopWidgetLook.Clear, Strings.DesktopLookClear)], v => Shared.DesktopWidgetLook = v)));
        p.Children.Add(Row(Strings.DesktopCorner, null, Slider(Shared.DesktopWidgetCorner, 0, 32, 1, v => $"{v:0} px", v => Shared.DesktopWidgetCorner = v)));

        // 1.x's top bar, with its settings while it is on.
        var bar = Shared.TopBar;
        p.Children.Add(_kit.Heading(Strings.TopBar));
        p.Children.Add(Row(Strings.TopBar, Strings.TopBarHint, Toggle(bar.Enabled, on => bar.Enabled = on)));
        if (bar.Enabled)
        {
            p.Children.Add(Row(Strings.Edge, null, Choice(bar.Edge is DockEdge.Bottom ? DockEdge.Bottom : DockEdge.Top, [
                (DockEdge.Top, Strings.Top), (DockEdge.Bottom, Strings.Bottom)], v => bar.Edge = v)));
            p.Children.Add(Row(Strings.Size, null, Choice(bar.Size, [
                (DockSize.Small, Strings.Small), (DockSize.Medium, Strings.Medium), (DockSize.Large, Strings.Large)], v => bar.Size = v)));
            // 1.x's own glass for the bar, in its words (1.x and the Mac read them): its blur is the shaped glass here.
            p.Children.Add(Row(Strings.Glass, null, Choice(bar.Backdrop is BackdropKind.Transparent ? BackdropKind.Solid : bar.Backdrop, [
                ((BackdropKind?)null, Strings.GlassSameAsDock), (BackdropKind.Blur, Strings.GlassShaped),
                (BackdropKind.Acrylic, Strings.GlassAcrylic), (BackdropKind.Solid, Strings.GlassColor)], v => bar.Backdrop = v)));
            p.Children.Add(Row(Strings.ShowClock, null, Toggle(bar.ShowClock, on => bar.ShowClock = on)));
            p.Children.Add(Row(Strings.ShowControlCenterButton, null, Toggle(!Shared.HideControlCenterButton, on => Shared.HideControlCenterButton = !on)));
            p.Children.Add(Row(Strings.TopBarHides, null, Toggle(bar.AutoHide, on => bar.AutoHide = on)));
        }

        // 1.x's media notch, with its settings while it is on.
        p.Children.Add(_kit.Heading(Strings.Notch));
        p.Children.Add(Row(Strings.MediaNotch, Strings.MediaNotchHint, Toggle(Shared.MediaNotch, on => Shared.MediaNotch = on)));
        if (Shared.MediaNotch)
        {
            p.Children.Add(Row(Strings.NotchSize, null, Choice(Shared.MediaNotchSize, [
                (NotchSize.Small, Strings.Small), (NotchSize.Medium, Strings.Medium), (NotchSize.Large, Strings.Large)], v => Shared.MediaNotchSize = v)));
            p.Children.Add(Row(Strings.NotchColors, Strings.NotchColorsHint, Choice(Shared.MediaNotchStyle, [
                (NotchStyle.CoverColor, Strings.FromTheCover), (NotchStyle.Black, Strings.Black), (NotchStyle.Theme, Strings.LikeTheTheme)], v => Shared.MediaNotchStyle = v)));
            p.Children.Add(Row(Strings.ShowLyrics, Strings.ShowLyricsHint, Toggle(!Shared.NotchLyricsOff, on => Shared.NotchLyricsOff = !on)));
            p.Children.Add(Row(Strings.NotchNotices, Strings.NotchNoticesHint, Toggle(!Shared.MediaNotchNoActivities, on => Shared.MediaNotchNoActivities = !on)));
            p.Children.Add(Row(Strings.NotchDesktopOnly, Strings.NotchDesktopOnlyHint, Toggle(Shared.MediaNotchDesktopOnly, on => Shared.MediaNotchDesktopOnly = on)));
            var displays = Displays.All();
            if (displays.Count > 1)
            {
                var options = new[] { ("", Strings.SameAsTheDock) }
                    .Concat(displays.Select((d, i) => (d.Device, Strings.DisplayNumber(i + 1, d.Primary)))).ToArray();
                p.Children.Add(Row(Strings.NotchDisplay, null, Choice(Shared.MediaNotchDisplay ?? "", options, v => Shared.MediaNotchDisplay = v.Length == 0 ? null : v)));
            }
        }

        // 1.x's volume and brightness indicator at the right edge, with its mixer.
        p.Children.Add(_kit.Heading(Strings.SideIndicator));
        p.Children.Add(Row(Strings.SideIndicator, Strings.SideIndicatorHint, Toggle(Shared.VolumeIndicator, on => Shared.VolumeIndicator = on)));
        if (Shared.VolumeIndicator)
            p.Children.Add(Row(Strings.HideWindowsVolume, Strings.HideWindowsVolumeHint, Toggle(Shared.HideWindowsVolumeOsd, on => Shared.HideWindowsVolumeOsd = on)));
    }

    private void Keyboard(StackPanel p)
    {
        p.Children.Add(Header(Strings.PageKeyboard));
        p.Children.Add(Row(Strings.WinNumbers, Strings.WinNumbersHint, Toggle(Shared.WinNumberHotkeys, on => Shared.WinNumberHotkeys = on)));
        // The shortcuts, shared with 1.x: click, then press the keys (Backspace turns one off, Esc keeps it).
        p.Children.Add(new TextBlock { Text = Strings.ShortcutHint, Opacity = 0.7, Margin = new Thickness(2, 12, 0, 4), TextWrapping = TextWrapping.Wrap });
        foreach (var action in DockHub.Core.Input.HotkeyActions.All.Where(a => a.Id != DockHub.Core.Input.HotkeyActions.Voice || _host.V2.VoiceEnabled))
            p.Children.Add(Row(Strings.ShortcutName(action.Id), null, ShortcutRecorder(action.Id)));
    }

    private void Behavior(StackPanel p)
    {
        p.Children.Add(Header(Strings.PageBehavior));
        p.Children.Add(Row(Strings.ReplaceTaskbar, Strings.ReplaceTaskbarHint, Toggle(Shared.TaskbarMode == TaskbarMode.Replace,
            on => Shared.TaskbarMode = on ? TaskbarMode.Replace : TaskbarMode.ShowBoth)));
        if (_host.ReplacesTaskbar)
        {
            p.Children.Add(Row(Strings.ShowTray, Strings.ShowTrayHint, Toggle(Shared.ShowTray, on => Shared.ShowTray = on)));
            if (Shared.ShowTray)
                foreach (var icon in _host.Tray.All)
                    p.Children.Add(Row(_host.Tray.NameOf(icon.Key) ?? icon.Path, Strings.TrayAlways, Toggle(_host.Tray.IsPinned(icon.Key), on => _host.Tray.Pin(icon.Key, on))));
        }
        p.Children.Add(Row(Strings.ShowStartButton, null, Toggle(Shared.ShowStartButton, on => Shared.ShowStartButton = on)));
        p.Children.Add(Row(Strings.StartButtonOpens, null, Choice(_host.V2.StartMenu, [
            (StartMenuChoice.DockHub, Strings.DockHubStart), (StartMenuChoice.Windows, Strings.WindowsStart)],
            v => _host.ChangeV2(s => s.StartMenu = v))));
        p.Children.Add(Row(Strings.ShowRunningApps, Strings.ShowRunningAppsHint, Toggle(Shared.ShowRunningApps, on => Shared.ShowRunningApps = on)));
        p.Children.Add(Row(Strings.L("Combine app buttons"), Strings.L("Always: one button for all of an app's windows. Never: each window has a button of its own with its title (only its icon on a side dock), and the icons don't grow under the pointer."),
            Choice(Shared.CombineButtons, new[] { (CombineButtons.Always, Strings.L("Always")), (CombineButtons.Never, Strings.L("Never")) }, v => Shared.CombineButtons = v)));
        p.Children.Add(Row(Strings.PreviewPeek, Strings.PreviewPeekHint, Toggle(Shared.PreviewPeek, on => Shared.PreviewPeek = on)));
        p.Children.Add(Row(Strings.StartWithWindows, Strings.StartWithWindowsHint, Toggle(Shared.StartWithWindows && Startup.IsThisApp(), on =>
        {
            if (Shared.StartWithWindows == on) Startup.Set(on);
            else Shared.StartWithWindows = on;
        })));
        p.Children.Add(Row(Strings.BatterySaving, Strings.BatterySavingHint, Choice(_host.V2.BatterySaving, [
            (BatterySaving.Auto, Strings.BatteryAuto), (BatterySaving.Always, Strings.BatteryAlways), (BatterySaving.Never, Strings.BatteryNever)],
            v => _host.ChangeV2(s => s.BatterySaving = v))));
        p.Children.Add(Row(Strings.Language, null, Choice(Shared.Language, [
            (UiLanguage.System, Strings.LanguageSystem), (UiLanguage.English, "English"), (UiLanguage.Turkish, "Türkçe"),
            (UiLanguage.German, "Deutsch"), (UiLanguage.Spanish, "Español")], v => Shared.Language = v)));
        p.Children.Add(Row(Strings.TimeFormat, null, Choice(Shared.TimeFormat, [
            ("System", Strings.LanguageSystem), ("TwentyFourHour", Strings.Time24), ("TwelveHour", Strings.Time12)], v => Shared.TimeFormat = v)));
        SyncSection(p);
    }

    /// <summary>1.x's assistant settings: off by default; the key in Credential Manager, never in a file.</summary>
    private void AssistantPage(StackPanel p)
    {
        p.Children.Add(Header(Strings.PageAssistant));
        p.Children.Add(Row(Strings.AssistantOn, Strings.AssistantOnHint, Toggle(Shared.AssistantEnabled, on => Shared.AssistantEnabled = on)));
        p.Children.Add(Row(Strings.VoiceOn, Strings.VoiceOnHint, Toggle(_host.V2.VoiceEnabled, on =>
        {
            _host.ChangeV2(v => v.VoiceEnabled = on);
            _host.Dock.RefreshHotkeys();
            _host.Ui.TryEnqueue(Build);
        })));
        if (_host.V2.VoiceEnabled)
            p.Children.Add(Row(Strings.ShortcutName("voice"), Strings.VoiceExamples, ShortcutRecorder(DockHub.Core.Input.HotkeyActions.Voice)));
        if (!Shared.AssistantEnabled) return;
        var provider = Shared.AssistantProvider;
        p.Children.Add(Row(Strings.AssistantProviderLabel, null, Choice(provider,
            Enum.GetValues<AssistantProvider>().Select(v => (v, Strings.AssistantProviderName(v))).ToArray(),
            v => Shared.AssistantProvider = v)));
        if (AssistantWire.NeedsKey(provider) || provider == AssistantProvider.OpenAICompatible)
        {
            var key = new PasswordBox { MinWidth = 220, PlaceholderText = AssistantService.Key(provider) is { Length: > 0 } ? Strings.AssistantKeySaved : "" };
            var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            tools.Children.Add(key);
            tools.Children.Add(Button(Strings.Save, () =>
            {
                if (key.Password.Length == 0) return;
                SecretStore.Set(AssistantWire.SecretName(provider), key.Password);
                key.Password = "";
                key.PlaceholderText = Strings.AssistantKeySaved;
            }));
            tools.Children.Add(Button(Strings.Delete, () =>
            {
                SecretStore.Set(AssistantWire.SecretName(provider), null);
                key.PlaceholderText = "";
            }));
            p.Children.Add(Row(Strings.AssistantKeyLabel, Strings.AssistantKeyHint, tools));
        }
        p.Children.Add(Row(Strings.AssistantModelLabel, Strings.AssistantModelHint, TextField(Shared.AssistantModel, v => Shared.AssistantModel = v)));
        if (!AssistantWire.NeedsKey(provider))
            p.Children.Add(Row(Strings.AssistantAddressLabel, Strings.AssistantAddressHint, TextField(Shared.AssistantAddress, v => Shared.AssistantAddress = v)));
        var result = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 360 };
        var test = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        test.Children.Add(Button(Strings.Test, async () =>
        {
            result.Text = Strings.Testing;
            result.Text = await _host.Assistant.TestAsync() ?? Strings.AssistantWorks;
        }));
        test.Children.Add(result);
        p.Children.Add(Row(Strings.AssistantUsage, null, test));
        SummarySection(p);
    }

    /// <summary>1.x's daily summary.</summary>
    private void SummarySection(StackPanel p)
    {
        p.Children.Add(_kit.Subheading(Strings.L("Daily summary")));
        p.Children.Add(Row(Strings.L("Summary of my day"), Strings.L("Every morning, a few sentences about today's calendar, to-dos, weather and reminders, in the notch and as a notification. Only those go to the provider."),
            Toggle(Shared.AssistantDailySummary, on =>
            {
                Shared.AssistantDailySummary = on;
                _host.Ui.TryEnqueue(Build);
            })));
        if (!Shared.AssistantDailySummary) return;
        p.Children.Add(Row(Strings.L("Time"), Strings.L("When it comes (HH:mm). If the PC is off then, it comes when DockHub starts later that day."),
            TextField(Shared.AssistantSummaryTime, v => Shared.AssistantSummaryTime = v)));
        p.Children.Add(Row(Strings.L("Add news headlines"), Strings.L("Three headlines from a news site in your language."),
            Toggle(Shared.AssistantSummaryNews, on => Shared.AssistantSummaryNews = on)));
        var said = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 320 };
        var show = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        show.Children.Add(Button(Strings.L("Show it now"), async () =>
        {
            said.Text = Strings.L("Writing…");
            said.Text = await _host.Summary.ShowAsync(manual: true) ?? Strings.L("Shown in the notch.");
        }));
        show.Children.Add(said);
        p.Children.Add(Row(Strings.L("Try the summary"), null, show));
    }

    /// <summary>A text box that saves when it loses the focus or on Enter.</summary>
    private TextBox TextField(string value, Action<string> set)
    {
        var box = new TextBox { Text = value, MinWidth = 260 };
        void Commit()
        {
            if (box.Text != value) Write(() => set(box.Text));
            value = box.Text;
        }
        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter) Commit();
        };
        return box;
    }

    private void About(StackPanel p)
    {
        p.Children.Add(Header("DockHub"));
        string version = typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3) ?? "2.0";
        p.Children.Add(new TextBlock { Text = Strings.Version(version), Opacity = 0.8, Margin = new Thickness(0, 0, 0, 8) });
        p.Children.Add(new TextBlock { Text = Strings.SharedWith1x, TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Margin = new Thickness(0, 0, 0, 16) });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Button(Strings.SettingsFolder, () => ShellLaunch.Start(_host.Store.Paths.Root)));
        buttons.Children.Add(Button(Strings.CopyReport, () => _host.Dock.CopyReport()));
        buttons.Children.Add(Button(Strings.TourShow, () => DockHub.Tour.TourWindow.Open(_host)));
        p.Children.Add(buttons);

        var updates = _host.Updates;
        p.Children.Add(_kit.Heading(Strings.Updates));
        p.Children.Add(Row(Strings.UpdatesLook, Strings.UpdatesLookHint, Toggle(Shared.CheckForUpdates, on => Shared.CheckForUpdates = on)));
        var button = updates.State is DockHub.Updates.UpdateState.Available || (updates.State is DockHub.Updates.UpdateState.Failed && updates.Release is not null)
            ? Button(Strings.UpdateInstall, () => _ = updates.InstallAsync())
            : Button(Strings.UpdateCheck, () => _ = updates.CheckAsync());
        button.IsEnabled = updates.State is not (DockHub.Updates.UpdateState.Checking or DockHub.Updates.UpdateState.Downloading or DockHub.Updates.UpdateState.Installing);
        p.Children.Add(Row(updates.State switch
        {
            DockHub.Updates.UpdateState.Checking => Strings.UpdateChecking,
            DockHub.Updates.UpdateState.UpToDate => Strings.UpdateNone,
            DockHub.Updates.UpdateState.Available => Strings.UpdateFound(updates.Release!.Version.ToString()),
            DockHub.Updates.UpdateState.Downloading => Strings.UpdateDownloading(updates.Percent),
            DockHub.Updates.UpdateState.Installing => Strings.UpdateInstalling,
            DockHub.Updates.UpdateState.Failed => Strings.UpdateFailed,
            _ => Strings.Version(version),
        }, null, button));
    }

    private void OnTrayChanged()
    {
        if (_page == "behavior") _host.Ui.TryEnqueue(Build);
    }

    private void OnUpdateChanged()
    {
        if (_page == "about") Build();
    }

    // ---------------------------------------------------------------- Parts

    private TextBlock Header(string text) => _kit.Title(text);

    /// <summary>One setting: its name and a line about it on the left, the control on the right.</summary>
    private Border Row(string title, string? hint, FrameworkElement control, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(title))] string? name = null)
    {
        var grid = new Grid { ColumnSpacing = 16, MinHeight = 60, Padding = new Thickness(16, 9, 16, 9) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        text.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (hint is not null) text.Children.Add(new TextBlock { Text = hint, FontSize = 12, Foreground = DockHub.UI.Design.Brushes.Of(_kit.Palette.TextDim), TextWrapping = TextWrapping.Wrap });
        control.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(_kit.Icon(RowGlyph(name), 16, _kit.Palette.TextDim));
        Grid.SetColumn(text, 1);
        Grid.SetColumn(control, 2);
        grid.Children.Add(text);
        grid.Children.Add(control);
        return new Border
        {
            Child = grid,
            CornerRadius = new CornerRadius(Radius.Item),
            BorderThickness = new Thickness(1),
            // WinUI's card colors for each theme. Looked up in the app's resources they would follow Windows' theme,
            // not the one this window shows.
            Background = DockHub.UI.Design.Brushes.Of(_host.Dock.IsDark ? 0x0DFFFFFFu : 0xB3FFFFFFu),
            BorderBrush = DockHub.UI.Design.Brushes.Of(_host.Dock.IsDark ? 0x19000000u : 0x0F000000u),
        };
    }

    /// <summary>A row's icon, by the name its title has in the code (1.x's icons); others take their page's.</summary>
    private string RowGlyph(string? name)
    {
        int code = name?.Replace("Strings.L(\"", "", StringComparison.Ordinal).Replace("Strings.", "", StringComparison.Ordinal).TrimEnd('"', ')') switch
        {
            "Edge" => 0xE8A0,
            "Display" or "NotchDisplay" or "NotchDesktopOnly" or "DesktopLook" => 0xE7F4,
            "ShowOnAllDisplays" => 0xE7F9,
            "RunningOnOwnDisplay" or "Stage manager" => 0xE737,
            "Size" or "NotchSize" or "FullWidth" or "HideOnFullscreen" => 0xE740,
            "Layout" or "Combine app buttons" => 0xE8A9,
            "Alignment" => 0xE8E3,
            "EdgeMargin" => 0xE9A6,
            "Even widget widths" => 0xE9A6,
            "Magnification" => 0xE71E,
            "Real refraction" => 0xE7B3,
            "Summary of my day" => 0xE706,
            "Time" => 0xE823,
            "Add news headlines" => 0xE12A,
            "Try the summary" => 0xE768,
            "AutoHide" => 0xE89F,
            "Glass" => 0xE727,
            "Theme" or "NotchColors" => 0xE790,
            "AccentColor" => 0xE2B1,
            "TintOpacity" => 0xE706,
            "Widget style" => 0xE80A,
            "Card hover" or "PreviewPeek" or "HideWindowsVolume" => 0xE7B3,
            "RunningMark" or "ShowRunningApps" or "Hide the dock while focusing" => 0xE7C4,
            "Motion" => 0xE805,
            "DesktopCorner" => 0xE71A,
            "TopBar" => 0xE8A1,
            "ShowClock" or "TimeFormat" or "Screen time" => 0xE823,
            "ShowControlCenterButton" => 0xE713,
            "TopBarHides" or "NotchNotices" or "Hold notifications" or "Live activities in the notch" => 0xE7E7,
            "MediaNotch" => 0xE8D6,
            "ShowLyrics" => 0xE8BD,
            "SideIndicator" or "Volume" or "Dock sounds" => 0xE767,
            "WinNumbers" => 0xE765,
            "ReplaceTaskbar" => 0xE75B,
            "ShowTray" => 0xE7EB,
            "ShowStartButton" or "StartButtonOpens" => 0xECA5,
            "StartWithWindows" => 0xE7E8,
            "BatterySaving" => 0xE83F,
            "Language" => 0xF2B7,
            "AssistantKeyLabel" => 0xE8D7,
            "AssistantAddressLabel" or "Pause these sites" => 0xE774,
            "VoiceOn" => 0xE720,
            "New automation" => 0xE710,
            "Focus now" => 0xE71C,
            "Pause these apps" => 0xE71D,
            "Focus sound" or "Play with every focus" => 0xE768,
            "Weekly goal" => 0xE735,
            "Icon pack" => 0xE8B9,
            "Share my theme" => 0xE72D,
            "Load a theme file" => 0xE8E5,
            "Sync folder" or "UpdatesLook" => 0xE895,
            "Save this desktop as a scene" => 0xE74E,
            _ => 0,
        };
        if (code != 0) return ((char)code).ToString();
        return _nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == _page)?.Icon is FontIcon icon ? icon.Glyph : Glyphs.Settings;
    }

    private FrameworkElement Toggle(bool on, Action<bool> set)
    {
        var toggle = new ToggleSwitch { IsOn = on, OnContent = "", OffContent = "", MinWidth = 0 };
        toggle.Toggled += (_, _) => Write(() => set(toggle.IsOn));
        return toggle;
    }

    private FrameworkElement Choice<T>(T current, (T Value, string Label)[] options, Action<T> set, double minWidth = 220)
    {
        // A few short choices lie side by side, as in 1.x; more, or longer ones, open as a list.
        if (options.Length is >= 2 and <= 4 && options.Sum(o => o.Label.Length * 7 + 32) <= 330)
            return _kit.Segments(options.Select(o => o.Label).ToArray(), Array.FindIndex(options, o => EqualityComparer<T>.Default.Equals(o.Value, current)), i => Write(() => set(options[i].Value)));
        var box = new ComboBox { MinWidth = minWidth };
        foreach (var (_, label) in options) box.Items.Add(label);
        box.SelectedIndex = Array.FindIndex(options, o => EqualityComparer<T>.Default.Equals(o.Value, current));
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex < 0) return;
            var value = options[box.SelectedIndex].Value;
            if (!EqualityComparer<T>.Default.Equals(value, current)) Write(() => set(value));
            current = value;
        };
        return box;
    }

/// <summary>The accent colors as swatches: Windows' own first, then DockHub's set; the chosen one has a ring.</summary>
    private FrameworkElement AccentPicker()
    {
        bool dark = _host.Dock.IsDark;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = DockHub.Core.Design.Spacing.XS };
        var swatches = new List<(Border Ring, string? Value)>();
        void Mark()
        {
            string? current = Shared.ThemeAccent;
            uint? chosen = DockHub.Core.Design.Accents.Parse(current);
            foreach (var (ring, value) in swatches)
            {
                bool on = value is null ? chosen is null
                    : chosen is { } c && DockHub.Core.Design.Accents.NameOf(c) == DockHub.Core.Design.Accents.NameOf(DockHub.Core.Design.Accents.Parse(value)!.Value);
                ring.BorderBrush = DockHub.UI.Design.Brushes.Of(on ? (dark ? 0xFFFFFFFFu : 0xFF1C1C1Eu) : 0x00000000u);
            }
        }
        void Add(string? value, uint color, string tip, string? glyph)
        {
            var dot = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = DockHub.UI.Design.Brushes.Of(color) };
            if (glyph is not null)
                dot.Child = new FontIcon { Glyph = glyph, FontFamily = new FontFamily(DockHub.Core.Design.Glyphs.FontFamily), FontSize = 11, Foreground = DockHub.UI.Design.Brushes.Of(DockHub.Core.Design.Accents.TextOn(color)) };
            var ring = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(2), Child = dot };
            var button = new Button { Content = ring, Padding = new Thickness(0), Background = DockHub.UI.Design.Brushes.Of(0), BorderThickness = new Thickness(0), MinWidth = 0, MinHeight = 0 };
            ToolTipService.SetToolTip(button, tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
            button.Click += (_, _) => { Write(() => Shared.ThemeAccent = value); Mark(); };
            swatches.Add((ring, value));
            row.Children.Add(button);
        }
        // Windows' color as the dock shows it while nothing is chosen.
        uint windows = DockHub.Core.Design.Accents.Parse(Shared.ThemeAccent) is null ? _host.Dock.Palette.Accent : DockHub.Core.Design.Palette.For(dark).Accent;
        Add(null, windows, Strings.AccentWindows, DockHub.Core.Design.Glyphs.System);
        foreach (var (name, d, l) in DockHub.Core.Design.Accents.Choices)
            Add(DockHub.Core.Design.Accents.Format(d), dark ? d : l, Strings.AccentName(name), null);
        Mark();
        return row;
    }

    private FrameworkElement Slider(double value, double min, double max, double step, Func<double, string> show, Action<double> set)
    {
        var label = new TextBlock { Text = show(value), MinWidth = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var slider = new Microsoft.UI.Xaml.Controls.Slider { Minimum = min, Maximum = max, StepFrequency = step, Value = value, Width = 200 };
        slider.ValueChanged += (_, e) =>
        {
            label.Text = show(e.NewValue);
            Write(() => set(e.NewValue));
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.Add(slider);
        row.Children.Add(label);
        return row;
    }

    private FrameworkElement ShortcutRecorder(string action)
    {
        var record = RecordButton(() => Shared.HotkeyFor(action), hotkey => Shared.SetHotkey(action, hotkey));
        var reset = Button(Strings.ShortcutDefault, () =>
        {
            Write(() => Shared.ResetHotkey(action));
            record.Content = Shared.HotkeyFor(action)?.ToString() ?? Strings.ShortcutOff;
        });
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { record, reset } };
    }

    /// <summary>A button that takes the next shortcut pressed: Backspace turns it off, Esc keeps it.</summary>
    private Button RecordButton(Func<DockHub.Core.Input.Hotkey?> read, Action<DockHub.Core.Input.Hotkey?> set)
    {
        string Shown() => read()?.ToString() ?? Strings.ShortcutOff;
        var record = new Button { Content = Shown(), MinWidth = 150 };
        bool listening = false;
        record.Click += (_, _) =>
        {
            listening = true;
            record.Content = Strings.ShortcutPress;
        };
        record.LostFocus += (_, _) =>
        {
            listening = false;
            record.Content = Shown();
        };
        record.PreviewKeyDown += (_, e) =>
        {
            if (!listening) return;
            e.Handled = true;
            var key = e.Key;
            if (key is Windows.System.VirtualKey.Control or Windows.System.VirtualKey.Menu or Windows.System.VirtualKey.Shift
                or Windows.System.VirtualKey.LeftWindows or Windows.System.VirtualKey.RightWindows
                or Windows.System.VirtualKey.LeftControl or Windows.System.VirtualKey.RightControl
                or Windows.System.VirtualKey.LeftMenu or Windows.System.VirtualKey.RightMenu
                or Windows.System.VirtualKey.LeftShift or Windows.System.VirtualKey.RightShift)
                return; // still choosing modifiers
            uint modifiers = 0;
            if (Down(Windows.System.VirtualKey.Control)) modifiers |= DockHub.Core.Input.Hotkey.Control;
            if (Down(Windows.System.VirtualKey.Menu)) modifiers |= DockHub.Core.Input.Hotkey.Alt;
            if (Down(Windows.System.VirtualKey.Shift)) modifiers |= DockHub.Core.Input.Hotkey.Shift;
            if (Down(Windows.System.VirtualKey.LeftWindows) || Down(Windows.System.VirtualKey.RightWindows)) modifiers |= DockHub.Core.Input.Hotkey.Win;
            listening = false;
            if (key == Windows.System.VirtualKey.Escape && modifiers == 0)
            {
                record.Content = Shown();
                return;
            }
            if (key is Windows.System.VirtualKey.Back or Windows.System.VirtualKey.Delete && modifiers == 0)
            {
                Write(() => set(null));
                record.Content = Shown();
                return;
            }
            // Read back through the text form: a shortcut 1.x couldn't read isn't written.
            var hotkey = DockHub.Core.Input.Hotkey.Parse(new DockHub.Core.Input.Hotkey(modifiers, (uint)key).ToString());
            if (hotkey is null)
            {
                record.Content = Strings.ShortcutNeedsModifier;
                listening = true;
                return;
            }
            Write(() => set(hotkey));
            record.Content = Shown();
        };
        return record;
    }

    private static bool Down(Windows.System.VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private static Button Button(string text, Action click)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => click();
        return button;
    }
}
