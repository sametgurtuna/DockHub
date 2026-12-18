using DockHub.Core.Diagnostics;
using DockHub.Core.Media;
using Windows.Devices.Enumeration;
using Windows.Media.Devices;
using Windows.System.Power;

namespace DockHub.Platform;

/// <summary>
/// Devices and power, told to the notch (a port of 1.x's DeviceNoticeSource without its WPF parts): USB devices plugged
/// in or out, paired Bluetooth devices connecting or leaving, audio outputs appearing or becoming the default, the
/// laptop's charger, its battery running low and battery saver. Everything is event driven (device watchers, WinRT's
/// power events); events arrive on WinRT's threads and are handed to <c>post</c> (the UI thread). What is already
/// there when it starts is never told.
/// </summary>
public sealed class DeviceNoticeSource(Action<Action> post)
{
    private const string UsbDeviceInterface = "{A5DCBF10-6530-11D2-901F-00C04FB951ED}";
    private const string BluetoothClassicProtocol = "{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}";
    private const string BluetoothLeProtocol = "{bb7bb05e-5972-42b5-94fc-76eaa7084d49}";
    private const string ContainerIdProperty = "System.Devices.ContainerId";
    private const string AepContainerIdProperty = "System.Devices.Aep.ContainerId";
    private const string ConnectedProperty = "System.Devices.Aep.IsConnected";
    private const string CategoryIdsProperty = "System.Devices.CategoryIds";
    private const string FormFactorProperty = "{1da5d803-d492-4edd-8c23-e0c0ffee7f0e} 0"; // PKEY_AudioEndpoint_FormFactor

    /// <summary>The container of everything built into the computer.</summary>
    private static readonly Guid LocalMachineContainer = new("00000000-0000-0000-FFFF-FFFFFFFFFFFF");

    /// <summary>Headphones on a Bluetooth radio are told by the Bluetooth notice a moment before their audio output.</summary>
    private static readonly TimeSpan OutputAfterDevice = TimeSpan.FromSeconds(3);

