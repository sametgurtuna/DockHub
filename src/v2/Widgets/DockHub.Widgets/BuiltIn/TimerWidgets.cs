using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;
using DockHub.Core.Settings;

namespace DockHub.Widgets.BuiltIn;

/// <summary>A stopwatch: the button starts and pauses it, the time opens laps and reset.</summary>
public sealed class StopwatchWidget : Widget
{
    private readonly Stopwatch _watch = new();
    private readonly List<TimeSpan> _laps = [];

    public override void Start()
    {
        Render();
        Context.Every(TimeSpan.FromSeconds(1), () => { if (_watch.IsRunning) Render(); }, followsPower: false);
    }

    public override void OnAction(string action)
    {
        switch (action)
        {
            case "toggle":
                if (_watch.IsRunning) _watch.Stop();
                else _watch.Start();
                break;
            case "lap" when _watch.Elapsed > TimeSpan.Zero:
                _laps.Add(_watch.Elapsed);
                break;
            case "reset":
                _watch.Reset();
                _laps.Clear();
                break;
        }
        Render();
    }

    private void Render()
    {
        var elapsed = _watch.Elapsed;
        string time = Ui.Clock(elapsed);
        string state = _watch.IsRunning ? T("Running", "Çalışıyor") : elapsed > TimeSpan.Zero ? T("Paused", "Duraklatıldı") : T("Stopwatch", "Kronometre");
        var view = Context.Globals.Compact
            ? View.Button("toggle", View.Column(0, View.Glyph(_watch.IsRunning ? Ui.Pause : Ui.Play, 14, "accent"), View.Text(time.Length > 5 ? time[..^3] : time, "caption")))
            : View.Row(4,
                View.Button("toggle", View.Glyph(_watch.IsRunning ? Ui.Pause : Ui.Play, 16, "accent")),
                View.Button(View.OpenPanel, View.Column(0, View.Text(time, "title"), View.Text(state, "caption", "dim"))));

        var laps = new List<JsonObject?>();
        TimeSpan previous = TimeSpan.Zero;
        for (int i = 0; i < _laps.Count; i++)
        {
            var lap = _laps[i] - previous;
            previous = _laps[i];
            if (i >= _laps.Count - 8)
                laps.Add(View.Row(10, View.Text(T($"Lap {i + 1}", $"Tur {i + 1}"), "caption", "dim"), View.Text(Ui.Clock(lap), "body"), View.Text(Ui.Clock(_laps[i]), "caption", "dim")));
        }
        laps.Reverse();
        var panel = Ui.Panel(10,
            Ui.Header(T("Stopwatch", "Kronometre"), state),
            View.Text(time, "display"),
            View.Row(8,
                Ui.Action("toggle", _watch.IsRunning ? Ui.Pause : Ui.Play, _watch.IsRunning ? T("Pause", "Duraklat") : T("Start", "Başlat"), "accent"),
                Ui.Action("lap", Ui.Flag, T("Lap", "Tur")),
                Ui.Action("reset", Ui.Reset, T("Reset", "Sıfırla"))),
            laps.Count > 0 ? Ui.Panel(4, laps) : null);
        Context.Show(view, Context.Globals.Compact ? 44 : Math.Max(92, 34 + time.Length * 9.5), panel);
    }
}

/// <summary>
/// A countdown (1.x's "countdown": seconds and label in its settings). The button starts and pauses it; its panel
/// sets the length (presets or typed) and the name.
/// </summary>
public sealed class CountdownWidget : Widget
{
    private DateTime? _endsAt;
    private TimeSpan? _pausedAt;

    private TimeSpan Total => TimeSpan.FromSeconds(Math.Clamp(Context.Settings.GetInt("seconds", 300), 5, 24 * 3600));

    private string Label => Context.Settings.GetString("label") is { Length: > 0 } label && label != "Countdown" ? label : T("Countdown", "Geri sayım");

    private bool Running => _endsAt is not null;

    private TimeSpan Remaining => _endsAt is { } end ? end - DateTime.Now : _pausedAt ?? Total;

    private bool Finished => Running && Remaining <= TimeSpan.Zero;

    public override void Start()
    {
        Render();
        Context.Every(TimeSpan.FromSeconds(1), () => { if (Running) Render(); }, followsPower: false);
    }

    public override void OnAction(string action)
    {
        if (action == "toggle")
        {
            if (Finished) Reset();
            else if (Running)
            {
                _pausedAt = Remaining;
                _endsAt = null;
            }
            else _endsAt = DateTime.Now + (_pausedAt ?? Total);
        }
        else if (action == "reset") Reset();
        else if (action.StartsWith("set:", StringComparison.Ordinal) && int.TryParse(action[4..], CultureInfo.InvariantCulture, out int seconds)) SetLength(seconds);
        Render();
    }

