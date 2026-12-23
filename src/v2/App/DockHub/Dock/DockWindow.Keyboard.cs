using System.Numerics;
using DockHub.Core.Diagnostics;
using DockHub.Core.Input;
using DockHub.Core.Motion;
using DockHub.Core.Settings;
using DockHub.Platform;
using DockHub.UI.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace DockHub.Dock;

/// <summary>
/// The keyboard, as 1.x has it: global shortcuts from its "hotkeys" map, keyboard mode on the dock ("Move focus to
/// the dock": arrows, Enter, the menu key, Esc), and Win+1..9 for the dock's apps while the taskbar is hidden.
/// </summary>
internal sealed partial class DockWindow
{
    private const int HotkeyIdBase = 0x4400;

    private GlobalHotkeys? _hotkeys;
    private WinNumberKeys? _winNumbers;
    private readonly ContentControl _keySink = new()
    {
        IsTabStop = true,
        Width = 1,
        Height = 1,
        Opacity = 0,
        UseSystemFocusVisuals = false,
    };
    private readonly Border _focusRing = new()
    {
        IsHitTestVisible = false,
        Opacity = 0,
        BorderThickness = new Thickness(2),
    };
    private DockItemView? _keyItem;
    private nint _beforeKeyboard;

    /// <summary>The item keyboard mode is on (measurement), or null.</summary>
    public DockItemView? KeyboardItem => _keyItem;

    public bool InKeyboardMode => _keyItem is not null;

    /// <summary>Whether the Win+number hook is in place (measurement).</summary>
    public bool WinNumbersOn => _winNumbers?.Enabled == true;

    private void HookKeyboard()
    {
        _root.Children.Add(_keySink);
        _root.Children.Add(_focusRing);
        _keySink.KeyDown += OnKey;
        Window.Activated += (_, e) =>
        {
            // Another window took the keys (a click elsewhere, Alt+Tab): keyboard mode ends where it is.
            if (e.WindowActivationState == WindowActivationState.Deactivated && InKeyboardMode && !_menuOpen)
                LeaveKeyboardMode(restore: false);
        };
    }

    // ---------------------------------------------------------------- Global shortcuts

    /// <summary>(Re)registers the shortcuts the settings name. A shortcut another app holds is logged and skipped.</summary>
    private void RegisterHotkeys()
    {
        // Shortcuts and the Win+number keys are the dock's; the top bar takes none.
        // Docks on other displays take none either: one dock answers them.
        if (IsBar || IsSecondary) return;
        _hotkeys ??= new GlobalHotkeys(Hwnd);
        _hotkeys.Clear();
        var actions = HotkeyActions.All;
        for (int i = 0; i < actions.Count; i++)
        {
            if (actions[i].Id == HotkeyActions.Voice && !_host.V2.VoiceEnabled) continue;
            if (Shared.HotkeyFor(actions[i].Id) is not { } hotkey) continue;
            if (!_hotkeys.Register(HotkeyIdBase + i, hotkey.Modifiers, hotkey.VirtualKey))
                Log.Warn($"shortcut {hotkey} for {actions[i].Id} is taken by another app");
        }
        _extraHotkeys = _host.ExtraHotkeys();
        for (int i = 0; i < _extraHotkeys.Count; i++)
        {
            var (name, hotkey, _) = _extraHotkeys[i];
            if (!_hotkeys.Register(ExtraHotkeyBase + i, hotkey.Modifiers, hotkey.VirtualKey))
                Log.Warn($"shortcut {hotkey} for {name} is taken by another app");
        }
        UpdateWinNumbers();
    }

    /// <summary>The shortcuts of scenes and automations.</summary>
    private IReadOnlyList<(string Name, Hotkey Hotkey, Action Run)> _extraHotkeys = Array.Empty<(string, Hotkey, Action)>();
    private const int ExtraHotkeyBase = HotkeyIdBase + 0x100;

    /// <summary>Voice commands were turned on or off: their shortcut comes or goes.</summary>
    public void RefreshHotkeys() => RegisterHotkeys();

    /// <summary>Where the Start button is on the screen, if the dock has one.</summary>
    public Windows.Graphics.RectInt32? StartRect => ScreenRectOf(StartId);

