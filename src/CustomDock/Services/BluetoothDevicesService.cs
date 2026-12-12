using CustomDock.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace CustomDock.Services;

/// <summary>The Bluetooth devices paired with this PC and whether each is connected, for the control center.</summary>
public sealed class BluetoothDevicesService
{
    public sealed record Device(string Name, bool Connected, string Kind);

    private const string IsConnected = "System.Devices.Aep.IsConnected";

    public async Task<IReadOnlyList<Device>> PairedAsync()
    {
        var found = new List<Device>();
        await Collect(BluetoothDevice.GetDeviceSelectorFromPairingState(true), "classic", found);
        await Collect(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true), "le", found);
        return Order(found);
    }

    /// <summary>Connected first, then by name; a device paired over both kinds of Bluetooth shows once.</summary>
    public static IReadOnlyList<Device> Order(IEnumerable<Device> devices)
        => devices.Where(d => !string.IsNullOrWhiteSpace(d.Name))
            .GroupBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => g.OrderByDescending(d => d.Connected).First())
            .OrderByDescending(d => d.Connected).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    private static async Task Collect(string selector, string kind, List<Device> into)
    {
        try
        {
            var devices = await DeviceInformation.FindAllAsync(selector, new[] { IsConnected }, DeviceInformationKind.AssociationEndpoint);
            foreach (var d in devices)
            {
                bool connected = d.Properties.TryGetValue(IsConnected, out var value) && value is true;
                into.Add(new Device(d.Name, connected, kind));
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't list Bluetooth devices");
        }
    }
}
