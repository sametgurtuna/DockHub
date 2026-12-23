using DockHub.Core.Design;
using System.Text.Json;
using DockHub.Core.Diagnostics;
using DockHub.Core.Motion;
using DockHub.Core.Settings;
using DockHub.Platform;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace DockHub.Dock;

/// <summary>The pointer on the dock: magnification, clicks, and the right-click menu.</summary>
internal sealed partial class DockWindow
{
    private void HookPointer()
    {
        _hitArea.PointerMoved += (_, e) =>
        {
            var r = WindowRect;
            if (Pointing.MousePlace.IsIn(e, _root, r.X, r.Y, r.Width, r.Height)) Hover(MainOf(e.GetCurrentPoint(_root).Position));
        };
        _hitArea.PointerExited += (_, _) => EndHover();
        _hitArea.PointerCanceled += (_, _) => EndHover();
        _hitArea.Tapped += (_, e) =>
        {
            if (TakeDragTap()) return;
            var point = e.GetPosition(_root);
            if (ItemAt(MainOf(point)) is { } item) Press(item, point);
        };
        _hitArea.RightTapped += (_, e) =>
        {
            var item = ItemAt(MainOf(e.GetPosition(_root)));
            // A tray icon's menu is its app's own.
            if (item?.Kind == ItemKind.Tray) ClickTray(item, Core.Tray.TrayButton.Right);
            else _ = ShowMenuAsync(e.GetPosition(_hitArea), item);
        };
    }

    private double MainOf(Point p)
    {
        var (w, h) = WindowDip;
        return DockGeometry.MainOf(Edge, p.X, p.Y, w, h);
    }

    private void Hover(double main)
    {
        CancelHide();
        bool entered = !_pointerOver;
        _pointerOver = true;
        _pointer = main;
        bool magnify = Magnify > 0;
        if (magnify)
        {
            _factor.Target = 1;
            if (Motion != MotionLevel.Full) _factor.Snap();
        }
        if (SeeThrough && (!_grown || !_labelRoomPlaced))
        {
            // Room beyond the bar for the grown icons and the name, only while the pointer is on the dock.
            _grown = true;
            ClearRegion();
            PlaceWindow();
        }
        if (!_loop.Running) ApplyFrame();
        if (magnify) Animate();
        var item = ItemAt(main);
        LightCard(item);
        FlowLiquid(entered);
        UpdateLabel(PreviewShown ? null : item);
        UpdatePreview(item);
    }

    /// <summary>Measurement: the pointer over the app at this index.</summary>
    public void SimulateHover(int index)
    {
        var apps = _items.Where(i => i.Magnifies).ToList();
        if (apps.Count == 0) return;
        var item = apps[Math.Clamp(index, 0, apps.Count - 1)];
        Hover(item.Pos.Value + item.Length / 2);
    }

    /// <summary>Measurement: the pointer over the first running app that isn't pinned; false if there is none.</summary>
    public bool SimulateHoverRunning()
    {
        var item = _items.FirstOrDefault(i => i.Kind == ItemKind.Running && !double.IsNaN(i.Pos.Value));
        if (item is null) return false;
        Hover(item.Pos.Value + item.Length / 2);
        return true;
    }

    public void EndHover()
    {
        bool was = _pointerOver;
        _pointerOver = false;
        HideLabel();
        LightCard(null);
        UpdatePreview(null);
        if (AutoHides && (was || _hideTimer is { IsRunning: false })) ScheduleHide(HideAfter);
        if (_factor.Target == 0 && !_grown && _liquid is null) return;
        _factor.Target = 0;
        if (Motion != MotionLevel.Full) _factor.Snap();
        Animate();
    }

    /// <summary>The item at a place along the bar, as drawn (grown and pushed aside); a click in a gap goes to the nearer neighbor.</summary>
    private DockItemView? ItemAt(double main)
    {
        DockItemView? nearest = null;
        double best = Metrics.Gap / 2 + 0.5;
        foreach (var item in _items)
        {
            double length = item.Length * item.Scale;
            double left = item.Pos.Value + item.Offset - (item.Scale - 1) * item.Length / 2;
            if (main >= left && main < left + length) return item;
            double distance = main < left ? left - main : main - (left + length);
            if (distance < best)
            {
                best = distance;
                nearest = item;
            }
        }
        return nearest;
    }

