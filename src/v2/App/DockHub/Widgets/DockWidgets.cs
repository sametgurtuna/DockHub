using DockHub.Core.Language;
using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Hosting;
using DockHub.Core.Media;
using DockHub.Core.Protocol;
using DockHub.Platform;
using DockHub.Core.Diagnostics;
using Microsoft.UI.Dispatching;

namespace DockHub.Widgets;

/// <summary>
/// A widget that runs in the dock itself because it drives what only the dock has (the player, the volume, the
/// screen, the radios). It draws the same view trees as the widget process, so the dock shows both the same way.
/// </summary>
internal abstract class DockWidget
{
    public string Id { get; set; } = "";
    public string Variant { get; set; } = "";
    public JsonObject Settings { get; set; } = [];
    public bool Compact { get; set; }
    public string Code { get; set; } = "en";
    public AppHost Host { get; set; } = null!;
    public Action<DockWidget> Changed { get; set; } = _ => { };

    private readonly List<DispatcherQueueTimer> _timers = [];

    /// <summary>Timers of dock widgets running now, all widgets together (measurement).</summary>
    public static int LiveTimers;

    protected string T(string en, string tr) => Phrases.Pick(Code, en, tr);

    protected string T(Phrase en, Phrase tr) => Phrases.Pick(Code, en, tr);

    protected void Redraw() => Changed(this);

    /// <summary>Keeps the settings in config.json, beside the item, as the widget process does.</summary>
    protected void Save() => Host.SaveWidgetSettings(Id, Settings);

    protected void Every(TimeSpan interval, Action tick)
    {
        var timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        timer.Interval = interval;
        timer.Tick += (_, _) => tick();
        timer.Start();
        _timers.Add(timer);
        Interlocked.Increment(ref LiveTimers);
    }

    public virtual void Start() { }

    public virtual void Stop()
    {
        foreach (var timer in _timers) timer.Stop();
        Interlocked.Add(ref LiveTimers, -_timers.Count);
        _timers.Clear();
    }

    public abstract (JsonObject Root, double Width, JsonObject? Panel) Draw();

    public virtual void Press(string action, string? text) { }

    protected static JsonObject Panel(params JsonObject?[] children) => View.Column(8, children);

    protected static JsonObject Header(string title, string? caption = null)
        => View.Column(4, View.Text(title, "title"), caption is null ? null : View.Text(caption, "caption", "dim"));

    protected static JsonObject Chip(string action, string text, bool on = false)
        => View.Button(action, View.Text(text, "caption", on ? "accent" : "default"));

    protected static JsonObject Chips(IEnumerable<JsonObject> chips) => View.Stack("h", 10, chips);

    protected static string Short(string text, int max) => text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";
}

/// <summary>The dock's own widgets, kept in step with the dock's items as <see cref="WidgetHostClient"/> keeps the process's.</summary>
internal sealed class DockWidgets(AppHost host, Action<WidgetViewEvent> view)
{
    private static readonly (string Id, string[] Variants, Func<DockWidget> Create)[] Kinds =
    [
        ("media", ["full", "compact", "mini"], () => new MediaWidget()),
        ("audio", ["compact", "slider"], () => new AudioWidget()),
        ("display", ["slider", "icon"], () => new DisplayWidget()),
        ("radios", ["buttons", "icons"], () => new RadiosWidget()),
        ("power-mode", ["icon", "buttons"], () => new PowerModeWidget()),
        ("screenshot", ["icon", "buttons"], () => new ScreenshotWidget()),
        ("control-center", ["icon"], () => new ControlCenterWidget()),
        ("clipboard", ["latest", "icon"], () => new ClipboardWidget()),
        ("battery-devices", ["single", "multi"], () => new DeviceBatteryWidget()),
        ("assistant", ["status", "icon"], () => new AssistantWidget()),
        ("do-not-disturb", ["icon", "status"], () => new DoNotDisturbWidget()),
        ("drawing", ["thumb"], () => new DrawingWidget()),
    ];

    private readonly Dictionary<string, (string Key, DockWidget Widget)> _running = [];

    public IEnumerable<string> Types => Kinds.Select(k => k.Id);

    public IReadOnlyList<string>? VariantsOf(string type) => Kinds.FirstOrDefault(k => k.Id == type).Variants;

    public bool Has(string id) => _running.ContainsKey(id);

