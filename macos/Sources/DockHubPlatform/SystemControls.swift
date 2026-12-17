import AppKit
import CoreGraphics
import DockHubCore

/// Kontrol merkezinin ve asistanin Mac'te yapabildikleri (1.7). macOS'un uygulamalara acmadigi seyler (Wi-Fi ve
/// Bluetooth acma kapama, Rahatsiz Etme, parlaklik) yalniz ilgili Sistem Ayarlari sayfasini acar.
@MainActor
public enum SystemControls {
    /// Sistem karanlik modda mi.
    public static var isDark: Bool {
        UserDefaults.standard.string(forKey: "AppleInterfaceStyle")?.lowercased() == "dark"
    }

    /// Karanlik ya da acik moda gecer. System Events'e AppleScript: ilk seferde macOS Otomasyon iznini sorar.
    @discardableResult
    public static func setDark(_ dark: Bool) -> Bool {
        var error: NSDictionary?
        NSAppleScript(source: "tell application \"System Events\" to tell appearance preferences to set dark mode to \(dark)")?
            .executeAndReturnError(&error)
        if let error { Log.error("Karanlik mod degistirilemedi: \(error)") }
        return error == nil
    }

    /// Ekrani kilitler: Erisilebilirlik izni varsa ⌃⌘Q (macOS'un kendi kisayolu), yoksa ekran koruyucu.
    public static func lockScreen() {
        if AXIsProcessTrusted(), let source = CGEventSource(stateID: .hidSystemState) {
            for down in [true, false] {
                let event = CGEvent(keyboardEventSource: source, virtualKey: 0x0C, keyDown: down)   // Q
                event?.flags = [.maskCommand, .maskControl]
                event?.post(tap: .cghidEventTap)
            }
            return
        }
        NSWorkspace.shared.open(URL(fileURLWithPath: "/System/Library/CoreServices/ScreenSaverEngine.app"))
    }

    /// Sistem Ayarlari'nin sayfalari.
    public enum Page: String, Sendable {
        case wifi = "com.apple.wifi-settings-extension"
        case bluetooth = "com.apple.BluetoothSettings"
        case focus = "com.apple.Focus-Settings.extension"
        case displays = "com.apple.Displays-Settings.extension"
        case sound = "com.apple.Sound-Settings.extension"
        case battery = "com.apple.Battery-Settings.extension"
    }

    public static func open(_ page: Page) {
        if let url = URL(string: "x-apple.systempreferences:" + page.rawValue) { NSWorkspace.shared.open(url) }
    }
}
