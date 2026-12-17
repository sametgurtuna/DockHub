import AppKit
import ApplicationServices
import DockHubCore

/// macOS'un Erisilebilirlik izni: baska uygulamalarin pencerelerini tasimak icin gerekir (1.7).
@MainActor
public enum Accessibility {
    public static var isTrusted: Bool { AXIsProcessTrusted() }

    /// Izin yoksa macOS'un kendi sorusunu bir kez gosterir; su anki durumu dondurur.
    @discardableResult
    public static func request() -> Bool {
        // kAXTrustedCheckOptionPrompt'un degeri; sabitin kendisi Swift 6'da es zamanlilik uyarisi verir.
        AXIsProcessTrustedWithOptions(["AXTrustedCheckOptionPrompt": true] as CFDictionary)
    }

    /// Sistem Ayarlari > Gizlilik ve Guvenlik > Erisilebilirlik.
    public static func openSettings() {
        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility") {
            NSWorkspace.shared.open(url)
        }
    }
}

/// Erisilebilirlik API'si uzerinden bir uygulama penceresi. Koordinatlar AX'inki: ana ekranin sol ustu, y asagi.
public struct AXWindow {
    public let element: AXUIElement
    public let app: NSRunningApplication

    /// Pencerenin uygulamasinin yolu (`.app` paketi).
    public var path: String? { app.bundleURL?.path }

    public var frame: WindowBox? {
        guard let p = AXWindow.point(element, "AXPosition"), let s = AXWindow.size(element, "AXSize") else { return nil }
        return WindowBox(Int(p.x.rounded()), Int(p.y.rounded()), Int(s.width.rounded()), Int(s.height.rounded()))
    }

    public var isMinimized: Bool { (AXWindow.copy(element, "AXMinimized") as? Bool) ?? false }
    public var isFullScreen: Bool { (AXWindow.copy(element, "AXFullScreen") as? Bool) ?? false }
    public var isStandard: Bool { (AXWindow.copy(element, "AXSubrole") as? String) == "AXStandardWindow" }

    /// Pencereyi `box`a koyar. Boyut, konum ve yine boyut: baska ekrana gecerken uygulama boyutu kirpmasin.
    public func setFrame(_ box: WindowBox) {
        let appElement = AXUIElementCreateApplication(app.processIdentifier)
        // "Gelismis kullanici arayuzu" acik uygulamalar (bazi tarayicilar) her adimi canlandirir; kisa sure kapatilir.
        let enhanced = (AXWindow.copy(appElement, "AXEnhancedUserInterface") as? Bool) == true
        if enhanced { AXUIElementSetAttributeValue(appElement, "AXEnhancedUserInterface" as CFString, NSNumber(value: false)) }
        var size = CGSize(width: box.width, height: box.height)
        var point = CGPoint(x: box.x, y: box.y)
        if let s = AXValueCreate(.cgSize, &size) { AXUIElementSetAttributeValue(element, "AXSize" as CFString, s) }
        if let p = AXValueCreate(.cgPoint, &point) { AXUIElementSetAttributeValue(element, "AXPosition" as CFString, p) }
        if let s = AXValueCreate(.cgSize, &size) { AXUIElementSetAttributeValue(element, "AXSize" as CFString, s) }
        if enhanced { AXUIElementSetAttributeValue(appElement, "AXEnhancedUserInterface" as CFString, NSNumber(value: true)) }
    }

    public func minimize() {
        AXUIElementSetAttributeValue(element, "AXMinimized" as CFString, NSNumber(value: true))
    }

    public func unminimize() {
        if isMinimized { AXUIElementSetAttributeValue(element, "AXMinimized" as CFString, NSNumber(value: false)) }
    }

    /// Kapat dugmesine basar (uygulama kaydedilmemis is icin sorabilir).
    public func close() {
        guard let button = AXWindow.copy(element, "AXCloseButton"), CFGetTypeID(button) == AXUIElementGetTypeID() else { return }
        AXUIElementPerformAction(button as! AXUIElement, "AXPress" as CFString)
    }

