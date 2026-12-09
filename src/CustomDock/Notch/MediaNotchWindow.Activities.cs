using System.Management;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Services;
using Microsoft.Win32;
using static CustomDock.Native.NativeMethods;
using Forms = System.Windows.Forms;

namespace CustomDock.Notch;

/// <summary>
/// Short notices in the notch's compact size (volume, brightness, audio device, charging), and the rule that shows the
/// media part only while the desktop is in front.
/// </summary>
public sealed partial class MediaNotchWindow
{
    /// <summary>A notice: an icon, a title and a detail, and an optional level (0-1) drawn as a bar.</summary>
    private sealed record Activity(string Glyph, string Title, string Detail, double? Level);

    private static readonly TimeSpan ActivityDuration = TimeSpan.FromSeconds(1.8);

    private Activity? _activity;
    private TextBlock _activityIcon = null!;
    private TextBlock _activityTitle = null!;
    private TextBlock _activityDetail = null!;
    private Border _activityTrack = null!;
    private Border _activityFill = null!;
    private readonly DispatcherTimer _activityTimer = new() { Interval = ActivityDuration };

    private (int Percent, bool Muted)? _lastVolume;
    private string? _lastDeviceId;
    private Forms.PowerLineStatus? _lastPowerLine;
    private ManagementEventWatcher? _brightnessWatcher;
    private bool _activitiesStarted;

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
        _activityTimer.Tick += (_, _) => EndActivity(animate: true);
        return Columns(new Thickness(10, 0, 18, 0), _activityIcon, texts, _activityTrack);
    }

    private void RenderActivity(Activity activity)
    {
        _activityIcon.Text = activity.Glyph;
        _activityTitle.Text = activity.Title;
        _activityDetail.Text = activity.Detail;
        _activityDetail.Visibility = string.IsNullOrEmpty(activity.Detail) ? Visibility.Collapsed : Visibility.Visible;
        _activityTrack.Visibility = activity.Level is null ? Visibility.Collapsed : Visibility.Visible;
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

    /// <summary>
    /// Shows a notice for a moment. Notices are off with their setting unless <paramref name="force"/> (the user turned
    /// the wheel on the notch itself), and never over a full screen app.
    /// </summary>
    private void ShowActivity(Activity activity, bool force = false)
    {
        if (_closing || _fullscreen) return;
        if (!force && AppServices.Config.MediaNotchNoActivities) return;
        bool wasShown = _activity is not null;
        RenderActivity(activity);
        _activity = activity;
        _activityTimer.Stop();
        _activityTimer.Start();
        _hoverTimer.Stop();
        if (!IsVisible) UpdateVisibility();
        else if (!wasShown) ApplyView(animate: true);
    }

    private void EndActivity(bool animate)
    {
        _activityTimer.Stop();
        if (_activity is null) return;
        _activity = null;
        if (!IsVisible) return;
        // Back to what the media part showed; the pointer over the pill keeps it open.
        if (_state == NotchState.Collapsed && _pill.IsMouseOver) _state = NotchState.Compact;
        if (MediaWanted && !_fullscreen) ApplyView(animate);
        else UpdateVisibility();
    }

    // ------------------------------------------------------------------ Sources

    private void StartActivities()
    {
        if (_activitiesStarted) return;
        _activitiesStarted = true;
        var audio = AppServices.Audio;
        _lastVolume = (audio.VolumePercent, audio.IsMuted);
        _lastDeviceId = audio.DefaultDevice?.Id;
        audio.VolumeChanged += OnSystemVolumeChanged;
        audio.DevicesChanged += OnAudioDevicesChanged;

        _lastPowerLine = ReadPowerLine();
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        StartBrightnessWatch();
    }

    private void StopActivities()
    {
        _activityTimer.Stop();
        if (!_activitiesStarted) return;
        _activitiesStarted = false;
        AppServices.Audio.VolumeChanged -= OnSystemVolumeChanged;
        AppServices.Audio.DevicesChanged -= OnAudioDevicesChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        StopBrightnessWatch();
    }

    /// <summary>The volume notice; also used by the wheel on the notch, with the app it changed.</summary>
    private void ShowVolumeNotice(int percent, bool muted, string app, bool force)
    {
        string glyph = muted || percent == 0 ? "" : percent < 34 ? "" : percent < 67 ? "" : "";
        string detail = muted ? L.T("Muted") : $"{percent}%";
        string title = string.IsNullOrWhiteSpace(app) ? L.T("Volume") : app;
        ShowActivity(new Activity(glyph, title, detail, muted ? 0 : percent / 100.0), force);
    }

    private void OnSystemVolumeChanged(object? sender, EventArgs e)
    {
        var audio = AppServices.Audio;
        var now = (audio.VolumePercent, audio.IsMuted);
        if (_lastVolume == now) return;
        _lastVolume = now;
        // The open notch shows the volume in its own row; a notice would cover the controls.
        if (IsVisible && _activity is null && _state == NotchState.Expanded)
        {
            ReadVolume();
            return;
        }
        ShowVolumeNotice(now.VolumePercent, now.IsMuted, "", force: false);
    }

    private void OnAudioDevicesChanged(object? sender, EventArgs e)
    {
        var device = AppServices.Audio.DefaultDevice;
        if (device is null || device.Id == _lastDeviceId) return;
        bool first = _lastDeviceId is null;
        _lastDeviceId = device.Id;
        if (first) return;
        ShowActivity(new Activity(device.IsHeadphone ? "" : "", L.T("Output device"), device.Name, null));
    }

    private static Forms.PowerLineStatus? ReadPowerLine()
    {
        try
        {
            var status = Forms.SystemInformation.PowerStatus;
            // Desktops have no battery: nothing to tell.
            if (status.BatteryChargeStatus.HasFlag(Forms.BatteryChargeStatus.NoSystemBattery)) return null;
            return status.PowerLineStatus == Forms.PowerLineStatus.Unknown ? null : status.PowerLineStatus;
        }
        catch { return null; }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.StatusChange) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_closing) return;
            var line = ReadPowerLine();
            if (line is null || line == _lastPowerLine) return;
            bool first = _lastPowerLine is null;
            _lastPowerLine = line;
            if (first) return;
            float charge = Forms.SystemInformation.PowerStatus.BatteryLifePercent;
            int percent = (int)Math.Round(Math.Clamp(charge, 0, 1) * 100);
            bool charging = line == Forms.PowerLineStatus.Online;
            string glyph = charging ? (percent >= 95 ? "" : "") : (percent >= 95 ? "" : "");
            ShowActivity(new Activity(glyph, charging ? L.T("Charging") : L.T("On battery"), $"{percent}%", percent / 100.0));
        });
    }

    /// <summary>Laptop panels report brightness keys through WMI; external screens do not, and then nothing is shown.</summary>
    private void StartBrightnessWatch()
    {
        try
        {
            var watcher = new ManagementEventWatcher(new ManagementScope(@"root\WMI"), new EventQuery("SELECT * FROM WmiMonitorBrightnessEvent"));
            watcher.EventArrived += OnBrightnessEvent;
            watcher.Start();
            _brightnessWatcher = watcher;
        }
        catch (Exception ex)
        {
            Log.Debug($"Notch brightness watch unavailable: {ex.Message}");
            _brightnessWatcher = null;
        }
    }

    private void StopBrightnessWatch()
    {
        var watcher = _brightnessWatcher;
        _brightnessWatcher = null;
        if (watcher is null) return;
        try
        {
            watcher.EventArrived -= OnBrightnessEvent;
            watcher.Stop();
            watcher.Dispose();
        }
        catch { }
    }

    private void OnBrightnessEvent(object sender, EventArrivedEventArgs e)
    {
        int percent;
        try { percent = Convert.ToInt32(e.NewEvent["Brightness"]); }
        catch { return; }
        Dispatcher.BeginInvoke(() =>
        {
            if (_closing) return;
            ShowActivity(new Activity("", L.T("Brightness"), $"{percent}%", Math.Clamp(percent, 0, 100) / 100.0));
        });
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
        _foregroundProc = OnForegroundChanged;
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
