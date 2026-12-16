import XCTest
@testable import DockHubCore

/// Windows karsiligi: tests/CustomDock.Tests/GitHubDataTests.cs.
final class GitHubDataTests: XCTestCase {
    func testNotificationsOpenTheRightPage() {
        let json = """
        [{"id":"1","reason":"review_requested","updated_at":"2026-12-16T10:00:00Z",
          "subject":{"title":"Add the assistant","url":"https://api.github.com/repos/acme/dock/pulls/42","type":"PullRequest"},
          "repository":{"full_name":"acme/dock"}},
         {"id":"2","reason":"subscribed","updated_at":"2026-12-15T08:30:00Z",
          "subject":{"title":"v2.0","url":null,"type":"Release"},"repository":{"full_name":"acme/site"}}]
        """
        let list = GitHubData.parseNotifications(json)
        XCTAssertEqual(list.count, 2)
        XCTAssertEqual(list[0].title, "Add the assistant")
        XCTAssertEqual(list[0].repo, "acme/dock")
        XCTAssertEqual(list[0].url, "https://github.com/acme/dock/pull/42")
        XCTAssertEqual(list[0].updated, ISO8601DateFormatter().date(from: "2026-12-16T10:00:00Z"))
        XCTAssertEqual(list[1].url, "https://github.com/acme/site")
    }

    func testAPIAddressesBecomePages() {
        XCTAssertEqual(GitHubData.webURL("https://api.github.com/repos/o/r/issues/7", repo: "x/y"), "https://github.com/o/r/issues/7")
        XCTAssertEqual(GitHubData.webURL("https://api.github.com/repos/o/r/commits/abc", repo: "x/y"), "https://github.com/o/r/commit/abc")
        XCTAssertEqual(GitHubData.webURL("https://api.github.com/repos/o/r/releases/99", repo: "x/y"), "https://github.com/o/r/releases")
        XCTAssertEqual(GitHubData.webURL("https://api.github.com/repos/o/r", repo: "x/y"), "https://github.com/o/r")
        XCTAssertEqual(GitHubData.webURL(nil, repo: "x/y"), "https://github.com/x/y")
    }

    func testPullsComeFromTheSearch() {
        let json = """
        {"total_count":1,"items":[{"number":12,"title":"Fix the dock","html_url":"https://github.com/o/r/pull/12",
          "repository_url":"https://api.github.com/repos/o/r","draft":true,"updated_at":"2026-12-16T09:00:00Z"}]}
        """
        let pulls = GitHubData.parsePulls(json)
        XCTAssertEqual(pulls.count, 1)
        XCTAssertEqual(pulls[0].repo, "o/r")
        XCTAssertEqual(pulls[0].number, 12)
        XCTAssertTrue(pulls[0].draft)
        XCTAssertTrue(GitHubData.parsePulls(#"{"message":"Bad credentials"}"#).isEmpty)
        XCTAssertEqual(GitHubData.headSha(#"{"head":{"sha":"abc123"}}"#), "abc123")
        XCTAssertNil(GitHubData.headSha("{}"))
    }

    func testChecksAreSummedUp() {
        XCTAssertEqual(GitHubData.summarize(#"{"check_runs":[]}"#), .none)
        XCTAssertEqual(GitHubData.summarize(#"{"check_runs":[{"status":"completed","conclusion":"success"},{"status":"completed","conclusion":"skipped"}]}"#), .success)
        XCTAssertEqual(GitHubData.summarize(#"{"check_runs":[{"status":"completed","conclusion":"success"},{"status":"in_progress","conclusion":null}]}"#), .pending)
        XCTAssertEqual(GitHubData.summarize(#"{"check_runs":[{"status":"in_progress"},{"status":"completed","conclusion":"failure"}]}"#), .failure)
        XCTAssertEqual(GitHubData.summarize(#"{"check_runs":[{"status":"completed","conclusion":"timed_out"}]}"#), .failure)
    }

    func testSearchesAskForTheUsersOwnPulls() {
        XCTAssertTrue(GitHubData.myPullsURL.contains("author%3A%40me"))
        XCTAssertTrue(GitHubData.reviewsURL.contains("review-requested%3A%40me"))
        XCTAssertEqual(GitHubData.checkRunsURL("o/r", "s"), "https://api.github.com/repos/o/r/commits/s/check-runs?per_page=100")
        XCTAssertEqual(GitHubData.repoFromAPIURL("https://api.github.com/repos/o/r/pulls/1"), "o/r")
        XCTAssertEqual(GitHubData.repoFromAPIURL("https://example.com"), "")
    }
}
