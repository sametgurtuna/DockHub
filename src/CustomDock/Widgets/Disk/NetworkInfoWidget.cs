using System.Globalization;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using System.Windows.Threading;
using CustomDock.Core;
using CustomDock.Dock;
using WinRtNetworkInformation = Windows.Networking.Connectivity.NetworkInformation;

namespace CustomDock.Widgets;

/// <summary>What the widget knows about the connection.</summary>
public sealed record NetworkInfo(
    string? Name, bool Wifi, int? SignalBars, string? LocalIp, string? LocalIpv6, string? Gateway, string? Dns,
    string? Adapter, bool Vpn, string? VpnName)
{
    public static readonly NetworkInfo None = new(null, false, null, null, null, null, null, null, false, null);

    public bool Connected => Name is not null || LocalIp is not null;
}

/// <summary>
/// The network in use: its name, Wi-Fi signal, local address, gateway, DNS and VPN. The public address is asked from
/// ipify only when the panel opens.
/// </summary>
public sealed class NetworkInfoWidget : WidgetBase
{
    public const string Icon = "M2,9 A15,15 0 0 1 22,9 M5,12.5 A10.5,10.5 0 0 1 19,12.5 M8.5,16 A5,5 0 0 1 15.5,16 M12,19.5 H12.01";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static (DateTime At, string Ip)? s_publicIp;

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly StackPanel _signalLayout;
    private readonly Canvas _bars;
    private readonly TextBlock _signalName;
    private readonly StackPanel _detailsLayout;
    private readonly TextBlock _detailsName;
    private readonly TextBlock _detailsIp;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private NetworkInfo _info = NetworkInfo.None;
    private bool _loadingPublicIp;
    private string? _publicIpError;

