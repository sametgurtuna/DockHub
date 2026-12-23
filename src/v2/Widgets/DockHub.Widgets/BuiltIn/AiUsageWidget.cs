using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Assistant;
using DockHub.Core.Protocol;
using DockHub.Core.Settings;

namespace DockHub.Widgets.BuiltIn;

/// <summary>
/// 1.x's "ai-usage" (numbers, rings, bars; provider, refreshMinutes, geminiDailyLimit): the limits of an AI coding
/// assistant read on this PC. Claude Code answers "claude -p /usage" in a hidden process; Codex and Gemini CLI write
/// logs that are only read. When the Claude CLI's answer isn't understood twice in a row the checks pause until
/// "Check now", so a CLI that sends "/usage" to the model as a prompt never spends the subscription on its own.
/// </summary>
public sealed class AiUsageWidget : Widget
{
    private static readonly string[] Providers = ["claude", "codex", "gemini"];

    private AiLimits? _limits;
    private string? _problem;
    private bool _loading, _paused;
    private int _failures;
    private DateTime _next = DateTime.MinValue;

    /// <summary>1.x wrote the provider by name ("Codex") or, in older files, by number.</summary>
    private string Provider => Context.Settings["provider"] is JsonValue v && v.TryGetValue(out int n) && n is >= 0 and < 3 ? Providers[n]
        : Context.Settings.GetString("provider")?.ToLowerInvariant() is { } p && Providers.Contains(p) ? p : "claude";
    private TimeSpan Interval => TimeSpan.FromMinutes(Math.Clamp(Context.Settings.GetInt("refreshMinutes", 15), 5, 120));
    private int GeminiLimit => Math.Clamp(Context.Settings.GetInt("geminiDailyLimit", 1000), 1, 1_000_000);

    private string Title => Provider switch { "codex" => "OpenAI Codex", "gemini" => "Gemini CLI", _ => "Claude Code" };

    public override void Start()
    {
        Render();
        // Codex's and Gemini's logs are read at once; Claude's check, a whole process, waits for the next minute.
        if (Provider == "claude") _next = DateTime.Now.AddSeconds(30);
        else Refresh();
        Context.Every(TimeSpan.FromMinutes(1), Tick);
    }

    private void Tick()
    {
        if (_paused || _loading || DateTime.Now < _next) { Render(); return; }
        Refresh();
    }

    private void Refresh()
    {
        _loading = true;
        string provider = Provider;
        int limit = GeminiLimit;
        Context.Run(() => Task.Run(() => Read(provider, limit)), result =>
        {
            _loading = false;
            (_limits, _problem) = result;
            if (_limits is not null)
            {
                _failures = 0;
                _next = DateTime.Now + Interval;
            }
            else
            {
                _failures++;
                _next = DateTime.Now + (_failures switch { 1 => TimeSpan.FromMinutes(10), 2 => TimeSpan.FromMinutes(20), _ => TimeSpan.FromHours(1) });
                if (provider == "claude" && _problem == "unknown" && _failures >= 2) _paused = true;
            }
            Render();
        }, e =>
        {
            _loading = false;
            _problem = "error";
            _next = DateTime.Now.AddMinutes(10);
            Context.Log("ai usage: " + e.Message);
            Render();
        });
    }

    private static (AiLimits?, string?) Read(string provider, int geminiLimit)
    {
        var now = DateTime.Now;
        switch (provider)
        {
            case "codex":
                return Directory.Exists(AiUsage.CodexHome) ? AiUsage.ReadCodex(AiUsage.CodexHome, now) is { } c ? (c, null) : (null, "empty") : (null, "missing");
            case "gemini":
                return AiUsage.ReadGemini(AiUsage.GeminiHome, geminiLimit, now) is { } g ? (g, null) : (null, "missing");
            default:
                if (!OperatingSystem.IsWindows() || !ClaudePresent()) return (null, "missing");
                var (output, timedOut) = RunClaude();
                if (timedOut) return (null, "timeout");
                if (string.IsNullOrWhiteSpace(output)) return (null, "error");
                var u = AiUsage.ParseClaude(output);
                if (u.Session is null && u.Week is null) return (null, AiUsage.AsksToSignIn(output) ? "login" : "unknown");
                return (new AiLimits(u.Session, null, "5h", u.Week, null, "week", Join(u.SessionResets, u.WeekResets)), null);
        }
    }

