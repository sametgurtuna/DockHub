using DockHub.Core.Diagnostics;
using DockHub.Core.Shell;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.WiFi;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;

namespace DockHub.Platform;

/// <summary>
/// The Wi-Fi networks in range and joining one, for the control center, as 1.x. Windows may ask for location access
/// before it tells an app network names; when it says no, the list is empty and the panel offers Settings.
/// </summary>
public sealed class WifiNetworks
{
    public enum JoinResult { Joined, NeedsPassword, WrongPassword, Failed }

    private WiFiAdapter? _adapter;
    private readonly Dictionary<string, WiFiAvailableNetwork> _native = [];

    /// <summary>False when Windows refused access or there is no Wi-Fi adapter.</summary>
    public bool Available { get; private set; } = true;

    private async Task<WiFiAdapter?> AdapterAsync()
    {
        if (_adapter is not null) return _adapter;
        try
        {
            if (await WiFiAdapter.RequestAccessAsync() != WiFiAccessStatus.Allowed)
            {
                Available = false;
                return null;
            }
            var adapters = await WiFiAdapter.FindAllAdaptersAsync();
            _adapter = adapters.FirstOrDefault();
            Available = _adapter is not null;
            return _adapter;
        }
        catch (Exception e)
        {
            Log.Warn("wi-fi adapter: " + e.Message.Split('\n')[0].Trim());
            Available = false;
            return null;
        }
    }

    /// <summary>Scans and returns the networks: the connected one first, then by signal, each name once.</summary>
    public async Task<IReadOnlyList<WifiNetwork>> ScanAsync()
    {
        var adapter = await AdapterAsync();
        if (adapter is null) return Array.Empty<WifiNetwork>();
        try
        {
            await adapter.ScanAsync();
            string? connected = null;
            try
            {
                var profile = await adapter.NetworkAdapter.GetConnectedProfileAsync();
                connected = profile?.WlanConnectionProfileDetails?.GetConnectedSsid();
            }
            catch (Exception)
            {
                // No connection, or not allowed to read it.
            }
            var found = adapter.NetworkReport.AvailableNetworks
                .Where(n => !string.IsNullOrWhiteSpace(n.Ssid))
                .Select(n => (Network: new WifiNetwork(n.Ssid, n.SignalBars, IsSecured(n), n.Ssid == connected), Native: n))
                .ToList();
            var list = NetworkLists.Networks(found, f => f.Network);
            _native.Clear();
            foreach (var (network, native) in list) _native[network.Ssid] = native;
            return list.Select(f => f.Network).ToArray();
        }
        catch (Exception e)
        {
            Log.Warn("wi-fi scan: " + e.Message.Split('\n')[0].Trim());
            return Array.Empty<WifiNetwork>();
        }
    }

    private static bool IsSecured(WiFiAvailableNetwork n) =>
        n.SecuritySettings.NetworkAuthenticationType is not (NetworkAuthenticationType.Open80211 or NetworkAuthenticationType.None);

    /// <summary>
    /// Joins a network from the last scan: a saved or open one at once; a secured one Windows doesn't know asks for
    /// its password (NeedsPassword), then joins with it. The password goes to Windows only; DockHub keeps none.
    /// </summary>
    public async Task<JoinResult> JoinAsync(WifiNetwork network, string? password = null)
    {
        var adapter = await AdapterAsync();
        if (adapter is null || !_native.TryGetValue(network.Ssid, out var native)) return JoinResult.Failed;
        try
        {
            WiFiConnectionResult result = password is null
                ? await adapter.ConnectAsync(native, WiFiReconnectionKind.Automatic)
                : await adapter.ConnectAsync(native, WiFiReconnectionKind.Automatic, new PasswordCredential { Password = password });
            return result.ConnectionStatus switch
            {
                WiFiConnectionStatus.Success => JoinResult.Joined,
                WiFiConnectionStatus.InvalidCredential when password is null => JoinResult.NeedsPassword,
                WiFiConnectionStatus.InvalidCredential => JoinResult.WrongPassword,
                _ when password is null && network.Secured => JoinResult.NeedsPassword,
                _ => JoinResult.Failed,
            };
        }
        catch (Exception e)
        {
            Log.Warn("wi-fi join: " + e.Message.Split('\n')[0].Trim());
            return network.Secured && password is null ? JoinResult.NeedsPassword : JoinResult.Failed;
        }
    }

    public async Task DisconnectAsync()
    {
        if (await AdapterAsync() is not { } adapter) return;
        try { adapter.Disconnect(); }
        catch (Exception e) { Log.Warn("wi-fi leave: " + e.Message.Split('\n')[0].Trim()); }
    }
}

/// <summary>The Bluetooth devices paired with this PC and whether each is connected, for the control center.</summary>
public static class PairedDevices
{
    private const string IsConnected = "System.Devices.Aep.IsConnected";

    public static async Task<IReadOnlyList<PairedDevice>> ListAsync()
    {
        var found = new List<PairedDevice>();
        await Collect(BluetoothDevice.GetDeviceSelectorFromPairingState(true), found);
        await Collect(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true), found);
        return NetworkLists.Devices(found);
    }

    private static async Task Collect(string selector, List<PairedDevice> into)
    {
        try
        {
            var devices = await DeviceInformation.FindAllAsync(selector, new[] { IsConnected }, DeviceInformationKind.AssociationEndpoint);
            foreach (var d in devices)
                into.Add(new PairedDevice(d.Name, d.Properties.TryGetValue(IsConnected, out var value) && value is true));
        }
        catch (Exception e)
        {
            Log.Warn("bluetooth devices: " + e.Message.Split('\n')[0].Trim());
        }
    }
}
