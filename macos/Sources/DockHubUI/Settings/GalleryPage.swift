import AppKit
import SwiftUI
import DockHubCore

/// Windows karsiligi: Settings/SettingsWindow.Gallery.cs ("Widget gallery").
/// Windows kartlarda canli onizleme gosteriyor; burada simge ve aciklama var
/// (fark docs/AYARLAR.md'de).
struct GalleryPage: View {
    @ObservedObject var store: SettingsStore
    @State private var chosen: [String: String] = [:]
    @State private var justAdded: String?
    @State private var query = ""
    @State private var refreshTrigger = 0
    /// Secili kategori cipi; nil: hepsi. "new": yeni gelenler.
    @State private var category: String?
    static let newIn = "1.6.0"

    private var allWidgets: [WidgetDefinition] {
        var list = WidgetRegistry.all
        _ = refreshTrigger
        let webWidgets = WebWidgetCatalog.shared.installed.map { WebWidgetCatalog.definition(for: $0) }
        list.append(contentsOf: webWidgets)
        return list
    }

    /// Arama: yerel ve Ingilizce ad, aciklama ve kategori (Windows: GalleryFilter).
    private var visible: [WidgetDefinition] {
        allWidgets.filter { def in
            GalleryFilter.matches(query, [def.displayName, def.name, def.displayCategory, def.category,
                                          WidgetCatalog.info(def.id).summary, WidgetCatalog.englishSummary(def.id)])
        }
    }

    private var categories: [String] {
        let present = Set(allWidgets.map(\.category))
        return WidgetCatalog.categoryOrder.filter(present.contains) + present.filter { !WidgetCatalog.categoryOrder.contains($0) }.sorted()
    }

    private var newWidgets: [WidgetDefinition] { visible.filter { $0.since == Self.newIn } }

    private var groups: [(String, [WidgetDefinition])] {
        if category == "new" { return newWidgets.isEmpty ? [] : [("New widgets", newWidgets)] }
        let byCategory = Dictionary(grouping: visible.filter { category == nil || $0.category == category }, by: \.category)
        let order = WidgetCatalog.categoryOrder + byCategory.keys.filter { !WidgetCatalog.categoryOrder.contains($0) }.sorted()
        var list = order.compactMap { cat in byCategory[cat].map { (cat, $0) } }
        // Yeni gelenler rafi: arama ve kategori secili degilken en ustte (Windows: GalleryFilter.New).
        if category == nil, query.isEmpty, !newWidgets.isEmpty { list.insert(("New widgets", newWidgets), at: 0) }
        return list
    }

