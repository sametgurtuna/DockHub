using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DockHub.Core.Media;

/// <summary>
/// What a web widget asks to show in the notch (1.x's rules): start, update or end a live activity, or raise a short
/// alert. Everything is checked here: lengths, the icon, buttons that may only open web links.
/// </summary>
public sealed partial class ActivityRequest
{
    public const int MaxTitle = 60, MaxDetail = 140, MaxButtons = 2, MaxButtonLabel = 24;
    public static readonly TimeSpan MaxCountdown = TimeSpan.FromDays(7);
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(2);
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromHours(24);

    public enum Kind { Start, Update, End, Alert }

    public sealed record Button(string Label, string Url);

    public Kind Action { get; init; }
    public string Id { get; init; } = "";
    public string? Title { get; init; }
    public string? Detail { get; init; }
    /// <summary>A Segoe Fluent Icons code point ("E7C3"), or a single character.</summary>
    public string? Icon { get; init; }
    /// <summary>0 to 100.</summary>
    public double? Progress { get; init; }
    public TimeSpan? Countdown { get; init; }
    public bool Stopwatch { get; init; }
    public IReadOnlyList<Button>? Buttons { get; init; }
    /// <summary>For an alert: how long it stays. For an activity: how long it lives without an update.</summary>
    public TimeSpan? Lifetime { get; init; }
    /// <summary>Who sent it (an app's name, a widget's name), for the log.</summary>
    public string? Source { get; init; }

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex IdPattern();

    /// <summary>The icon as the character to draw, or null for the default.</summary>
    public string? Glyph()
    {
        if (string.IsNullOrWhiteSpace(Icon)) return null;
        string icon = Icon.Trim();
        if (icon.StartsWith("\\u", StringComparison.OrdinalIgnoreCase) || icon.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) icon = icon[2..];
        if (icon.Length is >= 4 and <= 5 && int.TryParse(icon, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code)
            && code is >= 0xE000 and <= 0xF8FF)
            return char.ConvertFromUtf32(code);
        return new System.Globalization.StringInfo(icon).LengthInTextElements == 1 ? icon : null;
    }

    /// <summary>Why the request can't be used, or null when it is fine.</summary>
    public string? Problem()
    {
        if (Action != Kind.Alert && !IdPattern().IsMatch(Id)) return "id must be 1 to 64 letters, digits, '.', '_' or '-'.";
        if (Action is Kind.Start or Kind.Alert && string.IsNullOrWhiteSpace(Title)) return "title is required.";
        if (Title is { Length: > MaxTitle }) return $"title is longer than {MaxTitle} characters.";
        if (Detail is { Length: > MaxDetail }) return $"detail is longer than {MaxDetail} characters.";
        if (Progress is { } p && (double.IsNaN(p) || p < 0 || p > 100)) return "progress must be between 0 and 100.";
        if (Countdown is { } c && (c <= TimeSpan.Zero || c > MaxCountdown)) return "countdown must be between 1 second and 7 days.";
        if (Countdown is not null && Stopwatch) return "an activity is a countdown or a stopwatch, not both.";
        if (Icon is not null && Glyph() is null) return "icon must be a Segoe Fluent Icons code such as E7C3, or one character.";
        if (Lifetime is { } l && (l <= TimeSpan.Zero || l > MaxLifetime)) return "seconds/ttl must be between 1 second and 24 hours.";
        if (Buttons is { } buttons)
        {
            if (buttons.Count > MaxButtons) return $"at most {MaxButtons} buttons.";
            foreach (var b in buttons)
            {
                if (string.IsNullOrWhiteSpace(b.Label) || b.Label.Length > MaxButtonLabel) return $"a button needs a label of up to {MaxButtonLabel} characters.";
                if (!IsWebLink(b.Url)) return "a button can only open an http or https link.";
            }
        }
        return null;
    }

