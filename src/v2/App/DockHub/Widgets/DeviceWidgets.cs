using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Diagnostics;
using DockHub.Core.Power;
using DockHub.Core.Protocol;
using DockHub.Platform;
using Microsoft.UI.Dispatching;
using Windows.ApplicationModel.DataTransfer;

namespace DockHub.Widgets;

/// <summary>
/// The last 25 copied texts, while DockHub runs: in memory only, never written to disk. What apps mark as private
/// (password managers set ExcludeClipboardContentFromMonitorProcessing or CanIncludeInClipboardHistory) is never kept.
/// </summary>
internal static class ClipboardHistory
{
    public const int Capacity = 25;
    private const int MaxText = 20_000;

    public sealed record Entry(string Text, bool Pinned);

    private static int _listeners;

    public static List<Entry> Entries { get; } = [];

    public static event Action? Changed;

    public static void Listen()
    {
        if (_listeners++ == 0) Clipboard.ContentChanged += OnChanged;
    }

    public static void Unlisten()
    {
        if (_listeners > 0 && --_listeners == 0) Clipboard.ContentChanged -= OnChanged;
    }

    private static async void OnChanged(object? sender, object e)
    {
        try
        {
            var view = Clipboard.GetContent();
            if (view.Contains("ExcludeClipboardContentFromMonitorProcessing") || view.Contains("CanIncludeInClipboardHistory")) return;
            if (!view.Contains(StandardDataFormats.Text)) return;
            string text = await view.GetTextAsync();
            Add(text);
        }
        catch (Exception x)
        {
            // The app that just copied often holds the clipboard for a moment.
            Log.Warn("clipboard: " + x.Message.Split('\n')[0].Trim());
        }
    }

    /// <summary>Copying the same text again moves it to the top; past the capacity the oldest unpinned one goes.</summary>
    public static void Add(string text)
    {
        if (text.Trim().Length == 0) return;
        if (text.Length > MaxText) text = text[..MaxText];
        int at = Entries.FindIndex(x => x.Text == text);
        bool pinned = at >= 0 && Entries[at].Pinned;
        if (at >= 0) Entries.RemoveAt(at);
        Entries.Insert(0, new Entry(text, pinned));
        while (Entries.Count > Capacity && Entries.FindLastIndex(x => !x.Pinned) is var last and >= 0) Entries.RemoveAt(last);
        Changed?.Invoke();
    }

    public static void Restore(int index)
    {
        if (index < 0 || index >= Entries.Count) return;
        var package = new DataPackage();
        package.SetText(Entries[index].Text);
        try { Clipboard.SetContent(package); }
        catch (Exception x) { Log.Warn("clipboard restore: " + x.Message.Split('\n')[0].Trim()); }
        Add(Entries[index].Text);
    }

    public static void Pin(int index)
    {
        if (index < 0 || index >= Entries.Count) return;
        Entries[index] = Entries[index] with { Pinned = !Entries[index].Pinned };
        Changed?.Invoke();
    }

    public static void Remove(int index)
    {
        if (index < 0 || index >= Entries.Count) return;
        Entries.RemoveAt(index);
        Changed?.Invoke();
    }

    public static void Clear()
    {
        Entries.RemoveAll(x => !x.Pinned);
        Changed?.Invoke();
    }

    public static string Preview(string text, int max)
    {
        string line = string.Join(" ", text.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return line.Length <= max ? line : line[..(max - 1)].TrimEnd() + "…";
    }
}

/// <summary>1.x's "clipboard" (latest, icon): the last copied texts; a click copies one again, pins keep it.</summary>
internal sealed class ClipboardWidget : DockWidget
{
    public override void Start()
    {
        ClipboardHistory.Listen();
        ClipboardHistory.Changed += Redraw;
    }

    public override void Stop()
    {
        ClipboardHistory.Changed -= Redraw;
        ClipboardHistory.Unlisten();
        base.Stop();
    }

    public override void Press(string action, string? text)
    {
        int colon = action.IndexOf(':');
        int i = colon > 0 && int.TryParse(action[(colon + 1)..], CultureInfo.InvariantCulture, out int n) ? n : -1;
        switch (colon > 0 ? action[..colon] : action)
        {
            case "copy": ClipboardHistory.Restore(i); break;
            case "pin": ClipboardHistory.Pin(i); break;
            case "drop": ClipboardHistory.Remove(i); break;
            case "clear": ClipboardHistory.Clear(); break;
        }
    }