    public int Count => _running.Count;

    public void Run(IEnumerable<WidgetInstance> instances, bool compact, string code)
    {
        var wanted = new Dictionary<string, (string Key, WidgetInstance Instance)>();
        foreach (var i in instances)
        {
            if (Kinds.All(k => k.Id != i.Type)) continue;
            bool small = i.Compact ?? compact;
            wanted[i.Id] = ($"{i.Type}|{i.Variant}|{small}|{code}|{i.Settings?.ToJsonString()}", i);
        }
        foreach (var id in _running.Keys.ToList())
            if (!wanted.TryGetValue(id, out var w) || w.Key != _running[id].Key)
            {
                Stop(_running[id].Widget);
                _running.Remove(id);
            }
        foreach (var (id, (key, i)) in wanted)
        {
            if (_running.ContainsKey(id)) continue;
            var kind = Kinds.First(k => k.Id == i.Type);
            var widget = Init(kind.Create(), id, kind.Variants.Contains(i.Variant ?? "") ? i.Variant! : kind.Variants[0], i.Settings, i.Compact ?? compact, code);
            _running[id] = (key, widget);
            try { widget.Start(); }
            catch (Exception e) { Log.Error("dock widget " + i.Type, e); }
            Show(widget);
        }
    }

    private DockWidget Init(DockWidget widget, string id, string variant, JsonObject? settings, bool compact, string code)
    {
        widget.Id = id;
        widget.Variant = variant;
        widget.Settings = settings?.DeepClone() as JsonObject ?? [];
        widget.Compact = compact;
        widget.Code = code;
        widget.Host = host;
        widget.Changed = Show;
        return widget;
    }

    private void Show(DockWidget widget)
    {
        if (!_running.TryGetValue(widget.Id, out var r) || r.Widget != widget) return;
        try
        {
            var (root, width, panel) = widget.Draw();
            view(new WidgetViewEvent(widget.Id, width, root, panel));
        }
        catch (Exception e) { Log.Error("dock widget draw " + widget.GetType().Name, e); }
    }

    public bool Press(string id, string action, string? text)
    {
        if (!_running.TryGetValue(id, out var r)) return false;
        try { r.Widget.Press(action, text); }
        catch (Exception e) { Log.Error("dock widget press " + r.Widget.GetType().Name, e); }
        Show(r.Widget);
        return true;
    }

    private static void Stop(DockWidget widget)
    {
        try { widget.Stop(); }
        catch (Exception e) { Log.Error("dock widget stop", e); }
    }

    public void StopAll()
    {
        foreach (var (_, w) in _running.Values) Stop(w);
        _running.Clear();
    }
}

/// <summary>1.x's "media": the song Windows' media controls report, with play, pause and skip; the panel picks the player.</summary>
internal sealed class MediaWidget : DockWidget
{
    private MediaSessions? _media;

    public override void Start()
    {
        _media = Host.EnsureMedia();
        _media.Changed += Redraw;
        _ = _media.StartAsync();
        Every(TimeSpan.FromSeconds(1), () => { if (_media.Current.Playing) Redraw(); });
    }

    public override void Stop()
    {
        if (_media is not null) _media.Changed -= Redraw;
        base.Stop();
    }

    public override void Press(string action, string? text)
    {
        if (_media is null) return;
        switch (action)
        {
            case "play": _ = _media.PlayPauseAsync(); break;
            case "next": _ = _media.NextAsync(); break;
            case "previous": _ = _media.PreviousAsync(); break;
            default:
                if (action.StartsWith("player:", StringComparison.Ordinal)) _media.Choose(action[7..]);
                break;
        }
    }

