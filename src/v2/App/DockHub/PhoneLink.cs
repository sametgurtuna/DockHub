using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using DockHub.Core.Diagnostics;
using DockHub.Core.Notifications;
using DockHub.Core.Phone;
using DockHub.Core.Settings;
using DockHub.Platform;

namespace DockHub;

/// <summary>
/// The phone link in the dock. Off until the user turns it on; then DockHub listens on the local network only (a phone
/// from anywhere else is closed at once), never on the internet and with no cloud in between. Paired phones' keys are in
/// Credential Manager; config.json has only their names. What a phone sends: its notifications (into the notification
/// center and, unless Do Not Disturb is on, the notch), what it plays (the notch), its battery, copied text (the PC's
/// clipboard) and files (Downloads\DockHub). What the PC sends: its clipboard, player commands, and "ring".
/// </summary>
internal sealed class PhoneLink(AppHost host) : IDisposable
{
    private sealed class Keys : IPhoneKeys
    {
        public byte[]? Get(string id)
        {
            try { return SecretStore.Get("phone-" + id) is { } b64 ? Convert.FromBase64String(b64) : null; }
            catch (FormatException) { return null; }
        }

        public void Set(string id, byte[]? key) => SecretStore.Set("phone-" + id, key is null ? null : Convert.ToBase64String(key));
    }

    private PhoneHub? _hub;
    private TcpListener? _listener;
    private CancellationTokenSource? _stop;
    private PhoneInbox? _inbox;
    private readonly Dictionary<string, PhoneBattery> _battery = [];
    private readonly Dictionary<string, PhoneMedia> _media = [];
    private readonly List<NotificationItem> _notifications = [];

    /// <summary>Raised on the UI thread when phones, pairing or what they sent changed.</summary>
    public event Action? Changed;

    public bool Listening => _listener is not null;

    public int Port { get; private set; }

    /// <summary>Why it isn't listening although it's on (the port is taken, say), else null.</summary>
    public string? Problem { get; private set; }

    public string? Code => _hub?.Code;

    public IReadOnlyList<PhoneEntry> Phones => host.V2.Phones;

    public IReadOnlyCollection<string> Connected => _hub?.Connected ?? (IReadOnlyCollection<string>)Array.Empty<string>();

    public PhoneBattery? Battery(string id) => _battery.GetValueOrDefault(id);

    public PhoneMedia? Media(string id) => _media.GetValueOrDefault(id);

    /// <summary>Phone notifications, newest first (the notification center adds them to its groups).</summary>
    public IReadOnlyList<NotificationItem> Notifications => _notifications;

    /// <summary>The last file and text that came, for the settings page and the measurement.</summary>
    public string? LastFile { get; private set; }

    public string? LastClipboard { get; private set; }

    public string Folder => _inbox?.Folder ?? DownloadsFolder();

    /// <summary>Starts or stops listening to match the setting. Called at startup and when the setting changes.</summary>
    public void Apply()
    {
        if (host.V2.PhoneEnabled) Start(host.V2.PhonePort);
        else Stop();
    }

    public void SetEnabled(bool on)
    {
        host.ChangeV2(v => v.PhoneEnabled = on);
        Apply();
        Changed?.Invoke();
    }

    /// <summary>Starts listening on the port (0: any free port, which the measurement uses). True when listening.</summary>
    public bool Start(int port)
    {
        if (_listener is not null && (port == 0 || port == Port)) return true;
        Stop();
        _hub ??= NewHub();
        _inbox ??= new PhoneInbox(DownloadsFolder());
        try
        {
            var listener = new TcpListener(IPAddress.IPv6Any, port);
            listener.Server.DualMode = true;
            listener.Start();
            _listener = listener;
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Problem = null;
        }
        catch (SocketException e)
        {
            Problem = e.SocketErrorCode.ToString();
            Log.Warn($"phone link: can't listen on {port}: {e.SocketErrorCode}");
            return false;
        }
        _stop = new CancellationTokenSource();
        _ = AcceptLoop(_listener, _stop.Token);
        Log.Info($"phone link: listening on {Port}");
        return true;
    }

