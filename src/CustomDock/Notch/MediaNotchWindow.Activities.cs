using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Native;
using CustomDock.Services;
using static CustomDock.Native.NativeMethods;

namespace CustomDock.Notch;

/// <summary>
/// Short notices in the notch's compact size (devices plugged in or connected, audio outputs, charging), and the rule
/// that shows the media part only while the desktop is in front. Volume and brightness have their own indicator at the
/// side of the screen (<see cref="SideIndicatorWindow"/>).
/// </summary>
public sealed partial class MediaNotchWindow
{
    /// <summary>
    /// A notice: an icon, a title and a detail, and an optional level (0-1) drawn as a bar. An alert also has buttons
    /// and stays longer than a plain notice.
    /// </summary>
    private sealed record Activity(string Glyph, string Title, string Detail, double? Level,
        TimeSpan? Duration = null, IReadOnlyList<LiveAction>? Actions = null, bool Celebrate = false)
    {
        public bool HasActions => Actions is { Count: > 0 };
    }

    private static readonly TimeSpan ActivityDuration = TimeSpan.FromSeconds(1.8);

    private Activity? _activity;
    private TextBlock _activityIcon = null!;
    private TextBlock _activityTitle = null!;
    private TextBlock _activityDetail = null!;
    private Border _activityTrack = null!;
    private Border _activityFill = null!;
    private StackPanel _activityActions = null!;
    private readonly DispatcherTimer _activityTimer = new() { Interval = ActivityDuration };

    private DeviceNoticeSource? _devices;
    private RainNoticeSource? _rain;

    // Desktop rule: a foreground hook, only while the setting is on. The delegate is kept so it is not collected.
    private WinEventProc? _foregroundProc;
    private IntPtr _foregroundHook;
    private bool _desktopInFront = true;

    // ------------------------------------------------------------------ View