    private readonly NoticeThrottle _throttle = new();
    private readonly Dictionary<string, Guid> _usbContainers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, (string Name, string Glyph)> _containerNames = [];
    private readonly Dictionary<string, (string Name, bool Connected, Guid? Container)> _bluetooth = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Name, bool Headphones, DateTimeOffset Added)> _outputs = new(StringComparer.OrdinalIgnoreCase);

    private DeviceWatcher? _usbWatcher, _classicWatcher, _leWatcher, _outputWatcher;
    private bool _usbReady, _classicReady, _leReady, _outputsReady;
    private string? _defaultOutput;
    private bool _hasBattery, _plugged, _saver;
    private int? _percent;
    private bool _running;

    /// <summary>Raised on the UI thread.</summary>
    public event Action<DeviceNotice>? Notice;

    /// <summary>The names of a device Windows gives none (set by the app, in its language).</summary>
    public string UsbName { get; set; } = "USB device";

    public string BluetoothName { get; set; } = "Bluetooth device";

    public bool Running => _running;

    public void Start()
    {
        if (_running) return;
        _running = true;

        _usbWatcher = StartWatcher(
            $"System.Devices.InterfaceClassGuid:=\"{UsbDeviceInterface}\" AND System.Devices.InterfaceEnabled:=System.StructuredQueryType.Boolean#True",
            new[] { ContainerIdProperty }, DeviceInformationKind.DeviceInterface,
            OnUsbAdded, OnUsbRemoved, null, () => _usbReady = true);
        _classicWatcher = StartBluetoothWatcher(BluetoothClassicProtocol, () => _classicReady = true);
        _leWatcher = StartBluetoothWatcher(BluetoothLeProtocol, () => _leReady = true);
        _outputWatcher = StartWatcher(MediaDevice.GetAudioRenderSelector(), new[] { FormFactorProperty }, DeviceInformationKind.DeviceInterface,
            OnOutputAdded, update => _outputs.Remove(update.Id), null, () => _outputsReady = true);
        try
        {
            _defaultOutput = MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default);
            MediaDevice.DefaultAudioRenderDeviceChanged += OnDefaultOutputChanged;
        }
        catch (Exception e)
        {
            Log.Info("device notices, audio outputs: " + e.Message.Split('\n')[0].Trim());
        }
        try
        {
            _hasBattery = PowerManager.BatteryStatus != BatteryStatus.NotPresent;
            _plugged = PowerManager.PowerSupplyStatus != PowerSupplyStatus.NotPresent;
            _percent = _hasBattery ? PowerManager.RemainingChargePercent : null;
            _saver = PowerManager.EnergySaverStatus == EnergySaverStatus.On;
            PowerManager.PowerSupplyStatusChanged += OnSupplyChanged;
            PowerManager.RemainingChargePercentChanged += OnPercentChanged;
            PowerManager.EnergySaverStatusChanged += OnSaverChanged;
        }
        catch (Exception e)
        {
            Log.Info("device notices, power: " + e.Message.Split('\n')[0].Trim());
        }
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        try
        {
            MediaDevice.DefaultAudioRenderDeviceChanged -= OnDefaultOutputChanged;
            PowerManager.PowerSupplyStatusChanged -= OnSupplyChanged;
            PowerManager.RemainingChargePercentChanged -= OnPercentChanged;
            PowerManager.EnergySaverStatusChanged -= OnSaverChanged;
        }
        catch (Exception e)
        {
            Log.Info("device notices, stop: " + e.Message.Split('\n')[0].Trim());
        }
        StopWatcher(ref _usbWatcher);
        StopWatcher(ref _classicWatcher);
        StopWatcher(ref _leWatcher);
        StopWatcher(ref _outputWatcher);
        _usbReady = _classicReady = _leReady = _outputsReady = false;
        _usbContainers.Clear();
        _bluetooth.Clear();
        _outputs.Clear();
    }

    private void Emit(DeviceNotice notice)
    {
        if (!_running || !_throttle.Allow(notice.Key)) return;
        Notice?.Invoke(notice);
    }

    /// <summary>A notice as a device would make it (measurement: the CI machine plugs nothing in).</summary>
    public void Simulate(DeviceNotice notice) => Notice?.Invoke(notice);

    // ---------------------------------------------------------------- USB

    private void OnUsbAdded(DeviceInformation info)
    {
        if (!info.Properties.TryGetValue(ContainerIdProperty, out var value) || value is not Guid container) return;
        _usbContainers[info.Id] = container;
        // The first pass lists what is already plugged in: nothing to tell.
        if (_usbReady && container != LocalMachineContainer) _ = AnnounceUsbAsync(container, connected: true);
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
        if (!_containerNames.TryGetValue(container, out var known))
        {
            known = (UsbName, DeviceGlyphs.Other);
            try
            {
                var device = await DeviceInformation.CreateFromIdAsync(container.ToString("B"), new[] { CategoryIdsProperty }, DeviceInformationKind.DeviceContainer);
                if (device is not null && !string.IsNullOrWhiteSpace(device.Name))
                {
                    var categories = device.Properties.TryGetValue(CategoryIdsProperty, out var ids) && ids is string[] list ? list : null;
                    known = (device.Name, DeviceGlyphs.For(device.Name, categories));
                }
            }
            catch (Exception e)
            {
                Log.Info("device notices, USB name: " + e.Message.Split('\n')[0].Trim());
            }
            _containerNames[container] = known;
        }
        Emit(new DeviceNotice(connected ? NoticeKind.Connected : NoticeKind.Disconnected, $"device:{container}:{connected}", known.Glyph, known.Name));
    }

    // ---------------------------------------------------------------- Bluetooth

    private DeviceWatcher? StartBluetoothWatcher(string protocol, Action ready) => StartWatcher(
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
        string name = string.IsNullOrWhiteSpace(device.Name) ? BluetoothName : device.Name;
        string key = device.Container is { } container ? container.ToString() : name;
        Emit(new DeviceNotice(connected ? NoticeKind.Connected : NoticeKind.Disconnected, $"device:{key}:{connected}", DeviceGlyphs.For(name), name));
    }

    // ---------------------------------------------------------------- Audio outputs

    private void OnOutputAdded(DeviceInformation info)
    {
        bool headphones = info.Properties.TryGetValue(FormFactorProperty, out var value) && value is uint form && form is 3 or 5;
        _outputs[info.Id] = (info.Name, headphones, DateTimeOffset.UtcNow);
        if (!_outputsReady || _throttle.JustTold(OutputAfterDevice)) return;
        Emit(new DeviceNotice(NoticeKind.Connected, $"output:{info.Id}", DeviceGlyphs.Output(info.Name, headphones), info.Name));
    }

    private void OnDefaultOutputChanged(object? sender, DefaultAudioRenderDeviceChangedEventArgs args)
    {
        if (args.Role != AudioDeviceRole.Default) return;
        string id = args.Id;
        post(() =>
        {
            if (!_running || string.IsNullOrEmpty(id) || string.Equals(id, _defaultOutput, StringComparison.OrdinalIgnoreCase)) return;
            bool first = _defaultOutput is null;
            _defaultOutput = id;
            if (first || !_outputs.TryGetValue(id, out var output)) return;
            // A device that just came, after its own notice: that one said enough.
            bool justAdded = DateTimeOffset.UtcNow - output.Added < OutputAfterDevice;
            if (justAdded && _throttle.JustTold(OutputAfterDevice)) return;
            Emit(new DeviceNotice(NoticeKind.Output, $"default:{id}", DeviceGlyphs.Output(output.Name, output.Headphones), output.Name));
        });
    }

    // ---------------------------------------------------------------- Power

    private void OnSupplyChanged(object? sender, object args) => post(() =>
    {
        if (!_running || !_hasBattery) return;
        bool plugged = PowerManager.PowerSupplyStatus != PowerSupplyStatus.NotPresent;
        if (plugged == _plugged) return;
        _plugged = plugged;
        int percent = PowerManager.RemainingChargePercent;
        // Windows estimates the time left a little after the charger comes out; it is told when already known.
        TimeSpan? left = !plugged && PowerManager.RemainingDischargeTime is { } time && time > TimeSpan.Zero && time < TimeSpan.FromDays(2) ? time : null;
        Emit(new DeviceNotice(plugged ? NoticeKind.Charging : NoticeKind.OnBattery, $"power:{plugged}", BatteryNotices.Glyph(percent, plugged), "", percent, left));
    });

    private void OnPercentChanged(object? sender, object args) => post(() =>
    {
        if (!_running || !_hasBattery) return;
        int? before = _percent;
        int percent = PowerManager.RemainingChargePercent;
        _percent = percent;
        bool onBattery = PowerManager.PowerSupplyStatus == PowerSupplyStatus.NotPresent;
        if (BatteryNotices.LowCrossed(before, percent, onBattery) is not { } threshold) return;
        TimeSpan? left = PowerManager.RemainingDischargeTime is { } time && time > TimeSpan.Zero && time < TimeSpan.FromDays(2) ? time : null;
        Emit(new DeviceNotice(NoticeKind.BatteryLow, $"battery-low:{threshold}", BatteryNotices.LowGlyph(threshold), "", percent, left));
    });

    private void OnSaverChanged(object? sender, object args) => post(() =>
    {
        if (!_running) return;
        bool saver = PowerManager.EnergySaverStatus == EnergySaverStatus.On;
        if (saver == _saver) return;
        _saver = saver;
        int? percent = _hasBattery ? PowerManager.RemainingChargePercent : null;
        Emit(new DeviceNotice(saver ? NoticeKind.SaverOn : NoticeKind.SaverOff, $"saver:{saver}", BatteryNotices.SaverGlyph(percent ?? 100), "", percent));
    });

    // ---------------------------------------------------------------- Watchers

    /// <summary>A device watcher whose events all run on the UI thread; null where Windows refuses it.</summary>
    private DeviceWatcher? StartWatcher(string aqs, string[] properties, DeviceInformationKind kind,
        Action<DeviceInformation> added, Action<DeviceInformationUpdate> removed, Action<DeviceInformationUpdate>? updated, Action ready)
    {
        try
        {
            var watcher = DeviceInformation.CreateWatcher(aqs, properties, kind);
            watcher.Added += (_, info) => post(() => { if (_running) added(info); });
            watcher.Removed += (_, update) => post(() => { if (_running) removed(update); });
            // Windows only reports changes to a watcher that also listens for updates.
            watcher.Updated += (_, update) => post(() => { if (_running) updated?.Invoke(update); });
            watcher.EnumerationCompleted += (_, _) => post(() => { if (_running) ready(); });
            watcher.Start();
            return watcher;
        }
        catch (Exception e)
        {
            Log.Info($"device watcher unavailable ({kind}): {e.Message.Split('\n')[0].Trim()}");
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
        catch (Exception e)
        {
            Log.Info("device watcher not stopped: " + e.Message.Split('\n')[0].Trim());
        }
    }

    /// <summary>What is being watched (measurement).</summary>
    public string Describe() =>
        $"usb {(_usbWatcher is null ? "off" : _usbReady ? "ready" : "starting")}, bluetooth {(_classicWatcher is null && _leWatcher is null ? "off" : _classicReady && _leReady ? "ready" : "starting")}, "
        + $"outputs {(_outputWatcher is null ? "off" : _outputsReady ? $"ready ({_outputs.Count})" : "starting")}, battery {(_hasBattery ? $"{_percent}%" : "none")}";
}
