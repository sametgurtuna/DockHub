import AppKit
import SwiftUI
import Combine
import DockHubCore
import DockHubPlatform

// Windows 1.4.2 sistem widget'larinin Mac karsiliklari: disk alani, calisma suresi, Wi-Fi ve IP, internet hizi,
// sicaklik. Kimlikler ve varyantlar Windows'la ayni.

// MARK: - Disk alani

struct DiskSpaceWidget: View {
    let item: DockItem
    let style: DockStyle
    @ObservedObject var model: DockModel
    @State private var volumes: [VolumeUsage] = []
    @State private var open = false
    private let tick = Timer.publish(every: 60, on: .main, in: .common).autoconnect()

    private var shown: VolumeUsage? {
        DiskMath.pick(volumes, name: { $0.name }, used: { $0.usedPercent }, chosen: item.stringSetting("drive", default: ""))
    }

    var body: some View {
        tile
            .contentShape(Rectangle())
            .onTapGesture { open = true }
            .onReceive(tick) { _ in volumes = Volumes.all() }
            .onAppear { volumes = Volumes.all() }
            .showcaseOpens($open).popover(isPresented: $open, arrowEdge: .top) { panel }
            .help(shown.map { L.t("{0}: {1} free of {2}", $0.name, size($0.free), size($0.total)) } ?? L.t("No drives can be read."))
    }

    @ViewBuilder private var tile: some View {
        if let v = shown {
            let color = brushColor(DiskMath.brush(forUsed: v.usedPercent))
            switch item.effectiveVariant {
            case "bar":
                VStack(alignment: .leading, spacing: 3) {
                    TileText(value: v.name, detail: L.t("{0} free", size(v.free)), style: style, width: style.itemHeight * 2)
                    ProgressView(value: v.usedPercent, total: 100).tint(color).frame(width: style.itemHeight * 2)
                }
            case "all":
                HStack(spacing: 8) {
                    ForEach(volumes.prefix(3)) { vol in
                        ProgressRing(value: vol.usedPercent / 100, color: brushColor(DiskMath.brush(forUsed: vol.usedPercent))) {
                            Text(String(vol.name.prefix(2))).font(.system(size: style.height * 0.14, weight: .semibold))
                        }
                        .frame(width: style.itemHeight * 0.75, height: style.itemHeight * 0.75)
                    }
                }
            default:
                ProgressRing(value: v.usedPercent / 100, color: color) {
                    Text("\(Int(v.usedPercent.rounded()))").font(.system(size: style.height * 0.17, weight: .semibold)).monospacedDigit()
                }
                .frame(width: style.itemHeight * 0.8, height: style.itemHeight * 0.8)
            }
        } else {
            IconTile(symbol: "internaldrive", color: .secondary, value: L.t("Disk"), style: style)
        }
    }

    private var panel: some View {
        WidgetPanel(title: L.t("Disk space"), symbol: "internaldrive", width: .standard) {
            if volumes.isEmpty {
                PanelEmptyState(symbol: "internaldrive", title: L.t("No drives can be read."))
            }
            ForEach(volumes) { v in
                VStack(alignment: .leading, spacing: 3) {
                    HStack {
                        Text(v.name).font(.callout.weight(.semibold))
                        if v.removable { Text(L.t("Removable")).font(.caption2).foregroundStyle(.secondary) }
                        Spacer()
                        Text(L.t("{0} free of {1}", size(v.free), size(v.total))).font(.caption).foregroundStyle(.secondary)
                    }
                    ProgressView(value: v.usedPercent, total: 100).tint(brushColor(DiskMath.brush(forUsed: v.usedPercent)))
                }
                .contentShape(Rectangle())
                .onTapGesture { NSWorkspace.shared.open(URL(fileURLWithPath: v.path)) }
                .help(L.t("Open {0}", v.name))
            }
            Picker(L.t("The drive on the dock"), selection: Binding(
                get: { item.stringSetting("drive", default: "") },
                set: { model.setSetting(item.id, "drive", .string($0)) })) {
                Text(L.t("The fullest drive")).tag("")
                ForEach(volumes) { Text($0.name).tag($0.name) }
            }
        } footer: {
            Button(L.t("Storage settings")) {
                NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.settings.Storage")!)
            }
        }
        .onAppear { volumes = Volumes.all() }
    }

