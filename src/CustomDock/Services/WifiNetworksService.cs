using CustomDock.Core;
using Windows.Devices.WiFi;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;

namespace CustomDock.Services;

/// <summary>
/// The Wi-Fi networks in range and joining one, for the control center. Windows may ask for location access before it
/// tells an app network names; when it says no, the list is empty and the caller opens Settings instead.
/// </summary>
public sealed class WifiNetworksService
{
    public sealed record Network(string Ssid, byte Bars, bool Secured, bool Connected, WiFiAvailableNetwork Native);

    public enum JoinResult { Joined, NeedsPassword, WrongPassword, Failed }

    private WiFiAdapter? _adapter;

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
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't open the Wi-Fi adapter");
            Available = false;
            return null;
        }
    }

    /// <summary>Scans and returns the networks by strength, the connected one first, each name once.</summary>
    public async Task<IReadOnlyList<Network>> ScanAsync()
    {
        var adapter = await AdapterAsync();
        if (adapter is null) return Array.Empty<Network>();
        try
        {
            await adapter.ScanAsync();
            string? connected = null;
            try
            {
                var profile = await adapter.NetworkAdapter.GetConnectedProfileAsync();
                connected = profile?.WlanConnectionProfileDetails?.GetConnectedSsid();
            }
            catch
            {
                // No connection, or not allowed to read it.
            }
            return Order(adapter.NetworkReport.AvailableNetworks
                .Where(n => !string.IsNullOrWhiteSpace(n.Ssid))
                .Select(n => new Network(n.Ssid, n.SignalBars, IsSecured(n), n.Ssid == connected, n)));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Wi-Fi scan failed");
            return Array.Empty<Network>();
        }
    }

    /// <summary>The connected network first, then by signal, each name once (a network seen through several access points).</summary>
    public static IReadOnlyList<Network> Order(IEnumerable<Network> networks)
        => networks.GroupBy(n => n.Ssid)
            .Select(g => g.OrderByDescending(n => n.Connected).ThenByDescending(n => n.Bars).First())
            .OrderByDescending(n => n.Connected).ThenByDescending(n => n.Bars).ThenBy(n => n.Ssid, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    private static bool IsSecured(WiFiAvailableNetwork n)
        => n.SecuritySettings.NetworkAuthenticationType is not (NetworkAuthenticationType.Open80211 or NetworkAuthenticationType.None);

    /// <summary>
    /// Joins a network: a saved or open one straight away; a secured one Windows doesn't know asks for its password
    /// (NeedsPassword), then joins with it.
    /// </summary>
    public async Task<JoinResult> JoinAsync(Network network, string? password = null)
    {
        var adapter = await AdapterAsync();
        if (adapter is null) return JoinResult.Failed;
        try
        {
            WiFiConnectionResult result = password is null
                ? await adapter.ConnectAsync(network.Native, WiFiReconnectionKind.Automatic)
                : await adapter.ConnectAsync(network.Native, WiFiReconnectionKind.Automatic, new PasswordCredential { Password = password });
            return result.ConnectionStatus switch
            {
                WiFiConnectionStatus.Success => JoinResult.Joined,
                WiFiConnectionStatus.InvalidCredential when password is null => JoinResult.NeedsPassword,
                WiFiConnectionStatus.InvalidCredential => JoinResult.WrongPassword,
                _ when password is null && network.Secured => JoinResult.NeedsPassword,
                _ => JoinResult.Failed,
            };
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't join the Wi-Fi network");
            return network.Secured && password is null ? JoinResult.NeedsPassword : JoinResult.Failed;
        }
    }

    public async Task DisconnectAsync()
    {
        if (await AdapterAsync() is { } adapter)
        {
            try { adapter.Disconnect(); }
            catch (Exception ex) { Log.Error(ex, "Couldn't leave the Wi-Fi network"); }
        }
    }
}