    public override (JsonObject Root, double Width, JsonObject? Panel) Draw()
    {
        var m = _media?.Current ?? MediaInfo.None;
        bool hide = Settings["hideWhenIdle"] is JsonValue v && v.TryGetValue(out bool h) && h;
        var play = View.Button("play", View.Glyph(m.Playing ? 0xE769 : 0xE768, 16, m.HasSession ? "default" : "dim"));
        var prev = View.Button("previous", View.Glyph(0xE892, 14, m.CanPrevious ? "default" : "dim"));
        var next = View.Button("next", View.Glyph(0xE893, 14, m.CanNext ? "default" : "dim"));
        JsonObject root;
        double width;
        if (!m.HasSession)
        {
            root = View.Button(View.OpenPanel, Compact || Variant == "mini" || hide ? View.Glyph(0xE8D6, 18, "pink") : View.Row(10, View.Tile(0xE8D6, 36, "pink"), View.Lines(View.Text(T("Nothing playing", "Çalan yok"), "body"), View.Text(T("Start a media player", "Bir medya oynatıcı başlatın"), "caption", "dim"))));
            width = Compact || Variant == "mini" ? 44 : hide ? 44 : 176;
        }
        else if (Compact || Variant == "mini")
        {
            root = play;
            width = 44;
        }
        else if (Variant == "compact")
        {
            root = View.Row(9, View.Tile(0xE8D6, 32, "pink"), View.Button(View.OpenPanel, View.Lines(View.Text(Short(m.Title, 18), "body"), View.Text(Short(m.Artist, 20), "caption", "dim"))), play, next);
            width = 200;
        }
        else
        {
            double share = m.Duration > TimeSpan.Zero ? m.PositionNow(DateTimeOffset.Now) / m.Duration : 0;
            root = View.Row(10, View.Tile(0xE8D6, 36, "pink"), View.Button(View.OpenPanel, View.Stack("v", 1, new JsonObject?[] { View.Text(Short(m.Title, 24), "body"), View.Text(Short(m.Artist, 26), "caption", "dim"), View.Bar(share, "dim") }, "start")), prev, play, next);
            width = 260;
        }
        var players = _media?.Players() ?? [];
        var panel = Panel(
            Header(m.HasSession ? Short(m.Title, 40) : T("Nothing playing", "Çalan bir şey yok"), m.HasSession ? Short(m.Artist + (m.Album.Length > 0 ? " · " + m.Album : ""), 50) : null),
            m.HasSession ? View.Row(16, prev, play, next, View.Text(m.AppName, "caption", "dim")) : null,
            players.Count > 1 ? View.Text(T("Players", "Oynatıcılar"), "caption", "dim") : null,
            players.Count > 1 ? Chips(players.Select(p => Chip("player:" + p.Id, Short(p.Name, 16) + (p.Playing ? " ▶" : ""), p.Current))) : null);
        return (root, width, panel);
    }
}

/// <summary>1.x's "audio": the volume, with mute; the panel sets a level.</summary>
internal sealed class AudioWidget : DockWidget
{
    private float? _level;
    private bool _muted;

    public override void Start()
    {
        Read();
        Every(TimeSpan.FromSeconds(2), () =>
        {
            var (l, m) = Volume.Read();
            if (l != _level || m != _muted) { _level = l; _muted = m; Redraw(); }
        });
    }

    private void Read() => (_level, _muted) = Volume.Read();

    public override void Press(string action, string? text)
    {
        if (_level is not float level) return;
        switch (action)
        {
            case "mute": Volume.SetMuted(!_muted); break;
            case "down": Volume.Set(Math.Max(0, level - 0.1f)); break;
            case "up": Volume.Set(Math.Min(1, level + 0.1f)); if (_muted) Volume.SetMuted(false); break;
            default:
                if (action.StartsWith("level:", StringComparison.Ordinal) && int.TryParse(action[6..], CultureInfo.InvariantCulture, out int p))
                {
                    Volume.Set(Math.Clamp(p, 0, 100) / 100f);
                    if (_muted && p > 0) Volume.SetMuted(false);
                }
                break;
        }
        Read();
    }

    public override (JsonObject Root, double Width, JsonObject? Panel) Draw()
    {
        int percent = _level is float l ? (int)Math.Round(l * 100) : 0;
        int glyph = _level is null || _muted || percent == 0 ? 0xE74F : percent < 34 ? 0xE993 : percent < 67 ? 0xE994 : 0xE995;
        string tone = _level is null ? "dim" : "default";
        JsonObject root;
        double width;
        if (Compact || Variant == "compact")
        {
            root = View.Button("mute", View.Column(0, View.Glyph(glyph, 16, tone), Compact ? null : View.Text(_level is null ? "–" : percent + "%", "caption", "dim")));
            width = 44;
        }
        else
        {
            root = View.Row(6, View.Button("mute", View.Glyph(glyph, 18, tone)), View.Button("down", View.Glyph(0xE738, 12, "dim")),
                View.Button(View.OpenPanel, View.Column(2, View.Text(_muted ? T("Muted", "Sessiz") : percent + "%", "caption"), View.Bar(_muted ? 0 : percent / 100.0))),
                View.Button("up", View.Glyph(0xE710, 12, "dim")));
            width = 150;
        }
        var panel = Panel(Header(T("Volume", "Ses"), _level is null ? T("No output device", "Ses çıkışı yok") : _muted ? T("Muted", "Sessiz") : percent + "%"),
            View.Bar(_muted ? 0 : percent / 100.0),
            Chips(new[] { 0, 25, 50, 75, 100 }.Select(p => Chip("level:" + p, p + "%", !_muted && Math.Abs(p - percent) < 5))),
            Chip("mute", _muted ? T("Unmute", "Sesi aç") : T("Mute", "Sessize al"), _muted));
        return (root, width, panel);
    }
}