    public void Stop()
    {
        _stop?.Cancel();
        _stop = null;
        try { _listener?.Stop(); }
        catch (SocketException) { }
        _listener = null;
        _hub?.StopPairing();
        _inbox?.AbortAll();
        if (_hub is { } hub)
            foreach (string id in hub.Connected.ToArray())
                hub.Disconnect(id);
    }

    private PhoneHub NewHub()
    {
        var hub = new PhoneHub(new Keys(), Environment.MachineName);
        hub.Paired += phone => host.Ui.TryEnqueue(() =>
        {
            host.ChangeV2(v => v.Phones.Add(new PhoneEntry { Id = phone.Id, Name = phone.Name, PairedAt = phone.PairedAt }));
            host.Notch?.ShowMessage("\uE8EA", Strings.PhonePaired, phone.Name);
            Log.Info("phone link: paired " + phone.Id);
            Changed?.Invoke();
        });
        hub.Connection += (id, on) => host.Ui.TryEnqueue(() =>
        {
            if (!on)
            {
                _inbox?.Abort(id);
                _media.Remove(id);
            }
            Changed?.Invoke();
        });
        hub.Message += (id, message) =>
        {
            // Files are written off the UI thread, as they come.
            if (message["t"]?.GetValue<string>() is "file" or "chunk" or "file-end")
            {
                ReceivedFile? saved = null;
                try { saved = _inbox?.Handle(id, message); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("phone link: file: " + e.Message); }
                if (saved is not null) host.Ui.TryEnqueue(() => FileArrived(saved));
                return;
            }
            host.Ui.TryEnqueue(() => Handle(id, message));
        };
        return hub;
    }