    private func size(_ bytes: Int64) -> String {
        let s = DiskMath.size(bytes)
        return s.value == s.value.rounded() ? "\(Int(s.value)) \(s.unit)" : String(format: "%.1f %@", s.value, s.unit)
    }
}

// MARK: - Calisma suresi

struct UptimeWidget: View {
    let item: DockItem
    let style: DockStyle
    @State private var now = Date()
    @State private var open = false
    private let tick = Timer.publish(every: 60, on: .main, in: .common).autoconnect()
    private let boot = Uptime.bootTime

    private var uptime: TimeInterval { boot.map { now.timeIntervalSince($0) } ?? ProcessInfo.processInfo.systemUptime }

    var body: some View {
        Group {
            if item.effectiveVariant == "details" {
                IconTile(symbol: "power", color: UptimeMath.isLong(uptime) ? .orange : .accentColor, value: DurationText.long(uptime),
                         detail: boot.map { L.t("Since {0}", DurationText.day($0)) }, style: style)
            } else {
                IconTile(symbol: "power", color: UptimeMath.isLong(uptime) ? .orange : .accentColor, value: DurationText.short(uptime), style: style)
            }
        }
        .contentShape(Rectangle())
        .onTapGesture { open = true }
        .onReceive(tick) { now = $0 }
        .help(L.t("On for {0}, since {1}", DurationText.long(uptime), boot.map { DurationText.day($0) + " " + DurationText.time($0) } ?? "?"))
        .showcaseOpens($open).popover(isPresented: $open, arrowEdge: .top) {
            WidgetPanel(title: L.t("Uptime"), symbol: "power", width: .narrow) {
                Grid(alignment: .leading, horizontalSpacing: 16, verticalSpacing: 4) {
                    GridRow { Text(L.t("On for")).foregroundStyle(.secondary); Text(DurationText.long(uptime)) }
                    if let boot {
                        GridRow { Text(L.t("Started")).foregroundStyle(.secondary); Text(DurationText.day(boot) + " " + DurationText.time(boot)) }
                    }
                }
                .font(.callout.monospacedDigit())
                if UptimeMath.isLong(uptime) {
                    Text(L.t("A restart now and then clears memory leaks and finishes updates.")).font(.caption).foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
            } footer: {
                Button(L.t("Software Update")) {
                    NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.Software-Update-Settings.extension")!)
                }
            }
        }
    }
}

// MARK: - Wi-Fi ve IP

struct NetworkInfoWidget: View {
    let item: DockItem
    let style: DockStyle
    @State private var info = NetworkDetails()
    @State private var gateway: String?
    @State private var publicAddress: String?
    @State private var lookingUp = false
    @State private var open = false
    private let tick = Timer.publish(every: 15, on: .main, in: .common).autoconnect()

    var body: some View {
        tile
            .contentShape(Rectangle())
            .onTapGesture { open = true }
            .onReceive(tick) { _ in info = NetworkInfoReader.read() }
            .onAppear { info = NetworkInfoReader.read() }
            .help(info.localAddress.map { L.t("Local address: {0}", $0) } ?? L.t("Not connected"))
            .showcaseOpens($open).popover(isPresented: $open, arrowEdge: .top) { panel }
    }

    @ViewBuilder private var tile: some View {
        let symbol = !info.connected ? "wifi.slash" : info.ssid != nil || info.signal != nil ? "wifi" : "network"
        if item.effectiveVariant == "details" {
            IconTile(symbol: symbol, value: info.ssid ?? info.interface ?? L.t("Not connected"),
                     detail: info.localAddress, style: style, width: style.itemHeight * 2.2)
        } else {
            IconTile(symbol: symbol, color: info.connected ? .accentColor : .secondary,
                     value: info.signal.map { L.t("Signal: {0}%", $0) } ?? (info.connected ? L.t("Connected") : L.t("Not connected")),
                     detail: info.ssid, style: style, width: style.itemHeight * 2.2)
        }
    }

