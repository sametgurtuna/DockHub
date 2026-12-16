import Foundation

public struct GitHubNotification: Sendable, Equatable, Identifiable {
    public let id: String
    public let title: String
    public let repo: String
    public let type: String
    public let reason: String
    public let updated: Date
    public let url: String
}

public enum CheckState: Sendable { case none, pending, success, failure }

public struct GitHubPull: Sendable, Equatable, Identifiable {
    public var id: String { "\(repo)#\(number)" }
    public let repo: String
    public let number: Int
    public let title: String
    public let url: String
    public let draft: Bool
    public let updated: Date
    public var checks: CheckState = .none
}

/// GitHub widget'inin REST okumasi. Windows karsiligi: Core/GitHubData.cs.
public enum GitHubData {
    public static let api = "https://api.github.com"
    public static let newTokenURL = "https://github.com/settings/tokens/new?scopes=notifications,repo&description=DockHub"

    private static func query(_ q: String) -> String {
        var allowed = CharacterSet.alphanumerics
        allowed.insert(charactersIn: "-._~")
        return q.addingPercentEncoding(withAllowedCharacters: allowed) ?? q
    }

    public static var notificationsURL: String { api + "/notifications?per_page=30" }
    public static var myPullsURL: String { api + "/search/issues?q=" + query("is:pr is:open archived:false author:@me") + "&sort=updated&per_page=20" }
    public static var reviewsURL: String { api + "/search/issues?q=" + query("is:pr is:open archived:false review-requested:@me") + "&sort=updated&per_page=20" }
    public static func pullURL(_ repo: String, _ number: Int) -> String { "\(api)/repos/\(repo)/pulls/\(number)" }
    public static func checkRunsURL(_ repo: String, _ sha: String) -> String { "\(api)/repos/\(repo)/commits/\(sha)/check-runs?per_page=100" }

    private static func json(_ text: String) -> Any? { try? JSONSerialization.jsonObject(with: Data(text.utf8)) }

    private static func date(_ value: Any?) -> Date {
        guard let s = value as? String else { return .distantPast }
        return ISO8601DateFormatter().date(from: s) ?? .distantPast
    }

    public static func repoFromAPIURL(_ url: String) -> String {
        guard let r = url.range(of: "/repos/") else { return "" }
        let parts = url[r.upperBound...].split(separator: "/", omittingEmptySubsequences: false)
        return parts.count >= 2 ? "\(parts[0])/\(parts[1])" : ""
    }

    public static func webURL(_ apiURL: String?, repo: String) -> String {
        guard let apiURL, !apiURL.isEmpty, case let r = repoFromAPIURL(apiURL), !r.isEmpty,
              let range = apiURL.range(of: "/repos/" + r) else { return "https://github.com/\(repo)" }
        let rest = apiURL[range.upperBound...].split(separator: "/").map(String.init)
        if rest.count >= 2 {
            switch rest[0] {
            case "pulls": return "https://github.com/\(r)/pull/\(rest[1])"
            case "issues": return "https://github.com/\(r)/issues/\(rest[1])"
            case "commits": return "https://github.com/\(r)/commit/\(rest[1])"
            case "releases": return "https://github.com/\(r)/releases"
            default: break
            }
        }
        return "https://github.com/\(r)"
    }

    public static func parseNotifications(_ text: String) -> [GitHubNotification] {
        guard let list = json(text) as? [[String: Any]] else { return [] }
        return list.map { n in
            let subject = n["subject"] as? [String: Any] ?? [:]
            let repo = (n["repository"] as? [String: Any])?["full_name"] as? String ?? ""
            return GitHubNotification(id: n["id"] as? String ?? "", title: subject["title"] as? String ?? "", repo: repo,
                                      type: subject["type"] as? String ?? "", reason: n["reason"] as? String ?? "",
                                      updated: date(n["updated_at"]), url: webURL(subject["url"] as? String, repo: repo))
        }
    }

    public static func parsePulls(_ text: String) -> [GitHubPull] {
        guard let root = json(text) as? [String: Any], let items = root["items"] as? [[String: Any]] else { return [] }
        return items.map { p in
            GitHubPull(repo: repoFromAPIURL(p["repository_url"] as? String ?? ""), number: (p["number"] as? NSNumber)?.intValue ?? 0,
                       title: p["title"] as? String ?? "", url: p["html_url"] as? String ?? "", draft: p["draft"] as? Bool ?? false,
                       updated: date(p["updated_at"]))
        }
    }

    public static func headSha(_ text: String) -> String? {
        guard let root = json(text) as? [String: Any], let sha = (root["head"] as? [String: Any])?["sha"] as? String, !sha.isEmpty else { return nil }
        return sha
    }

    public static func summarize(_ text: String) -> CheckState {
        guard let root = json(text) as? [String: Any], let runs = root["check_runs"] as? [[String: Any]], !runs.isEmpty else { return .none }
        var pending = false
        for run in runs {
            if run["status"] as? String != "completed" { pending = true; continue }
            if ["failure", "timed_out", "cancelled", "action_required", "startup_failure"].contains(run["conclusion"] as? String ?? "") {
                return .failure
            }
        }
        return pending ? .pending : .success
    }
}
