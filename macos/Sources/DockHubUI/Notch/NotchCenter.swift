import AppKit
import SwiftUI
import Combine
import DockHubCore
import DockHubPlatform

// Mac centigi. Windows karsiligi: Notch/MediaNotchWindow (calan muzik, zamanlayicilar, toplanti geri sayimi,
// gol, fiyat alarmi ve kutlama). Centikli MacBook'ta gercek centige yapisir; centiksiz ekranda menu cubugunun
// altinda bir hap olur. Tam ekran uygulama onundeyken gizlenir.

/// Kisa bir centik bildirimi (gol, fiyat alarmi, kutlama, guncelleme).
public struct NotchAlert: Identifiable {
    public let id = UUID()
    public let symbol: String
    public let title: String
    public let detail: String?
    public let tint: Color
    public let confetti: Bool
    public let duration: TimeInterval
    public let actionTitle: String?
    public let action: (@MainActor () -> Void)?

    public init(symbol: String, title: String, detail: String? = nil, tint: Color = .accentColor, confetti: Bool = false,
                duration: TimeInterval = 6, actionTitle: String? = nil, action: (@MainActor () -> Void)? = nil) {
        self.symbol = symbol
        self.title = title
        self.detail = detail
        self.tint = tint
        self.confetti = confetti
        self.duration = duration
        self.actionTitle = actionTitle
        self.action = action
    }
}

/// Yaklasan toplanti: bes dakika kala geri sayim ve Katil dugmesi.
public struct NotchMeeting: Equatable {
    public let title: String
    public let start: Date
    public let joinURL: URL?
}

@MainActor
public final class NotchCenter: ObservableObject {
    public static let shared = NotchCenter()

    @Published private(set) var alert: NotchAlert?
    @Published private(set) var meeting: NotchMeeting?
    @Published private(set) var media: NowPlaying?
    @Published private(set) var timerStart: Date?
    @Published var hovering = false

    /// Calan muzik ve zamanlayicilar (Windows: mediaNotch). Bildirimler bu kapaliyken de gelir.
    public var liveEnabled = false { didSet { if liveEnabled != oldValue { refresh() } } }

    private var queue: [NotchAlert] = []
    private var panel: NSPanel?
    private var hideTask: Task<Void, Never>?
    private var poll: Timer?
    private var cancellables: Set<AnyCancellable> = []

    private init() {}

    // MARK: - Disaridan

    public func show(_ alert: NotchAlert) {
        if self.alert == nil {
            present(alert)
        } else if queue.count < 5 {
            queue.append(alert)
        }
    }

    public func setMeeting(_ meeting: NotchMeeting?) {
        guard meeting != self.meeting else { return }
        self.meeting = meeting
        refresh()
    }

    /// Ilk calisan zamanlayicinin baslangici (yalniz gosterim icin).
    public func setTimer(startedAt: Date?) {
        guard startedAt != timerStart else { return }
        timerStart = startedAt
        refresh()
    }

    // MARK: - Durum

    enum Mode { case hidden, live, alert }

    var mode: Mode {
        if alert != nil { return .alert }
        if meeting != nil { return .live }
        if liveEnabled && (media?.playing == true || timerStart != nil) { return .live }
        return .hidden
    }

    private func present(_ alert: NotchAlert) {
        self.alert = alert
        refresh()
        hideTask?.cancel()
        hideTask = Task { @MainActor [weak self] in
            try? await Task.sleep(for: .seconds(alert.duration))
            guard !Task.isCancelled, let self else { return }
            // Fare ustundeyken kapanmaz; ayrilinca kapanir.
            while self.hovering {
                try? await Task.sleep(for: .seconds(1))
            }
            self.dismissAlert()
        }
    }

    func dismissAlert() {
        alert = nil
        if !queue.isEmpty {
            present(queue.removeFirst())
        } else {
            refresh()
        }
    }

    private func refresh() {
        if liveEnabled || meeting != nil {
            startPolling()
        } else if poll != nil, alert == nil {
            poll?.invalidate()
            poll = nil
            cancellables.removeAll()
            media = nil
        }
        let mode = self.mode
        guard mode != .hidden, !NotchGeometry.fullscreenInFront() else {
            panel?.orderOut(nil)
            return
        }
        let panel = self.panel ?? makePanel()
        let frame = NotchGeometry.frame(for: mode)
        panel.setFrame(frame, display: true)
        panel.ignoresMouseEvents = false
        panel.orderFrontRegardless()
    }