    private void OnHotkey(int id)
    {
        if (id >= ExtraHotkeyBase)
        {
            if (id - ExtraHotkeyBase < _extraHotkeys.Count) _extraHotkeys[id - ExtraHotkeyBase].Run();
            return;
        }
        int index = id - HotkeyIdBase;
        if (index < 0 || index >= HotkeyActions.All.Count) return;
        switch (HotkeyActions.All[index].Id)
        {
            case HotkeyActions.ToggleDock:
                // Brings the dock up; with auto-hide, a second press sends it away again.
                if (AutoHides && !_hidden && !_pointerOver) HideNow();
                else Greet();
                break;
            case HotkeyActions.FocusDock:
                EnterKeyboardMode();
                break;
            case HotkeyActions.OpenSettings:
                DockHub.Settings.SettingsWindow.Open(_host);
                break;
            case HotkeyActions.ToggleAutoHide:
                Shared.AutoHide = !Shared.AutoHide;
                break;
            case HotkeyActions.ControlCenter:
                DockHub.ControlCenter.ControlCenterWindow.Toggle(_host);
                break;
            case HotkeyActions.OpenLauncher:
                // 1.x's launcher shortcut opens the Start menu, ready to type into (even when the Start button opens Windows').
                DockHub.Start.StartMenuWindow.Toggle(_host, this, ScreenRectOf(StartId));
                break;
            case HotkeyActions.DesktopWidgets:
                _host.Desktop?.Toggle();
                break;
            case HotkeyActions.StageManager:
                Shared.StageManager = !Shared.StageManager;
                break;
            case HotkeyActions.FocusMode:
                _host.Focus.Toggle();
                break;
            case HotkeyActions.EditDock:
                DockHub.Settings.SettingsWindow.Open(_host, "items");
                break;
            case HotkeyActions.Voice:
                _ = _host.Voice.ListenAsync();
                break;
            case var other when HotkeyActions.SnapOf(other) is { } snap:
                // 1.x's window shortcuts: the window in front (never the dock, which doesn't take focus).
                WindowPlacer.Snap(snap);
                break;
        }
    }

    // ---------------------------------------------------------------- Win+number

    /// <summary>On while DockHub has the taskbar's place (replace mode) and the setting allows it, as in 1.x.</summary>
    private void UpdateWinNumbers()
    {
        bool want = Shared.WinNumberHotkeys && Shared.TaskbarMode == TaskbarMode.Replace;
        if (!want)
        {
            _winNumbers?.Disable();
            return;
        }
        _winNumbers ??= new WinNumberKeys(
            (place, shift) => _ui.TryEnqueue(() => OpenByNumber(place, shift)),
            held => _ui.TryEnqueue(() => OnWinHeld(held)));
        if (!_winNumbers.Enabled && !_winNumbers.Enable()) Log.Warn("Win+number: the keyboard hook was refused");
    }

    /// <summary>The apps in the order Win+1..9 count them: pins and running apps, as on the taskbar.</summary>
    private List<DockItemView> NumberedItems() =>
        [.. LayoutOrder.Where(i => i.Kind is ItemKind.App or ItemKind.Running && !double.IsNaN(i.Pos.Value))];

    /// <summary>Win+N: the Nth app comes forward or starts (Shift: a new one), as Win+N does on the taskbar.</summary>
    public void OpenByNumber(int place, bool newOne)
    {
        var items = NumberedItems();
        if (place < 0 || place >= items.Count) return;
        var item = items[place];
        ShowNumbers(false);
        Reveal();
        if (newOne)
        {
            string? path = item.Node?.Path ?? item.App?.Exe;
            if (path is not null && ShellLaunch.Start(path, item.Node?.Arguments)) Hop(item, 1);
        }
        else
        {
            Press(item, default);
        }
    }

    // ---------------------------------------------------------------- Numbers while Win is held

    private static readonly TimeSpan NumbersAfter = TimeSpan.FromMilliseconds(800);
    private readonly List<(Border Tag, DockItemView Item)> _numberTags = [];
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _numbersTimer;

    /// <summary>Win held alone for a moment shows which number opens which app, as the taskbar does.</summary>
    private void OnWinHeld(bool held)
    {
        if (!held)
        {
            _numbersTimer?.Stop();
            ShowNumbers(false);
            return;
        }
        if (_numbersTimer is null)
        {
            _numbersTimer = _ui.CreateTimer();
            _numbersTimer.Interval = NumbersAfter;
            _numbersTimer.IsRepeating = false;
            _numbersTimer.Tick += (_, _) => ShowNumbers(true);
        }
        _numbersTimer.Stop();
        _numbersTimer.Start();
    }