    public override (JsonObject Root, double Width, JsonObject? Panel) Draw()
    {
        var entries = ClipboardHistory.Entries;
        string count = entries.Count.ToString(CultureInfo.InvariantCulture);
        JsonObject root;
        double width;
        if (Compact || Variant == "icon")
        {
            root = View.Button(View.OpenPanel, View.Column(0, View.Glyph(0xE77F, 16, entries.Count > 0 ? "accent" : "dim"), entries.Count > 0 ? View.Text(count, "caption", "dim") : null));
            width = 44;
        }
        else
        {
            root = View.Button(View.OpenPanel, View.Row(6, View.Glyph(0xE77F, 16, entries.Count > 0 ? "accent" : "dim"),
                View.Text(entries.Count > 0 ? ClipboardHistory.Preview(entries[0].Text, 22) : T("Nothing copied yet", "Henüz kopyalanan yok"), "caption", entries.Count > 0 ? "default" : "dim")));
            width = 180;
        }
        var rows = new List<JsonObject?> { Header(T("Clipboard history", "Pano geçmişi"), T("Kept only while DockHub runs, never saved", "Yalnız DockHub açıkken tutulur, kaydedilmez")) };
        if (entries.Count == 0) rows.Add(View.Text(T("Copy some text and it shows up here.", "Bir metin kopyalayın, burada görünür."), "body", "dim"));
        for (int i = 0; i < Math.Min(entries.Count, 12); i++)
        {
            string n = i.ToString(CultureInfo.InvariantCulture);
            rows.Add(View.Row(8,
                View.Button("copy:" + n, View.Text(ClipboardHistory.Preview(entries[i].Text, 40), "body")),
                View.Button("pin:" + n, View.Glyph(entries[i].Pinned ? 0xE841 : 0xE718, 12, entries[i].Pinned ? "accent" : "dim")),
                View.Button("drop:" + n, View.Glyph(0xE711, 12, "dim"))));
        }
        if (entries.Any(x => !x.Pinned)) rows.Add(Chip("clear", T("Clear (pins stay)", "Temizle (iğneliler kalır)")));
        return (root, width, View.Column(8, [.. rows]));
    }
}

/// <summary>
/// 1.x's "battery-devices" (single, multi; lowBatteryAlert): headphones, mice, keyboards and controllers, on Bluetooth or
/// a receiver of their own, with their battery levels, and a notification when one runs low.
/// </summary>
internal sealed class DeviceBatteryWidget : DockWidget
{
    private static readonly LowBatteryAlerts Alerts = new();
    private IReadOnlyList<BatteryDevice> _devices = Array.Empty<BatteryDevice>();
    private bool _scanning, _scanned;

    private int Threshold => Settings["lowBatteryAlert"] is JsonValue v && v.TryGetValue(out int t) ? Math.Clamp(t, 0, 50) : 15;

    public override void Start()
    {
        Scan();
        Every(TimeSpan.FromMinutes(2), Scan);
    }

    private void Scan()
    {
        if (_scanning) return;
        _scanning = true;
        var queue = DispatcherQueue.GetForCurrentThread();
        string root = Host.Store.Paths.Root, code = Strings.Code;
        _ = Task.Run(async () =>
        {
            IReadOnlyList<BatteryDevice> found = Array.Empty<BatteryDevice>();
            try { found = await DeviceBatteries.ScanAsync(root, code).ConfigureAwait(false); }
            catch (Exception e) { Log.Warn("device batteries: " + e.Message.Split('\n')[0].Trim()); }
            queue.TryEnqueue(() =>
            {
                _scanning = false;
                _scanned = true;
                _devices = found;
                foreach (var low in Alerts.Check(found, Threshold))
                    Notifier.Show(Host, T($"{low.Name} is low", $"{low.Name} pili azaldı"), T($"{low.Percent}% left", $"%{low.Percent} kaldı"));
                Redraw();
            });
        });
    }

    public override void Press(string action, string? text)
    {
        switch (action)
        {
            case "scan": Scan(); break;
            case "settings": ShellLaunch.Start("ms-settings:bluetooth"); break;
            case "alert":
                int[] steps = [0, 10, 15, 20, 30];
                Settings["lowBatteryAlert"] = steps[(Array.IndexOf(steps, Threshold) + 1) % steps.Length];
                Save();
                break;
        }
    }