    private func startPolling() {
        guard poll == nil else { return }
        NowPlayingStore.shared.start()
        NowPlayingStore.shared.$sonuc.receive(on: RunLoop.main).sink { [weak self] sonuc in
            MainActor.assumeIsolated {
                guard let self else { return }
                if case .calan(let now) = sonuc { self.media = now } else { self.media = nil }
                self.refresh()
            }
        }
        .store(in: &cancellables)
        poll = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self else { return }
                if let m = self.meeting, m.start.addingTimeInterval(10 * 60) < Date() { self.meeting = nil }
                self.refresh()
            }
        }
    }

    private func makePanel() -> NSPanel {
        let panel = NSPanel(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: true)
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = false
        panel.level = .statusBar
        panel.collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle, .fullScreenAuxiliary]
        panel.isMovable = false
        panel.hidesOnDeactivate = false
        let host = NSHostingView(rootView: NotchView(center: self))
        host.autoresizingMask = [.width, .height]
        panel.contentView = host
        self.panel = panel
        return panel
    }
}

// MARK: - Yerlesim

enum NotchGeometry {
    /// Menu cubuklu ana ekran.
    static var screen: NSScreen? { NSScreen.screens.first }

    /// Gercek centik: genisligi ve yuksekligi; centiksiz ekranda nil.
    static var notch: CGSize? {
        guard let s = screen, s.safeAreaInsets.top > 0,
              let left = s.auxiliaryTopLeftArea, let right = s.auxiliaryTopRightArea else { return nil }
        return CGSize(width: s.frame.width - left.width - right.width, height: s.safeAreaInsets.top)
    }

    static func size(for mode: NotchCenter.Mode) -> CGSize {
        let base = notch ?? CGSize(width: 0, height: 0)
        switch mode {
        case .hidden: return .zero
        case .live: return CGSize(width: max(base.width + 2 * 60, 300), height: base.height + (notch == nil ? 34 : 26))
        case .alert: return CGSize(width: max(base.width + 2 * 70, 380), height: base.height + 64)
        }
    }

    static func frame(for mode: NotchCenter.Mode) -> NSRect {
        guard let s = screen else { return .zero }
        let size = size(for: mode)
        let top = notch != nil ? s.frame.maxY : s.visibleFrame.maxY - 6
        return NSRect(x: s.frame.midX - size.width / 2, y: top - size.height, width: size.width, height: size.height)
    }

    /// Ondeki uygulamanin bir penceresi menu cubuklu ekrani tamamen kapliyor mu (tam ekran)?
    static func fullscreenInFront() -> Bool {
        guard let s = screen, let app = NSWorkspace.shared.frontmostApplication,
              app.processIdentifier != ProcessInfo.processInfo.processIdentifier,
              let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]]
        else { return false }
        for info in list {
            guard info[kCGWindowOwnerPID as String] as? pid_t == app.processIdentifier,
                  info[kCGWindowLayer as String] as? Int == 0,
                  let dict = info[kCGWindowBounds as String] as? NSDictionary,
                  let bounds = CGRect(dictionaryRepresentation: dict as CFDictionary) else { continue }
            if bounds.width >= s.frame.width && bounds.height >= s.frame.height { return true }
        }
        return false
    }
}

// MARK: - Gorunum

struct NotchView: View {
    @ObservedObject var center: NotchCenter
    @State private var now = Date()
    private let tick = Timer.publish(every: 1, on: .main, in: .common).autoconnect()

    private var notchHeight: CGFloat { NotchGeometry.notch?.height ?? 0 }

    var body: some View {
        ZStack(alignment: .top) {
            shape.fill(Color.black)
            VStack(spacing: 0) {
                Color.clear.frame(height: notchHeight)
                content
                    .padding(.horizontal, 14)
                    .frame(maxHeight: .infinity)
            }
            if let alert = center.alert, alert.confetti {
                ConfettiView().allowsHitTesting(false)
            }
        }
        .foregroundStyle(.white)
        .environment(\.colorScheme, .dark)
        .onHover { center.hovering = $0 }
        .onReceive(tick) { now = $0 }
        .animation(.spring(duration: 0.35), value: center.alert?.id)
    }

    private var shape: some Shape {
        NotchShape(topRadius: notchHeight > 0 ? 8 : 17, bottomRadius: notchHeight > 0 ? 16 : 17, attached: notchHeight > 0)
    }