    public override void OnInput(string action, string text)
    {
        text = text.Trim();
        if (action == "length" && ParseLength(text) is int seconds) SetLength(seconds);
        else if (action == "label")
        {
            Context.Settings["label"] = text.Length > 0 ? Ui.Short(text, 40) : "Countdown";
            Context.SaveSettings();
        }
        Render();
    }

    /// <summary>"12" is minutes, "1:30" minutes and seconds, "1:00:00" hours too.</summary>
    public static int? ParseLength(string text)
    {
        var parts = text.Split(':');
        if (parts.Length is < 1 or > 3 || parts.Any(p => !int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out _))) return null;
        var n = parts.Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        int seconds = n.Length switch { 1 => n[0] * 60, 2 => n[0] * 60 + n[1], _ => n[0] * 3600 + n[1] * 60 + n[2] };
        return seconds is >= 5 and <= 24 * 3600 ? seconds : null;
    }

    private void SetLength(int seconds)
    {
        Context.Settings["seconds"] = Math.Clamp(seconds, 5, 24 * 3600);
        Context.SaveSettings();
        Reset();
    }

    private void Reset()
    {
        _endsAt = null;
        _pausedAt = null;
    }

    private void Render()
    {
        var remaining = Finished ? TimeSpan.Zero : Remaining;
        double done = Finished ? 1 : 1 - remaining.TotalSeconds / Total.TotalSeconds;
        string tone = Finished ? "good" : "accent";
        string time = Ui.Clock(remaining);
        string state = Finished ? T("Time's up", "Süre doldu") : Running ? Label : _pausedAt is not null ? T("Paused", "Duraklatıldı") : Label;
        var view = Context.Globals.Compact
            ? View.Button("toggle", View.Ring(done, 34, tone, View.Text(Finished ? "✓" : ((int)Math.Ceiling(remaining.TotalMinutes)).ToString(CultureInfo.InvariantCulture), "caption")))
            : View.Row(6,
                View.Button("toggle", View.Ring(done, 30, tone, View.Glyph(Finished ? Ui.Reset : Running ? Ui.Pause : Ui.Play, 12, tone))),
                View.Button(View.OpenPanel, View.Column(0, View.Text(time, "title", Finished ? "good" : "default"), View.Text(Ui.Short(state, 14), "caption", "dim"))));

        int[] presets = [60, 180, 300, 600, 900, 1500, 1800, 3600];
        int total = (int)Total.TotalSeconds;
        var panel = Ui.Panel(10,
            Ui.Header(Label, state == Label ? T($"{Ui.Clock(Total)} in all", $"Toplam {Ui.Clock(Total)}") : state),
            View.Row(12, View.Ring(done, 56, tone), View.Text(time, "display", Finished ? "good" : "default")),
            View.Row(8,
                Ui.Action("toggle", Finished ? Ui.Reset : Running ? Ui.Pause : Ui.Play,
                    Finished ? T("Again", "Yeniden") : Running ? T("Pause", "Duraklat") : _pausedAt is not null ? T("Resume", "Sürdür") : T("Start", "Başlat"), "accent"),
                Ui.Action("reset", Ui.Reset, T("Reset", "Sıfırla"))),
            Ui.Chips(presets.Select(s => Ui.Chip("set:" + s, s < 3600 ? $"{s / 60}{T("m", "dk")}" : $"1{T("h", "sa")}", s == total))),
            View.Input("length", "", T("Length: minutes, or m:ss", "Süre: dakika ya da dk:sn")),
            View.Input("label", "", T("Name", "Ad")));
        Context.Show(view, Context.Globals.Compact ? 44 : Math.Max(104, 52 + time.Length * 9.5), panel);
    }
}

/// <summary>
/// A focus timer (Pomodoro): focus, short break, and a long break every few sessions. 1.x's settings: focusMinutes,
/// breakMinutes, longBreakMinutes, sessionsBeforeLongBreak, autoStartNext.
/// </summary>
public sealed class FocusWidget : Widget
{
    private bool _break;
    private int _session = 1;
    private DateTime? _endsAt;
    private TimeSpan? _pausedAt;
    private bool _reported;

    private int FocusMinutes => Math.Clamp(Context.Settings.GetInt("focusMinutes", 25), 1, 180);
    private int BreakMinutes => Math.Clamp(Context.Settings.GetInt("breakMinutes", 5), 1, 60);
    private int LongBreakMinutes => Math.Clamp(Context.Settings.GetInt("longBreakMinutes", 15), 1, 60);
    private int Sessions => Math.Clamp(Context.Settings.GetInt("sessionsBeforeLongBreak", 4), 2, 8);
    private bool AutoStart => Context.Settings.GetBool("autoStartNext", false);

    private bool LongBreak => _break && _session % Sessions == 0;

