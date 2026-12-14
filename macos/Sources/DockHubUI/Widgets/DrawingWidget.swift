import AppKit
import SwiftUI
import UniformTypeIdentifiers
import DockHubCore
import DockHubPlatform

// Cizim tahtasi: panelde bir tahta, ekranin ustune cizim, PNG kaydetme ve kopyalama.
// Windows murekkebi kendi ikili biciminde (ISF) tuttugu icin Mac cizgileri ayri bir dosyada durur:
// data/drawing-<oge>-mac.json.

struct InkStroke: Codable, Equatable, Identifiable {
    var id = UUID()
    var color: Int
    var width: Double
    var highlighter = false
    var points: [CGPoint] = []
}

struct DrawingData: Codable, Equatable {
    var strokes: [InkStroke] = []
}

enum DrawTools {
    /// Windows DrawTools.Colors ile ayni sekiz renk.
    static let colors: [Int] = [0x1F1F24, 0xF2F2F2, 0xE5484D, 0xF5A524, 0xF7D33C, 0x3DB86B, 0x3B82F6, 0xA85CF0]
    static let sizes: [Double] = [2, 4, 8]

    static func color(_ rgb: Int, highlighter: Bool = false) -> Color {
        Color(red: Double((rgb >> 16) & 0xFF) / 255, green: Double((rgb >> 8) & 0xFF) / 255, blue: Double(rgb & 0xFF) / 255)
            .opacity(highlighter ? 0.5 : 1)
    }

    static func path(_ points: [CGPoint]) -> Path {
        var path = Path()
        guard let first = points.first else { return path }
        path.move(to: first)
        if points.count == 1 { path.addLine(to: CGPoint(x: first.x + 0.1, y: first.y + 0.1)); return path }
        // Noktalar arasinda yumusak egriler (orta noktalardan gecen ikinci derece).
        for i in 1..<points.count {
            let mid = CGPoint(x: (points[i - 1].x + points[i].x) / 2, y: (points[i - 1].y + points[i].y) / 2)
            path.addQuadCurve(to: mid, control: points[i - 1])
        }
        path.addLine(to: points[points.count - 1])
        return path
    }

    static func draw(_ strokes: [InkStroke], in context: inout GraphicsContext) {
        for stroke in strokes {
            context.stroke(path(stroke.points), with: .color(color(stroke.color, highlighter: stroke.highlighter)),
                           style: StrokeStyle(lineWidth: stroke.highlighter ? stroke.width * 3 : stroke.width, lineCap: .round, lineJoin: .round))
        }
    }

    /// Silgi: dokunulan noktaya yakin gecen ilk cizgi.
    static func hit(_ strokes: [InkStroke], at point: CGPoint, reach: CGFloat = 8) -> Int? {
        strokes.lastIndex { stroke in stroke.points.contains { hypot($0.x - point.x, $0.y - point.y) <= reach + stroke.width / 2 } }
    }

    @MainActor
    static func image(_ strokes: [InkStroke], size: CGSize, paper: Color) -> NSImage? {
        let renderer = ImageRenderer(content: Canvas { context, _ in
            draw(strokes, in: &context)
        }
        .frame(width: size.width, height: size.height)
        .background(paper))
        renderer.scale = 2
        return renderer.nsImage
    }

    @MainActor
    static func copy(_ image: NSImage?) {
        guard let image else { return }
        NSPasteboard.general.clearContents()
        NSPasteboard.general.writeObjects([image])
    }

    @MainActor
    static func save(_ image: NSImage?) {
        guard let image, let tiff = image.tiffRepresentation, let bitmap = NSBitmapImageRep(data: tiff),
              let png = bitmap.representation(using: .png, properties: [:]) else { return }
        let panel = NSSavePanel()
        panel.allowedContentTypes = [.png]
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyy-MM-dd HHmm"
        let stamp = formatter.string(from: Date())
        panel.nameFieldStringValue = L.t("Drawing") + " " + stamp + ".png"
        panel.directoryURL = FileManager.default.urls(for: .picturesDirectory, in: .userDomainMask).first
        NSApp.activate()
        guard panel.runModal() == .OK, let url = panel.url else { return }
        do {
            try png.write(to: url)
        } catch {
            let alert = NSAlert()
            alert.messageText = L.t("The drawing couldn't be saved")
            alert.informativeText = error.localizedDescription
            alert.runModal()
        }
    }
}

/// Cizim yuzeyi ve araclari: hem paneldeki tahta hem ekran cizimi bunu kullanir.
@MainActor
final class InkBoard: ObservableObject {
    @Published var strokes: [InkStroke]
    @Published var current: InkStroke?
    @Published var color: Int
    @Published var size: Double = 4
    @Published var highlighter = false
    @Published var eraser = false
    private var history: [[InkStroke]] = []
    var changed: ([InkStroke]) -> Void = { _ in }