    @ViewBuilder private var content: some View {
        if let alert = center.alert {
            HStack(spacing: 10) {
                Image(systemName: alert.symbol).font(.system(size: 22)).foregroundStyle(alert.tint)
                VStack(alignment: .leading, spacing: 1) {
                    Text(alert.title).font(.system(size: 13, weight: .semibold)).lineLimit(1)
                    if let detail = alert.detail { Text(detail).font(.system(size: 11)).opacity(0.75).lineLimit(1) }
                }
                Spacer(minLength: 4)
                if let title = alert.actionTitle, let action = alert.action {
                    Button(title) { action(); center.dismissAlert() }.controlSize(.small).buttonStyle(.borderedProminent)
                }
            }
        } else if let meeting = center.meeting {
            HStack(spacing: 8) {
                Image(systemName: "video.fill").foregroundStyle(brushColor("AccentBlueBrush"))
                Text(meeting.title).font(.system(size: 12, weight: .medium)).lineLimit(1)
                Spacer(minLength: 4)
                Text(countdown(to: meeting.start)).font(.system(size: 12, weight: .semibold)).monospacedDigit()
                if let url = meeting.joinURL {
                    Button(L.t("Join")) { NSWorkspace.shared.open(url) }.controlSize(.mini).buttonStyle(.borderedProminent)
                }
            }
        } else {
            HStack(spacing: 8) {
                if let media = center.media, media.playing {
                    Image(systemName: "music.note").foregroundStyle(.pink)
                    Text(media.title).font(.system(size: 12, weight: .medium)).lineLimit(1)
                    Spacer(minLength: 4)
                    Equalizer().frame(width: 16, height: 12)
                } else {
                    Spacer(minLength: 0)
                }
                if let start = center.timerStart {
                    Image(systemName: "timer").foregroundStyle(.orange)
                    Text(clock(now.timeIntervalSince(start))).font(.system(size: 12, weight: .semibold)).monospacedDigit()
                }
            }
        }
    }

    private func countdown(to date: Date) -> String {
        let s = date.timeIntervalSince(now)
        return s <= 0 ? L.t("now") : clock(s)
    }

    private func clock(_ seconds: TimeInterval) -> String {
        let t = Int(max(0, seconds))
        return t >= 3600 ? String(format: "%d:%02d:%02d", t / 3600, t % 3600 / 60, t % 60) : String(format: "%d:%02d", t / 60, t % 60)
    }
}

/// Ust kenari ekrana yapisan (centik) ya da tamamen yuvarlak (hap) bicim.
struct NotchShape: Shape {
    var topRadius: CGFloat
    var bottomRadius: CGFloat
    var attached: Bool

    func path(in rect: CGRect) -> Path {
        if !attached { return Path(roundedRect: rect, cornerRadius: min(bottomRadius, rect.height / 2)) }
        var p = Path()
        let t = topRadius, b = bottomRadius
        p.move(to: CGPoint(x: rect.minX, y: rect.minY))
        p.addQuadCurve(to: CGPoint(x: rect.minX + t, y: rect.minY + t), control: CGPoint(x: rect.minX + t, y: rect.minY))
        p.addLine(to: CGPoint(x: rect.minX + t, y: rect.maxY - b))
        p.addQuadCurve(to: CGPoint(x: rect.minX + t + b, y: rect.maxY), control: CGPoint(x: rect.minX + t, y: rect.maxY))
        p.addLine(to: CGPoint(x: rect.maxX - t - b, y: rect.maxY))
        p.addQuadCurve(to: CGPoint(x: rect.maxX - t, y: rect.maxY - b), control: CGPoint(x: rect.maxX - t, y: rect.maxY))
        p.addLine(to: CGPoint(x: rect.maxX - t, y: rect.minY + t))
        p.addQuadCurve(to: CGPoint(x: rect.maxX, y: rect.minY), control: CGPoint(x: rect.maxX - t, y: rect.minY))
        p.closeSubpath()
        return p
    }
}

/// Calan muzigin kucuk ekolayzeri.
struct Equalizer: View {
    var body: some View {
        TimelineView(.animation(minimumInterval: 0.15)) { context in
            let t = context.date.timeIntervalSinceReferenceDate
            HStack(alignment: .bottom, spacing: 2) {
                ForEach(0..<4) { i in
                    RoundedRectangle(cornerRadius: 1)
                        .fill(Color.pink)
                        .frame(width: 2.5, height: 3 + 9 * CGFloat(abs(sin(t * (2.2 + Double(i) * 0.7) + Double(i)))))
                }
            }
        }
    }
}

/// Kutlama konfetisi: ~2.5 saniye dusen renkli parcalar.
struct ConfettiView: View {
    @State private var start = Date()
    private static let colors: [Color] = [.pink, .yellow, .green, .cyan, .orange, .purple]

    var body: some View {
        TimelineView(.animation) { context in
            Canvas { gc, size in
                let t = context.date.timeIntervalSince(start)
                guard t < 2.6 else { return }
                for i in 0..<36 {
                    let seed = Double(i) * 12.9898
                    let x0 = (sin(seed) * 0.5 + 0.5) * size.width
                    let vx = cos(seed * 1.7) * 40
                    let y = -8 + t * (60 + 50 * (sin(seed * 3.1) * 0.5 + 0.5)) + 40 * t * t
                    let x = x0 + vx * t
                    let angle = Angle.degrees(t * 360 * (1 + Double(i % 3)))
                    var piece = gc
                    piece.translateBy(x: x, y: y)
                    piece.rotate(by: angle)
                    piece.opacity = max(0, 1 - t / 2.6)
                    piece.fill(Path(CGRect(x: -2.5, y: -1.5, width: 5, height: 3)), with: .color(Self.colors[i % Self.colors.count]))
                }
            }
        }
    }
}