/// <summary>1.x's "display": the screen's brightness (laptops and screens that let Windows set it).</summary>
internal sealed class DisplayWidget : DockWidget
{
    private int? _level;
    private bool _read;

    public override void Start()
    {
        Read();
        Every(TimeSpan.FromSeconds(15), Read);
    }

    private async void Read()
    {
        int? level = await Task.Run(Platform.Brightness.Read);
        if (level != _level || !_read) { _level = level; _read = true; Redraw(); }
    }

    public override void Press(string action, string? text)
    {
        if (_level is not int level) return;
        int to = action switch
        {
            "down" => level - 10,
            "up" => level + 10,
            _ when action.StartsWith("level:", StringComparison.Ordinal) && int.TryParse(action[6..], CultureInfo.InvariantCulture, out int p) => p,
            _ => level,
        };
        to = Math.Clamp(to, 0, 100);
        if (to == level) return;
        _level = to;
        _ = Platform.Brightness.SetAsync(to);
    }

    public override (JsonObject Root, double Width, JsonObject? Panel) Draw()
    {
        string caption = !_read ? "…" : _level is int l ? l + "%" : T("Not adjustable", "Ayarlanamıyor");
        JsonObject root;
        double width;
        if (Compact || Variant == "icon")
        {
            root = View.Button(View.OpenPanel, View.Column(0, View.Glyph(0xE706, 16, _level is null ? "dim" : "default"), Compact ? null : View.Text(caption, "caption", "dim")));
            width = 44;
        }
        else
        {
            bool can = _level is not null;
            root = View.Row(6, View.Glyph(0xE706, 16, can ? "default" : "dim"), can ? View.Button("down", View.Glyph(0xE738, 12, "dim")) : null,
                View.Button(View.OpenPanel, View.Column(2, View.Text(caption, "caption", can ? "default" : "dim"), can ? View.Bar(_level!.Value / 100.0) : null)), can ? View.Button("up", View.Glyph(0xE710, 12, "dim")) : null);
            width = 150;
        }
        var panel = Panel(Header(T("Brightness", "Parlaklık"), caption),
            _level is null ? View.Wrap(T("Windows can't set this screen's brightness. Use the screen's own buttons.", "Windows bu ekranın parlaklığını ayarlayamıyor. Ekranın kendi düğmelerini kullanın."), "dim") : View.Bar(_level.Value / 100.0),
            _level is null ? null : Chips(new[] { 10, 30, 50, 70, 100 }.Select(p => Chip("level:" + p, p + "%", Math.Abs(p - _level.Value) < 5))));
        return (root, width, panel);
    }
}

/// <summary>1.x's "radios": Wi-Fi and Bluetooth on or off.</summary>
internal sealed class RadiosWidget : DockWidget
{
    private Radios? _radios;

    public override void Start()
    {
        _radios = Host.Radios;
        _radios.Changed += Redraw;
        _ = _radios.StartAsync();
    }

    public override void Stop()
    {
        if (_radios is not null) _radios.Changed -= Redraw;
        base.Stop();
    }

    public override void Press(string action, string? text)
    {
        if (_radios is null) return;
        if (action is "wifi" or "bluetooth") _ = _radios.ToggleAsync(action == "wifi");
        else if (action == "settings") ShellLaunch.Start("ms-settings:network");
    }

    private (int Glyph, string Tone, string State) Of(bool? on, int glyph) => (glyph, on switch { true => "accent", false => "dim", null => "dim" },
        on switch { true => T("On", "Açık"), false => T("Off", "Kapalı"), null => T("Not available", "Yok") });