    private void Press(DockItemView item, Point rootPoint)
    {
        HidePreview();
        switch (item.Kind)
        {
            case ItemKind.Start:
                // DockHub's own Start menu (2.0's choice by default), or Windows' Start for those who chose it.
                if (_host.V2.StartMenu == StartMenuChoice.DockHub) DockHub.Start.StartMenuWindow.Toggle(_host, this, ScreenRectOf(StartId));
                else Win32.PressWindowsKey();
                Hop(item, 1);
                break;
            case ItemKind.App when item.Node?.Path is { } path:
                // A running app comes forward; Shift starts another one, as on the taskbar.
                if (RunningOf(item) is { } running && !ShiftDown) PressRunning(item, running);
                else if (ShellLaunch.Start(path, item.Node.Arguments))
                {
                    Hop(item, 1);
                    DockHub.Appearance.DockSounds.Play(_host, DockHub.Core.Appearance.DockSound.Launch);
                }
                break;
            case ItemKind.Running when item.App is { } app:
                if (ShiftDown && app.Exe is { } exe) ShellLaunch.Start(exe);
                else PressRunning(item, app);
                break;
            case ItemKind.Tray:
                ClickTray(item, Core.Tray.TrayButton.Left);
                break;
            case ItemKind.TrayMore:
                OpenTrayMore(item);
                break;
            case ItemKind.Group:
                DockHub.Appearance.DockSounds.Play(_host, DockHub.Core.Appearance.DockSound.Open);
                OpenGroup(item);
                break;
            case ItemKind.ControlCenter:
                DockHub.ControlCenter.ControlCenterWindow.Toggle(_host);
                break;
            case ItemKind.Clock:
                // DockHub's notification center (Windows' own is a button in it).
                DockHub.Notifications.NotificationCenterWindow.Toggle(_host);
                break;
            case ItemKind.Widget when item.Widget is { } widget:
                var t = item.Container.Translation;
                string? action = Vertical ? widget.SoleAction : widget.ActionAt(new Point(rootPoint.X - t.X - Cards.Pad, rootPoint.Y - t.Y - 1)) ?? widget.SoleAction;
                // "panel" is the dock's own action; a widget with a panel and no other button opens it anywhere.
                bool hasPanel = _host.LastWidgetPanel(item.Id) is not null;
                if (hasPanel && (action is null || action == DockHub.Core.Protocol.View.OpenPanel || Vertical))
                {
                    DockHub.Appearance.DockSounds.Play(_host, DockHub.Core.Appearance.DockSound.Open);
                    WidgetPanelWindow.Toggle(_host, this, item.Id, ScreenRectOf(item.Id));
                }
                else if (action is not null && action != DockHub.Core.Protocol.View.OpenPanel) _host.PressWidget(item.Id, action);
                break;
        }
    }

    // ---------------------------------------------------------------- Menu

    private bool _menuOpen;

    /// <summary>The menu, with the app's recent files if they are read in a moment (they are on a disk).</summary>
    private async Task ShowMenuAsync(Point at, DockItemView? item)
    {
        IReadOnlyList<AppMenus.Recent> recent = Array.Empty<AppMenus.Recent>();
        if (item is not null && item.Kind is ItemKind.App or ItemKind.Running && ExeOf(item) is { } exe)
        {
            var reading = Task.Run(() => AppMenus.RecentFor(exe));
            if (await Task.WhenAny(reading, Task.Delay(400)) == reading && reading.IsCompletedSuccessfully) recent = reading.Result;
        }
        ShowMenu(at, item, recent);
    }

    private MenuFlyout? _shownMenu;

    /// <summary>Measurement: the menu of the first pinned app that runs.</summary>
    public async Task<bool> TryAppMenuAsync()
    {
        if (_items.FirstOrDefault(i => i.Kind == ItemKind.App && RunningOf(i) is not null) is not { } item) return false;
        await ShowMenuAsync(GroupPoint(item), item);
        return true;
    }

    /// <summary>Measurement: closes it and says how many entries it had.</summary>
    public int CloseAppMenu()
    {
        _shownMenu?.Hide();
        return _shownMenu?.Items.Count(i => i is not MenuFlyoutSeparator) ?? 0;
    }

