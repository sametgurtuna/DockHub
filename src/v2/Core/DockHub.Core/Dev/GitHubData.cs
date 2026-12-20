using System.Globalization;
using System.Text.Json;

namespace DockHub.Core.Dev;

public sealed record GitHubNotification(string Id, string Title, string Repo, string Type, string Reason, DateTime Updated, string Url);

/// <summary>The checks of a pull request's last commit, summed up.</summary>
public enum CheckState { None, Pending, Success, Failure }

public sealed record GitHubPull(string Repo, int Number, string Title, string Url, bool Draft, DateTime Updated)
{
    public CheckState Checks { get; init; } = CheckState.None;
}

/// <summary>
/// The GitHub widget's reading of the REST API (with the user's personal access token): notifications, the user's open
/// pull requests and those waiting for their review, and the checks on a commit. Mirrors
/// macos/Sources/DockHubCore/GitHubData.swift.
/// </summary>
public static class GitHubData
{
    public const string Api = "https://api.github.com";

    /// <summary>Where to make a token: classic, with the scopes the widget reads (notifications, and repo for private pull requests).</summary>
    public const string NewTokenUrl = "https://github.com/settings/tokens/new?scopes=notifications,repo&description=DockHub";

    public static string NotificationsUrl => Api + "/notifications?per_page=30";

    public static string MyPullsUrl => Api + "/search/issues?q=" + Uri.EscapeDataString("is:pr is:open archived:false author:@me") + "&sort=updated&per_page=20";

    public static string ReviewsUrl => Api + "/search/issues?q=" + Uri.EscapeDataString("is:pr is:open archived:false review-requested:@me") + "&sort=updated&per_page=20";

    public static string PullUrl(string repo, int number) => $"{Api}/repos/{repo}/pulls/{number}";

    public static string CheckRunsUrl(string repo, string sha) => $"{Api}/repos/{repo}/commits/{sha}/check-runs?per_page=100";

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static DateTime Time(JsonElement e, string name) =>
        DateTime.TryParse(Str(e, name), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
            ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : DateTime.MinValue;

    /// <summary>"https://api.github.com/repos/o/r" → "o/r".</summary>
    public static string RepoFromApiUrl(string url)
    {
        const string marker = "/repos/";
        int i = url.IndexOf(marker, StringComparison.Ordinal);
        if (i < 0) return "";
        var parts = url[(i + marker.Length)..].Split('/');
        return parts.Length >= 2 ? $"{parts[0]}/{parts[1]}" : "";
    }

    /// <summary>The page to open for an API address: pulls → pull, issues and commits as they are; anything else the repository.</summary>
    public static string WebUrl(string? apiUrl, string repo)
    {
        string home = $"https://github.com/{repo}";
        if (string.IsNullOrEmpty(apiUrl) || RepoFromApiUrl(apiUrl) is not { Length: > 0 } r) return home;
        var rest = apiUrl[(apiUrl.IndexOf("/repos/", StringComparison.Ordinal) + 7 + r.Length)..].Trim('/').Split('/');
        if (rest.Length >= 2)
        {
            switch (rest[0])
            {
                case "pulls": return $"https://github.com/{r}/pull/{rest[1]}";
                case "issues": return $"https://github.com/{r}/issues/{rest[1]}";
                case "commits": return $"https://github.com/{r}/commit/{rest[1]}";
                case "releases": return $"https://github.com/{r}/releases";
            }
        }
        return $"https://github.com/{r}";
    }

    public static List<GitHubNotification> ParseNotifications(string json)
    {
        var list = new List<GitHubNotification>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var n in doc.RootElement.EnumerateArray())
        {
            var subject = n.TryGetProperty("subject", out var s) ? s : default;
            var repository = n.TryGetProperty("repository", out var r) ? r : default;
            string repo = Str(repository, "full_name");
            string? api = subject.ValueKind == JsonValueKind.Object && subject.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
            list.Add(new GitHubNotification(Str(n, "id"), Str(subject, "title"), repo, Str(subject, "type"), Str(n, "reason"), Time(n, "updated_at"), WebUrl(api, repo)));
        }
        return list;
    }

    /// <summary>Pull requests from a search answer.</summary>
    public static List<GitHubPull> ParsePulls(string json)
    {
        var list = new List<GitHubPull>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return list;
        foreach (var p in items.EnumerateArray())
        {
            int number = p.TryGetProperty("number", out var n) && n.TryGetInt32(out int v) ? v : 0;
            bool draft = p.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True;
            list.Add(new GitHubPull(RepoFromApiUrl(Str(p, "repository_url")), number, Str(p, "title"), Str(p, "html_url"), draft, Time(p, "updated_at")));
        }
        return list;
    }

    /// <summary>The last commit of a pull request (from its own answer), for the checks.</summary>
    public static string? HeadSha(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("head", out var head) && Str(head, "sha") is { Length: > 0 } sha ? sha : null;
    }

    /// <summary>Any failed check fails; any still running is pending; otherwise success (skipped and neutral count as fine).</summary>
    public static CheckState Summarize(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("check_runs", out var runs) || runs.ValueKind != JsonValueKind.Array || runs.GetArrayLength() == 0)
            return CheckState.None;
        bool pending = false;
        foreach (var run in runs.EnumerateArray())
        {
            if (Str(run, "status") != "completed")
            {
                pending = true;
                continue;
            }
            if (Str(run, "conclusion") is "failure" or "timed_out" or "cancelled" or "action_required" or "startup_failure")
                return CheckState.Failure;
        }
        return pending ? CheckState.Pending : CheckState.Success;
    }
}