    public override (JsonObject Root, double Width, JsonObject? Panel) Draw()
    {
        var wifi = Of(_radios?.WiFi, 0xE701);
        var bt = Of(_radios?.Bluetooth, 0xE702);
        JsonObject root;
        double width;
        if (Compact)
        {
            root = View.Column(4, View.Button("wifi", View.Glyph(wifi.Glyph, 14, wifi.Tone)), View.Button("bluetooth", View.Glyph(bt.Glyph, 14, bt.Tone)));
            width = 44;
        }
        else if (Variant == "icons")
        {
            root = View.Row(10, View.Button("wifi", View.Glyph(wifi.Glyph, 16, wifi.Tone)), View.Button("bluetooth", View.Glyph(bt.Glyph, 16, bt.Tone)));
            width = 70;
        }
        else
        {
            root = View.Row(10,
                View.Button("wifi", View.Row(4, View.Glyph(wifi.Glyph, 14, wifi.Tone), View.Text("Wi-Fi", "caption", wifi.Tone))),
                View.Button("bluetooth", View.Row(4, View.Glyph(bt.Glyph, 14, bt.Tone), View.Text("Bluetooth", "caption", bt.Tone))));
            width = 170;
        }
        string? name = _radios?.WiFi == true ? Platform.Radios.WifiName() : null;
        var panel = Panel(Header(T("Wireless", "Kablosuz"), _radios?.AccessDenied == true ? T("Windows didn't allow DockHub to switch radios", "Windows radyoları değiştirmeye izin vermedi") : null),
            View.Button("wifi", View.Row(8, View.Glyph(wifi.Glyph, 16, wifi.Tone), View.Text("Wi-Fi", "body"), View.Text(name ?? wifi.State, "caption", "dim"))),
            View.Button("bluetooth", View.Row(8, View.Glyph(bt.Glyph, 16, bt.Tone), View.Text("Bluetooth", "body"), View.Text(bt.State, "caption", "dim"))),
            Chip("settings", T("Network settings", "Ağ ayarları")));
        return (root, width, panel);
    }
}

/// <summary>1.x's "power-mode": Windows' power mode (efficiency, balanced, performance).</summary>
internal sealed class PowerModeWidget : DockWidget
{
    private PowerMode? _mode;

    public override void Start()
    {
        _mode = PowerModes.Current();
        Every(TimeSpan.FromSeconds(10), () =>
        {
            var now = PowerModes.Current();
            if (now != _mode) { _mode = now; Redraw(); }
        });
    }

    public override void Press(string action, string? text)
    {
        PowerMode? to = action switch
        {
            "efficiency" => PowerMode.BestEfficiency,
            "balanced" => PowerMode.Balanced,
            "performance" => PowerMode.BestPerformance,
            "cycle" => _mode switch { PowerMode.BestEfficiency => PowerMode.Balanced, PowerMode.Balanced => PowerMode.BestPerformance, _ => PowerMode.BestEfficiency },
            _ => null,
        };
        if (to is { } mode && PowerModes.TrySet(mode)) _mode = mode;
        else if (action == "settings") ShellLaunch.Start("ms-settings:powersleep");
    }

    private string Name(PowerMode mode) => mode switch
    {
        PowerMode.BestEfficiency => T("Efficiency", "Verimlilik"),
        PowerMode.Balanced => T("Balanced", "Dengeli"),
        _ => T("Performance", "Performans"),
    };

    private static int Glyph(PowerMode? mode) => mode switch { PowerMode.BestEfficiency => 0xEC0A, PowerMode.BestPerformance => 0xE945, _ => 0xE83F };

    public override (JsonObject Root, double Width, JsonObject? Panel) Draw()
    {
        string tone = _mode is null ? "dim" : "accent";
        JsonObject root;
        double width;
        if (Compact || Variant == "icon")
        {
            root = View.Button(_mode is null ? View.OpenPanel : "cycle", View.Column(0, View.Glyph(Glyph(_mode), 16, tone), Compact ? null : View.Text(_mode is { } m ? Short(Name(m), 7) : "–", "caption", "dim")));
            width = 44;
        }
        else
        {
            root = View.Row(10, [.. new[] { PowerMode.BestEfficiency, PowerMode.Balanced, PowerMode.BestPerformance }.Select(m => View.Button(Key(m), View.Glyph(Glyph(m), 16, m == _mode ? "accent" : "dim")))]);
            width = 100;
        }
        var panel = Panel(Header(T("Power mode", "Güç modu"), _mode is { } cur ? Name(cur) : T("Windows sets the power mode on this PC", "Bu bilgisayarda güç modunu Windows seçiyor")),
            Chips(new[] { PowerMode.BestEfficiency, PowerMode.Balanced, PowerMode.BestPerformance }.Select(m => Chip(Key(m), Name(m), m == _mode))),
            Chip("settings", T("Power settings", "Güç ayarları")));
        return (root, width, panel);
    }