    init(strokes: [InkStroke] = [], color: Int) {
        self.strokes = strokes
        self.color = color
    }

    var canUndo: Bool { !history.isEmpty }

    func drag(_ point: CGPoint) {
        if eraser {
            if let index = DrawTools.hit(strokes, at: point) {
                remember()
                strokes.remove(at: index)
                changed(strokes)
            }
            return
        }
        if current == nil { current = InkStroke(color: color, width: size, highlighter: highlighter) }
        current?.points.append(point)
    }

    func end() {
        guard let stroke = current else { return }
        current = nil
        remember()
        strokes.append(stroke)
        changed(strokes)
    }

    func undo() {
        guard let last = history.popLast() else { return }
        strokes = last
        changed(strokes)
    }

    func clear() {
        guard !strokes.isEmpty else { return }
        remember()
        strokes = []
        changed(strokes)
    }

    private func remember() {
        history.append(strokes)
        if history.count > 50 { history.removeFirst() }
    }
}

struct InkSurface: View {
    @ObservedObject var board: InkBoard

    var body: some View {
        Canvas { context, _ in
            DrawTools.draw(board.strokes, in: &context)
            if let current = board.current { DrawTools.draw([current], in: &context) }
        }
        .contentShape(Rectangle())
        .gesture(DragGesture(minimumDistance: 0, coordinateSpace: .local)
            .onChanged { board.drag($0.location) }
            .onEnded { _ in board.end() })
    }
}

struct InkToolbar<Extra: View>: View {
    @ObservedObject var board: InkBoard
    @ViewBuilder var extra: () -> Extra

    var body: some View {
        HStack(spacing: 6) {
            ForEach(DrawTools.colors, id: \.self) { rgb in
                Circle().fill(DrawTools.color(rgb))
                    .overlay(Circle().strokeBorder(Color.gray.opacity(0.5), lineWidth: 1))
                    .overlay(Circle().strokeBorder(Color.accentColor, lineWidth: board.color == rgb && !board.eraser ? 2 : 0).padding(-3))
                    .frame(width: 16, height: 16)
                    .onTapGesture { board.color = rgb; board.eraser = false }
                    .help(L.t("Color"))
            }
            Divider().frame(height: 16)
            Menu {
                ForEach(DrawTools.sizes, id: \.self) { size in
                    Button { board.size = size } label: { Text(verbatim: "\(Int(size)) pt") }
                }
            } label: { Image(systemName: "lineweight") }
                .menuStyle(.borderlessButton).fixedSize().help(L.t("Pen size"))
            Toggle(isOn: $board.highlighter) { Image(systemName: "highlighter") }
                .toggleStyle(.button).help(L.t("Highlighter"))
            Toggle(isOn: $board.eraser) { Image(systemName: "eraser") }
                .toggleStyle(.button).help(L.t("Eraser"))
            Button { board.undo() } label: { Image(systemName: "arrow.uturn.backward") }
                .disabled(!board.canUndo).keyboardShortcut("z", modifiers: .command).help(L.t("Undo (Cmd+Z)"))
            Button { board.clear() } label: { Image(systemName: "trash") }
                .disabled(board.strokes.isEmpty).help(L.t("Clear"))
            Spacer(minLength: 0)
            extra()
        }
        .buttonStyle(.borderless)
    }
}

struct DrawingWidget: View {
    let item: DockItem
    let style: DockStyle
    @StateObject private var file: ItemFile<DrawingData>
    @StateObject private var board = InkBoard(color: DrawTools.colors[6])
    @State private var open = false
    static let boardSize = CGSize(width: 392, height: 250)

    init(item: DockItem, style: DockStyle) {
        self.item = item
        self.style = style
        _file = StateObject(wrappedValue: ItemFile(widget: "drawing", itemId: item.id + "-mac", empty: DrawingData()))
    }

    private var paper: Color { Color(nsColor: .textBackgroundColor) }

    var body: some View {
        thumb
            .contentShape(Rectangle())
            .onTapGesture { open = true }
            .onAppear { connect() }
            .help(file.value.strokes.isEmpty ? L.t("Drawing board · click to draw") : L.t("Drawing board · {0} strokes", file.value.strokes.count))
            .showcaseOpens($open).popover(isPresented: $open, arrowEdge: .top) { panel }
    }

    private func connect() {
        if board.strokes.isEmpty && !file.value.strokes.isEmpty { board.strokes = file.value.strokes }
        board.changed = { [file] strokes in file.value.strokes = strokes }
    }

