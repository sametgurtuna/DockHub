using System.Windows.Threading;
using CustomDock.Core;
using CustomDock.Services;
using Microsoft.Win32;
using Windows.Devices.Enumeration;
using Forms = System.Windows.Forms;

namespace CustomDock.Notch;

/// <summary>A short notice for the notch: an icon, a title, a detail and an optional level (0-1).</summary>
internal sealed record DeviceNotice(string Glyph, string Title, string Detail, double? Level);

/// <summary>
/// Watches for devices coming and going and tells the notch: USB devices plugged in or out (a mouse on its charging
/// cable, a phone), Bluetooth devices connecting, headphones and other audio outputs, the laptop's charger, and
/// wireless devices DockHub can read a battery from starting to charge. Everything is event driven; the device
/// battery scan is the one the battery widget already uses.
/// </summary>
internal sealed class DeviceNoticeSource
{
    private const string UsbDeviceInterface = "{A5DCBF10-6530-11D2-901F-00C04FB951ED}";
    private const string BluetoothClassicProtocol = "{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}";
    private const string BluetoothLeProtocol = "{bb7bb05e-5972-42b5-94fc-76eaa7084d49}";
    private const string ContainerIdProperty = "System.Devices.ContainerId";
    private const string AepContainerIdProperty = "System.Devices.Aep.ContainerId";
    private const string ConnectedProperty = "System.Devices.Aep.IsConnected";
    private const string CategoryIdsProperty = "System.Devices.CategoryIds";

    /// <summary>The container of everything built into the computer.</summary>
    private static readonly Guid LocalMachineContainer = new("00000000-0000-0000-FFFF-FFFFFFFFFFFF");

    /// <summary>One device often shows up several times at once (interfaces, radios): one notice per this window.</summary>
    private static readonly TimeSpan SameDeviceWindow = TimeSpan.FromSeconds(4);

    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<string, DateTime> _recent = new();
    private readonly Dictionary<string, Guid> _usbContainers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, (string Name, string Glyph)> _containerNames = new();
    private readonly Dictionary<string, (string Name, bool Connected, Guid? Container)> _bluetooth = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _charging = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _devicePercent = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _audioOutputs = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _batteryRefresh;

    private DeviceWatcher? _usbWatcher;
    private DeviceWatcher? _classicWatcher;
    private DeviceWatcher? _leWatcher;
    private bool _usbReady, _classicReady, _leReady;
    private bool _batteryPrimed;
    private string? _defaultOutput;
    private Forms.PowerLineStatus? _powerLine;
    private int? _batteryPercent;
    private bool _batterySaver;
    private DateTime _lastNotice;
    private bool _running;