    private static int Glyph(BatteryDevice d) => d.EffectiveKind switch
    {
        BatteryDeviceKind.Headset => 0xE7F6,
        BatteryDeviceKind.Mouse => 0xE962,
        BatteryDeviceKind.Keyboard => 0xE765,
        BatteryDeviceKind.Controller => 0xE7FC,
        _ => 0xE702,
    };

    private string Tone(BatteryDevice d) => d.Percent <= Math.Max(Threshold, 10) ? "bad" : d.Percent <= 30 ? "warn" : "default";

    private string Ring(BatteryDevice d) => Tone(d) is "default" ? "good" : Tone(d);

    public override (JsonObject Root, double Width, JsonObject? Panel) Draw()
    {
        var lowest = _devices.OrderBy(d => d.Percent).FirstOrDefault();
        JsonObject root;
        double width;
        if (lowest is null)
        {
            root = View.Button(View.OpenPanel, View.Column(0, View.Glyph(0xE83F, 16, "dim"), Compact ? null : View.Text(_scanned ? T("No devices", "Cihaz yok") : "…", "caption", "dim")));
            width = Compact ? 44 : 80;
        }
        else if (Compact || Variant != "multi")
        {
            root = View.Button(View.OpenPanel, View.Column(1, View.Ring(lowest.Percent / 100.0, 28, Ring(lowest), View.Glyph(Glyph(lowest), 13)), View.Text($"{lowest.Percent}%", "caption", "dim")));
            width = 48;
        }
        else
        {
            root = View.Button(View.OpenPanel, View.Row(10, _devices.Take(4).Select(d => View.Column(1, View.Ring(d.Percent / 100.0, 28, Ring(d), View.Glyph(Glyph(d), 13)), View.Text($"{d.Percent}%", "caption", "dim"))).ToArray()));
            width = 40 * Math.Min(4, _devices.Count);
        }
        var rows = new List<JsonObject?> { Header(T("Device batteries", "Cihaz pilleri"), T("Bluetooth, wireless receivers and controllers", "Bluetooth, kablosuz alıcılar ve oyun kolları")) };
        if (_devices.Count == 0) rows.Add(View.Text(_scanned ? T("No connected device reports a battery level.", "Pil seviyesi bildiren bağlı cihaz yok.") : "…", "body", "dim"));
        foreach (var d in _devices.Take(10))
            rows.Add(View.Row(8, View.Glyph(Glyph(d), 14, Tone(d)), View.Text(Short(d.Name, 28), "body"), View.Bar(d.Percent / 100.0, Tone(d)), View.Text(d.Charging ? $"{d.Percent}% ⚡" : $"{d.Percent}%", "caption", Tone(d))));
        rows.Add(Chips(new[] {
            Chip("scan", T("Check now", "Şimdi bak")),
            Chip("alert", Threshold == 0 ? T("Low warning off", "Düşük uyarısı kapalı") : T($"Warn at {Threshold}%", $"%{Threshold} altında uyar"), Threshold > 0),
            Chip("settings", T("Bluetooth settings", "Bluetooth ayarları")) }));
        return (root, width, View.Column(8, [.. rows]));
    }
}

/// <summary>
/// 1.x's "assistant": ask DockHub in your own words from the dock. It is the Start menu's assistant (off by default,
/// your own key or a model on this PC); changes are asked first and can be undone.
/// </summary>
internal sealed class AssistantWidget : DockWidget
{
    private Assistant.AssistantService? _assistant;

    public override void Start()
    {
        _assistant = Host.Assistant;
        _assistant.Changed += Redraw;
    }

    public override void Stop()
    {
        if (_assistant is not null) _assistant.Changed -= Redraw;
        base.Stop();
    }

    public override void Press(string action, string? text)
    {
        if (_assistant is null) return;
        switch (action)
        {
            case "ask" when text is { Length: > 0 } && !_assistant.IsBusy && _assistant.NotReady() is null:
                _ = _assistant.AskAsync(text.Trim());
                break;
            case "allow": _assistant.Decide(true); break;
            case "deny": _assistant.Decide(false); break;
            case "undo": _assistant.UndoLast(); break;
            case "stop": _assistant.Stop(); break;
            case "clear": _assistant.Clear(); break;
            case "settings": DockHub.Settings.SettingsWindow.Open(Host, "assistant"); break;
        }
    }

