import AppKit
import SwiftUI
import DockHubCore
import DockHubPlatform

/// GitHub'i kullanicinin kisisel erisim jetonuyla okur. Jeton Anahtar Zinciri'nde ("github") durur, config'e girmez.
/// Windows karsiligi: Widgets/Dev/GitHubWidget.cs (GitHubClient).
enum GitHubClient {
    static let secretName = "github"

    struct Failure: Error { let status: Int }

    static var token: String? { KeychainStore.get(secretName) }

    static func setToken(_ token: String?) {
        KeychainStore.set(token?.trimmingCharacters(in: .whitespacesAndNewlines), for: secretName)
        NotificationCenter.default.post(name: .gitHubTokenChanged, object: nil)
    }

    static func send(_ method: String, _ url: String) async throws -> String {
        guard let address = URL(string: url) else { throw Failure(status: 0) }
        var request = URLRequest(url: address, timeoutInterval: 20)
        request.httpMethod = method
        request.setValue("DockHub (+https://github.com/sametgurtuna/DockHub)", forHTTPHeaderField: "User-Agent")
        request.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        request.setValue("2022-11-28", forHTTPHeaderField: "X-GitHub-Api-Version")
        if let token { request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization") }
        let (data, response) = try await URLSession.shared.data(for: request)
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        guard (200..<300).contains(status) else { throw Failure(status: status) }
        return String(decoding: data, as: UTF8.self)
    }

    static func get(_ url: String) async throws -> String { try await send("GET", url) }

    static func markAllRead() async throws { _ = try await send("PUT", GitHubData.api + "/notifications") }

    /// Bir pull request'in son commit'inin kontrolleri; okunamazsa .none.
    static func checks(_ pull: GitHubPull) async -> CheckState {
        guard let pr = try? await get(GitHubData.pullURL(pull.repo, pull.number)), let sha = GitHubData.headSha(pr),
              let runs = try? await get(GitHubData.checkRunsURL(pull.repo, sha)) else { return .none }
        return GitHubData.summarize(runs)
    }

    static func problem(_ error: Error) -> String {
        switch (error as? Failure)?.status {
        case 401: L.t("GitHub didn't accept the token.")
        case 403: L.t("GitHub refused: the token lacks a scope, or the hourly limit was reached.")
        default: L.t("Couldn't reach GitHub.")
        }
    }
}

extension Notification.Name {
    static let gitHubTokenChanged = Notification.Name("DockHubGitHubTokenChanged")
}

@MainActor
final class GitHubFeed: ObservableObject {
    @Published private(set) var notifications: [GitHubNotification] = []
    @Published private(set) var pulls: [GitHubPull] = []
    @Published private(set) var reviews: [GitHubPull] = []
    @Published private(set) var error: String?
    @Published private(set) var loading = false
    private var showReviews = true
    private var timer: Timer?
    private var observer: NSObjectProtocol?

    func start(showReviews: Bool) {
        self.showReviews = showReviews
        if timer == nil {
            timer = Timer.scheduledTimer(withTimeInterval: 300, repeats: true) { [weak self] _ in
                MainActor.assumeIsolated { self?.load() }
            }
            observer = NotificationCenter.default.addObserver(forName: .gitHubTokenChanged, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.load() }
            }
        }
        load()
    }

    func load() {
        guard !loading else { return }
        guard let token = GitHubClient.token, !token.isEmpty else {
            notifications = []
            pulls = []
            reviews = []
            error = L.t("Add a GitHub token in the widget settings.")
            return
        }
        loading = true
        let showReviews = showReviews
        Task { @MainActor in
            do {
                let notifications = GitHubData.parseNotifications(try await GitHubClient.get(GitHubData.notificationsURL))
                var pulls = GitHubData.parsePulls(try await GitHubClient.get(GitHubData.myPullsURL))
                let reviews = showReviews ? GitHubData.parsePulls(try await GitHubClient.get(GitHubData.reviewsURL)) : []
                // En yeni bes pull request'in kontrolleri: her biri iki istek, bes dakikada bir; sinirin cok altinda.
                for i in pulls.indices.prefix(5) { pulls[i].checks = await GitHubClient.checks(pulls[i]) }
                self.notifications = notifications
                self.pulls = pulls
                self.reviews = reviews
                self.error = nil
            } catch {
                self.error = GitHubClient.problem(error)
                Log.error("GitHub okunamadi", error)
            }
            loading = false
        }
    }