    public DeviceNoticeSource(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        // A device on its cable often only reports charging once it has been read again: read a moment after it appears.
        _batteryRefresh = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(2) };
        _batteryRefresh.Tick += (_, _) =>
        {
            _batteryRefresh.Stop();
            if (_running) AppServices.DeviceBattery.Refresh();
        };
    }

    /// <summary>Raised on the UI thread.</summary>
    public event Action<DeviceNotice>? Notice;

    public void Start()
    {
        if (_running) return;
        _running = true;

        var audio = AppServices.Audio;
        _defaultOutput = audio.DefaultDevice?.Id;
        _audioOutputs.Clear();
        foreach (var device in audio.Devices) _audioOutputs.Add(device.Id);
        audio.DevicesChanged += OnAudioDevicesChanged;

        _powerLine = ReadPowerLine();
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        var power = AppServices.PowerMode;
        power.EnsureStarted();
        _batteryPercent = power.BatteryPercent;
        _batterySaver = power.BatterySaver;
        power.Changed += OnPowerChanged;

        _batteryPrimed = false;
        _charging.Clear();
        _devicePercent.Clear();
        AppServices.DeviceBattery.Updated += OnBatteriesUpdated;

        _usbWatcher = StartWatcher(
            $"System.Devices.InterfaceClassGuid:=\"{UsbDeviceInterface}\" AND System.Devices.InterfaceEnabled:=System.StructuredQueryType.Boolean#True",
            new[] { ContainerIdProperty }, DeviceInformationKind.DeviceInterface,
            OnUsbAdded, OnUsbRemoved, null, () => _usbReady = true);
        _classicWatcher = StartBluetoothWatcher(BluetoothClassicProtocol, () => _classicReady = true);
        _leWatcher = StartBluetoothWatcher(BluetoothLeProtocol, () => _leReady = true);
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _batteryRefresh.Stop();
        AppServices.Audio.DevicesChanged -= OnAudioDevicesChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        AppServices.PowerMode.Changed -= OnPowerChanged;
        AppServices.DeviceBattery.Updated -= OnBatteriesUpdated;
        StopWatcher(ref _usbWatcher);
        StopWatcher(ref _classicWatcher);
        StopWatcher(ref _leWatcher);
        _usbReady = _classicReady = _leReady = false;
        _usbContainers.Clear();
        _bluetooth.Clear();
    }

    // ------------------------------------------------------------------ Notices

    private void Emit(string key, DeviceNotice notice)
    {
        if (!_running) return;
        var now = DateTime.UtcNow;
        if (_recent.TryGetValue(key, out var last) && now - last < SameDeviceWindow) return;
        _recent[key] = now;
        foreach (var stale in _recent.Where(pair => now - pair.Value > TimeSpan.FromMinutes(1)).Select(pair => pair.Key).ToList())
            _recent.Remove(stale);
        _lastNotice = now;
        Notice?.Invoke(notice);
    }

    private static string GlyphFor(string name, IEnumerable<string>? categories = null)
    {
        string all = name + " " + string.Join(" ", categories ?? Array.Empty<string>());
        bool Has(params string[] words) => words.Any(w => all.Contains(w, StringComparison.OrdinalIgnoreCase));
        if (Has("phone", "iphone", "galaxy", "pixel", "xiaomi", "redmi", "oneplus", "huawei", "telefon")) return "";
        if (Has("tablet", "ipad")) return "";
        if (Has("storage", "disk", "drive", "flash", "ssd")) return "";
        return BatteryDeviceInfo.GuessKind(all) switch
        {
            BatteryDeviceKind.Mouse => "",
            BatteryDeviceKind.Keyboard => "",
            BatteryDeviceKind.Headset => "",
            BatteryDeviceKind.Controller => "",
            _ => Has("speaker", "audio", "sound") ? "" : "",
        };
    }

    // ------------------------------------------------------------------ USB

    private void OnUsbAdded(DeviceInformation info)
    {
        if (info.Properties.TryGetValue(ContainerIdProperty, out var value) && value is Guid container)
        {
            _usbContainers[info.Id] = container;
            // The first pass lists what is already plugged in: nothing to tell.
            if (_usbReady && container != LocalMachineContainer) _ = AnnounceUsbAsync(container, connected: true);
        }
    }

    private void OnUsbRemoved(DeviceInformationUpdate update)
    {
        if (!_usbContainers.Remove(update.Id, out var container)) return;
        if (!_usbReady || container == LocalMachineContainer) return;
        // A device with several interfaces is gone once the last one goes.
        if (_usbContainers.ContainsValue(container)) return;
        _ = AnnounceUsbAsync(container, connected: false);
    }

    private async Task AnnounceUsbAsync(Guid container, bool connected)
    {
        if (connected) _batteryRefresh.Start();
        if (!_containerNames.TryGetValue(container, out var known))
        {
            known = (L.T("USB device"), "");
            try
            {
                var device = await DeviceInformation.CreateFromIdAsync(container.ToString("B"), new[] { CategoryIdsProperty }, DeviceInformationKind.DeviceContainer).AsTask();
                if (device is not null && !string.IsNullOrWhiteSpace(device.Name))
                {
                    var categories = device.Properties.TryGetValue(CategoryIdsProperty, out var ids) && ids is string[] list ? list : null;
                    known = (device.Name, GlyphFor(device.Name, categories));
                }
            }
            catch (Exception ex)
            {
                Log.Debug($"USB device name could not be read: {ex.Message}");
            }
            _containerNames[container] = known;
        }
        Emit($"device:{container}:{connected}", new DeviceNotice(known.Glyph, connected ? L.T("Connected") : L.T("Disconnected"), known.Name, null));
    }

    // ------------------------------------------------------------------ Bluetooth

    private DeviceWatcher? StartBluetoothWatcher(string protocol, Action ready)
        => StartWatcher(
            $"System.Devices.Aep.ProtocolId:=\"{protocol}\" AND System.Devices.Aep.IsPaired:=System.StructuredQueryType.Boolean#True",
            new[] { ConnectedProperty, AepContainerIdProperty }, DeviceInformationKind.AssociationEndpoint,
            OnBluetoothAdded, update => _bluetooth.Remove(update.Id), OnBluetoothUpdated, ready);

    private void OnBluetoothAdded(DeviceInformation info)
    {
        bool connected = info.Properties.TryGetValue(ConnectedProperty, out var value) && value is true;
        Guid? container = info.Properties.TryGetValue(AepContainerIdProperty, out var id) && id is Guid guid ? guid : null;
        _bluetooth[info.Id] = (info.Name, connected, container);
    }

    private void OnBluetoothUpdated(DeviceInformationUpdate update)
    {
        if (!_bluetooth.TryGetValue(update.Id, out var device)) return;
        if (!update.Properties.TryGetValue(ConnectedProperty, out var value) || value is not bool connected) return;
        if (connected == device.Connected) return;
        _bluetooth[update.Id] = (device.Name, connected, device.Container);
        if (!_classicReady || !_leReady) return;
        string name = string.IsNullOrWhiteSpace(device.Name) ? L.T("Bluetooth Device") : device.Name;
        string key = device.Container is { } container ? container.ToString() : name;
        Emit($"device:{key}:{connected}", new DeviceNotice(GlyphFor(name), connected ? L.T("Connected") : L.T("Disconnected"), name, null));
        if (connected) _batteryRefresh.Start();
    }

    // ------------------------------------------------------------------ Batteries of wireless devices

    private void OnBatteriesUpdated(object? sender, EventArgs e)
    {
        if (!_running) return;
        var devices = AppServices.DeviceBattery.Devices;
        foreach (var device in devices)
        {
            bool known = _charging.TryGetValue(device.Id, out bool wasCharging);
            _charging[device.Id] = device.IsCharging;
            // A device that starts charging, or one that appears on its cable already charging.
            if (_batteryPrimed && device.IsCharging && (!known || !wasCharging))
                Emit($"charging:{device.Id}", new DeviceNotice(device.BatteryPercent >= 95 ? "" : "",
                    L.T("Charging"), $"{device.Name} · {device.FormattedPercent}", device.BatteryPercent / 100.0));

            // Headphones, a mouse or a keyboard running low: once at each level on the way down.
            int? before = _devicePercent.TryGetValue(device.Id, out int last) ? last : null;
            _devicePercent[device.Id] = device.BatteryPercent;
            if (BatteryNotices.LowCrossed(before, device.BatteryPercent, !device.IsCharging, BatteryNotices.DeviceLowLevels) is not null)
                Emit($"low:{device.Id}", new DeviceNotice(GlyphFor(device.Name), L.T("Battery low"),
                    $"{device.Name} · {device.FormattedPercent}", device.BatteryPercent / 100.0));
        }
        _batteryPrimed = true;
    }

    // ------------------------------------------------------------------ Audio outputs

    private void OnAudioDevicesChanged(object? sender, EventArgs e)
    {
        if (!_running) return;
        var audio = AppServices.Audio;
        var added = audio.Devices.Where(d => !_audioOutputs.Contains(d.Id)).ToList();
        _audioOutputs.Clear();
        foreach (var device in audio.Devices) _audioOutputs.Add(device.Id);

        var output = audio.DefaultDevice;
        bool defaultChanged = output is not null && _defaultOutput is not null && output.Id != _defaultOutput;
        if (output is not null) _defaultOutput = output.Id;

        // Headphones on a Bluetooth radio are told by the Bluetooth notice a moment earlier.
        bool justTold = DateTime.UtcNow - _lastNotice < TimeSpan.FromSeconds(3);
        if (defaultChanged && output is not null)
        {
            if (!(justTold && added.Any(d => d.Id == output.Id)))
                Emit($"output:{output.Id}", new DeviceNotice(output.IsHeadphone ? "" : "", L.T("Output device"), output.Name, null));
            return;
        }
        if (justTold) return;
        foreach (var device in added)
            Emit($"output:{device.Id}", new DeviceNotice(device.IsHeadphone ? "" : "", L.T("Connected"), device.Name, null));
    }

    // ------------------------------------------------------------------ Laptop charger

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
        _dispatcher.BeginInvoke(() =>
        {
            if (!_running) return;
            var line = ReadPowerLine();
            if (line is null || line == _powerLine) return;
            bool first = _powerLine is null;
            _powerLine = line;
            if (first) return;
            var status = Forms.SystemInformation.PowerStatus;
            int percent = (int)Math.Round(Math.Clamp(status.BatteryLifePercent, 0f, 1f) * 100);
            bool charging = line == Forms.PowerLineStatus.Online;
            string glyph = charging ? (percent >= 95 ? "" : "") : (percent >= 95 ? "" : "");
            // Windows estimates the time left a little after the charger comes out; it is shown when already known.
            TimeSpan? left = !charging && status.BatteryLifeRemaining > 0 ? TimeSpan.FromSeconds(status.BatteryLifeRemaining) : null;
            string detail = left is { } time ? $"{percent}% · {L.T("about {0} left", BatteryNotices.Duration(time))}" : $"{percent}%";
            Emit($"power:{charging}", new DeviceNotice(glyph, charging ? L.T("Charging") : L.T("On battery"), detail, percent / 100.0));
        });
    }

    /// <summary>The laptop's battery running low (20% and 10%) and battery saver turning on or off.</summary>
    private void OnPowerChanged()
    {
        if (!_running) return;
        var power = AppServices.PowerMode;
        int? before = _batteryPercent;
        bool saverBefore = _batterySaver;
        _batteryPercent = power.BatteryPercent;
        _batterySaver = power.BatterySaver;
        if (!power.HasBattery || power.BatteryPercent is not { } percent) return;

        if (BatteryNotices.LowCrossed(before, percent, power.OnBattery) is { } threshold)
        {
            string detail = power.BatteryTimeLeft is { } left
                ? $"{percent}% · {L.T("about {0} left", BatteryNotices.Duration(left))}"
                : $"{percent}%";
            Emit($"battery-low:{threshold}", new DeviceNotice(threshold <= 10 ? "\uE851" : "\uE852", L.T("Battery low"), detail, percent / 100.0));
        }
        if (power.BatterySaver != saverBefore)
        {
            string glyph = char.ConvertFromUtf32(0xEBB6 + Math.Clamp(percent / 10, 0, 10));
            Emit($"saver:{power.BatterySaver}", new DeviceNotice(glyph,
                L.T(power.BatterySaver ? "Battery saver on" : "Battery saver off"), $"{percent}%", percent / 100.0));
        }
    }

    // ------------------------------------------------------------------ Watchers

    /// <summary>A device watcher whose events all run on the UI thread; null where Windows refuses it.</summary>
    private DeviceWatcher? StartWatcher(string aqs, string[] properties, DeviceInformationKind kind,
        Action<DeviceInformation> added, Action<DeviceInformationUpdate> removed, Action<DeviceInformationUpdate>? updated, Action ready)
    {
        try
        {
            var watcher = DeviceInformation.CreateWatcher(aqs, properties, kind);
            watcher.Added += (_, info) => _dispatcher.BeginInvoke(() => { if (_running) added(info); });
            watcher.Removed += (_, update) => _dispatcher.BeginInvoke(() => { if (_running) removed(update); });
            // Windows only reports changes to a watcher that also listens for updates.
            watcher.Updated += (_, update) => _dispatcher.BeginInvoke(() => { if (_running) updated?.Invoke(update); });
            watcher.EnumerationCompleted += (_, _) => _dispatcher.BeginInvoke(() => { if (_running) ready(); });
            watcher.Start();
            return watcher;
        }
        catch (Exception ex)
        {
            Log.Debug($"Device watcher unavailable ({kind}): {ex.Message}");
            return null;
        }
    }

    private static void StopWatcher(ref DeviceWatcher? watcher)
    {
        var stopping = watcher;
        watcher = null;
        if (stopping is null) return;
        try
        {
            if (stopping.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) stopping.Stop();
        }
        catch (Exception ex)
        {
            Log.Debug($"Device watcher could not be stopped: {ex.Message}");
        }
    }
}