    public NetworkInfoWidget()
    {
        Background = System.Windows.Media.Brushes.Transparent;
        _bars = new Canvas { Width = 18, Height = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        _signalName = WidgetUi.Text("TitleText", "-", 13);
        _signalName.MaxWidth = 110;
        _signalName.TextTrimming = TextTrimming.CharacterEllipsis;
        _signalName.VerticalAlignment = VerticalAlignment.Center;
        _signalLayout = new StackPanel { Name = "Layout_signal", Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { _bars, _signalName } };

        _detailsName = WidgetUi.Text("TitleText", "-", 13);
        _detailsName.MaxWidth = 150;
        _detailsName.TextTrimming = TextTrimming.CharacterEllipsis;
        _detailsIp = WidgetUi.Text("CaptionText");
        _detailsLayout = new StackPanel { Name = "Layout_details", VerticalAlignment = VerticalAlignment.Center, Children = { _detailsName, _detailsIp } };

        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Standard, L.T("Network"), null);
        Content = new Grid { Background = System.Windows.Media.Brushes.Transparent, Children = { _signalLayout, _detailsLayout, _popup } };
        Cursor = System.Windows.Input.Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged) return;
            e.Handled = true;
            BuildPanel();
            OpenPopup(_popup);
            _ = LoadPublicIpAsync();
        };
        _timer.Tick += (_, _) => Refresh();
    }

    protected override void OnAttached()
    {
        if (IsPreview)
        {
            _info = new NetworkInfo("Home", true, 4, "192.168.1.24", null, "192.168.1.1", "1.1.1.1", "Wi-Fi", false, null);
            Render();
            return;
        }
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
        Refresh();
        _timer.Start();
    }

    protected override void OnDetached()
    {
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
        _timer.Stop();
    }

    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        s_publicIp = null;
        Dispatcher.BeginInvoke(Refresh);
    }

    protected override void OnVariantChanged()
    {
        ShowLayout(_signalLayout, _detailsLayout);
        Render();
    }

    private async void Refresh()
    {
        _info = await Task.Run(Read);
        Render();
    }

    private static readonly string[] VpnWords = { "vpn", "wireguard", "openvpn", "tap-windows", "wintun", "tunnel", "nordlynx", "tailscale", "zerotier" };

    internal static NetworkInfo Read()
    {
        string? name = null;
        bool wifi = false;
        int? bars = null;
        string? adapterId = null;
        try
        {
            var profile = WinRtNetworkInformation.GetInternetConnectionProfile();
            if (profile is not null)
            {
                name = profile.ProfileName;
                wifi = profile.IsWlanConnectionProfile;
                if (wifi)
                {
                    string? ssid = profile.WlanConnectionProfileDetails?.GetConnectedSsid();
                    if (!string.IsNullOrEmpty(ssid)) name = ssid;
                }
                bars = profile.GetSignalBars();
                adapterId = profile.NetworkAdapter?.NetworkAdapterId.ToString("B");
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"Connection profile can't be read: {ex.Message}");
        }

        string? localIp = null, localIpv6 = null, gateway = null, dns = null, adapter = null, vpnName = null;
        try
        {
            var interfaces = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up).ToList();
            var main = interfaces.FirstOrDefault(n => adapterId is not null && string.Equals(n.Id, adapterId, StringComparison.OrdinalIgnoreCase))
                       ?? interfaces.FirstOrDefault(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback && n.GetIPProperties().GatewayAddresses.Count > 0);
            if (main is not null)
            {
                var properties = main.GetIPProperties();
                adapter = main.Name;
                localIp = properties.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();
                localIpv6 = properties.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetworkV6 && !a.Address.IsIPv6LinkLocal)?.Address.ToString();
                gateway = properties.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)?.ToString();
                dns = string.Join(", ", properties.DnsAddresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Take(2));
                if (dns.Length == 0) dns = null;
            }
            var vpn = interfaces.FirstOrDefault(n => n.NetworkInterfaceType == NetworkInterfaceType.Ppp ||
                                                      VpnWords.Any(w => n.Description.Contains(w, StringComparison.OrdinalIgnoreCase) ||
                                                                        n.Name.Contains(w, StringComparison.OrdinalIgnoreCase)));
            vpnName = vpn?.Name;
        }
        catch (Exception ex)
        {
            Log.Debug($"Network adapters can't be read: {ex.Message}");
        }
        return new NetworkInfo(name, wifi, wifi ? bars : null, localIp, localIpv6, gateway, dns, adapter, vpnName is not null, vpnName);
    }

    private async Task LoadPublicIpAsync()
    {
        if (IsPreview || _loadingPublicIp || s_publicIp is { } cached && DateTime.Now - cached.At < TimeSpan.FromMinutes(5)) return;
        _loadingPublicIp = true;
        _publicIpError = null;
        if (_popup.IsOpen) BuildPanel();
        try
        {
            string ip = (await Http.GetStringAsync("https://api.ipify.org")).Trim();
            s_publicIp = (DateTime.Now, ip);
        }
        catch (Exception ex)
        {
            _publicIpError = L.T("Couldn't be found");
            Log.Debug($"Public IP failed: {ex.Message}");
        }
        finally
        {
            _loadingPublicIp = false;
        }
        if (_popup.IsOpen) BuildPanel();
    }

    private void DrawBars(Canvas canvas, int? bars, double scale = 1)
    {
        canvas.Children.Clear();
        for (int i = 0; i < 4; i++)
        {
            double height = (4 + i * 4) * scale;
            var bar = new Rectangle { Width = 3 * scale, Height = height, RadiusX = 1, RadiusY = 1 };
            int lit = bars is { } b ? (int)Math.Ceiling(b * 4 / 5.0) : _info.Connected ? 4 : 0;
            bar.SetResourceReference(Shape.FillProperty, i < lit ? (_info.Vpn ? "AccentGreenBrush" : "TextPrimaryBrush") : "SubtleFillBrush");
            Canvas.SetLeft(bar, i * 4.5 * scale);
            Canvas.SetTop(bar, 16 * scale - height);
            canvas.Children.Add(bar);
        }
    }

    private string NameText => _info.Connected ? _info.Name ?? _info.Adapter ?? L.T("Connected") : L.T("Not connected");

    private void Render()
    {
        DrawBars(_bars, _info.SignalBars);
        _signalName.Text = NameText;
        _detailsName.Text = NameText + (_info.Vpn ? " · VPN" : "");
        _detailsIp.Text = _info.LocalIp ?? "";
        var lines = new List<string> { NameText };
        if (_info.SignalBars is { } bars) lines.Add(L.T("Signal: {0}%", bars * 20));
        if (_info.LocalIp is { } ip) lines.Add(L.T("Local address: {0}", ip));
        if (_info.Vpn) lines.Add(L.T("VPN on: {0}", _info.VpnName ?? "VPN"));
        ToolTip = string.Join("\n", lines);
        if (_popup.IsOpen) BuildPanel();
        RefreshCompact();
    }

    private void BuildPanel()
    {
        _panel.Children.Clear();
        if (!_info.Connected)
        {
            _panel.Children.Add(WidgetUi.EmptyState("", L.T("Not connected")));
            _panel.Children.Add(WidgetUi.Buttons((L.T("Network settings"), () => WidgetUi.Open("ms-settings:network"))));
            return;
        }
        void Row(string label, string? value, string brush = "TextPrimaryBrush")
        {
            if (string.IsNullOrEmpty(value)) return;
            var row = WidgetUi.HoverRow(WidgetUi.InfoRow(label, value, brush), () =>
            {
                try { Clipboard.SetText(value); }
                catch (Exception) { /* the clipboard is busy */ }
            });
            row.Padding = new Thickness(4, 2, 4, 2);
            row.ToolTip = L.T("Click to copy");
            _panel.Children.Add(row);
        }
        Row(_info.Wifi ? L.T("Wi-Fi") : L.T("Network"), NameText);
        if (_info.SignalBars is { } bars) Row(L.T("Signal"), $"{bars * 20}%", bars <= 1 ? "AccentOrangeBrush" : "TextPrimaryBrush");
        Row(L.T("Local address"), _info.LocalIp);
        Row("IPv6", _info.LocalIpv6);
        Row(L.T("Gateway"), _info.Gateway);
        Row("DNS", _info.Dns);
        Row(L.T("Adapter"), _info.Adapter);
        Row("VPN", _info.Vpn ? L.T("On: {0}", _info.VpnName ?? "VPN") : L.T("Off"), _info.Vpn ? "AccentGreenBrush" : "TextPrimaryBrush");
        string publicIp = _loadingPublicIp ? L.T("Looking up…") : s_publicIp?.Ip ?? _publicIpError ?? "…";
        Row(L.T("Public address"), publicIp);
        _panel.Children.Add(WidgetUi.Note(L.T("Click a row to copy it. The public address is asked from ipify.org when this panel opens.")));
        _panel.Children.Add(WidgetUi.Buttons((L.T("Network settings"), () => WidgetUi.Open("ms-settings:network"))));
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        tile.ShowGlyph(Descriptor.Icon, _info.Connected ? (_info.Vpn ? "AccentGreenBrush" : "TextPrimaryBrush") : "TextSecondaryBrush");
        tile.Text = _info.SignalBars is { } bars ? $"{bars * 20}%" : null;
    }
}
