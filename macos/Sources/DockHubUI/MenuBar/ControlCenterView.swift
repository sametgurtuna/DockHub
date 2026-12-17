import AppKit
import Combine
import SwiftUI
import DockHubCore
import DockHubPlatform

/// Kontrol merkezinin paneli (1.7): Mac'in uygulamalara izin verdigi dosemeler. Wi-Fi, Bluetooth, Odak ve
/// parlaklik macOS'ta uygulamalara acik degil; dugmeleri ilgili Sistem Ayarlari sayfasini acar.
struct ControlCenterView: View {
    let profiles: [(id: String, name: String)]
    let activeProfile: String?
    let switchProfile: (String) -> Void
    let openSettings: () -> Void

    @State private var dark = false
    @State private var outputs: [AudioDevice] = []
    @State private var volume: Double = 0
    @State private var muted = false
    @State private var battery = BatteryState.none
    @State private var playing: NowPlaying?

    private let timer = Timer.publish(every: 2, on: .main, in: .common).autoconnect()

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 10) {
                RoundTile(symbol: "wifi", title: L.t("Wi-Fi")) { SystemControls.open(.wifi) }
                RoundTile(symbol: "dot.radiowaves.left.and.right", title: L.t("Bluetooth")) { SystemControls.open(.bluetooth) }
                RoundTile(symbol: "moon.fill", title: L.t("Focus")) { SystemControls.open(.focus) }
                RoundTile(symbol: dark ? "circle.lefthalf.filled" : "sun.max.fill", title: L.t("Dark mode"), on: dark) {
                    if SystemControls.setDark(!dark) { dark.toggle() }
                }
            }

            card {
                HStack {
                    Image(systemName: muted ? "speaker.slash.fill" : "speaker.wave.2.fill")
                        .frame(width: 20)
                        .onTapGesture { toggleMute() }
                    Slider(value: Binding(get: { volume }, set: { setVolume($0) }), in: 0...1)
                }
                if outputs.count > 1 {
                    Picker(L.t("Output"), selection: Binding(get: { outputs.first(where: \.isDefault)?.id ?? 0 },
                                                             set: { AudioDevices.setDefaultOutput($0); refresh() })) {
                        ForEach(outputs) { Text($0.name).tag($0.id) }
                    }
                    .pickerStyle(.menu)
                }
            }

            if let playing {
                card {
                    HStack {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(playing.title).font(.callout.weight(.semibold)).lineLimit(1)
                            Text(playing.artist).font(.caption).foregroundStyle(.secondary).lineLimit(1)
                        }
                        Spacer()
                        Button { NowPlayingService.komut(playing.app, "previous track"); later() } label: { Image(systemName: "backward.fill") }
                        Button { NowPlayingService.komut(playing.app, "playpause"); later() } label: { Image(systemName: "playpause.fill") }
                        Button { NowPlayingService.komut(playing.app, "next track"); later() } label: { Image(systemName: "forward.fill") }
                    }
                    .buttonStyle(.borderless)
                }
            }

            HStack(spacing: 10) {
                if battery.hasBattery {
                    card {
                        Label("\(battery.percent)%", systemImage: battery.isCharging ? "battery.100.bolt" : "battery.75")
                            .frame(maxWidth: .infinity, alignment: .leading)
                    }
                    .onTapGesture { SystemControls.open(.battery) }
                }
                card {
                    Button { SystemControls.open(.displays) } label: {
                        Label(L.t("Displays"), systemImage: "sun.max").frame(maxWidth: .infinity, alignment: .leading)
                    }
                    .buttonStyle(.plain)
                }
                card {
                    Button { SystemControls.lockScreen() } label: {
                        Label(L.t("Lock"), systemImage: "lock.fill").frame(maxWidth: .infinity, alignment: .leading)
                    }
                    .buttonStyle(.plain)
                }
            }

            if profiles.count > 1 {
                card {
                    Text(L.t("Profiles")).font(.caption).foregroundStyle(.secondary)
                    ForEach(profiles, id: \.id) { profile in
                        Button { switchProfile(profile.id) } label: {
                            HStack {
                                Text(profile.name)
                                Spacer()
                                if profile.id == activeProfile { Image(systemName: "checkmark") }
                            }
                            .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                    }
                }
            }

            HStack {
                Button(L.t("Desktop widgets")) { DesktopWidgets.shared.toggleRaised() }
                Spacer()
                Button(L.t("DockHub settings…"), action: openSettings)
            }
            .buttonStyle(.borderless)
            .font(.callout)
        }
        .padding(14)
        .frame(width: 320)
        .onAppear(perform: refresh)
        .onReceive(timer) { _ in refresh() }
    }

    @ViewBuilder private func card<Content: View>(@ViewBuilder _ content: () -> Content) -> some View {
        VStack(alignment: .leading, spacing: 8) { content() }
            .padding(10)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(Color.primary.opacity(0.06)))
    }

    private func refresh() {
        dark = SystemControls.isDark
        outputs = AudioDevices.outputDevices()
        if let id = AudioDevices.defaultOutputID() {
            volume = Double(AudioDevices.volume(of: id) ?? 0)
            muted = AudioDevices.isMuted(id) ?? false
        }
        battery = BatteryService.read()
        if case .calan(let now) = NowPlayingService.read() { playing = now } else { playing = nil }
    }

    private func later() {
        Task { @MainActor in
            try? await Task.sleep(for: .milliseconds(400))
            refresh()
        }
    }

    private func setVolume(_ value: Double) {
        volume = value
        guard let id = AudioDevices.defaultOutputID() else { return }
        AudioDevices.setVolume(Float(value), of: id)
        if muted, value > 0 { AudioDevices.setMuted(false, of: id); muted = false }
    }

    private func toggleMute() {
        guard let id = AudioDevices.defaultOutputID() else { return }
        muted.toggle()
        AudioDevices.setMuted(muted, of: id)
    }
}

/// Yuvarlak bir doseme: simge ve altinda adi.
private struct RoundTile: View {
    let symbol: String
    let title: String
    var on = false
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            VStack(spacing: 5) {
                Image(systemName: symbol)
                    .font(.system(size: 15, weight: .semibold))
                    .frame(width: 38, height: 38)
                    .background(Circle().fill(on ? Color.accentColor : Color.primary.opacity(0.1)))
                    .foregroundStyle(on ? Color.white : Color.primary)
                Text(title).font(.caption2).lineLimit(1)
            }
            .frame(maxWidth: .infinity)
        }
        .buttonStyle(.plain)
    }
}