    private async Task AcceptLoop(TcpListener listener, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(stop).ConfigureAwait(false); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
            var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address ?? IPAddress.None;
            client.NoDelay = true;
            _ = Task.Run(async () =>
            {
                using (client)
                    await _hub!.ServeAsync(client.GetStream(), remote, stop).ConfigureAwait(false);
            }, CancellationToken.None);
        }
    }

    private string Name(string id) => host.V2.Phones.FirstOrDefault(p => p.Id == id)?.Name ?? "Phone";

    private void Handle(string id, JsonObject message)
    {
        // A phone that was forgotten while connected says nothing more.
        if (host.V2.Phones.All(p => p.Id != id)) return;
        switch (message["t"]?.GetValue<string>())
        {
            case "notif":
                if (PhoneMessages.Notification(id, Name(id), message) is not { } item) return;
                _notifications.RemoveAll(n => n.Key == item.Key);
                _notifications.Insert(0, item);
                if (_notifications.Count > 100) _notifications.RemoveRange(100, _notifications.Count - 100);
                if (!host.Notifications.DoNotDisturb) host.Notch?.ShowMessage("\uE8EA", item.App + ": " + item.Title, item.Body);
                host.Notifications.PhoneChanged();
                break;
            case "notif-gone":
                if (message["key"]?.GetValue<string>() is { } key && _notifications.RemoveAll(n => n.Key == PhoneMessages.Key(id, key)) > 0)
                    host.Notifications.PhoneChanged();
                break;
            case "media":
                var media = PhoneMessages.Media(message);
                var before = _media.GetValueOrDefault(id);
                if (media is null) _media.Remove(id);
                else _media[id] = media;
                if (media is not null && (before is null || before.Title != media.Title) && media.Playing)
                    host.Notch?.ShowMessage("\uE8D6", media.Title, media.Artist.Length > 0 ? media.Artist : media.App);
                break;
            case "battery":
                if (PhoneMessages.Battery(message) is { } battery) _battery[id] = battery;
                break;
            case "clip":
                if (PhoneMessages.Clipboard(message) is not { } text) return;
                LastClipboard = text;
                try
                {
                    var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                    package.SetText(text);
                    Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
                }
                catch (Exception e) when (e is COMException or UnauthorizedAccessException) { Log.Warn("phone link: clipboard: " + e.Message); }
                host.Notch?.ShowMessage("\uE77F", Strings.PhoneCopied(Name(id)), text.Length > 60 ? text[..60] + "…" : text);
                break;
            default:
                return;
        }
        Changed?.Invoke();
    }

    private void FileArrived(ReceivedFile file)
    {
        LastFile = file.Path;
        Log.Info($"phone link: file {Path.GetFileName(file.Path)} ({file.Size} bytes)");
        host.Notch?.ShowMessage("\uE896", Strings.PhoneFile(Name(file.PhoneId)), Path.GetFileName(file.Path));
        Changed?.Invoke();
    }

    /// <summary>Opens pairing with a new code for two minutes (stretching the key takes a moment: off the UI thread).</summary>
    public async Task<string?> StartPairingAsync()
    {
        if (!host.V2.PhoneEnabled && _listener is null) return null;
        var hub = _hub ??= NewHub();
        string code = await Task.Run(hub.StartPairing).ConfigureAwait(true);
        Changed?.Invoke();
        return code;
    }

    public void StopPairing()
    {
        _hub?.StopPairing();
        Changed?.Invoke();
    }

    public void Forget(string id)
    {
        _hub ??= NewHub();
        _hub.Forget(id);
        host.ChangeV2(v => v.Phones.RemoveAll(p => p.Id == id));
        _battery.Remove(id);
        _media.Remove(id);
        if (_notifications.RemoveAll(n => n.AppId.StartsWith(PhoneMessages.AppIdPrefix + id + ":", StringComparison.Ordinal)) > 0)
            host.Notifications.PhoneChanged();
        Changed?.Invoke();
    }

    public Task<bool> SendMedia(string id, string command) => Send(id, PhoneMessages.MediaCommand(command));

    public Task<bool> Ring(string id) => Send(id, PhoneMessages.Ring());

    /// <summary>The PC's copied text to the phone; false when there is no text or the phone isn't connected.</summary>
    public async Task<bool> SendClipboard(string id)
    {
        string? text = null;
        try
        {
            var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)) text = await content.GetTextAsync();
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException) { Log.Warn("phone link: clipboard: " + e.Message); }
        return text is { Length: > 0 } && await Send(id, PhoneMessages.ClipboardMessage(text));
    }

    private Task<bool> Send(string id, JsonObject message) => _hub?.SendAsync(id, message) ?? Task.FromResult(false);

    /// <summary>This PC's addresses on the local network, for the pairing screen.</summary>
    public static IReadOnlyList<string> Addresses()
    {
        var list = new List<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var a in nic.GetIPProperties().UnicastAddresses)
                    if (a.Address.AddressFamily == AddressFamily.InterNetwork && PhoneHub.LocalNetwork(a.Address) && !IPAddress.IsLoopback(a.Address)
                        && !a.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                        list.Add(a.Address.ToString());
            }
        }
        catch (NetworkInformationException) { }
        return list.Distinct().ToArray();
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

    /// <summary>Downloads\DockHub, wherever the user moved Downloads.</summary>
    public static string DownloadsFolder()
    {
        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out IntPtr p) == 0)
        {
            downloads = Marshal.PtrToStringUni(p) ?? downloads;
            Marshal.FreeCoTaskMem(p);
        }
        return Path.Combine(downloads, "DockHub");
    }

    /// <summary>The measurement's line.</summary>
    public string Summary => $"listening {Listening} on {Port}, phones {host.V2.Phones.Count}, connected {Connected.Count}, notifications {_notifications.Count}";

    public void Dispose()
    {
        Stop();
        _inbox?.AbortAll();
    }
}
