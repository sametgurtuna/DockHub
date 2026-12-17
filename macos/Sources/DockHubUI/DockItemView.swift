import SwiftUI
import AppKit
import DockHubCore
import DockHubPlatform

/// Dock'taki tek bir oge: uygulama ikonu, widget kutucugu veya ayirici.
struct DockItemView: View {
    let item: DockItem
    let style: DockStyle
    @ObservedObject var model: DockModel
    let isRunning: Bool
    let hoverEffect: Bool
    /// Kutusuz widget stili: kutucuk arka plani yok.
    var seamless = false
    let onTap: () -> Void

    @State private var hovering = false

    var body: some View {
        if model.isEditing {
            base
                // Duzenlemede widget'larin kendi tiklamalari calismasin.
                .overlay(Color.black.opacity(0.001).contentShape(Rectangle()).onTapGesture {})
                .overlay(RoundedRectangle(cornerRadius: style.itemRadius, style: .continuous)
                    .strokeBorder(Color.secondary, style: StrokeStyle(lineWidth: 1, dash: [3, 3])))
                .overlay(alignment: .topLeading) {
                    Button { model.removeItem(item.id) } label: {
                        Image(systemName: "xmark.circle.fill")
                            .symbolRenderingMode(.palette)
                            .foregroundStyle(.white, Color.red)
                            .font(.system(size: max(11, style.height * 0.24)))
                    }
                    .buttonStyle(.plain)
                    .offset(x: -3, y: -3)
                    .help(L.t("Remove"))
                }
                .overlay(alignment: .bottomTrailing) {
                    if item.kind == .widget, (WidgetRegistry.find(item.widget)?.variants.count ?? 0) > 1 {
                        Button { model.cycleVariant(item.id) } label: {
                            Image(systemName: "arrow.left.arrow.right.circle.fill")
                                .font(.system(size: max(11, style.height * 0.22)))
                        }
                        .buttonStyle(.plain)
                        .offset(x: 3, y: 3)
                        .help(L.t("Next layout"))
                    }
                }
                .draggable(DockDrag.item(item.id))
        } else if item.kind == .widget, model.items.contains(where: { $0.id == item.id }) {
            base
                .contextMenu {
                    Menu(L.t("Show on")) {
                        Button { } label: { Label(L.t("Main dock"), systemImage: "checkmark") }
                        Button(L.t("Desktop")) { model.moveToDesktop(item.id) }
                        Button(L.t("Menu bar")) { model.moveToMenuBar(item.id) }
                    }
                    Button(L.t("Edit the dock")) { model.beginEditing() }
                    Button(L.t("Remove from dock")) { model.removeItem(item.id) }
                }
        } else {
            base
        }
    }

    @ViewBuilder private var base: some View {
        switch item.kind {
        case .app:      appIcon
        case .widget:   widgetPill
        case .separator: separator
        case .group:    groupTile
        }
    }

    // ---- Klasor (grup): Windows'taki kapali hal (Dock/GroupItemView.cs) -
    // vurgu kenarli kutucuk, icinde ilk dort uygulamanin 2x2 ikonu, bossa
    // klasor simgesi. Acma, yeniden adlandirma ve renk secimi wf-dock-groups
    // gorevinde; burada yalniz icerigin dock'ta kaybolmamasi saglaniyor.
    private var groupTile: some View {
        let accent = DockStyle.groupAccent(item.groupAccent)
        let icons = (item.children ?? []).compactMap { child -> NSImage? in
            guard child.kind == .app, let path = child.path else { return nil }
            return IconPackStore.icon(forAppAt: path, pack: model.config.iconPack)
        }.prefix(4)
        let cell = style.iconSize * 0.36
        return ZStack {
            RoundedRectangle(cornerRadius: style.iconSize * 0.24, style: .continuous)
                .fill(Color(nsColor: DockStyle.itemBackground))
                .overlay(
                    RoundedRectangle(cornerRadius: style.iconSize * 0.24, style: .continuous)
                        .strokeBorder(Color(nsColor: accent).opacity(0.7), lineWidth: 1.2)
                )
            if icons.isEmpty {
                Image(systemName: "folder.fill")
                    .font(.system(size: style.iconSize * 0.42))
                    .foregroundStyle(Color(nsColor: accent))
            } else {
                LazyVGrid(columns: [GridItem(.fixed(cell), spacing: 2), GridItem(.fixed(cell), spacing: 2)],
                          spacing: 2) {
                    ForEach(Array(icons.enumerated()), id: \.offset) { _, icon in
                        Image(nsImage: icon).resizable().interpolation(.high)
                            .frame(width: cell, height: cell)
                    }
                }
            }
        }
        .frame(width: style.iconSize, height: style.iconSize)
        .frame(height: style.itemHeight)
        .help(item.groupName ?? "")
    }

    // ---- Uygulama: sade ikon, altinda calisiyor noktasi (macOS Dock gibi)
    private var appIcon: some View {
        VStack(spacing: 2) {
            Group {
                if let path = item.path, let icon = IconPackStore.icon(forAppAt: path, pack: model.config.iconPack) {
                    Image(nsImage: icon).resizable().interpolation(.high)
                } else {
                    Image(systemName: "questionmark.app.dashed").resizable()
                }
            }
            .frame(width: style.iconSize, height: style.iconSize)
            .modifier(MagnifiedIcon(amount: model.isEditing ? 0 : model.config.magnificationAmount,
                                    itemSize: style.itemHeight, edge: model.config.edge))

            Circle()
                .fill(Color.primary.opacity(isRunning ? 0.55 : 0))
                .frame(width: style.runningDot, height: style.runningDot)
        }
        .frame(height: style.itemHeight)
        .contentShape(Rectangle())
        .onHover { hovering = $0 }
        .onTapGesture {
            if let path = item.path, !model.runningPaths.contains(path) { DockSoundPlayer.play(.launch, config: model.config) }
            onTap()
        }
        .help(item.name ?? item.path.map(AppCatalog.displayName(forAppAt:)) ?? "")
    }

    // ---- Widget: neredeyse gorunmez arka planli yuvarlak kutucuk
    @ViewBuilder private var widgetPill: some View {
        if model.config.edge.isVertical {
            // Dikey dock: dock genisliginde kare kutucuk; sigmayan widget orantili kuculur.
            WidgetHost(item: item, style: style, model: model)
                .modifier(SquareFit(side: style.itemHeight - style.gap))
                .padding(style.gap * 0.5)
                .background(
                    RoundedRectangle(cornerRadius: style.itemRadius, style: .continuous)
                        .fill(Color(nsColor: seamless ? (hovering ? DockStyle.itemBackground : .clear) : DockStyle.itemBackground))
                )
                .onHover { hovering = $0 }
        } else {
            horizontalPill
        }
    }

    private var horizontalPill: some View {
        WidgetHost(item: item, style: style, model: model)
        .padding(.horizontal, style.gap * 1.6)
        .frame(height: style.itemHeight)
        .background(
            RoundedRectangle(cornerRadius: style.itemRadius, style: .continuous)
                .fill(Color(nsColor: seamless ? (hovering ? DockStyle.itemBackground : .clear) : DockStyle.itemBackground))
        )
        .onHover { hovering = $0 }
    }

    private var separator: some View {
        let vertical = model.config.edge.isVertical
        return Rectangle()
            .fill(Color(nsColor: DockStyle.separatorColor))
            .frame(width: vertical ? style.itemHeight * 0.55 : 1, height: vertical ? 1 : style.itemHeight * 0.55)
            .padding(vertical ? .vertical : .horizontal, style.gap * 0.5)
    }
}