    /// One getirir: pencere uygulamasinin en onune, uygulama da one.
    public func raise() {
        unminimize()
        AXUIElementPerformAction(element, "AXRaise" as CFString)
        AXUIElementSetAttributeValue(element, "AXMain" as CFString, NSNumber(value: true))
        app.activate()
    }

    public func same(_ other: AXWindow) -> Bool { CFEqual(element, other.element) }

    // MARK: AX okuma

    static func copy(_ element: AXUIElement, _ attribute: String) -> CFTypeRef? {
        var value: CFTypeRef?
        guard AXUIElementCopyAttributeValue(element, attribute as CFString, &value) == .success else { return nil }
        return value
    }

    static func point(_ element: AXUIElement, _ attribute: String) -> CGPoint? {
        guard let value = copy(element, attribute), CFGetTypeID(value) == AXValueGetTypeID() else { return nil }
        var p = CGPoint.zero
        return AXValueGetValue(value as! AXValue, .cgPoint, &p) ? p : nil
    }

    static func size(_ element: AXUIElement, _ attribute: String) -> CGSize? {
        guard let value = copy(element, attribute), CFGetTypeID(value) == AXValueGetTypeID() else { return nil }
        var s = CGSize.zero
        return AXValueGetValue(value as! AXValue, .cgSize, &s) ? s : nil
    }

    // MARK: Bulmak

    /// Ondeki uygulamanin odaktaki penceresi.
    @MainActor
    public static func focused() -> AXWindow? {
        guard let app = NSWorkspace.shared.frontmostApplication, app.processIdentifier != ProcessInfo.processInfo.processIdentifier
        else { return nil }
        let element = AXUIElementCreateApplication(app.processIdentifier)
        for attribute in ["AXFocusedWindow", "AXMainWindow"] {
            if let value = copy(element, attribute), CFGetTypeID(value) == AXUIElementGetTypeID() {
                return AXWindow(element: value as! AXUIElement, app: app)
            }
        }
        return nil
    }

    /// Siradan uygulamalarin standart pencereleri, uygulamalar ondan arkaya (DockHub'in kendisi haric).
    @MainActor
    public static func all() -> [AXWindow] {
        let me = ProcessInfo.processInfo.processIdentifier
        // Ondan arkaya uygulama sirasi: ekrandaki pencerelerin listesindeki ilk gorunusleri.
        var order: [pid_t] = []
        if let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] {
            for info in list {
                if let pid = info[kCGWindowOwnerPID as String] as? pid_t, (info[kCGWindowLayer as String] as? Int) == 0, !order.contains(pid) {
                    order.append(pid)
                }
            }
        }
        let apps = NSWorkspace.shared.runningApplications
            .filter { $0.activationPolicy == .regular && $0.processIdentifier != me }
            .sorted { (order.firstIndex(of: $0.processIdentifier) ?? Int.max) < (order.firstIndex(of: $1.processIdentifier) ?? Int.max) }
        var result: [AXWindow] = []
        for app in apps {
            let element = AXUIElementCreateApplication(app.processIdentifier)
            guard let windows = copy(element, "AXWindows") as? [AXUIElement] else { continue }
            for w in windows {
                let window = AXWindow(element: w, app: app)
                if window.isStandard { result.append(window) }
            }
        }
        return result
    }
}

/// Ekranlar AX koordinatlarinda.
@MainActor
public enum ScreenGeometry {
    /// Ana ekranin (koken) yuksekligi: Cocoa (y yukari) ile AX (y asagi) arasindaki ceviri.
    private static var primaryHeight: CGFloat { NSScreen.screens.first?.frame.height ?? 0 }

    public static func ax(_ rect: NSRect) -> WindowBox {
        WindowBox(Int(rect.minX.rounded()), Int((primaryHeight - rect.maxY).rounded()), Int(rect.width.rounded()), Int(rect.height.rounded()))
    }