    public override (JsonObject Root, double Width, JsonObject? Panel) Draw()
    {
        var a = _assistant;
        string? notReady = a?.NotReady();
        string tone = notReady is not null ? "dim" : a?.Pending is not null ? "warn" : a?.IsBusy == true ? "accent" : "default";
        var root = View.Button(View.OpenPanel, Compact || Variant == "icon"
            ? View.Glyph(0xE99A, 18, tone)
            : View.Row(6, View.Glyph(0xE99A, 16, tone), View.Text(notReady is not null ? T("Assistant off", "Asistan kapalı") : a?.IsBusy == true ? T("Thinking…", "Düşünüyor…") : T("Ask DockHub", "DockHub'a sor"), "caption", tone)));
        var rows = new List<JsonObject?> { Header(T("Assistant", "Asistan"), notReady ?? T("Changes are asked first and can be undone", "Değişiklikler önce sorulur ve geri alınabilir")) };
        if (notReady is not null)
            rows.Add(Chip("settings", T("Turn it on in Settings", "Ayarlar'dan açın")));
        else if (a is not null)
        {
            foreach (var m in a.Messages.Where(m => m.Role != Core.Assistant.ChatRole.Tool).TakeLast(4))
                rows.Add(View.Wrap((m.Role == Core.Assistant.ChatRole.User ? "› " : "") + Short(m.Text, 400), m.Role == Core.Assistant.ChatRole.User ? "dim" : "default"));
            if (a.IsBusy && a.Streaming.Length > 0) rows.Add(View.Wrap(Short(a.Streaming, 400), "accent"));
            if (a.Error is { } error) rows.Add(View.Wrap(error, "bad"));
            if (a.Pending is { } pending)
            {
                foreach (var line in pending.Lines.Take(4)) rows.Add(View.Wrap("• " + line, "warn"));
                rows.Add(Chips(new[] { Chip("allow", T("Allow", "İzin ver"), true), Chip("deny", T("Don't", "Verme")) }));
            }
            rows.Add(View.Input("ask", "", T("Ask, e.g. move the dock to the left", "Sorun, ör. dock'u sola taşı")));
            var chips = new List<JsonObject>();
            if (a.IsBusy) chips.Add(Chip("stop", T("Stop", "Durdur")));
            if (a.CanUndo) chips.Add(Chip("undo", T("Undo", "Geri al")));
            if (a.Messages.Count > 0 && !a.IsBusy) chips.Add(Chip("clear", T("New chat", "Yeni sohbet")));
            if (chips.Count > 0) rows.Add(Chips(chips.ToArray()));
        }
        return (root, Compact || Variant == "icon" ? 44 : 130, View.Column(8, [.. rows]));
    }
}

/// <summary>
/// 1.x's Do Not Disturb widget: whether Do Not Disturb (or a Focus session) is on and how many notifications wait.
/// A click opens DockHub's notification center, whose top button opens Windows' own to switch it.
/// </summary>
internal sealed class DoNotDisturbWidget : DockWidget
{
    private Notifications.NotificationCenter? _center;

    public override void Start()
    {
        _center = Host.Notifications;
        _center.Changed += Redraw;
    }

    public override void Stop()
    {
        if (_center is not null) _center.Changed -= Redraw;
        base.Stop();
    }

    public override void Press(string action, string? text)
    {
        if (action == "center") DockHub.Notifications.NotificationCenterWindow.Toggle(Host);
    }

    public override (JsonObject Root, double Width, JsonObject? Panel) Draw()
    {
        bool on = _center?.DoNotDisturb == true;
        int count = _center?.Count ?? 0;
        string tone = on ? "accent" : "dim";
        string counted = count switch { 0 => T("No notifications", "Bildirim yok"), 1 => T("1 notification", "1 bildirim"), _ => T($"{count} notifications", $"{count} bildirim") };
        if (Compact || Variant == "icon")
            return (View.Button("center", View.Column(0, View.Glyph(0xE708, 18, tone), count > 0 ? View.Text(count > 9 ? "9+" : count.ToString(), "caption", "dim") : null)), 44, null);
        var root = View.Button("center", View.Row(6, View.Glyph(0xE708, 16, tone), View.Lines(
            View.Text(T("Do not disturb", "Rahatsız etmeyin"), "caption"),
            View.Text((on ? T("On", "Açık") : T("Off", "Kapalı")) + " · " + counted, "caption", "dim"))));
        return (root, 150, null);
    }
}