    private func chip(_ title: String, _ value: String?) -> some View {
        let on = category == value
        return Button { category = value } label: {
            Text(title).font(.caption.weight(on ? .semibold : .regular))
                .padding(.horizontal, 10).padding(.vertical, 4)
                .background(Capsule().fill(on ? Color.accentColor.opacity(0.22) : Color.primary.opacity(0.06)))
                .overlay(Capsule().strokeBorder(on ? Color.accentColor.opacity(0.6) : .clear))
        }
        .buttonStyle(.plain)
    }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 22) {
                VStack(alignment: .leading, spacing: 6) {
                    HStack(spacing: 8) {
                        TextField(L.t("Search widgets"), text: $query)
                            .textFieldStyle(.roundedBorder)
                            .frame(maxWidth: 320)
                        Button {
                            pickAndInstallWidget()
                        } label: {
                            Label(L.t("Install widget…"), systemImage: "plus.rectangle.on.folder")
                        }
                        .help(L.t("Install a .dockwidget package (HTML/JavaScript widget)"))
                        Button {
                            openWidgetsFolder()
                        } label: {
                            Label(L.t("Open widgets folder"), systemImage: "folder")
                        }
                    }
                    RowNote(L.t("Press + or drag a card onto the dock. To change a widget's layout later, edit the dock."))
                    // Dar pencerede ciplerin son kismi kesilmesin: alt satira gecer.
                    ChipFlow(spacing: 6) {
                        chip(L.t("All"), nil)
                        chip(L.t("New"), "new")
                        ForEach(categories, id: \.self) { chip(L.t($0), $0) }
                    }
                }
                if groups.isEmpty {
                    Text(L.t("No widgets match “{0}”.", query)).foregroundStyle(.secondary)
                }
                ForEach(groups, id: \.0) { category, defs in
                    VStack(alignment: .leading, spacing: 10) {
                        Text(L.t(category)).font(.headline)
                        if category == "New widgets" {
                            Text(L.t("Came with version {0}.", Self.newIn)).font(.caption).foregroundStyle(.secondary)
                        }
                        LazyVGrid(columns: [GridItem(.adaptive(minimum: 280), spacing: 12, alignment: .top)],
                                  alignment: .leading, spacing: 12) {
                            ForEach(defs) { def in card(def) }
                        }
                    }
                }
            }
            .padding(20)
        }
    }

    private func card(_ def: WidgetDefinition) -> some View {
        let info = WidgetCatalog.info(def.id)
        let variant = chosen[def.id] ?? def.defaultVariant
        let count = store.config.items.filter { $0.widget == def.id }.count
        return HStack(alignment: .top, spacing: 12) {
            Image(systemName: info.symbol)
                .font(.system(size: 20))
                .foregroundStyle(Color.accentColor)
                .frame(width: 40, height: 40)
                .background(RoundedRectangle(cornerRadius: 10).fill(Color.accentColor.opacity(0.12)))
            VStack(alignment: .leading, spacing: 6) {
                HStack {
                    Text(def.displayName).font(.body.weight(.semibold))
                    if count > 0 {
                        Text(L.t("On the dock ×{0}", count)).font(.caption2).foregroundStyle(.secondary)
                    }
                }
                Text(info.summary).font(.caption).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                HStack(spacing: 8) {
                    if def.variants.count > 1 {
                        Picker(L.t("Layout"), selection: Binding(get: { variant }, set: { chosen[def.id] = $0 })) {
                            ForEach(def.variants) { Text($0.displayName).tag($0.id) }
                        }
                        .labelsHidden()
                        .fixedSize()
                    }
                    Spacer()
                    if def.id.hasPrefix("web.") {
                        Button(role: .destructive) {
                            let manifestId = String(def.id.dropFirst(4))
                            try? WebWidgetCatalog.shared.uninstall(id: manifestId)
                            refreshTrigger += 1
                        } label: {
                            Image(systemName: "trash")
                        }
                        .help(L.t("Remove"))
                    }
                    if justAdded == def.id {
                        Label(L.t("Added"), systemImage: "checkmark").font(.caption).foregroundStyle(.green)
                    }
                    Button {
                        store.addWidget(def.id, variant: variant)
                        justAdded = def.id
                        Task { @MainActor in
                            try? await Task.sleep(for: .seconds(1.5))
                            if justAdded == def.id { justAdded = nil }
                        }
                    } label: { Image(systemName: "plus") }
                    .help(L.t("Add {0} to the dock", def.displayName))
                    if !def.id.hasPrefix("web.") {
                        Button {
                            _ = store.addWidget(def.id, variant: variant, desktop: true)
                            justAdded = def.id
                            Task { @MainActor in
                                try? await Task.sleep(for: .seconds(1.5))
                                if justAdded == def.id { justAdded = nil }
                            }
                        } label: { Image(systemName: "menubar.dock.rectangle") }
                        .help(L.t("Add {0} to the desktop", def.displayName))
                    }
                }
            }
        }
        .padding(12)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(RoundedRectangle(cornerRadius: 10).fill(Color(nsColor: .controlBackgroundColor)))
        .overlay(RoundedRectangle(cornerRadius: 10).strokeBorder(Color(nsColor: .separatorColor)))
        // Galeriden dock'a surukleme (Windows: NewWidgetFormat).
        .draggable(DockDrag.widget(def.id, variant: variant)) {
            Label(def.displayName, systemImage: info.symbol)
                .padding(8)
                .background(RoundedRectangle(cornerRadius: 8).fill(.regularMaterial))
        }
    }

    private func pickAndInstallWidget() {
        let panel = NSOpenPanel()
        panel.title = L.t("Install a widget")
        panel.allowedFileTypes = ["dockwidget", "zip"]
        panel.allowsMultipleSelection = false
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        if panel.runModal() == .OK, let url = panel.url {
            inspectAndPrompt(url: url)
        }
    }

    private func inspectAndPrompt(url: URL) {
        do {
            let (manifest, tempDir) = try WebWidgetCatalog.inspect(packageURL: url)
            defer { try? FileManager.default.removeItem(at: tempDir) }

            let alert = NSAlert()
            alert.messageText = String(format: L.t("Install “{0}”?"), manifest.name)

            var info = "\(manifest.description)\n\n"
            info += String(format: L.t("Version {0}"), manifest.version)
            if let author = manifest.author {
                info += " · \(author)"
            }

            var permissions: [String] = []
            if !manifest.permissions.network.isEmpty {
                permissions.append(String(format: L.t("Internet access to: {0}"), manifest.permissions.network.joined(separator: ", ")))
            }
            for key in manifest.permissions.networkFromSettings {
                let label = manifest.settings.first(where: { $0.key == key })?.label ?? key
                permissions.append(String(format: L.t("Internet access to the address you enter in “{0}” (also plain http, for servers on your network)"), label))
            }
            if manifest.permissions.notifications {
                permissions.append(L.t("Show notifications"))
            }
            if permissions.isEmpty {
                permissions.append(L.t("No internet access, no notifications"))
            }

            info += "\n\n" + L.t("This widget can use:") + "\n• " + permissions.joined(separator: "\n• ")

            alert.informativeText = info
            alert.addButton(withTitle: L.t("Install"))
            alert.addButton(withTitle: L.t("Cancel"))

            if alert.runModal() == .alertFirstButtonReturn {
                try WebWidgetCatalog.shared.install(manifest: manifest)
                refreshTrigger += 1
            }
        } catch {
            let errAlert = NSAlert()
            errAlert.messageText = L.t("Can't install this widget")
            errAlert.informativeText = error.localizedDescription
            errAlert.runModal()
        }
    }

    private func openWidgetsFolder() {
        let dir = AppPaths.widgetsDir
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        NSWorkspace.shared.open(dir)
    }
}

