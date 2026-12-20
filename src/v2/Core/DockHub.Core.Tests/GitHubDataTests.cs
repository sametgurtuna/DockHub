using DockHub.Core.Dev;

namespace DockHub.Core.Tests;

/// <summary>Mirrors macos/Tests/DockHubCoreTests/GitHubDataTests.swift.</summary>
public class GitHubDataTests
{
    private const string Notifications = """
        [
          {"id":"1","reason":"review_requested","updated_at":"2026-12-16T10:00:00Z",
           "subject":{"title":"Add the assistant","url":"https://api.github.com/repos/acme/dock/pulls/42","type":"PullRequest"},
           "repository":{"full_name":"acme/dock"}},
          {"id":"2","reason":"subscribed","updated_at":"2026-12-15T08:30:00Z",
           "subject":{"title":"v2.0","url":null,"type":"Release"},
           "repository":{"full_name":"acme/site"}}
        ]
        """;

    [Fact]
    public void Notifications_open_the_right_page()
    {
        var list = GitHubData.ParseNotifications(Notifications);
        Assert.Equal(2, list.Count);
        Assert.Equal("Add the assistant", list[0].Title);
        Assert.Equal("acme/dock", list[0].Repo);
        Assert.Equal("PullRequest", list[0].Type);
        Assert.Equal("review_requested", list[0].Reason);
        Assert.Equal("https://github.com/acme/dock/pull/42", list[0].Url);
        Assert.Equal(new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc), list[0].Updated);
        Assert.Equal("https://github.com/acme/site", list[1].Url);
    }

    [Theory]
    [InlineData("https://api.github.com/repos/o/r/issues/7", "https://github.com/o/r/issues/7")]
    [InlineData("https://api.github.com/repos/o/r/commits/abc", "https://github.com/o/r/commit/abc")]
    [InlineData("https://api.github.com/repos/o/r/releases/99", "https://github.com/o/r/releases")]
    [InlineData("https://api.github.com/repos/o/r", "https://github.com/o/r")]
    [InlineData(null, "https://github.com/x/y")]
    public void Api_addresses_become_pages(string? api, string web) => Assert.Equal(web, GitHubData.WebUrl(api, "x/y"));

    [Fact]
    public void Pulls_come_from_the_search()
    {
        const string json = """
            {"total_count":1,"items":[{"number":12,"title":"Fix the dock","html_url":"https://github.com/o/r/pull/12",
              "repository_url":"https://api.github.com/repos/o/r","draft":true,"updated_at":"2026-12-16T09:00:00Z"}]}
            """;
        var pull = Assert.Single(GitHubData.ParsePulls(json));
        Assert.Equal(("o/r", 12, "Fix the dock", true), (pull.Repo, pull.Number, pull.Title, pull.Draft));
        Assert.Equal("https://github.com/o/r/pull/12", pull.Url);
        Assert.Empty(GitHubData.ParsePulls("""{"message":"Bad credentials"}"""));
        Assert.Equal("abc123", GitHubData.HeadSha("""{"head":{"sha":"abc123"}}"""));
        Assert.Null(GitHubData.HeadSha("{}"));
    }

    [Theory]
    [InlineData("""{"check_runs":[]}""", CheckState.None)]
    [InlineData("""{"check_runs":[{"status":"completed","conclusion":"success"},{"status":"completed","conclusion":"skipped"}]}""", CheckState.Success)]
    [InlineData("""{"check_runs":[{"status":"completed","conclusion":"success"},{"status":"in_progress","conclusion":null}]}""", CheckState.Pending)]
    [InlineData("""{"check_runs":[{"status":"in_progress"},{"status":"completed","conclusion":"failure"}]}""", CheckState.Failure)]
    [InlineData("""{"check_runs":[{"status":"completed","conclusion":"timed_out"}]}""", CheckState.Failure)]
    public void Checks_are_summed_up(string json, CheckState state) => Assert.Equal(state, GitHubData.Summarize(json));

    [Fact]
    public void Searches_ask_for_the_users_own_pulls()
    {
        Assert.Contains("author%3A%40me", GitHubData.MyPullsUrl);
        Assert.Contains("review-requested%3A%40me", GitHubData.ReviewsUrl);
        Assert.Equal("https://api.github.com/repos/o/r/commits/s/check-runs?per_page=100", GitHubData.CheckRunsUrl("o/r", "s"));
        Assert.Equal("o/r", GitHubData.RepoFromApiUrl("https://api.github.com/repos/o/r/pulls/1"));
        Assert.Equal("", GitHubData.RepoFromApiUrl("https://example.com"));
    }
}