    private var panel: some View {
        WidgetPanel(title: L.t("Network"), symbol: "wifi", width: .standard) {
            Grid(alignment: .leading, horizontalSpacing: 16, verticalSpacing: 5) {
                row(L.t("Wi-Fi"), info.ssid ?? (info.signal != nil ? L.t("Connected") : L.t("Off")))
                if let signal = info.signal { row(L.t("Signal"), "\(signal)%") }
                row(L.t("Adapter"), info.interface ?? "-")
                row(L.t("Local address"), info.localAddress ?? "-")
                row(L.t("Gateway"), gateway ?? "-")
                row(L.t("DNS"), info.dns.isEmpty ? "-" : info.dns.prefix(2).joined(separator: ", "))
                row(L.t("VPN"), info.vpn.map { L.t("On: {0}", $0) } ?? L.t("Off"))
                row(L.t("Public address"), lookingUp ? L.t("Looking up…") : publicAddress ?? L.t("Couldn't be found"))
            }
            .font(.callout.monospacedDigit())
            Text(L.t("Click a row to copy it. The public address is asked from ipify.org when this panel opens."))
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        } footer: {
            Button(L.t("Network settings")) {
                NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.Network-Settings.extension")!)
            }
        }
        .task {
            info = NetworkInfoReader.read()
            gateway = await NetworkInfoReader.gateway()
            lookingUp = true
            publicAddress = await NetworkInfoReader.publicAddress()
            lookingUp = false
        }
    }

    private func row(_ label: String, _ value: String) -> some View {
        GridRow {
            Text(label).foregroundStyle(.secondary)
            Text(value).lineLimit(1).truncationMode(.middle)
                .contentShape(Rectangle())
                .onTapGesture {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(value, forType: .string)
                }
                .help(L.t("Click to copy"))
        }
    }
}

// MARK: - Internet hizi

@MainActor
final class SpeedTestRunner: ObservableObject {
    static let shared = SpeedTestRunner()
    @Published var phase: SpeedTest.Phase?
    @Published var history: [SpeedResult] = SpeedTest.history()
    @Published var failed = false
    private var task: Task<Void, Never>?

    var running: Bool { task != nil }
    var last: SpeedResult? { history.last }

    func start() {
        guard task == nil else { return }
        failed = false
        task = Task { @MainActor in
            do {
                let result = try await SpeedTest.run { phase in
                    await MainActor.run { SpeedTestRunner.shared.phase = phase }
                }
                history.append(result)
                SpeedTest.save(history)
            } catch is CancellationError {
            } catch {
                failed = true
            }
            phase = nil
            task = nil
        }
    }

    func stop() {
        task?.cancel()
    }
}

struct SpeedTestWidget: View {
    let item: DockItem
    let style: DockStyle
    @ObservedObject private var runner = SpeedTestRunner.shared
    @State private var open = false

    var body: some View {
        tile
            .contentShape(Rectangle())
            .onTapGesture { open = true }
            .help(runner.last.map { L.t("Download {0} Mbps, upload {1} Mbps, ping {2} ms ({3})", Int($0.download.rounded()),
                                         Int($0.upload.rounded()), Int($0.ping.rounded()), DurationText.day($0.date)) }
                  ?? L.t("Click to test your internet speed."))
            .showcaseOpens($open).popover(isPresented: $open, arrowEdge: .top) { panel }
    }

    @ViewBuilder private var tile: some View {
        if let phase = runner.phase {
            HStack(spacing: 5) {
                ProgressView().controlSize(.small)
                TileText(value: phaseText(phase), style: style)
            }
        } else if let last = runner.last {
            if item.effectiveVariant == "details" {
                IconTile(symbol: "speedometer", value: "↓ \(Int(last.download.rounded()))  ↑ \(Int(last.upload.rounded()))",
                         detail: L.t("{0} ms", Int(last.ping.rounded())), style: style)
            } else {
                IconTile(symbol: "speedometer", value: "\(Int(last.download.rounded()))", detail: "Mbps", style: style)
            }
        } else {
            IconTile(symbol: "speedometer", color: .secondary, value: L.t("No test yet"), style: style)
        }
    }

    private func phaseText(_ phase: SpeedTest.Phase) -> String {
        switch phase {
        case .ping: L.t("Measuring ping…")
        case .download: L.t("Measuring download…")
        case .upload: L.t("Measuring upload…")
        }
    }