    func markAllRead() {
        Task { @MainActor in
            do {
                try await GitHubClient.markAllRead()
                notifications = []
            } catch {
                self.error = GitHubClient.problem(error)
            }
        }
    }
}

func gitHubCheckName(_ state: CheckState) -> String {
    switch state {
    case .failure: L.t("checks failing")
    case .success: L.t("checks passed")
    case .pending: L.t("checks running")
    case .none: L.t("no checks")
    }
}

func gitHubCheckColor(_ state: CheckState) -> Color {
    switch state {
    case .failure: .red
    case .success: .green
    case .pending: .orange
    case .none: .secondary
    }
}

/// GitHub (1.6): okunmamis bildirimler, kontrolleriyle acik pull request'ler, incelemeni bekleyenler.
struct GitHubWidget: View {
    let item: DockItem
    let style: DockStyle
    @ObservedObject var model: DockModel
    @StateObject private var feed = GitHubFeed()
    @State private var open = false

    private var showReviews: Bool { item.boolSetting("showReviews", default: true) }

    var body: some View {
        tile
            .help(feed.error ?? feed.notifications.prefix(5).map { "\($0.repo): \($0.title)" }.joined(separator: "\n"))
            .contentShape(Rectangle())
            .onTapGesture { open = true }
            .onAppear { feed.start(showReviews: showReviews) }
            .onChange(of: item.settings) { _, _ in feed.start(showReviews: showReviews) }
            .showcaseOpens($open).dockPopover(isPresented: $open) { GitHubPanel(item: item, model: model, feed: feed) }
    }

    @ViewBuilder private var tile: some View {
        let unread = feed.notifications.count
        if let error = feed.error, unread == 0, feed.pulls.isEmpty {
            IconTile(symbol: "chevron.left.forwardslash.chevron.right", color: .secondary, value: "GitHub", detail: error,
                     style: style, width: style.itemHeight * 2.6)
        } else {
            IconTile(symbol: "chevron.left.forwardslash.chevron.right", color: .purple,
                     value: unread == 0 ? L.t("All caught up") : L.t("{0} unread", unread), detail: caption,
                     style: style, width: style.itemHeight * 2.6)
        }
    }

    private var caption: String {
        var parts = [L.t("{0} open PRs", feed.pulls.count)]
        if !feed.reviews.isEmpty { parts.append(L.t("{0} to review", feed.reviews.count)) }
        if feed.pulls.contains(where: { $0.checks == .failure }) { parts.append(L.t("checks failing")) }
        return parts.joined(separator: " · ")
    }
}

private struct GitHubPanel: View {
    let item: DockItem
    @ObservedObject var model: DockModel
    @ObservedObject var feed: GitHubFeed
    @State private var settings = false
    @State private var token = ""
    @State private var saved: String?

    var body: some View {
        WidgetPanel(title: "GitHub", symbol: "chevron.left.forwardslash.chevron.right", width: .wide) {
            Button { settings.toggle() } label: { Image(systemName: "gearshape") }.help(L.t("Settings"))
            Button { feed.load() } label: { Image(systemName: "arrow.clockwise") }.help(L.t("Refresh"))
        } content: {
            if settings || GitHubClient.token == nil {
                settingsView
            } else {
                content
            }
        }
    }