    @ViewBuilder private var thumb: some View {
        if file.value.strokes.isEmpty {
            Image(systemName: "scribble.variable").font(.system(size: style.iconSize * 0.55)).foregroundStyle(brushColor("AccentBlueBrush"))
        } else {
            Canvas { context, size in
                    let scale = min(size.width / Self.boardSize.width, size.height / Self.boardSize.height)
                context.scaleBy(x: scale, y: scale)
                DrawTools.draw(file.value.strokes, in: &context)
            }
            .frame(width: style.itemHeight * 1.25, height: style.itemHeight * 0.8)
            .background(paper, in: RoundedRectangle(cornerRadius: 4))
            .overlay(RoundedRectangle(cornerRadius: 4).strokeBorder(Color.primary.opacity(0.15)))
        }
    }

    private var panel: some View {
        WidgetPanel(title: L.t("Drawing board"), symbol: "scribble.variable", width: .wide) {
            InkToolbar(board: board) {
                Button { DrawTools.copy(DrawTools.image(board.strokes, size: Self.boardSize, paper: paper)) } label: { Image(systemName: "doc.on.doc") }
                    .help(L.t("Copy as an image"))
                Button { DrawTools.save(DrawTools.image(board.strokes, size: Self.boardSize, paper: paper)) } label: { Image(systemName: "square.and.arrow.down") }
                    .help(L.t("Save as PNG"))
                Button { open = false; ScreenDraw.shared.start() } label: { Image(systemName: "rectangle.and.pencil.and.ellipsis") }
                    .help(L.t("Draw on the screen"))
            }
            InkSurface(board: board)
                .frame(width: Self.boardSize.width, height: Self.boardSize.height)
                .background(paper, in: RoundedRectangle(cornerRadius: 8))
                .overlay(RoundedRectangle(cornerRadius: 8).strokeBorder(Color.primary.opacity(0.15)))
                .clipShape(RoundedRectangle(cornerRadius: 8))
            Text(L.t("Your drawing is kept until you clear it. Cmd+Z undoes.")).font(.caption).foregroundStyle(.secondary)
        }
    }
}

/// Ekranin ustune cizim: fare olan ekranda saydam, tam ekran bir pencere. Esc biter.
@MainActor
final class ScreenDraw {
    static let shared = ScreenDraw()
    private var window: NSWindow?
    private var monitor: Any?

    final class DrawWindow: NSWindow {
        override var canBecomeKey: Bool { true }
    }

    func start() {
        stop()
        let mouse = NSEvent.mouseLocation
        guard let screen = NSScreen.screens.first(where: { $0.frame.contains(mouse) }) ?? NSScreen.main else { return }
        let window = DrawWindow(contentRect: screen.frame, styleMask: [.borderless], backing: .buffered, defer: false)
        window.isOpaque = false
        window.backgroundColor = NSColor.black.withAlphaComponent(0.01)
        window.level = .screenSaver
        window.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        window.title = L.t("Draw on the screen")
        let board = InkBoard(color: DrawTools.colors[2])
        window.contentView = NSHostingView(rootView: ScreenDrawView(board: board) { [weak self] in self?.stop() })
        window.setFrame(screen.frame, display: true)
        window.makeKeyAndOrderFront(nil)
        NSApp.activate()
        self.window = window
        monitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { event in
            if event.keyCode == 53 { MainActor.assumeIsolated { ScreenDraw.shared.stop() }; return nil }
            return event
        }
    }

    func stop() {
        if let monitor { NSEvent.removeMonitor(monitor) }
        monitor = nil
        window?.orderOut(nil)
        window = nil
    }
}

private struct ScreenDrawView: View {
    @ObservedObject var board: InkBoard
    let close: () -> Void

    var body: some View {
        ZStack(alignment: .top) {
            InkSurface(board: board)
            VStack(spacing: 4) {
                InkToolbar(board: board) {
                    Button { DrawTools.copy(screenImage()) } label: { Image(systemName: "doc.on.doc") }.help(L.t("Copy as an image"))
                    Button(action: close) { Image(systemName: "xmark.circle.fill") }.help(L.t("Close (Esc)"))
                }
                .frame(width: 420)
                Text(L.t("Draw anywhere. Esc to finish.")).font(.caption).foregroundStyle(.secondary)
            }
            .padding(10)
            .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 12))
            .padding(.top, 40)
        }
    }

    private func screenImage() -> NSImage? {
        let size = NSScreen.main?.frame.size ?? CGSize(width: 1440, height: 900)
        return DrawTools.image(board.strokes, size: size, paper: .clear)
    }
}