    private var panel: some View {
        WidgetPanel(title: L.t("Internet speed"), symbol: "speedometer", width: .standard) {
            if let last = runner.last {
                Grid(alignment: .leading, horizontalSpacing: 16, verticalSpacing: 4) {
                    GridRow { Text(L.t("Download")).foregroundStyle(.secondary); Text("\(Int(last.download.rounded())) Mbps") }
                    GridRow { Text(L.t("Upload")).foregroundStyle(.secondary); Text("\(Int(last.upload.rounded())) Mbps") }
                    GridRow { Text(L.t("Ping")).foregroundStyle(.secondary); Text(L.t("{0} ms", Int(last.ping.rounded()))) }
                    GridRow { Text(L.t("Jitter")).foregroundStyle(.secondary); Text(L.t("{0} ms", Int(last.jitter.rounded()))) }
                    GridRow { Text(L.t("Tested")).foregroundStyle(.secondary); Text(DurationText.day(last.date) + " " + DurationText.time(last.date)) }
                }
                .font(.callout.monospacedDigit())
                if runner.history.count > 1 {
                    Text(L.t("Earlier tests")).font(.caption.weight(.semibold))
                    Sparkline(values: runner.history.map(\.download), color: .green).frame(height: 30)
                }
            } else {
                Text(L.t("A test moves about 100 MB or less and takes around 15 seconds.")).font(.caption).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            if runner.failed {
                Text(L.t("The test couldn't reach speed.cloudflare.com.")).font(.caption).foregroundStyle(.red)
            }
        } footer: {
            HStack {
                Text(L.t("Measured with speed.cloudflare.com.")).font(.caption2).foregroundStyle(.secondary)
                Spacer()
                if runner.phase != nil {
                    Button(L.t("Stop")) { runner.stop() }
                } else {
                    Button(runner.last == nil ? L.t("Start test") : L.t("Test again")) { runner.start() }
                        .keyboardShortcut(.defaultAction)
                }
            }
        }
    }
}

// MARK: - Sicaklik

/// macOS ayrintili sicaklik vermez (yonetici izni ya da ozel API gerekir); yalniz sistemin isil durumu gosterilir.
struct TemperatureWidget: View {
    let item: DockItem
    let style: DockStyle
    @State private var state = ProcessInfo.processInfo.thermalState
    @State private var open = false

    private var level: Int {
        switch state {
        case .nominal: 0
        case .fair: 1
        case .serious: 2
        case .critical: 3
        @unknown default: 0
        }
    }

    private var name: String {
        [L.t("Normal"), L.t("Warm"), L.t("Hot"), L.t("Critical")][level]
    }

    var body: some View {
        let color = brushColor(TemperatureMath.brush(forThermalState: level))
        Group {
            if item.effectiveVariant == "chart" {
                HStack(spacing: 5) {
                    Image(systemName: "thermometer.medium").font(.system(size: style.iconSize * 0.48)).foregroundStyle(color)
                    HStack(spacing: 2) {
                        ForEach(0..<4) { i in
                            RoundedRectangle(cornerRadius: 1.5).fill(i <= level ? color : Color.primary.opacity(0.15))
                                .frame(width: style.height * 0.09, height: style.itemHeight * (0.3 + 0.12 * CGFloat(i)))
                        }
                    }
                    TileText(value: name, style: style)
                }
            } else {
                IconTile(symbol: "thermometer.medium", color: color, value: name, detail: L.t("Temp."), style: style)
            }
        }
        .contentShape(Rectangle())
        .onTapGesture { open = true }
        .onReceive(NotificationCenter.default.publisher(for: ProcessInfo.thermalStateDidChangeNotification).receive(on: RunLoop.main)) { _ in
            state = ProcessInfo.processInfo.thermalState
        }
        .help(L.t("System {0}", name))
        .showcaseOpens($open).popover(isPresented: $open, arrowEdge: .top) {
            WidgetPanel(title: L.t("Temperatures"), symbol: "thermometer.medium", width: .narrow) {
                HStack {
                    Text(L.t("System")).foregroundStyle(.secondary)
                    Spacer()
                    Text(name).foregroundStyle(color).font(.callout.weight(.semibold))
                }
                Text(L.t("Detailed temperatures aren't available on a Mac without administrator rights, so DockHub shows how warm macOS says the system is."))
                    .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
        }
    }
}
