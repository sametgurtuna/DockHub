import AppKit
import Combine
import SwiftUI
import DockHubCore
import DockHubPlatform

/// Ayarlar > Pencereler ve sahneler (1.7): Erisilebilirlik izni, pencere kisayollari ve masaustu sahneleri.
/// Windows karsiligi: Settings/SettingsWindow.Windows.cs (surukleme bolgeleri Mac'te yok).
struct ScenesPage: View {
    @ObservedObject var store: SettingsStore
    let openKeyboard: () -> Void
    @State private var trusted = false
    @State private var nothingToSave = false

    private let permissionTimer = Timer.publish(every: 2, on: .main, in: .common).autoconnect()

    static let placeNames: [(ScenePlace, String)] = [
        (.saved, "Where it was saved"), (.maximized, "Maximized"),
        (.leftHalf, "Left half"), (.rightHalf, "Right half"),
        (.leftThird, "Left third"), (.middleThird, "Middle third"), (.rightThird, "Right third"),
        (.leftTwoThirds, "Left two thirds"), (.rightTwoThirds, "Right two thirds"),
        (.topLeft, "Top left corner"), (.topRight, "Top right corner"),
        (.bottomLeft, "Bottom left corner"), (.bottomRight, "Bottom right corner"),
        (.center, "Centered"),
    ]

    static let othersNames: [(SceneOthers, String)] = [
        (.leave, "Leave other windows"), (.minimize, "Minimize other windows"), (.close, "Close other windows"),
    ]

    var body: some View {
        Form {
            Section(L.t("Window shortcuts")) {
                LabeledContent {
                    if trusted {
                        Label(L.t("Allowed"), systemImage: "checkmark.circle.fill").foregroundStyle(.green)
                    } else {
                        Button(L.t("Allow…")) { SceneRunner.askForPermission() }
                    }
                } label: {
                    Text(L.t("Accessibility permission"))
                    RowNote(L.t("It moves and sizes the windows of other apps. Turn DockHub on in Privacy & Security › Accessibility."))
                }
                LabeledContent {
                    Button(L.t("Keyboard shortcuts"), action: openKeyboard)
                } label: {
                    Text(L.t("Control+Option and an arrow: halves, then thirds and two thirds; U, I, J and K: corners; Return: maximize or restore; Shift with the arrows: the next display."))
                }
            }

            Section {
                ForEach(store.config.scenes ?? []) { scene in
                    SceneCard(scene: scene)
                }
                if (store.config.scenes ?? []).isEmpty {
                    RowNote(L.t("Open the apps of the scene first, put them where you want them, then save."))
                }
            } header: {
                HStack {
                    Text(L.t("Scenes"))
                    Spacer()
                    Button(L.t("Save this desktop as a scene")) { saveDesktop() }
                }
            }
        }
        .formStyle(.grouped)
        .onAppear { trusted = Accessibility.isTrusted }
        .onReceive(permissionTimer) { _ in
            let now = Accessibility.isTrusted
            if now != trusted { trusted = now }
        }
        .alert(L.t("No windows to save"), isPresented: $nothingToSave) {
            Button(L.t("OK")) {}
        } message: {
            Text(L.t("Open the apps of the scene first, put them where you want them, then save."))
        }
    }

    private func saveDesktop() {
        guard Accessibility.isTrusted else { SceneRunner.askForPermission(); return }
        let scene = SceneRunner.shared.capture(name: L.t("Scene {0}", (store.config.scenes?.count ?? 0) + 1))
        if scene.apps.isEmpty { nothingToSave = true; return }
        SceneRunner.shared.save(scene)
    }
}

/// Bir sahnenin karti: adi, digerleri, kisayolu ve uygulamalarinin yerleri.
private struct SceneCard: View {
    let scene: DesktopScene
    @State private var name = ""

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                TextField(L.t("Name"), text: $name)
                    .textFieldStyle(.roundedBorder)
                    .font(.body.weight(.semibold))
                    .onSubmit(rename)
                Button(L.t("Open")) { SceneRunner.shared.open(scene) }
                Button(L.t("Delete"), role: .destructive) { SceneRunner.shared.delete(scene.id) }
            }
            HStack {
                Picker("", selection: Binding(get: { scene.others }, set: { value in change { $0.others = value } })) {
                    ForEach(ScenesPage.othersNames, id: \.0) { value, label in Text(L.t(label)).tag(value) }
                }
                .labelsHidden()
                .fixedSize()
                Spacer()
                ShortcutRecorder(gesture: HotkeyGesture.parse(scene.hotkey), isCustom: scene.hotkey != nil,
                                 onChange: { gesture in change { $0.hotkey = gesture?.text } },
                                 onReset: { change { $0.hotkey = nil } })
                    .help(L.t("Shortcut that opens the scene"))
            }
            if scene.apps.isEmpty {
                RowNote(L.t("No apps: save the desktop again with the apps open."))
            }
            ForEach(Array(scene.apps.enumerated()), id: \.offset) { index, app in
                HStack {
                    Image(nsImage: icon(app.path))
                        .resizable()
                        .frame(width: 18, height: 18)
                    Text(appName(app.path)).lineLimit(1)
                    Spacer()
                    Picker("", selection: Binding(get: { app.place }, set: { value in change { $0.apps[index].place = value } })) {
                        ForEach(ScenesPage.placeNames, id: \.0) { value, label in Text(L.t(label)).tag(value) }
                    }
                    .labelsHidden()
                    .fixedSize()
                    Button { change { $0.apps.remove(at: index) } } label: { Image(systemName: "minus.circle") }
                        .buttonStyle(.borderless)
                        .help(L.t("Remove"))
                }
            }
        }
        .padding(.vertical, 4)
        .onAppear { name = scene.name }
        .onChange(of: scene.name) { _, new in name = new }
    }

    private func rename() {
        let text = name.trimmingCharacters(in: .whitespaces)
        guard !text.isEmpty, text != scene.name else { name = scene.name; return }
        change { $0.name = text }
    }

    private func change(_ edit: (inout DesktopScene) -> Void) {
        var copy = scene
        edit(&copy)
        SceneRunner.shared.save(copy)
    }

    private func appName(_ path: String) -> String {
        path.hasSuffix(".app") ? FileManager.default.displayName(atPath: path).replacingOccurrences(of: ".app", with: "")
            : (path.replacingOccurrences(of: "\\", with: "/") as NSString).lastPathComponent
    }

    private func icon(_ path: String) -> NSImage {
        FileManager.default.fileExists(atPath: path) ? NSWorkspace.shared.icon(forFile: path)
            : NSImage(systemSymbolName: "app.dashed", accessibilityDescription: nil) ?? NSImage()
    }
}
