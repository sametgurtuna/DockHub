import AppKit
import SwiftUI
import UniformTypeIdentifiers
import DockHubCore

/// Windows karsiligi: SettingsWindow.xaml "Appearance" sayfasi ve konum satirlari.
/// Yalniz macOS dock'unun gercekten uyguladigi ayarlar var.
struct AppearancePage: View {
    @ObservedObject var store: SettingsStore

    var body: some View {
        Form {
            Section(L.t("Style")) {
                Picker(L.t("Theme"), selection: store.binding(\.theme)) {
                    Text(L.t("Dark")).tag(ThemePreference.dark)
                    Text(L.t("Light")).tag(ThemePreference.light)
                    Text(L.t("System")).tag(ThemePreference.system)
                }
                .pickerStyle(.segmented)
                VStack(alignment: .leading, spacing: 4) {
                    Picker(L.t("Backdrop"), selection: store.binding(\.backdrop)) {
                        Text(L.t("Blur")).tag(BackdropKind.blur)
                        Text(L.t("Acrylic")).tag(BackdropKind.acrylic)
                        Text(L.t("Transparent")).tag(BackdropKind.transparent)
                        Text(L.t("Solid")).tag(BackdropKind.solid)
                    }
                    .pickerStyle(.segmented)
                    RowNote(L.t("Blur is a frosted glass, Acrylic a lighter material, Transparent has no blur (the desktop shows through), Solid has no transparency."))
                }
                LabeledContent {
                    CommitSlider(value: store.config.tintOpacity, range: 0...1, step: 0.05,
                                 label: { "\(Int(($0 * 100).rounded()))%" },
                                 commit: { v in store.update { $0.tintOpacity = v } })
                } label: {
                    Text(L.t("Tint opacity"))
                    RowNote(L.t("Color layer over the glass."))
                }
                VStack(alignment: .leading, spacing: 4) {
                    Picker(L.t("Widget style"), selection: store.binding(\.widgetStyle)) {
                        Text(L.t("Cards")).tag(WidgetStyle.cards)
                        Text(L.t("Seamless")).tag(WidgetStyle.seamless)
                    }
                    .pickerStyle(.segmented)
                    RowNote(L.t("Cards puts every widget on a card of its own. Seamless sets them right on the dock, with a thin line between two widgets."))
                }
                Toggle(isOn: store.binding(\.hoverEffect)) {
                    Text(L.t("Card hover"))
                    RowNote(L.t("Widget card gently lights up when hovered."))
                }
            }

            Section(L.t("Effects")) {
                LabeledContent {
                    CommitSlider(value: store.config.magnification, range: 0...DockMagnification.maxPercent, step: 2,
                                 label: { "\(Int($0))%" },
                                 commit: { v in store.update { $0.magnification = DockMagnification.clamp(v) } })
                } label: {
                    Text(L.t("Magnification"))
                    RowNote(L.t("The icon under the pointer grows, and its neighbours a little. 0 turns it off; it is also off with reduced animations."))
                }
                LabeledContent {
                    HStack {
                        Button(L.t("Listen")) { DockSoundPlayer.preview(.launch) }
                        Toggle("", isOn: store.binding(\.dockSounds)).labelsHidden().toggleStyle(.switch)
                    }
                } label: {
                    Text(L.t("Dock sounds"))
                    RowNote(L.t("Short sounds when an app opens, a panel opens and something is added to or removed from the dock. Made by DockHub."))
                }
                IconPackRow(store: store)
            }

            Section(L.t("Size and shape")) {
                Picker(L.t("Size"), selection: store.binding(\.size)) {
                    Text(L.t("Small")).tag(DockSize.small)
                    Text(L.t("Medium")).tag(DockSize.medium)
                    Text(L.t("Large")).tag(DockSize.large)
                }
                .pickerStyle(.segmented)
                VStack(alignment: .leading, spacing: 4) {
                    Picker(L.t("Shape"), selection: store.binding(\.layout)) {
                        Text(L.t("Floating")).tag(DockLayout.floating)
                        Text(L.t("Attached")).tag(DockLayout.attached)
                    }
                    .pickerStyle(.segmented)
                    RowNote(L.t("Floating: detached with rounded corners and margins. Attached: sits flush against the screen edge."))
                }
                LabeledContent(L.t("Edge margin")) {
                    CommitSlider(value: store.config.edgeMargin, range: 0...24, step: 1,
                                 label: { "\(Int($0)) pt" },
                                 commit: { v in store.update { $0.edgeMargin = v } })
                }
                .disabled(store.config.layout == .attached)
                Picker(L.t("Width"), selection: store.binding(\.widthMode)) {
                    Text(L.t("Full width")).tag(DockWidthMode.full)
                    Text(L.t("Fit content")).tag(DockWidthMode.fit)
                }
                .pickerStyle(.segmented)
                Picker(L.t("Item alignment"), selection: store.binding(\.alignment)) {
                    Text(L.t("Start")).tag(DockAlignment.start)
                    Text(L.t("Center")).tag(DockAlignment.center)
                }
                .pickerStyle(.segmented)
            }

            Section(L.t("Position")) {
                Picker(L.t("Screen edge"), selection: store.binding(\.edge)) {
                    Text(L.t("Bottom")).tag(DockEdge.bottom)
                    Text(L.t("Top")).tag(DockEdge.top)
                    Text(L.t("Left")).tag(DockEdge.left)
                    Text(L.t("Right")).tag(DockEdge.right)
                }
                .pickerStyle(.segmented)
            }
        }
        .formStyle(.grouped)
    }
}

/// Ikon paketi satiri: klasor sec, .dockicons ice aktar, uygulama ikonlarina don. Windows: SettingsWindow.DockEffects.cs.
private struct IconPackRow: View {
    @ObservedObject var store: SettingsStore
    @State private var error: String?

    var body: some View {
        LabeledContent {
            VStack(alignment: .trailing, spacing: 6) {
                HStack {
                    Button(L.t("Choose folder")) { chooseFolder() }
                    Button(L.t("Import .dockicons")) { importPack() }
                    if !store.config.iconPack.isEmpty {
                        Button(L.t("Use app icons")) { store.update { $0.iconPack = "" } }
                    }
                }
                if let error { Text(error).font(.caption).foregroundStyle(.red) }
            }
        } label: {
            Text(L.t("Icon pack"))
            RowNote(L.t("Pictures named after apps (Safari.png, com.apple.Notes.icns) replace the icons of apps on the dock. A folder of your own or a .dockicons file."))
            RowNote(status)
        }
    }

    private var status: String {
        let folder = store.config.iconPack
        if folder.isEmpty { return L.t("The apps' own icons.") }
        guard FileManager.default.fileExists(atPath: folder) else { return L.t("The folder {0} is missing.", folder) }
        return L.t("{0}: {1} pictures.", IconPackStore.name(folder), IconPackStore.count(folder))
    }

    private func chooseFolder() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.message = L.t("Folder with the icon pack's pictures")
        guard panel.runModal() == .OK, let url = panel.url else { return }
        error = nil
        store.update { $0.iconPack = url.path }
    }

    private func importPack() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.allowedContentTypes = [UTType(filenameExtension: IconPack.fileExtension) ?? .zip, .zip]
        guard panel.runModal() == .OK, let url = panel.url else { return }
        do {
            let folder = try IconPackStore.importPack(url)
            error = nil
            store.update { $0.iconPack = folder }
        } catch {
            self.error = L.t("No pictures were found in the icon pack.")
        }
    }
}