    private TimeSpan Length => TimeSpan.FromMinutes(_break ? (LongBreak ? LongBreakMinutes : BreakMinutes) : FocusMinutes);

    private TimeSpan Remaining => _endsAt is { } end ? end - DateTime.Now : _pausedAt ?? Length;

    public override void Start()
    {
        Render();
        Context.Every(TimeSpan.FromSeconds(1), Tick, followsPower: false);
    }

    private void Tick()
    {
        if (_endsAt is null) return;
        if (Remaining <= TimeSpan.Zero)
        {
            bool rest = !_break;
            Next(AutoStart);
            Context.Notify(rest ? T("Focus session over", "Odak oturumu bitti") : T("Break over", "Mola bitti"),
                rest ? T("Time for a break.", "Mola zamanı.") : T("Back to focus.", "Odağa dönme zamanı."));
        }
        Render();
    }

    /// <summary>On to the next phase; a break after focus, focus (and the next session) after a break.</summary>
    private void Next(bool start)
    {
        if (_break) _session = _session % Sessions + 1;
        _break = !_break;
        _pausedAt = null;
        _endsAt = start ? DateTime.Now + Length : null;
    }

    public override void OnAction(string action)
    {
        switch (action)
        {
            case "toggle":
                if (_endsAt is not null)
                {
                    _pausedAt = Remaining;
                    _endsAt = null;
                }
                else _endsAt = DateTime.Now + (_pausedAt ?? Length);
                break;
            case "skip":
                Next(start: false);
                break;
            case "reset":
                _break = false;
                _session = 1;
                _endsAt = null;
                _pausedAt = null;
                break;
            case "auto":
                Context.Settings["autoStartNext"] = !AutoStart;
                Context.SaveSettings();
                break;
            default:
                int colon = action.IndexOf(':');
                if (colon > 0 && int.TryParse(action[(colon + 1)..], CultureInfo.InvariantCulture, out int minutes))
                {
                    string key = action[..colon] switch { "focus" => "focusMinutes", "break" => "breakMinutes", "long" => "longBreakMinutes", _ => "" };
                    if (key.Length == 0) break;
                    Context.Settings[key] = minutes;
                    Context.SaveSettings();
                    if (_endsAt is null) _pausedAt = null;
                }
                break;
        }
        Render();
    }

    private void Render()
    {
        bool focusing = _endsAt is not null && !_break;
        if (focusing != _reported) Context.Report("focus", _reported = focusing);
        var remaining = Remaining;
        double done = 1 - remaining.TotalSeconds / Length.TotalSeconds;
        string tone = _break ? "good" : "accent";
        string phase = !_break ? T("Focus", "Odak") : LongBreak ? T("Long break", "Uzun mola") : T("Break", "Mola");
        string time = Ui.Clock(remaining);
        bool running = _endsAt is not null;
        var view = Context.Globals.Compact
            ? View.Button("toggle", View.Ring(done, 34, tone, View.Text(((int)Math.Ceiling(remaining.TotalMinutes)).ToString(CultureInfo.InvariantCulture), "caption")))
            : View.Row(6,
                View.Button("toggle", View.Ring(done, 30, tone, View.Glyph(running ? Ui.Pause : Ui.Play, 12, tone))),
                View.Button(View.OpenPanel, View.Column(0, View.Text(time, "title"), View.Text(phase, "caption", "dim"))));

        var panel = Ui.Panel(10,
            Ui.Header(phase, T($"Session {_session} of {Sessions}", $"{Sessions} oturumun {_session}. oturumu")),
            View.Row(12, View.Ring(done, 56, tone), View.Text(time, "display")),
            View.Row(8,
                Ui.Action("toggle", running ? Ui.Pause : Ui.Play, running ? T("Pause", "Duraklat") : T("Start", "Başlat"), "accent"),
                Ui.Action("skip", Ui.Next, T("Skip", "Geç")),
                Ui.Action("reset", Ui.Reset, T("Reset", "Sıfırla"))),
            View.Text(T("Focus", "Odak"), "caption", "dim"),
            Ui.Chips(new[] { 15, 25, 45, 60, 90 }.Select(m => Ui.Chip("focus:" + m, m + T(" min", " dk"), m == FocusMinutes))),
            View.Text(T("Break", "Mola"), "caption", "dim"),
            Ui.Chips(new[] { 3, 5, 10, 15 }.Select(m => Ui.Chip("break:" + m, m + T(" min", " dk"), m == BreakMinutes))),
            Ui.Action("auto", AutoStart ? Ui.Checked : Ui.Box, T("Start the next phase by itself", "Sonraki aşamayı kendiliğinden başlat"), AutoStart ? "accent" : "default"));
        Context.Show(view, Context.Globals.Compact ? 44 : Math.Max(104, 52 + time.Length * 9.5), panel);
    }
}