    public static bool IsWebLink(string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    /// <summary>This update laid over the activity as it was: only the fields it sets change.</summary>
    public ActivityRequest MergedOnto(ActivityRequest? before)
    {
        if (before is null) return this;
        // A new countdown or a stopwatch replaces the other kind of time.
        bool timeGiven = Countdown is not null || Stopwatch;
        return new ActivityRequest
        {
            Action = Kind.Start,
            Id = Id,
            Title = Title ?? before.Title,
            Detail = Detail ?? before.Detail,
            Icon = Icon ?? before.Icon,
            Progress = Progress ?? before.Progress,
            Countdown = timeGiven ? Countdown : before.Countdown,
            Stopwatch = timeGiven ? Stopwatch : before.Stopwatch,
            Buttons = Buttons ?? before.Buttons,
            Lifetime = Lifetime ?? before.Lifetime,
            Source = Source ?? before.Source,
        };
    }

    // ------------------------------------------------------------------ JSON

    /// <summary>
    /// Reads {"action","id","title","detail","icon","progress","countdown","stopwatch","seconds","buttons":[{"label","url"}]}.
    /// Throws FormatException with a message for the caller when the JSON doesn't fit.
    /// </summary>
    public static ActivityRequest FromJson(JsonObject json, Kind? action = null, string? source = null)
    {
        try
        {
            var kind = action ?? ParseKind(json["action"]?.GetValue<string>() ?? "start");
            var buttons = json["buttons"] is JsonArray array
                ? array.OfType<JsonObject>().Select(b => new Button(b["label"]?.GetValue<string>() ?? "", b["url"]?.GetValue<string>() ?? "")).ToList()
                : null;
            return new ActivityRequest
            {
                Action = kind,
                Id = json["id"]?.GetValue<string>() ?? (kind == Kind.Alert ? "alert" : ""),
                Title = json["title"]?.GetValue<string>(),
                Detail = json["detail"]?.GetValue<string>(),
                Icon = json["icon"]?.GetValue<string>(),
                Progress = Number(json["progress"]),
                Countdown = Number(json["countdown"]) is { } seconds ? TimeSpan.FromSeconds(seconds) : null,
                Stopwatch = json["stopwatch"]?.GetValue<bool>() ?? false,
                Lifetime = Number(json["seconds"] ?? json["ttl"]) is { } life ? TimeSpan.FromSeconds(life) : null,
                Buttons = buttons,
                Source = source ?? json["source"]?.GetValue<string>(),
            };
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or ArgumentException)
        {
            throw new FormatException("The request isn't valid: " + ex.Message, ex);
        }
    }

    private static double? Number(JsonNode? node) => node is null ? null : node.GetValue<double>();

    public static Kind ParseKind(string text) => text.Trim().ToLowerInvariant() switch
    {
        "start" => Kind.Start,
        "update" => Kind.Update,
        "end" or "stop" => Kind.End,
        "alert" => Kind.Alert,
        _ => throw new FormatException($"Unknown action '{text}': use start, update, end or alert."),
    };
}

/// <summary>
/// The live activities shown now. Each lives until it is ended or goes without an update for its lifetime (two hours
/// unless it says otherwise), so a widget that dies doesn't leave one behind. At most <see cref="Max"/> at once.
/// </summary>
public sealed class ActivityBoard(TimeProvider? time = null)
{
    public const int Max = 8;

    /// <summary>An activity with its clock: a countdown keeps its end, and a stopwatch its start, across updates.</summary>
    public sealed record Live(ActivityRequest Request, DateTimeOffset Expires, DateTimeOffset? EndsAt, DateTimeOffset? StartedAt)
    {
        /// <summary>0 to 1: the progress it gave, or how much of the countdown has passed.</summary>
        public double? Level(DateTimeOffset now) => Request.Progress is { } p ? p / 100
            : EndsAt is { } end && Request.Countdown is { } total ? Math.Clamp(1 - (end - now) / total, 0, 1)
            : null;

        /// <summary>The second line: the detail, and the time left or passed.</summary>
        public string Detail(DateTimeOffset now)
        {
            string? clock = EndsAt is { } end ? Clock(end - now) : StartedAt is { } start ? Clock(now - start) : null;
            return string.Join(" · ", new[] { clock, Request.Detail }.Where(t => !string.IsNullOrWhiteSpace(t)));
        }

        private static string Clock(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
        }
    }

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    // Last changed last.
    private readonly List<Live> _live = [];

    public int Count => _live.Count;

    /// <summary>The one to show: the last started or updated.</summary>
    public Live? Current
    {
        get
        {
            _live.RemoveAll(l => l.Expires <= _time.GetUtcNow());
            return _live.Count > 0 ? _live[^1] : null;
        }
    }

    /// <summary>Applies a start, update or end; why it was refused, or null. (An alert isn't kept: the notch shows it.)</summary>
    public string? Apply(ActivityRequest request)
    {
        if (request.Problem() is { } problem) return problem;
        if (request.Action == ActivityRequest.Kind.Alert) return null;
        _ = Current; // the expired ones go first
        int at = _live.FindIndex(l => l.Request.Id == request.Id);
        var before = at >= 0 ? _live[at] : null;
        if (request.Action == ActivityRequest.Kind.End)
        {
            if (at >= 0) _live.RemoveAt(at);
            return null;
        }
        if (request.Action == ActivityRequest.Kind.Update && before is null) return $"No activity with id '{request.Id}': start it first.";
        if (before is null && _live.Count >= Max) return $"At most {Max} activities at once.";
        var merged = request.Action == ActivityRequest.Kind.Start ? request : request.MergedOnto(before!.Request);
        var now = _time.GetUtcNow();
        DateTimeOffset? ends = merged.Countdown is { } countdown
            ? before?.Request.Countdown == countdown && before.EndsAt is { } same ? same : now + countdown
            : null;
        DateTimeOffset? started = merged.Stopwatch ? before is { Request.Stopwatch: true, StartedAt: { } since } ? since : now : null;
        if (at >= 0) _live.RemoveAt(at);
        _live.Add(new Live(merged, now + (merged.Lifetime ?? ActivityRequest.DefaultLifetime), ends, started));
        return null;
    }

    public void End(string id) => _live.RemoveAll(l => l.Request.Id == id);
}