    private static string Key(PowerMode mode) => mode switch { PowerMode.BestEfficiency => "efficiency", PowerMode.Balanced => "balanced", _ => "performance" };
}

/// <summary>
/// 1.x's "screenshot": Windows' snipping for an area, or the whole screen into Pictures\Screenshots after the delay
/// in settings (delaySeconds).
/// </summary>
internal sealed class ScreenshotWidget : DockWidget
{
    private int _waiting;
    private string? _saved;

    private int Delay => Settings["delaySeconds"] is JsonValue v && v.TryGetValue(out int d) ? Math.Clamp(d, 0, 30) : 0;

    public override void Press(string action, string? text)
    {
        switch (action)
        {
            case "area": ShellLaunch.Start("ms-screenclip:"); break;
            case "screen": Whole(); break;
            case "folder" when _saved is not null: ShellLaunch.Start("explorer.exe", "/select,\"" + _saved + "\""); break;
            default:
                if (action.StartsWith("delay:", StringComparison.Ordinal) && int.TryParse(action[6..], CultureInfo.InvariantCulture, out int d))
                {
                    Settings["delaySeconds"] = Math.Clamp(d, 0, 30);
                    Save();
                }
                break;
        }
    }

    private async void Whole()
    {
        if (_waiting > 0) return;
        for (_waiting = Math.Max(1, Delay); _waiting > 0; _waiting--)
        {
            Redraw();
            await Task.Delay(Delay == 0 ? 300 : 1000);
        }
        Redraw();
        try
        {
            var screen = Displays.All()[0].Bounds;
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, "DockHub " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture) + ".png");
            await Task.Run(() => ScreenCapture.Save(file, screen));
            _saved = file;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Error("screenshot widget", e);
        }
        Redraw();
    }

    public override (JsonObject Root, double Width, JsonObject? Panel) Draw()
    {
        JsonObject root;
        double width;
        if (_waiting > 0 && Delay > 0)
        {
            root = View.Text(_waiting.ToString(CultureInfo.InvariantCulture), "title", "accent");
            width = 44;
        }
        else if (Compact || Variant == "icon")
        {
            root = View.Button("area", View.Glyph(0xF406, 18));
            width = 44;
        }
        else
        {
            root = View.Row(12, View.Button("area", View.Glyph(0xF406, 16)), View.Button("screen", View.Glyph(0xE7F4, 16)), View.Button(View.OpenPanel, View.Glyph(0xE712, 14, "dim")));
            width = 100;
        }
        var panel = Panel(Header(T("Screenshot", "Ekran resmi"), _saved is null ? null : T("Saved ", "Kaydedildi: ") + Path.GetFileName(_saved)),
            Chip("area", T("An area (Snipping Tool)", "Bir alan (Ekran Alıntısı)")),
            Chip("screen", T("The whole screen", "Tüm ekran")),
            View.Text(T("Delay for the whole screen", "Tüm ekran için bekleme"), "caption", "dim"),
            Chips(new[] { 0, 3, 5, 10 }.Select(d => Chip("delay:" + d, d == 0 ? T("None", "Yok") : d + " s", d == Delay))),
            _saved is null ? null : Chip("folder", T("Show in folder", "Klasörde göster")));
        return (root, width, panel);
    }
}

/// <summary>1.x's "control-center": a button that opens the control center.</summary>
internal sealed class ControlCenterWidget : DockWidget
{
    public override void Press(string action, string? text)
    {
        if (action == "open") DockHub.ControlCenter.ControlCenterWindow.Toggle(Host);
    }

    public override (JsonObject Root, double Width, JsonObject? Panel) Draw()
        => (View.Button("open", View.Glyph(0xE9E9, 18)), 44, null);
}