    /// Bir ekranin calisma alani (menu cubugu ve Dock haric).
    public static func work(_ screen: NSScreen) -> WindowBox { ax(screen.visibleFrame) }

    /// Pencerenin en cok ustunde durdugu ekran.
    public static func screen(of box: WindowBox) -> NSScreen? {
        var best: (NSScreen, Int)?
        for screen in NSScreen.screens {
            let s = ax(screen.frame)
            let w = min(box.right, s.right) - max(box.x, s.x)
            let h = min(box.bottom, s.bottom) - max(box.y, s.y)
            let area = w > 0 && h > 0 ? w * h : 0
            if best == nil || area > best!.1 { best = (screen, area) }
        }
        return best?.0 ?? NSScreen.main
    }

    /// Adi verilen ekran; yoksa ya da takili degilse ana ekran.
    public static func screen(named name: String?) -> NSScreen? {
        if let name, let match = NSScreen.screens.first(where: { $0.localizedName == name }) { return match }
        return NSScreen.screens.first
    }

    /// Ekranlar soldan saga (sonra yukaridan asagi): sonraki ve onceki ekran icin.
    public static var ordered: [NSScreen] {
        NSScreen.screens.sorted { ($0.frame.minX, -$0.frame.maxY) < ($1.frame.minX, -$1.frame.maxY) }
    }
}

/// Pencere kisayollari (1.7). Windows karsiligi: Services/WindowManager.cs.
@MainActor
public final class WindowManager {
    public static let shared = WindowManager()

    public enum Outcome { case done, noPermission, noWindow }

    private var lastSide: (action: SnapAction, step: Int, window: AXWindow)?
    /// Ortala ve buyut'un geri aldigi yerler (en yeni sonda).
    private var restore: [(window: AXWindow, frame: WindowBox)] = []

    private init() {}

    public func snap(_ action: SnapAction) -> Outcome {
        guard Accessibility.isTrusted else { return .noPermission }
        guard let window = AXWindow.focused(), let frame = window.frame,
              let screen = ScreenGeometry.screen(of: frame) else { return .noWindow }
        if window.isFullScreen { return .done }
        let work = ScreenGeometry.work(screen)
        var target: WindowBox?
        switch action {
        case .left, .right:
            var step = 0
            if let last = lastSide, last.action == action, last.window.same(window),
               frame.near(WindowLayout.target(action, work, step: last.step), tolerance: 16) {
                step = last.step + 1
            }
            lastSide = (action, step, window)
            target = WindowLayout.target(action, work, step: step)
        case .maximize:
            remember(window, frame)
            target = work
        case .center:
            let center = WindowLayout.target(.center, work)
            if frame.near(center, tolerance: 16), let saved = takeRestore(window) {
                target = saved
            } else {
                remember(window, frame)
                target = center
            }
        case .toggleMaximize:
            if frame.near(work, tolerance: 16) {
                target = takeRestore(window) ?? WindowLayout.target(.center, work)
            } else {
                remember(window, frame)
                target = work
            }
        case .topLeft, .topRight, .bottomLeft, .bottomRight:
            target = WindowLayout.target(action, work)
        case .nextDisplay, .previousDisplay:
            let screens = ScreenGeometry.ordered
            guard screens.count > 1, let index = screens.firstIndex(where: { $0.frame == screen.frame }) else { return .done }
            let next = screens[(index + (action == .nextDisplay ? 1 : screens.count - 1)) % screens.count]
            target = WindowLayout.moveToWork(frame, from: work, to: ScreenGeometry.work(next))
        }
        if action != .left && action != .right { lastSide = nil }
        if let target { window.setFrame(target) }
        return .done
    }

    private func remember(_ window: AXWindow, _ frame: WindowBox) {
        restore.removeAll { $0.window.same(window) }
        restore.append((window, frame))
        if restore.count > 30 { restore.removeFirst() }
    }

    private func takeRestore(_ window: AXWindow) -> WindowBox? {
        guard let index = restore.lastIndex(where: { $0.window.same(window) }) else { return nil }
        return restore.remove(at: index).frame
    }
}
