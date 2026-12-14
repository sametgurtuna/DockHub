import AppKit
import SwiftUI
import DockHubCore

/// Windows karsiligi: SettingsWindow.xaml "About" sayfasi.
struct AboutPage: View {
    @ObservedObject var store: SettingsStore
    @ObservedObject private var updater = Updater.shared
    @State private var checking = false
    @State private var statusMessage: String?
    @State private var availableUpdate: MacRelease?

    private var version: String {
        let b = Bundle.main
        let kisa = b.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.10.0"
        let yapi = b.object(forInfoDictionaryKey: "CFBundleVersion") as? String ?? "1"
        return L.t("Version {0}", "\(kisa) (\(yapi))")
    }

    var body: some View {
        Form {
            Section {
                HStack(spacing: 16) {
                    Image(nsImage: NSApp.applicationIconImage)
                        .resizable().frame(width: 64, height: 64)
                    VStack(alignment: .leading, spacing: 4) {
                        Text(L.t("DockHub for macOS")).font(.title2.weight(.semibold))
                        Text(version).foregroundStyle(.secondary)
                        Text(L.t("A native macOS version of DockHub, the dock for Windows."))
                            .foregroundStyle(.secondary)
                    }
                }
                .padding(.vertical, 6)
            }

            Section(L.t("Updates")) {
                Toggle(isOn: store.binding(\.checkForUpdates)) {
                    Text(L.t("Check automatically"))
                    Text(L.t("When DockHub starts and twice a day, it asks GitHub for the latest release. Nothing else is sent. A new version shows in the notch with an Update button, and installs and restarts DockHub by itself."))
                }
                VStack(alignment: .leading, spacing: 8) {
                    HStack(spacing: 10) {
                        Button(L.t("Check for updates")) {
                            checkForUpdates()
                        }
                        .disabled(checking)

                        if checking {
                            ProgressView().controlSize(.small)
                        }
                    }
                    if let statusMessage {
                        Text(statusMessage).font(.caption).foregroundStyle(.secondary)
                    }
                    if let update = availableUpdate {
                        HStack(spacing: 8) {
                            if update.hasDmg {
                                Button(L.t("Download and install")) {
                                    updater.install(update)
                                }
                                .disabled(updater.busy)
                            }
                            switch updater.state {
                            case .downloading: ProgressView().controlSize(.small); Text(L.t("Downloading…")).font(.caption)
                            case .installing: ProgressView().controlSize(.small); Text(L.t("Installing…")).font(.caption)
                            case .failed(let message): Text(message).font(.caption).foregroundStyle(.red)
                            case .idle: EmptyView()
                            }
                            Link(L.t("Project"), destination: update.pageUrl)
                        }
                    }
                }
            }

            Section {
                LabeledContent(L.t("Project")) {
                    Link("github.com/sametgurtuna/DockHub",
                         destination: URL(string: "https://github.com/sametgurtuna/DockHub")!)
                }
                LabeledContent(L.t("Support DockHub")) {
                    Link(L.t("Support…"), destination: URL(string: "https://github.com/sponsors/sametgurtuna")!)
                }
                RowNote(L.t("DockHub is free and stays free. If it helps you every day, you can support its development on GitHub Sponsors."))
                LabeledContent(L.t("Settings file")) {
                    HStack {
                        Text((AppPaths.config.path as NSString).abbreviatingWithTildeInPath)
                            .lineLimit(1).truncationMode(.middle).foregroundStyle(.secondary)
                        Button(L.t("Show in Finder")) {
                            NSWorkspace.shared.activateFileViewerSelecting([AppPaths.config])
                        }
                    }
                }
            }
        }
        .formStyle(.grouped)
    }

    private func checkForUpdates() {
        checking = true
        statusMessage = nil
        Task { @MainActor in
            defer { checking = false }
            do {
                if let release = try await UpdateService.shared.checkLatestRelease() {
                    let current = UpdateService.currentVersion
                    if UpdateService.compareVersions(release.version, current) > 0 {
                        availableUpdate = release
                        statusMessage = String(format: L.t("Version {0}"), release.version)
                    } else {
                        availableUpdate = nil
                        statusMessage = String(format: L.t("DockHub {0} is the latest version."), current)
                    }
                } else {
                    statusMessage = L.t("Update failed")
                }
            } catch {
                statusMessage = L.t("Update failed")
            }
        }
    }
}