    private void ShowMenu(Point at, DockItemView? item, IReadOnlyList<AppMenus.Recent>? recent = null)
    {
        App.Current.EnsureControlResources();
        HideLabel();
        HidePreview();
        var menu = _shownMenu = new MenuFlyout();

        if (item is not null) AddAppMenu(menu, item, recent ?? Array.Empty<AppMenus.Recent>());
        if (item?.Node is { } node && item.Kind is ItemKind.App or ItemKind.Widget or ItemKind.Group or ItemKind.Separator)
        {
            if (item.Kind == ItemKind.Widget && node.Widget is { } type)
            {
                var variants = _host.WidgetVariantsOf(type);
                if (variants.Count > 1)
                {
                    var look = new MenuFlyoutSubItem { Text = Strings.Variant };
                    string current = node.Variant ?? variants[0];
                    foreach (string variant in variants)
                    {
                        var choice = new RadioMenuFlyoutItem { Text = _host.WidgetVariantName(type, variant), GroupName = "variant", IsChecked = variant == current };
                        choice.Click += (_, _) =>
                        {
                            node.Variant = variant;
                            Shared.NotifyItemsChanged();
                        };
                        look.Items.Add(choice);
                    }
                    menu.Items.Add(look);
                }
            }
            // With docks on other displays a widget can move to one of them (1.x's "Show on").
            if (item.Kind == ItemKind.Widget && !IsBar && _host.SecondaryDocks.Count > 0)
            {
                var all = Displays.All();
                var showOn = new MenuFlyoutSubItem { Text = Strings.ShowOn };
                var choices = new List<(string? Device, string Label)> { (null, Strings.MainDock) };
                foreach (var dock in _host.SecondaryDocks)
                {
                    int number = all.ToList().FindIndex(d => string.Equals(d.Device, dock.SecondaryDevice, StringComparison.OrdinalIgnoreCase)) + 1;
                    choices.Add((dock.SecondaryDevice, Strings.DisplayNumber(number, false)));
                }
                foreach (var (device, label) in choices)
                {
                    var choice = new RadioMenuFlyoutItem { Text = label, GroupName = "showOn", IsChecked = string.Equals(device, SecondaryDevice, StringComparison.OrdinalIgnoreCase) };
                    choice.Click += (_, _) =>
                    {
                        node.Display = device;
                        Shared.NotifyItemsChanged();
                    };
                    showOn.Items.Add(choice);
                }
                menu.Items.Add(showOn);
            }
            if (item.Kind == ItemKind.Widget && _host.Bar is not null)
                menu.Items.Add(Item(IsBar ? Strings.MoveToDock : Strings.MoveToBar, () =>
                {
                    node.Surface = IsBar ? null : WidgetPlacement.BarSurface;
                    Shared.NotifyItemsChanged();
                }));
            if (item.Kind == ItemKind.Widget)
                menu.Items.Add(Item(Strings.MoveToDesktop, () =>
                {
                    DockHub.Core.Desktop.DesktopStacks.ToDesktop(node, SecondaryDevice);
                    Shared.NotifyItemsChanged();
                }));
            if (item.Web is { } page) AddWebMenu(menu, page, node);
            menu.Items.Add(Item(IsBar ? Strings.RemoveFromBar : Strings.RemoveFromDock, () => Shared.RemoveItem(node.Id)));
            menu.Items.Add(new MenuFlyoutSeparator());
        }

        if (IsBar) AddBarMenu(menu);
        else AddDockMenu(menu);

        // A menu needs a window that can be active; the dock is made activatable only while it is open.
        _noActivate = false;
        _menuOpen = true;
        WindowStyles.SetActivatable(Hwnd, true);
        menu.Closed += (_, _) =>
        {
            _menuOpen = false;
            if (InKeyboardMode)
            {
                // Back to the dock's keys after a menu opened from them.
                _keySink.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
                return;
            }
            _noActivate = true;
            WindowStyles.SetActivatable(Hwnd, false);
            EndHover();
        };
        try
        {
            menu.ShowAt(_hitArea, new FlyoutShowOptions { Position = at, Placement = FlyoutPlacementMode.Auto });
        }
        catch (Exception e)
        {
            Log.Error("menu", e);
            _menuOpen = false;
            _noActivate = true;
            WindowStyles.SetActivatable(Hwnd, false);
        }
    }

