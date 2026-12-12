using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CustomDock.Core;

/// <summary>
/// A request from another app or a script to show something in the notch: start, update or end a live activity, or
/// raise a short alert. The same shape comes from the command line (<c>DockHub.exe activity start --title …</c>), the
/// local API (JSON) and web widgets. Everything is checked here: lengths, the icon, buttons that may only open web links.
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

    // ------------------------------------------------------------------ JSON (local API, web widgets, the queue)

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

    public JsonObject ToJson()
    {
        var json = new JsonObject { ["action"] = Action.ToString().ToLowerInvariant(), ["id"] = Id };
        if (Title is not null) json["title"] = Title;
        if (Detail is not null) json["detail"] = Detail;
        if (Icon is not null) json["icon"] = Icon;
        if (Progress is { } p) json["progress"] = p;
        if (Countdown is { } c) json["countdown"] = c.TotalSeconds;
        if (Stopwatch) json["stopwatch"] = true;
        if (Lifetime is { } l) json["seconds"] = l.TotalSeconds;
        if (Source is not null) json["source"] = Source;
        if (Buttons is { } buttons)
            json["buttons"] = new JsonArray(buttons.Select(b => (JsonNode)new JsonObject { ["label"] = b.Label, ["url"] = b.Url }).ToArray());
        return json;
    }

    // ------------------------------------------------------------------ Command line

    /// <summary>
    /// Reads <c>activity &lt;start|update|end|alert&gt; [--id ID] [--title T] [--detail D] [--icon E7C3] [--progress 40]
    /// [--countdown 300] [--stopwatch] [--seconds 10] [--button "Label=https://…"]</c> (the arguments after the exe).
    /// Throws FormatException with a message for the user.
    /// </summary>
    public static ActivityRequest FromArguments(IReadOnlyList<string> args)
    {
        if (args.Count < 2 || !args[0].Equals("activity", StringComparison.OrdinalIgnoreCase))
            throw new FormatException("Usage: DockHub.exe activity start|update|end|alert --title \"...\" [options]");
        var kind = ParseKind(args[1]);
        string? id = null, title = null, detail = null, icon = null, source = null;
        double? progress = null, countdown = null, seconds = null;
        bool stopwatch = false;
        var buttons = new List<Button>();
        for (int i = 2; i < args.Count; i++)
        {
            string name = args[i].ToLowerInvariant();
            string Value()
            {
                if (i + 1 >= args.Count) throw new FormatException($"{args[i]} needs a value.");
                return args[++i];
            }
            double NumberValue()
            {
                string text = Value();
                return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                    ? value : throw new FormatException($"{name} needs a number, not '{text}'.");
            }
            switch (name)
            {
                case "--id": id = Value(); break;
                case "--title": title = Value(); break;
                case "--detail": detail = Value(); break;
                case "--icon": icon = Value(); break;
                case "--source": source = Value(); break;
                case "--progress": progress = NumberValue(); break;
                case "--countdown": countdown = NumberValue(); break;
                case "--seconds" or "--ttl": seconds = NumberValue(); break;
                case "--stopwatch": stopwatch = true; break;
                case "--button":
                    string button = Value();
                    int split = button.IndexOf('=');
                    if (split <= 0) throw new FormatException("--button needs \"Label=https://...\".");
                    buttons.Add(new Button(button[..split].Trim(), button[(split + 1)..].Trim()));
                    break;
                default: throw new FormatException($"Unknown option {args[i]}.");
            }
        }
        return new ActivityRequest
        {
            Action = kind,
            Id = id ?? (kind == Kind.Alert ? "alert" : "default"),
            Title = title,
            Detail = detail,
            Icon = icon,
            Progress = progress,
            Countdown = countdown is { } c ? TimeSpan.FromSeconds(c) : null,
            Stopwatch = stopwatch,
            Lifetime = seconds is { } s ? TimeSpan.FromSeconds(s) : null,
            Buttons = buttons.Count > 0 ? buttons : null,
            Source = source ?? "Command line",
        };
    }
}