/// <summary>The rules of the laptop battery notices, apart so they can be tested.</summary>
internal static class BatteryNotices
{
    /// <summary>The levels that get a notice on the way down.</summary>
    public static readonly int[] LowLevels = { 20, 10 };

    /// <summary>
    /// The level the battery just fell to or below while on battery, the lowest when it passed several at once; null
    /// when it passed none (charging, rising, or the first reading).
    /// </summary>
    /// <summary>The levels a wireless device (headphones, mouse, keyboard) gets a notice at on the way down.</summary>
    public static readonly int[] DeviceLowLevels = { 15, 5 };

    public static int? LowCrossed(int? before, int now, bool onBattery) => LowCrossed(before, now, onBattery, LowLevels);

    public static int? LowCrossed(int? before, int now, bool onBattery, IReadOnlyList<int> levels)
    {
        if (!onBattery || before is not { } previous || now >= previous) return null;
        int? crossed = null;
        foreach (int level in levels)
            if (previous > level && now <= level) crossed = crossed is null ? level : Math.Min(crossed.Value, level);
        return crossed;
    }

    public static string Duration(TimeSpan time)
        => time.TotalHours >= 1 ? L.T("{0} h {1} min", (int)time.TotalHours, time.Minutes) : L.T("{0} min", Math.Max(1, time.Minutes));
}