    /// <summary>The dock's own menu: widgets to add, its look and place, and DockHub.</summary>
    private void AddDockMenu(MenuFlyout menu)
    {
        var types = _host.WidgetTypes;
        if (types.Count > 0)
        {
            var add = new MenuFlyoutSubItem { Text = Strings.AddWidget };
            foreach (string type in types.Order())
                add.Items.Add(Item(_host.WidgetName(type), () => Shared.AddItem(DockItemNode.NewWidget(type, _host.WidgetVariantsOf(type).FirstOrDefault()))));
            menu.Items.Add(add);
        }

        menu.Items.Add(Choice(Strings.Glass, _host.Glass, [
            (GlassKind.Shaped, Strings.GlassShaped), (GlassKind.Acrylic, Strings.GlassAcrylic),
            (GlassKind.Accent, Strings.GlassAccent), (GlassKind.Color, Strings.GlassColor)], _host.SetGlass));
        menu.Items.Add(Choice(Strings.Size, Shared.Size, [
            (DockSize.Small, Strings.Small), (DockSize.Medium, Strings.Medium), (DockSize.Large, Strings.Large)], v => Shared.Size = v));
        menu.Items.Add(Choice(Strings.Edge, Shared.Edge, [
            (DockEdge.Bottom, Strings.Bottom), (DockEdge.Top, Strings.Top), (DockEdge.Left, Strings.Left), (DockEdge.Right, Strings.Right)], v => Shared.Edge = v));
        if (DisplayMenu() is { } displays) menu.Items.Add(displays);
        menu.Items.Add(Choice(Strings.Layout, Shared.Layout, [
            (DockLayout.Floating, Strings.Floating), (DockLayout.Attached, Strings.Attached)], v => Shared.Layout = v));
        menu.Items.Add(Choice(Strings.Theme, Shared.Theme is ThemePreference.Auto ? ThemePreference.System : Shared.Theme, [
            (ThemePreference.Dark, Strings.Dark), (ThemePreference.Light, Strings.Light), (ThemePreference.System, Strings.FollowWindows)], v => Shared.Theme = v));
        menu.Items.Add(Toggle(Strings.FullWidth, Shared.WidthMode == DockWidthMode.Full,
            on => Shared.WidthMode = on ? DockWidthMode.Full : DockWidthMode.Fit));
        menu.Items.Add(Toggle(Strings.ShowRunningApps, Shared.ShowRunningApps, on => Shared.ShowRunningApps = on));
        menu.Items.Add(Toggle(Strings.TopBar, Shared.TopBar.Enabled, on => Shared.TopBar.Enabled = on));
        menu.Items.Add(Toggle(Strings.ReplaceTaskbar, Shared.TaskbarMode == TaskbarMode.Replace,
            on => Shared.TaskbarMode = on ? TaskbarMode.Replace : TaskbarMode.ShowBoth));
        menu.Items.Add(Toggle(Strings.StartWithWindows, Shared.StartWithWindows && Startup.IsThisApp(), on =>
        {
            // Turning it on when the setting already says on (1.x wrote it) still points sign-in at this build.
            if (Shared.StartWithWindows == on) Startup.Set(on);
            else Shared.StartWithWindows = on;
        }));

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item(Strings.ControlCenter, () => DockHub.ControlCenter.ControlCenterWindow.Open(_host)));
        menu.Items.Add(Item(Strings.SettingsMenu, () => DockHub.Settings.SettingsWindow.Open(_host)));
        menu.Items.Add(Item(Strings.SettingsFolder, () => ShellLaunch.Start(_host.Store.Paths.Root)));
        menu.Items.Add(Item(Strings.CopyReport, CopyReport));
        menu.Items.Add(Item(Strings.ExitDockHub, () => _host.Exit("chosen from the menu")));
    }

    /// <summary>Which display the dock stands on, when there is more than one.</summary>
    private MenuFlyoutSubItem? DisplayMenu()
    {
        var all = Displays.All();
        if (all.Count < 2) return null;
        var sub = new MenuFlyoutSubItem { Text = Strings.Display };
        sub.Items.Add(Toggle(Strings.ShowOnAllDisplays, Shared.ShowOnAllDisplays, on => Shared.ShowOnAllDisplays = on));
        sub.Items.Add(new MenuFlyoutSeparator());
        // The main dock's display (a dock on another display answers for the main one too).
        string? current = _host.Dock.DisplayDevice;
        for (int i = 0; i < all.Count; i++)
        {
            var display = all[i];
            bool chosen = display.Primary ? current is null : string.Equals(display.Device, current, StringComparison.OrdinalIgnoreCase);
            var item = new RadioMenuFlyoutItem { Text = Strings.DisplayNumber(i + 1, display.Primary), GroupName = "display", IsChecked = chosen };
            // The primary display is stored as null, as 1.x does: the dock follows it if another display becomes primary.
            string? device = display.Primary ? null : display.Device;
            item.Click += (_, _) => Shared.MonitorDevice = device;
            sub.Items.Add(item);
        }
        return sub;
    }

    private static bool ShiftDown =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private static MenuFlyoutItem Item(string text, Action action)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += (_, _) => action();
        return item;
    }

    private static ToggleMenuFlyoutItem Toggle(string text, bool on, Action<bool> set)
    {
        var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = on };
        item.Click += (_, _) => set(item.IsChecked);
        return item;
    }

    private static MenuFlyoutSubItem Choice<T>(string text, T current, (T Value, string Label)[] options, Action<T> set) where T : struct, Enum
    {
        var sub = new MenuFlyoutSubItem { Text = text };
        string group = typeof(T).Name;
        foreach (var (value, label) in options)
        {
            var item = new RadioMenuFlyoutItem { Text = label, GroupName = group, IsChecked = value.Equals(current) };
            item.Click += (_, _) =>
            {
                if (!value.Equals(current)) set(value);
            };
            sub.Items.Add(item);
        }
        return sub;
    }

    public void CopyReport()
    {
        var package = new DataPackage();
        package.SetText(Diagnostics.Report.Build(_host).ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Clipboard.SetContent(package);
        Log.Info("report copied");
    }
}
