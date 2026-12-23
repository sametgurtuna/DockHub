using DockHub.Core.Diagnostics;
using DockHub.Core.Power;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Storage.Streams;

namespace DockHub.Platform;

/// <summary>
/// Connected devices with a battery level: 1.x's readers for wireless receivers and controllers, then Bluetooth as 1.x reads it: the level on the association endpoint,
/// else the one Windows keeps on the device node (what Settings shows), else the Low Energy Battery Service itself.
/// </summary>
public static class DeviceBatteries
{
    private const string ClassicProtocol = "{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}";
    private const string LeProtocol = "{bb7bb05e-5972-42b5-94fc-76eaa7084d49}";
    private const string BluetoothClass = "{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}";

    /// <summary>DEVPKEY_Bluetooth_Battery.</summary>
    private const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
    private const string AddressKey = "System.Devices.Aep.DeviceAddress";
    private const string ConnectedKey = "System.Devices.Aep.IsConnected";

    private static readonly Dictionary<string, DateTime> GattSkipUntil = [];

    private sealed record Connected(string Address, string Name, string AepId, bool LowEnergy, int? Level);

    /// <summary>Everything that reports a level. <paramref name="root"/> is DockHub's folder (its battery-devices.json adds receivers).</summary>
    public static async Task<IReadOnlyList<BatteryDevice>> ScanAsync(string root, string language)
    {
        CustomDock.Core.AppPaths.Root = root;
        CustomDock.Core.L.Code = language;
        var all = new List<BatteryDevice>();
        try
        {
            all.AddRange(CustomDock.Services.DeviceBatteryService.ScanHardware().Select(d =>
                new BatteryDevice(d.Id, d.Name, Math.Clamp(d.BatteryPercent, 0, 100), d.IsCharging, (BatteryDeviceKind)(int)d.Kind)));
        }
        catch (Exception e)
        {
            Log.Warn("device batteries (receivers): " + e.Message.Split('\n')[0].Trim());
        }
        // A controller read above is not listed a second time.
        foreach (var device in await BluetoothAsync().ConfigureAwait(false))
            if (!all.Any(d => d.Name.Equals(device.Name, StringComparison.OrdinalIgnoreCase))) all.Add(device);
        return all;
    }

    private static async Task<IReadOnlyList<BatteryDevice>> BluetoothAsync()
    {
        var connected = new Dictionary<string, Connected>(StringComparer.OrdinalIgnoreCase);
        await Add(connected, ClassicProtocol, lowEnergy: false).ConfigureAwait(false);
        await Add(connected, LeProtocol, lowEnergy: true).ConfigureAwait(false);
        var result = new List<BatteryDevice>();
        if (connected.Count == 0) return result;
        Dictionary<string, int>? nodes = null;
        foreach (var device in connected.Values)
        {
            int? level = device.Level;
            if (level is null)
            {
                nodes ??= await NodeLevels().ConfigureAwait(false);
                if (nodes.TryGetValue(device.Address, out int stored)) level = stored;
            }
            if (level is null && device.LowEnergy) level = await Gatt(device).ConfigureAwait(false);
            if (level is >= 0 and <= 100) result.Add(new BatteryDevice("bt-" + device.Address, device.Name, level.Value, false));
        }
        return result.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static async Task Add(Dictionary<string, Connected> into, string protocol, bool lowEnergy)
    {
        try
        {
            string aqs = $"System.Devices.Aep.ProtocolId:=\"{protocol}\" AND {ConnectedKey}:=System.StructuredQueryType.Boolean#True";
            var endpoints = await DeviceInformation.FindAllAsync(aqs, new[] { ConnectedKey, AddressKey, BatteryKey }, DeviceInformationKind.AssociationEndpoint).AsTask().ConfigureAwait(false);
            foreach (var e in endpoints)
            {
                string? address = BluetoothAddress.Normalize(Value(e, AddressKey)) ?? BluetoothAddress.Parse(e.Id);
                if (address is null) continue;
                int? level = Level(Value(e, BatteryKey));
                string name = string.IsNullOrWhiteSpace(e.Name) ? "Bluetooth" : e.Name;
                // A dual-mode device shows on both radios: keep the one with a level, else the Low Energy one.
                if (into.TryGetValue(address, out var had) && !(had.Level is null && (level is not null || lowEnergy && !had.LowEnergy))) continue;
                into[address] = new Connected(address, name, e.Id, lowEnergy, level);
            }
        }
        catch (Exception e)
        {
            Log.Warn("device batteries: " + e.Message.Split('\n')[0].Trim());
        }
    }

    private static async Task<Dictionary<string, int>> NodeLevels()
    {
        var levels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var nodes = await DeviceInformation.FindAllAsync($"System.Devices.ClassGuid:=\"{BluetoothClass}\"", new[] { BatteryKey }, DeviceInformationKind.Device).AsTask().ConfigureAwait(false);
            foreach (var node in nodes)
                if (Level(Value(node, BatteryKey)) is { } level && BluetoothAddress.Parse(node.Id) is { } address) levels.TryAdd(address, level);
        }
        catch (Exception e)
        {
            Log.Warn("device battery nodes: " + e.Message.Split('\n')[0].Trim());
        }
        return levels;
    }

    /// <summary>The standard Battery Level characteristic (0x2A19); a device without one isn't asked again for ten minutes.</summary>
    private static async Task<int?> Gatt(Connected device)
    {
        lock (GattSkipUntil)
            if (GattSkipUntil.TryGetValue(device.Address, out var until) && DateTime.UtcNow < until) return null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try
        {
            using var le = await BluetoothLEDevice.FromIdAsync(device.AepId).AsTask(timeout.Token).ConfigureAwait(false);
            if (le is null) return Skip(device);
            var services = await le.GetGattServicesForUuidAsync(GattServiceUuids.Battery, BluetoothCacheMode.Cached).AsTask(timeout.Token).ConfigureAwait(false);
            try
            {
                if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0) return Skip(device);
                var chars = await services.Services[0].GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel, BluetoothCacheMode.Cached).AsTask(timeout.Token).ConfigureAwait(false);
                if (chars.Status != GattCommunicationStatus.Success || chars.Characteristics.Count == 0) return Skip(device);
                var read = await chars.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(timeout.Token).ConfigureAwait(false);
                if (read.Status != GattCommunicationStatus.Success || read.Value is not { Length: > 0 } buffer) return null;
                using var reader = DataReader.FromBuffer(buffer);
                byte level = reader.ReadByte();
                return level <= 100 ? level : null;
            }
            finally
            {
                foreach (var s in services.Services) s.Dispose();
            }
        }
        catch (Exception)
        {
            return Skip(device);
        }
    }

    private static int? Skip(Connected device)
    {
        lock (GattSkipUntil) GattSkipUntil[device.Address] = DateTime.UtcNow.AddMinutes(10);
        return null;
    }

    private static object? Value(DeviceInformation info, string key) => info.Properties.TryGetValue(key, out var v) ? v : null;

    private static int? Level(object? value)
    {
        try { return value is null ? null : Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture) is var l and >= 0 and <= 100 ? l : null; }
        catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException) { return null; }
    }
}