    private Grid BuildActivityPanel()
    {
        _activityIcon = IconText("", 18, _textBrush);
        _activityIcon.Width = 32;
        _activityTitle = Text(12.5, _textBrush, FontWeights.SemiBold);
        _activityDetail = Text(11, _dimBrush, FontWeights.Normal);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
        texts.Children.Add(_activityTitle);
        texts.Children.Add(_activityDetail);
        _activityFill = new Border { Background = _accentBrush, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        _activityTrack = new Border
        {
            Width = 72,
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = _faintBrush,
            Child = _activityFill,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _activityActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        var end = new Grid { VerticalAlignment = VerticalAlignment.Center };
        end.Children.Add(_activityTrack);
        end.Children.Add(_activityActions);
        _activityTimer.Tick += (_, _) =>
        {
            // An alert waits while the pointer is on it, so its buttons do not go away under the hand.
            if (_activity is { HasActions: true } && _pill.IsMouseOver) return;
            EndActivity(animate: true);
        };
        return Columns(new Thickness(10, 0, 12, 0), _activityIcon, texts, end);
    }

    private void RenderActivity(Activity activity)
    {
        _activityIcon.Text = activity.Glyph;
        _activityTitle.Text = activity.Title;
        _activityDetail.Text = activity.Detail;
        _activityDetail.Visibility = string.IsNullOrEmpty(activity.Detail) ? Visibility.Collapsed : Visibility.Visible;
        _activityTrack.Visibility = activity.Level is null || activity.HasActions ? Visibility.Collapsed : Visibility.Visible;
        RenderActions(activity);
        if (activity.Level is double level)
        {
            double width = _activityTrack.Width * Math.Clamp(level, 0, 1);
            if (Motion.Level == MotionLevel.Off || _activity is null)
            {
                _activityFill.BeginAnimation(WidthProperty, null);
                _activityFill.Width = width;
            }
            else
                _activityFill.BeginAnimation(WidthProperty, new DoubleAnimation(width, TimeSpan.FromMilliseconds(120)), HandoffBehavior.SnapshotAndReplace);
        }
    }

    private void RenderActions(Activity activity)
    {
        _activityActions.Children.Clear();
        _activityActions.Visibility = activity.HasActions ? Visibility.Visible : Visibility.Collapsed;
        if (!activity.HasActions) return;
        foreach (var action in activity.Actions!)
        {
            var button = IconButton(action.Glyph, 14, action.Name, () =>
            {
                EndActivity(animate: true);
                try
                {
                    action.Run();
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Notch action failed");
                }
            }, width: 34);
            button.ToolTip = action.Name;
            _activityActions.Children.Add(button);
        }
    }

    /// <summary>
    /// Shows a notice for a moment. Notices are off with their setting unless <paramref name="force"/> (the user turned
    /// the wheel on the notch itself), and never over a full screen app.
    /// </summary>
    private void ShowActivity(Activity activity, bool force = false)
    {
        if (_closing || _fullscreen) return;
        if (!force && AppServices.Config.MediaNotchNoActivities) return;
        // A plain notice does not push an alert with buttons away.
        if (_activity is { HasActions: true } && !activity.HasActions) return;
        bool wasShown = _activity is not null;
        RenderActivity(activity);
        _activity = activity;
        _activityTimer.Stop();
        _activityTimer.Interval = activity.Duration ?? ActivityDuration;
        _activityTimer.Start();
        _hoverTimer.Stop();
        if (!_shown || _hiding) UpdateVisibility();
        else if (!wasShown) ApplyView(animate: true);
        if (activity.Celebrate) BurstConfetti();
    }

    private void EndActivity(bool animate)
    {
        _activityTimer.Stop();
        if (_activity is null) return;
        _activity = null;
        if (!_shown) return;
        // Back to what the media part showed; the pointer over the pill keeps it open.
        if (_state == NotchState.Collapsed && _pill.IsMouseOver) _state = NotchState.Compact;
        if ((MediaWanted || ShownTimer is not null) && !_fullscreen) ApplyView(animate);
        else UpdateVisibility();
    }

    // ------------------------------------------------------------------ Sources

    /// <summary>Device notices run while the notices setting is on (they also wake the device battery scan).</summary>
    private void StartActivities()
    {
        if (AppServices.Config.MediaNotchNoActivities)
        {
            StopActivities();
            return;
        }
        UpdateRain();
        if (_devices is not null) return;
        _devices = new DeviceNoticeSource(Dispatcher);
        _devices.Notice += OnDeviceNotice;
        try
        {
            _devices.Start();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Device notices could not start");
        }
    }

    /// <summary>The rain heads-up runs with the other notices, unless it has a setting of its own turned off.</summary>
    private void UpdateRain()
    {
        bool wanted = !AppServices.Config.MediaNotchNoActivities && !AppServices.Config.MediaNotchNoRain;
        if (wanted && _rain is null)
        {
            _rain = new RainNoticeSource();
            _rain.Notice += OnDeviceNotice;
            _rain.Start();
        }
        else if (!wanted)
        {
            StopRain();
        }
    }

    private void StopRain()
    {
        if (_rain is null) return;
        _rain.Notice -= OnDeviceNotice;
        _rain.Stop();
        _rain = null;
    }

    private void StopActivities()
    {
        StopRain();
        if (_devices is null) return;
        _devices.Notice -= OnDeviceNotice;
        _devices.Stop();
        _devices = null;
        if (_activity is not null) EndActivity(animate: true);
    }

    private void OnDeviceNotice(DeviceNotice notice)
    {
        if (FocusMode.HoldsNotifications)
        {
            FocusMode.Hold(notice.Title);
            return;
        }
        ShowActivity(new Activity(notice.Glyph, notice.Title, notice.Detail, notice.Level));
    }

    /// <summary>The wheel's volume, when the side indicator is off: the user turned the wheel on the notch itself.</summary>
    private void ShowVolumeNotice(int percent, bool muted, string app, bool force)
    {
        string glyph = muted || percent == 0 ? "\uE74F" : percent < 34 ? "\uE993" : percent < 67 ? "\uE994" : "\uE995";
        string detail = muted ? L.T("Muted") : $"{percent}%";
        string title = string.IsNullOrWhiteSpace(app) ? L.T("Volume") : app;
        ShowActivity(new Activity(glyph, title, detail, muted ? 0 : percent / 100.0), force);
    }

    // ------------------------------------------------------------------ Only on the desktop

    private void UpdateDesktopWatch()
    {
        if (!AppServices.Config.MediaNotchDesktopOnly)
        {
            StopDesktopWatch();
            _desktopInFront = true;
            return;
        }
        if (_foregroundHook != IntPtr.Zero) return;
        _foregroundProc = SafeCallbacks.Guard(OnForegroundChanged, "Notch foreground");
        _foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND_EVENT, EVENT_SYSTEM_FOREGROUND_EVENT, IntPtr.Zero, _foregroundProc, 0, 0, WINEVENT_OUTOFCONTEXT);
        _desktopInFront = IsDesktopWindow(GetForegroundWindow());
    }

    private void StopDesktopWatch()
    {
        if (_foregroundHook != IntPtr.Zero)
        {
            UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }
        _foregroundProc = null;
    }

    private void OnForegroundChanged(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        bool desktop = IsDesktopWindow(hwnd);
        // DockHub's own windows (the dock, the notch, a menu) keep whatever was decided before.
        if (desktop && IsOwnWindow(hwnd)) return;
        if (desktop == _desktopInFront) return;
        _desktopInFront = desktop;
        UpdateVisibility();
    }

    private static bool IsDesktopWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return true;
        if (IsOwnWindow(hwnd)) return true;
        return GetClassName(hwnd) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
    }

    private static readonly uint OwnProcessId = (uint)Environment.ProcessId;

    private static bool IsOwnWindow(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == OwnProcessId;
    }
}