    /// <summary>Puts the numbers on the apps (or takes them away). Public for the measurement.</summary>
    public void ShowNumbers(bool show)
    {
        foreach (var (tag, _) in _numberTags) _root.Children.Remove(tag);
        _numberTags.Clear();
        if (!show || _hidden) return;
        var items = NumberedItems();
        for (int i = 0; i < Math.Min(10, items.Count); i++)
        {
            var tag = new Border
            {
                IsHitTestVisible = false,
                MinWidth = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                Background = Brushes.Of(_palette.Accent),
                BorderBrush = Brushes.Of(0xFFFFFFFF),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = i == 9 ? "0" : (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    FontSize = 11,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = Brushes.Of(0xFFFFFFFF),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 4, 1),
                },
            };
            _root.Children.Add(tag);
            _numberTags.Add((tag, items[i]));
        }
        PlaceNumbers();
    }

    /// <summary>Each number in the middle of its app, as the app is drawn now.</summary>
    private void PlaceNumbers()
    {
        if (_numberTags.Count == 0) return;
        var m = Metrics;
        var (w, h) = WindowDip;
        var (ax, ay) = DockGeometry.Anchor(Edge, w, h);
        foreach (var (tag, item) in _numberTags)
        {
            if (double.IsNaN(item.Pos.Value)) continue;
            // On the icon's corner toward the screen edge and the start of the bar: the icon stays recognizable,
            // and the badge (the far corner) and the running mark (the middle) stay clear.
            double half = m.Icon * item.Scale / 2;
            double center = item.Pos.Value + item.Offset + item.Length / 2 - half + 5;
            double cross = BarCross + m.Thickness / 2 + (item.Scale - 1) * item.Depth / 2 - half + 5;
            var point = DockGeometry.Place(Edge, center, 0, cross, 0);
            tag.Translation = new Vector3((float)Math.Round(ax + point.X - 9), (float)Math.Round(ay + point.Y - 9), 0);
        }
    }

    // ---------------------------------------------------------------- Keyboard mode

    public void EnterKeyboardMode()
    {
        var first = KeyboardItems().FirstOrDefault();
        if (first is null || Hwnd == 0) return;
        _beforeKeyboard = Win32.GetForegroundWindow();
        Reveal();
        _noActivate = false;
        WindowStyles.SetActivatable(Hwnd, true);
        Window.Activate();
        _keySink.Focus(FocusState.Programmatic);
        // Activation can land a moment later than the call: focus is asked for again once it has.
        _ui.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (InKeyboardMode) _keySink.Focus(FocusState.Programmatic);
        });
        MoveKeyboardTo(first);
        Log.Info("keyboard mode");
    }

    public void LeaveKeyboardMode(bool restore)
    {
        if (_keyItem is null) return;
        _keyItem = null;
        _focusRing.Opacity = 0;
        HidePreview();
        EndHover();
        if (!_menuOpen)
        {
            _noActivate = true;
            WindowStyles.SetActivatable(Hwnd, false);
        }
        if (restore && _beforeKeyboard != 0) WindowTracker.Activate(_beforeKeyboard);
        _beforeKeyboard = 0;
    }

    private List<DockItemView> KeyboardItems() =>
        [.. LayoutOrder.Where(i => i.Kind is not ItemKind.Separator && !double.IsNaN(i.Pos.Value))];

    /// <summary>The item gets the ring and is grown and named as if the pointer were on it.</summary>
    private void MoveKeyboardTo(DockItemView item)
    {
        _keyItem = item;
        _focusRing.BorderBrush = Brushes.Of(_palette.Accent);
        _focusRing.Opacity = 1;
        Hover(item.Pos.Value + item.Length / 2);
        PlaceFocusRing();
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (_keyItem is not { } item) return;
        var items = KeyboardItems();
        int index = items.IndexOf(item);
        bool shift = ShiftDown;
        switch (e.Key)
        {
            case VirtualKey.Left or VirtualKey.Up:
                if (index > 0) MoveKeyboardTo(items[index - 1]);
                break;
            case VirtualKey.Right or VirtualKey.Down or VirtualKey.Tab:
                if (index >= 0 && index < items.Count - 1) MoveKeyboardTo(items[index + 1]);
                else if (e.Key == VirtualKey.Tab && items.Count > 0) MoveKeyboardTo(items[0]);
                break;
            case VirtualKey.Home:
                if (items.Count > 0) MoveKeyboardTo(items[0]);
                break;
            case VirtualKey.End:
                if (items.Count > 0) MoveKeyboardTo(items[^1]);
                break;
            case VirtualKey.Enter or VirtualKey.Space:
                LeaveKeyboardMode(restore: false);
                Press(item, default);
                break;
            case VirtualKey.Application:
            case VirtualKey.F10 when shift:
                ShowMenu(MenuPointOf(item), item);
                break;
            case VirtualKey.Escape:
                LeaveKeyboardMode(restore: true);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>Where a menu opened from the keyboard appears: the item's far side, in the hit area's coordinates.</summary>
    private Windows.Foundation.Point MenuPointOf(DockItemView item) => GroupPoint(item);

    /// <summary>Around the item as it is drawn now. Called with every frame while keyboard mode is on.</summary>
    private void PlaceFocusRing()
    {
        if (_keyItem is not { } item) return;
        if (!_items.Contains(item) || double.IsNaN(item.Pos.Value))
        {
            LeaveKeyboardMode(restore: false);
            return;
        }
        var m = Metrics;
        var (w, h) = WindowDip;
        var (ax, ay) = DockGeometry.Anchor(Edge, w, h);
        double grow = item.Scale - 1;
        double length = item.Length * item.Scale + 6, depth = item.Depth * item.Scale + 6;
        double main = item.Pos.Value + item.Offset - grow * item.Length / 2 - 3;
        double cross = BarCross + (m.Thickness - item.Depth) / 2 - 3;
        var box = DockGeometry.Place(Edge, main, length, cross, depth);
        _focusRing.Width = box.Width;
        _focusRing.Height = box.Height;
        _focusRing.CornerRadius = new CornerRadius(Math.Min(box.Width, box.Height) * 0.26);
        _focusRing.Translation = new Vector3((float)Math.Round(ax + box.X), (float)Math.Round(ay + box.Y), 0);
    }
}