/// Cipleri satir satir dizer; sigmayan alt satira gecer.
struct ChipFlow: Layout {
    var spacing: CGFloat = 6

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let rows = arrange(width: proposal.width ?? .infinity, subviews)
        let width = rows.map { $0.width }.max() ?? 0
        let height = rows.reduce(0) { $0 + $1.height } + spacing * CGFloat(max(rows.count - 1, 0))
        return CGSize(width: proposal.width ?? width, height: height)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        var y = bounds.minY
        for row in arrange(width: bounds.width, subviews) {
            var x = bounds.minX
            for index in row.items {
                let size = subviews[index].sizeThatFits(.unspecified)
                subviews[index].place(at: CGPoint(x: x, y: y + (row.height - size.height) / 2), proposal: ProposedViewSize(size))
                x += size.width + spacing
            }
            y += row.height + spacing
        }
    }

    private struct Row { var items: [Int] = []; var width: CGFloat = 0; var height: CGFloat = 0 }

    private func arrange(width: CGFloat, _ subviews: Subviews) -> [Row] {
        var rows: [Row] = [Row()]
        for index in subviews.indices {
            let size = subviews[index].sizeThatFits(.unspecified)
            let extra = rows[rows.count - 1].items.isEmpty ? size.width : rows[rows.count - 1].width + spacing + size.width
            if extra > width, !rows[rows.count - 1].items.isEmpty {
                rows.append(Row(items: [index], width: size.width, height: size.height))
            } else {
                rows[rows.count - 1].items.append(index)
                rows[rows.count - 1].width = extra
                rows[rows.count - 1].height = max(rows[rows.count - 1].height, size.height)
            }
        }
        return rows
    }
}