    private static string? Join(string? a, string? b) => a is null && b is null ? null : string.Join(" · ", new[] { a, b }.Where(x => x is not null));

    /// <summary>The process PATH with the user's and the machine's, as the CLI may have been installed after DockHub started.</summary>
    private static string Path()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parts = new List<string>();
        foreach (var target in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
            foreach (var segment in (Environment.GetEnvironmentVariable("PATH", target) ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
                if (seen.Add(segment)) parts.Add(segment);
        return string.Join(';', parts);
    }

    private static bool ClaudePresent()
    {
        foreach (var dir in Path().Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            foreach (var ext in new[] { ".cmd", ".exe", ".bat", "" })
            {
                try { if (File.Exists(System.IO.Path.Combine(dir, "claude" + ext))) return true; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            }
        return false;
    }

    private static (string? Output, bool TimedOut) RunClaude()
    {
        var psi = new ProcessStartInfo("cmd.exe", "/d /c claude -p \"/usage\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        psi.Environment["Path"] = Path();
        // Started from inside a Claude Code session, the CLI must not think it is nested.
        foreach (var name in psi.Environment.Keys.Where(k => k.StartsWith("CLAUDE_CODE", StringComparison.OrdinalIgnoreCase) || k.Equals("CLAUDECODE", StringComparison.OrdinalIgnoreCase)).ToList())
            psi.Environment.Remove(name);
        using var process = Process.Start(psi);
        if (process is null) return (null, false);
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(45_000))
        {
            try { process.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return (null, true);
        }
        string output = stdout.GetAwaiter().GetResult();
        return (string.IsNullOrWhiteSpace(output) ? stderr.GetAwaiter().GetResult() : output, false);
    }

    public override void OnAction(string action)
    {
        if (action == "refresh")
        {
            _paused = false;
            _failures = 0;
            _next = DateTime.MinValue;
            if (!_loading) Refresh();
        }
        else if (action.StartsWith("provider:", StringComparison.Ordinal) && Providers.Contains(action[9..]))
        {
            Context.Settings["provider"] = action[9..];
            Context.SaveSettings();
            _limits = null;
            _problem = null;
            _paused = false;
            _failures = 0;
            _next = DateTime.MinValue;
            if (!_loading) Refresh();
        }
        Render();
    }

    private string Label(string label) => label switch
    {
        "week" => T("Week", "Hafta"),
        "today" => T("Today", "Bugün"),
        _ => label.EndsWith('h') ? T($"{label[..^1]} hours", $"{label[..^1]} saat") : label,
    };

    private string Problem => _problem switch
    {
        "missing" => Provider switch { "codex" => T("Codex isn't on this PC", "Bu bilgisayarda Codex yok"), "gemini" => T("Gemini CLI isn't on this PC", "Bu bilgisayarda Gemini CLI yok"), _ => T("The claude command wasn't found", "claude komutu bulunamadı") },
        "login" => T("Sign in to Claude Code first", "Önce Claude Code'a giriş yapın"),
        "timeout" => T("No answer in 45 seconds", "45 saniyede yanıt gelmedi"),
        "empty" => T("No limits in Codex's logs yet", "Codex kayıtlarında henüz limit yok"),
        "unknown" => _paused ? T("Answer not understood; paused until Check now", "Yanıt anlaşılmadı; Şimdi bak'a kadar durdu") : T("Answer not understood", "Yanıt anlaşılmadı"),
        null => _loading ? T("Checking…", "Bakılıyor…") : "…",
        _ => T("Couldn't check", "Bakılamadı"),
    };

    private static string Tone(double percent) => percent >= 90 ? "bad" : percent >= 70 ? "warn" : "accent";

    private static string Pct(double? value) => value is { } v ? Math.Round(v).ToString(CultureInfo.InvariantCulture) + "%" : "–";

    private string Resets(DateTime? at) => at is not { } r ? "" : T("resets ", "sıfırlanır ") + (r.Date == DateTime.Today ? r.ToString("t", CultureInfo.CurrentCulture) : r.ToString("ddd t", CultureInfo.CurrentCulture));

    /// <summary>1.x's colors: orange for the short limit, blue for the long one, red when one is nearly used up.</summary>
    private static string First(AiLimits l) => l.Primary >= 90 ? "bad" : "orange";
    private static string Second(double value) => value >= 90 ? "bad" : "blue";
    private static string Points(double? value) => value is { } v ? Ui.Points(v / 100) : "–";

    private void Render()
    {
        var l = _limits;
        bool compact = Context.Globals.Compact;
        JsonObject root;
        double width;
        if (l is null)
        {
            root = View.Button(View.OpenPanel, View.Column(0, View.Glyph(0xE945, 16, "orange"), compact ? null : View.Text(_loading ? "…" : T("AI usage", "AI kullanımı"), "caption", "dim")));
            width = compact ? 44 : 80;
        }
        else if (Context.Variant == "rings" || compact)
        {
            var rings = new List<JsonObject?> { compact ? View.Ring((l.Primary ?? 0) / 100, 26, First(l), View.Text(Points(l.Primary), "caption")) : Ui.Gauge((l.Primary ?? 0) / 100, First(l), View.Text(Points(l.Primary), "caption"), Label(l.PrimaryLabel)) };
            if (!compact && l.Secondary is { } s) rings.Add(Ui.Gauge(s / 100, Second(s), View.Text(Points(s), "caption"), Label(l.SecondaryLabel ?? "week")));
            root = View.Button(View.OpenPanel, View.Stack(compact ? "v" : "h", compact ? 6 : 16, rings));
            width = compact ? 44 : 90;
        }
        else if (Context.Variant == "bars")
        {
            root = View.Button(View.OpenPanel, View.Column(3,
                Ui.Meter(Label(l.PrimaryLabel), (l.Primary ?? 0) / 100, First(l), Pct(l.Primary)),
                l.Secondary is { } s ? Ui.Meter(Label(l.SecondaryLabel ?? "week"), s / 100, Second(s), Pct(s)) : null));
            width = 170;
        }
        else
        {
            root = View.Button(View.OpenPanel, View.Row(18,
                Ui.Stat(Pct(l.Primary), Label(l.PrimaryLabel), First(l)),
                l.Secondary is { } s ? Ui.Stat(Pct(s), Label(l.SecondaryLabel ?? "week"), Second(s)) : null));
            width = 96;
        }
        var lines = new List<JsonObject?> { Ui.Header(Title, l is null ? Problem : l.Detail) };
        if (l is not null)
        {
            lines.Add(View.Row(8, View.Text(Label(l.PrimaryLabel), "body"), View.Bar((l.Primary ?? 0) / 100, First(l)), View.Text(Pct(l.Primary), "body"), View.Text(Resets(l.PrimaryResets), "caption", "dim")));
            if (l.Secondary is { } s)
                lines.Add(View.Row(8, View.Text(Label(l.SecondaryLabel ?? "week"), "body"), View.Bar(s / 100, Second(s)), View.Text(Pct(s), "body"), View.Text(Resets(l.SecondaryResets), "caption", "dim")));
        }
        lines.Add(View.Wrap(T("Read on this PC; nothing is sent anywhere.", "Bu bilgisayarda okunur; hiçbir yere gönderilmez."), "dim"));
        lines.Add(Ui.Chips(Providers.Select(p => Ui.Chip("provider:" + p, p switch { "codex" => "Codex", "gemini" => "Gemini", _ => "Claude" }, p == Provider))));
        lines.Add(Ui.Chip("refresh", T("Check now", "Şimdi bak"), false));
        Context.Show(root, width, Ui.Panel(8, lines));
    }
}
