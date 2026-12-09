using System.Text;

namespace CustomDock.Core;

/// <summary>
/// What a bug report says about the PC. Nothing personal: no window titles, paths or names. <paramref name="Crash"/> is
/// <see cref="CrashRecord.Report"/> of the last crash (module, code, offset, exception type and frames) or null.
/// </summary>
public sealed record IssueEnvironment(
    string Version, string Windows, string Language, string TaskbarMode, int Displays, IReadOnlyList<string> Widgets,
    string? Crash = null);

/// <summary>
/// The GitHub issue that Settings › About › Report a problem opens, prefilled through the bug report form
/// (<c>.github/ISSUE_TEMPLATE/bug_report.yml</c>; each query parameter fills the field with that id).
/// </summary>
public static class IssueReport
{
    public const string NewIssueUrl = "https://github.com/sametgurtuna/DockHub/issues/new";
    public const string Template = "bug_report.yml";

    /// <summary>GitHub and browsers refuse addresses of about 8 KB; the report stays well below that.</summary>
    public const int MaxUrlLength = 4000;

    private const int MaxSetupLength = 1500;
    private const int MaxCrashLength = 1200;

    /// <summary>"Windows 11 23H2 (build 22631.4037)"; Windows 11 still calls itself Windows 10 in the registry.</summary>
    public static string WindowsName(int build, string? displayVersion, int updateRevision)
    {
        string name = build >= 22000 ? "Windows 11" : "Windows 10";
        if (!string.IsNullOrWhiteSpace(displayVersion)) name += " " + displayVersion.Trim();
        return updateRevision > 0 ? $"{name} (build {build}.{updateRevision})" : $"{name} (build {build})";
    }

    /// <summary>The setup summary for the form's "setup" field.</summary>
    public static string Setup(IssueEnvironment environment, int maxWidgets = int.MaxValue)
    {
        var sb = new StringBuilder();
        sb.Append("Language: ").AppendLine(environment.Language);
        sb.Append("Taskbar mode: ").AppendLine(environment.TaskbarMode);
        sb.Append("Displays: ").AppendLine(environment.Displays.ToString(System.Globalization.CultureInfo.InvariantCulture));

        var widgets = environment.Widgets
            .GroupBy(w => w, StringComparer.Ordinal)
            .Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key)
            .ToList();
        var shown = widgets.Take(maxWidgets).ToList();
        sb.Append("Widgets: ");
        if (widgets.Count == 0) sb.Append("none");
        else if (shown.Count == 0) sb.Append($"{widgets.Count} kinds");
        else sb.Append(string.Join(", ", shown));
        if (shown.Count > 0 && shown.Count < widgets.Count) sb.Append($", and {widgets.Count - shown.Count} more");
        return sb.ToString();
    }

    /// <summary>The new-issue address with the form's fields filled in, never longer than <see cref="MaxUrlLength"/>.</summary>
    public static string BuildUrl(IssueEnvironment environment)
    {
        string version = Clip(environment.Version, 40);
        string windows = Clip(environment.Windows, 100);
        string? crash = environment.Crash is { } c ? Clip(c, MaxCrashLength) : null;
        // Fewer widgets until it fits, so the list ends with "and N more" rather than a cut-off name
        // (non-Latin text grows up to nine times when escaped).
        foreach (int maxWidgets in new[] { int.MaxValue, 30, 15, 5, 0 })
        {
            string setup = Setup(environment, maxWidgets);
            if (setup.Length > MaxSetupLength) continue;
            string url = Url(version, windows, setup, crash);
            if (url.Length <= MaxUrlLength) return url;
        }
        return Url(version, windows, Clip(Setup(environment, 0), 200), crash is null ? null : Clip(crash, 300));
    }

    private static string Url(string version, string windows, string setup, string? crash)
        => $"{NewIssueUrl}?template={Template}&version={Uri.EscapeDataString(version)}"
           + $"&windows={Uri.EscapeDataString(windows)}&setup={Uri.EscapeDataString(setup)}"
           + (crash is null ? "" : $"&crash={Uri.EscapeDataString(crash)}");

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}

/// <summary>
/// What Settings › About › Send feedback sends: the feature it is about, a rating from 1 to 5 (0 when not given) and
/// two free texts. Opened as a prefilled GitHub issue through <c>.github/ISSUE_TEMPLATE/feedback.yml</c>.
/// </summary>
public sealed record Feedback(string Feature, int Rating, string Good, string Bad);

public static class FeedbackReport
{
    public const string Template = "feedback.yml";
    private const int MaxTextLength = 1200;

    public static string BuildUrl(Feedback feedback, IssueEnvironment environment)
    {
        string feature = Clip(feedback.Feature.Trim(), 80);
        string rating = feedback.Rating is >= 1 and <= 5 ? $"{feedback.Rating} of 5" : "";
        string title = feature.Length > 0 ? $"Feedback: {feature}" : "Feedback";
        foreach (int max in new[] { MaxTextLength, 600, 250 })
        {
            string url = $"{IssueReport.NewIssueUrl}?template={Template}&title={Uri.EscapeDataString(title)}"
                + $"&feature={Uri.EscapeDataString(feature)}&rating={Uri.EscapeDataString(rating)}"
                + $"&good={Uri.EscapeDataString(Clip(feedback.Good.Trim(), max))}&bad={Uri.EscapeDataString(Clip(feedback.Bad.Trim(), max))}"
                + $"&version={Uri.EscapeDataString(Clip(environment.Version, 40))}&windows={Uri.EscapeDataString(Clip(environment.Windows, 100))}"
                + $"&setup={Uri.EscapeDataString(IssueReport.Setup(environment, 15))}";
            if (url.Length <= IssueReport.MaxUrlLength) return url;
        }
        return $"{IssueReport.NewIssueUrl}?template={Template}&title={Uri.EscapeDataString(title)}&feature={Uri.EscapeDataString(feature)}"
            + $"&rating={Uri.EscapeDataString(rating)}&version={Uri.EscapeDataString(Clip(environment.Version, 40))}";
    }

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
