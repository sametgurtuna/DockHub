import AppKit
import Combine
import SwiftUI
import DockHubCore
import DockHubPlatform

/// Sistem sagligi icin olcumler: islemci son bir dakikanin ortalamasi, disk ve pil seyrek okunur.
@MainActor
final class HealthTracker: ObservableObject {
    static let shared = HealthTracker()

    @Published private(set) var input = HealthInput(cpuPercent: 0, memoryPercent: 0, diskPercent: 0, batteryHealth: nil, uptimeDays: 0)
    @Published private(set) var memoryUsed: UInt64 = 0
    @Published private(set) var memoryTotal: UInt64 = 0
    private var cpu: [(at: Date, value: Double)] = []
    private var disk = 0.0
    private var diskAt = Date.distantPast
    private var battery: Double?
    private var batteryAt = Date.distantPast
    private var watching: AnyCancellable?

    func start() {
        guard watching == nil else { return }
        SystemMonitor.shared.start(interval: 2)
        watching = SystemMonitor.shared.$sample.sink { [weak self] sample in
            MainActor.assumeIsolated { self?.update(sample) }
        }
    }

    private func update(_ sample: SystemSample) {
        let now = Date()
        cpu.append((now, sample.cpuPercent))
        cpu.removeAll { now.timeIntervalSince($0.at) > 60 }
        if now.timeIntervalSince(diskAt) > 60 {
            diskAt = now
            if let v = try? URL(fileURLWithPath: "/").resourceValues(forKeys: [.volumeTotalCapacityKey, .volumeAvailableCapacityForImportantUsageKey]),
               let total = v.volumeTotalCapacity, total > 0 {
                disk = DiskMath.usedPercent(total: Int64(total), free: v.volumeAvailableCapacityForImportantUsage ?? 0)
            }
        }
        if now.timeIntervalSince(batteryAt) > 6 * 3600 {
            batteryAt = now
            battery = BatteryService.healthPercent()
        }
        let uptime = Uptime.bootTime.map { now.timeIntervalSince($0) } ?? ProcessInfo.processInfo.systemUptime
        memoryUsed = sample.memoryUsedBytes
        memoryTotal = sample.memoryTotalBytes
        input = HealthInput(cpuPercent: SystemHealth.average(cpu, now: now, window: 60), memoryPercent: sample.memoryPercent,
                            diskPercent: disk, batteryHealth: battery, uptimeDays: uptime / 86_400)
    }
}

func healthLevelName(_ level: HealthLevel) -> String {
    switch level {
    case .good: L.t("Good")
    case .fair: L.t("Needs a look")
    case .poor: L.t("Poor")
    }
}

func healthColor(_ level: HealthLevel) -> Color {
    switch level {
    case .good: .green
    case .fair: .orange
    case .poor: .red
    }
}

func healthIssueText(_ issue: HealthIssue) -> String {
    switch issue.kind {
    case .diskFull: L.t("The startup disk is {0}% full. Empty the Trash or move big files.", issue.value)
    case .memoryFull: L.t("Memory is {0}% used. Closing apps you don't need frees it.", issue.value)
    case .busyProcessor: L.t("The processor has been {0}% busy for a minute.", issue.value)
    case .wornBattery: L.t("The battery holds {0}% of its original charge.", issue.value)
    case .longUptime: L.t("On for {0} days. A restart clears things up.", issue.value)
    }
}

/// Sistem sagligi (1.6). Windows karsiligi: Widgets/System/HealthWidget.cs.
struct HealthWidget: View {
    let item: DockItem
    let style: DockStyle
    @ObservedObject private var tracker = HealthTracker.shared
    @State private var open = false

    var body: some View {
        let score = SystemHealth.score(tracker.input)
        let level = SystemHealth.level(score)
        let ring = ProgressRing(value: Double(score) / 100, color: healthColor(level), lineWidth: 3) {
            Text(verbatim: "\(score)").font(.system(size: style.itemHeight * 0.2, weight: .semibold)).monospacedDigit()
        }
        .frame(width: style.itemHeight * 0.62, height: style.itemHeight * 0.62)
        Group {
            if item.effectiveVariant == "icon" {
                ring
            } else {
                HStack(spacing: 6) {
                    ring
                    TileText(value: healthLevelName(level), detail: L.t("System health"), style: style)
                }
            }
        }
        .help(SystemHealth.issues(tracker.input).map(healthIssueText).joined(separator: "\n"))
        .contentShape(Rectangle())
        .onTapGesture { open = true }
        .onAppear { tracker.start() }
        .showcaseOpens($open).dockPopover(isPresented: $open) { HealthPanel(tracker: tracker) }
    }
}

private struct HealthPanel: View {
    @ObservedObject var tracker: HealthTracker

    var body: some View {
        let input = tracker.input
        let score = SystemHealth.score(input)
        let level = SystemHealth.level(score)
        let issues = SystemHealth.issues(input)
        WidgetPanel(title: L.t("System health"), symbol: "heart.text.square") {
            HStack(spacing: 14) {
                ProgressRing(value: Double(score) / 100, color: healthColor(level), lineWidth: 5) {
                    Text(verbatim: "\(score)").font(.title3.weight(.semibold)).monospacedDigit()
                }
                .frame(width: 56, height: 56)
                VStack(alignment: .leading, spacing: 2) {
                    Text(healthLevelName(level)).font(.headline)
                    Text(L.t("Out of 100, from the parts below.")).font(.caption).foregroundStyle(.secondary)
                }
            }
            Grid(alignment: .leading, horizontalSpacing: 16, verticalSpacing: 4) {
                row(L.t("Processor"), L.t("{0}% (last minute)", Int(input.cpuPercent.rounded())))
                row(L.t("Memory"), "\(Int(input.memoryPercent.rounded()))% · "
                    + ByteCountFormatter.string(fromByteCount: Int64(tracker.memoryUsed), countStyle: .memory) + " / "
                    + ByteCountFormatter.string(fromByteCount: Int64(tracker.memoryTotal), countStyle: .memory))
                row(L.t("Startup disk"), L.t("{0}% full", Int(input.diskPercent.rounded())))
                if let battery = input.batteryHealth { row(L.t("Battery health"), "\(Int(battery.rounded()))%") }
                row(L.t("On for"), L.t("{0} days", Int(input.uptimeDays)))
            }
            Text(issues.isEmpty ? L.t("Nothing needs a look.") : L.t("Worth a look")).font(.callout.weight(.semibold))
            ForEach(Array(issues.enumerated()), id: \.offset) { _, issue in
                HStack(alignment: .firstTextBaseline, spacing: 8) {
                    Circle().fill(healthColor(issue.level)).frame(width: 8, height: 8)
                    Text(healthIssueText(issue)).font(.callout).fixedSize(horizontal: false, vertical: true)
                }
            }
            Text(L.t("Measured on this Mac. Nothing is sent anywhere.")).font(.caption).foregroundStyle(.secondary)
        }
    }

    private func row(_ label: String, _ value: String) -> some View {
        GridRow {
            Text(label).foregroundStyle(.secondary)
            Text(value).monospacedDigit()
        }
    }
}