    @ViewBuilder private var settingsView: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(L.t("Personal access token")).font(.callout.weight(.semibold))
            SecureField("", text: $token, prompt: Text(GitHubClient.token == nil ? "" : "••••••••"))
                .onSubmit { save() }
            RowNote(L.t("A classic token with the notifications and repo scopes. Kept in your Mac's keychain, never in DockHub's settings file."))
            HStack {
                Button(L.t("Create a token")) {
                    if let url = URL(string: GitHubData.newTokenURL) { NSWorkspace.shared.open(url) }
                }
                Spacer()
                if GitHubClient.token != nil {
                    Button(L.t("Remove")) {
                        GitHubClient.setToken(nil)
                        saved = L.t("Token removed.")
                    }
                }
                Button(L.t("Save")) { save() }.disabled(token.trimmingCharacters(in: .whitespaces).isEmpty)
            }
            if let saved { Text(saved).font(.caption).foregroundStyle(.secondary) }
            Toggle(L.t("Review requests"), isOn: Binding(
                get: { item.boolSetting("showReviews", default: true) },
                set: { model.setSetting(item.id, "showReviews", .bool($0)) }))
            RowNote(L.t("Also list the pull requests waiting for your review."))
        }
    }

    private func save() {
        let value = token.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !value.isEmpty else { return }
        GitHubClient.setToken(value)
        token = ""
        saved = L.t("A token is saved.")
        settings = false
    }

    @ViewBuilder private var content: some View {
        if let error = feed.error { Text(error).font(.caption).foregroundStyle(.red) }
        ScrollView {
            VStack(alignment: .leading, spacing: 2) {
                HStack {
                    Text(L.t("Notifications")).font(.callout.weight(.semibold))
                    Spacer()
                    if !feed.notifications.isEmpty {
                        Button(L.t("Mark all read")) { feed.markAllRead() }.buttonStyle(.borderless).font(.caption)
                    }
                }
                if feed.notifications.isEmpty {
                    Text(L.t("No unread notifications")).font(.caption).foregroundStyle(.secondary)
                }
                ForEach(feed.notifications) { n in
                    row(n.title, "\(n.repo) · \(ago(n.updated))", n.url)
                }
                Text(L.t("My pull requests")).font(.callout.weight(.semibold)).padding(.top, 8)
                if feed.pulls.isEmpty {
                    Text(L.t("No open pull requests.")).font(.caption).foregroundStyle(.secondary)
                }
                ForEach(feed.pulls) { p in
                    row(p.title, detail(p, checks: true), p.url, dot: gitHubCheckColor(p.checks))
                }
                if !feed.reviews.isEmpty {
                    Text(L.t("Waiting for your review")).font(.callout.weight(.semibold)).padding(.top, 8)
                    ForEach(feed.reviews) { p in row(p.title, detail(p, checks: false), p.url) }
                }
            }
        }
        .frame(maxHeight: 380)
    }

    private func detail(_ p: GitHubPull, checks: Bool) -> String {
        var parts = ["\(p.repo) #\(p.number)"]
        if p.draft { parts.append(L.t("draft")) }
        if checks { parts.append(gitHubCheckName(p.checks)) }
        parts.append(ago(p.updated))
        return parts.joined(separator: " · ")
    }

    private func row(_ title: String, _ detail: String, _ url: String, dot: Color? = nil) -> some View {
        Button {
            if let address = URL(string: url) { NSWorkspace.shared.open(address) }
        } label: {
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                if let dot { Circle().fill(dot).frame(width: 8, height: 8) }
                VStack(alignment: .leading, spacing: 1) {
                    Text(title).font(.callout).lineLimit(2)
                    Text(detail).font(.caption).foregroundStyle(.secondary).lineLimit(1)
                }
                Spacer(minLength: 0)
            }
            .padding(.vertical, 4)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }

    private func ago(_ date: Date) -> String {
        let minutes = Int(Date().timeIntervalSince(date) / 60)
        if minutes < 1 { return L.t("just now") }
        if minutes < 60 { return L.t("{0} min ago", minutes) }
        if minutes < 24 * 60 { return L.t("{0} h ago", minutes / 60) }
        return DurationText.day(date)
    }
}
