// Windows surumunun enum'lari. JsonStringEnumConverter C# uye adini oldugu gibi
// yazdigi icin ham degerler PascalCase olmak ZORUNDA (MIMARI.md bolum 3).

public enum DockEdge: String, Codable, Sendable, CaseIterable {
    case bottom = "Bottom", top = "Top", left = "Left", right = "Right"

    public var isVertical: Bool { self == .left || self == .right }
}

public enum TaskbarMode: String, Codable, Sendable {
    case replace = "Replace", showBoth = "ShowBoth"
}

public enum ThemePreference: String, Codable, Sendable {
    case dark = "Dark", light = "Light", system = "System"
}

public enum BackdropKind: String, Codable, Sendable, CaseIterable {
    /// Transparent: bulaniklik yok, masaustunun uzerinde yalniz ton.
    case blur = "Blur", acrylic = "Acrylic", solid = "Solid", transparent = "Transparent"
}

public enum DockSize: String, Codable, Sendable {
    case small = "Small", medium = "Medium", large = "Large"

    /// Cubuk kalinligi: olceklenen icerik + olceklenmeyen iki kenar boslugu.
    /// Windows v0.6.0 karsiligi (Dock/DockWindow.Positioning.cs):
    /// ContentDip 40/46/54 + ZonesMargin 5 * 2. v0.3.0'da butun cubuk 56'nin
    /// 0.86 ve 1.18 katiydi (48/56/66); upstream bunu duzeltti.
    /// Windows'taki DIP degerleri; macOS'ta 1 point = 1 DIP.
    public var thickness: Double { contentThickness + 2 * DockSize.zonesMargin }

    /// Olceklenen icerik kalinligi (C#: ContentDip).
    public var contentThickness: Double {
        switch self {
        case .small: 40
        case .medium: 46
        case .large: 54
        }
    }

    /// C#: ZonesMargin
    public static let zonesMargin: Double = 5
}

public enum DockLayout: String, Codable, Sendable {
    case floating = "Floating", attached = "Attached"
}

public enum DockWidthMode: String, Codable, Sendable {
    case full = "Full", fit = "Fit"
}

public enum DockAlignment: String, Codable, Sendable {
    case start = "Start", center = "Center"
}

public enum DockItemKind: String, Codable, Sendable {
    case app = "App", widget = "Widget", separator = "Separator", group = "Group"
}

// ---------------- Windows 0.7-1.0 ayarlari

public enum MotionPreference: String, Codable, Sendable, CaseIterable {
    case system = "System", full = "Full", reduced = "Reduced", off = "Off"
}

public enum RunningIndicatorStyle: String, Codable, Sendable, CaseIterable {
    case line = "Line", dots = "Dots", off = "Off"
}

/// Widget'lar kendi kartinda (Cards) ya da kartsiz, aralarinda ince bir cizgiyle (Seamless).
public enum WidgetStyle: String, Codable, Sendable, CaseIterable {
    case cards = "Cards", seamless = "Seamless"
}

/// Masaustu widget'lari: cam kart, duz kart ya da kartsiz. Windows karsiligi: DesktopWidgetLook.
public enum DesktopWidgetLook: String, Codable, Sendable, CaseIterable {
    case glass = "Glass", solid = "Solid", clear = "Clear"
}

/// Uygulamanin pencereleri tek dugmede (Always) ya da her pencere basligiyla kendi dugmesinde (Never).
public enum CombineButtons: String, Codable, Sendable, CaseIterable {
    case always = "Always", never = "Never"
}

public enum MicrophoneIconMode: String, Codable, Sendable, CaseIterable {
    case whenInUse = "WhenInUse", always = "Always", off = "Off"
}

public enum SearchButtonAction: String, Codable, Sendable, CaseIterable {
    case windowsSearch = "WindowsSearch", launcher = "Launcher"
}

/// Arayuz dili; System isletim sisteminin dilini izler.
public enum UiLanguage: String, Codable, Sendable, CaseIterable {
    case system = "System", english = "English", turkish = "Turkish", german = "German", spanish = "Spanish"
}

/// Saatlerin yazimi (Windows: Core/TimeFormats.cs).
public enum TimeFormat: String, Codable, Sendable, CaseIterable {
    case system = "System", twentyFourHour = "TwentyFourHour", twelveHour = "TwelveHour"
}
