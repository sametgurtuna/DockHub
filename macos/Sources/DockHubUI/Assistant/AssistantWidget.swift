import AppKit
import SwiftUI
import DockHubCore
import DockHubPlatform

/// Asistan widget'i (1.6). Windows karsiligi: Widgets/AI/AssistantWidget.cs.
/// Dock'ta durum, tiklayinca sohbet paneli: mesajlar, onay karti, Geri al / Durdur, soru kutusu.
struct AssistantWidget: View {
    let item: DockItem
    let style: DockStyle
    @ObservedObject var model: DockModel
    @ObservedObject private var center = AssistantCenter.shared
    @State private var open = false

    private var status: String {
        if !center.pending.isEmpty { return L.t("Waiting for you") }
        if center.busy { return L.t("Thinking…") }
        return L.t("Ask DockHub")
    }

    var body: some View {
        tile
            .contentShape(Rectangle())
            .onTapGesture { open = true }
            .showcaseOpens($open).dockPopover(isPresented: $open) { AssistantPanel(center: center) }
    }

    @ViewBuilder private var tile: some View {
        let color = brushColor("AccentPurpleBrush")
        if item.effectiveVariant == "icon" {
            Image(systemName: center.pending.isEmpty ? "sparkles" : "exclamationmark.bubble")
                .font(.system(size: style.iconSize * 0.55)).foregroundStyle(color)
                .help(status)
        } else {
            IconTile(symbol: center.pending.isEmpty ? "sparkles" : "exclamationmark.bubble", color: color, value: status,
                     detail: center.messages.last(where: { $0.role == .user }).map { AssistantLogic.title($0.text, maxLength: 24) },
                     style: style)
        }
    }
}

private struct AssistantPanel: View {
    @ObservedObject var center: AssistantCenter
    @State private var question = ""
    @State private var note: String?
    @FocusState private var focused: Bool

    /// Gorunen mesajlar: arac sonuclari ve bos arac turlari gizli.
    private var visible: [AssistantMessage] {
        center.messages.filter { $0.role != .tool && !$0.text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }
    }

    var body: some View {
        WidgetPanel(title: L.t("Your assistant"), symbol: "sparkles", width: .wide) {
            Button { center.clear() } label: { Image(systemName: "trash") }
                .help(L.t("Delete the chat history")).disabled(center.messages.isEmpty)
            Button { center.openSettings?(.assistant) } label: { Image(systemName: "gearshape") }
                .help(L.t("Assistant settings"))
        } content: {
            if let reason = center.notReady() {
                PanelEmptyState(symbol: "sparkles", title: L.t("Set up the assistant"), message: reason,
                                actionTitle: L.t("Open settings")) { center.openSettings?(.assistant) }
            } else {
                conversation
                if !center.pending.isEmpty { confirmCard }
                controls
                input
            }
        }
        .onAppear { focused = true }
    }

    private var conversation: some View {
        ScrollViewReader { proxy in
            ScrollView {
                VStack(alignment: .leading, spacing: 8) {
                    if visible.isEmpty && center.streaming.isEmpty {
                        Text(L.t("Try: \"Move the dock to the left\", \"Remind me to call Ada at 5 pm\", \"Pin Safari\", \"Set the volume to 30\"."))
                            .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                    }
                    ForEach(Array(visible.enumerated()), id: \.offset) { _, message in
                        bubble(message.text, mine: message.role == .user)
                    }
                    if !center.streaming.isEmpty { bubble(center.streaming, mine: false) }
                    else if center.busy && center.pending.isEmpty {
                        Text(L.t("Thinking…")).font(.caption).foregroundStyle(.secondary)
                    }
                    if let error = center.error {
                        Text(error).font(.caption).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
                    }
                    if let note { Text(note).font(.caption).foregroundStyle(.secondary) }
                    Color.clear.frame(height: 1).id("end")
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            .frame(minHeight: 120, maxHeight: 320)
            .onChange(of: center.messages.count) { proxy.scrollTo("end", anchor: .bottom) }
            .onChange(of: center.streaming) { proxy.scrollTo("end", anchor: .bottom) }
            .onAppear { proxy.scrollTo("end", anchor: .bottom) }
        }
    }

    private func bubble(_ text: String, mine: Bool) -> some View {
        HStack {
            if mine { Spacer(minLength: 40) }
            Text(text)
                .font(.callout)
                .textSelection(.enabled)
                .fixedSize(horizontal: false, vertical: true)
                .padding(.horizontal, 10).padding(.vertical, 7)
                .background(RoundedRectangle(cornerRadius: 10)
                    .fill(mine ? Color.accentColor.opacity(0.18) : Color.primary.opacity(0.06)))
            if !mine { Spacer(minLength: 40) }
        }
    }

    private var confirmCard: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(L.t("DockHub will:")).font(.callout.weight(.semibold))
            ForEach(Array(center.pending.enumerated()), id: \.offset) { _, call in
                Label(AssistantTools.describe(call), systemImage: "checkmark.circle").font(.callout)
            }
            Text(L.t("You can undo it afterwards.")).font(.caption).foregroundStyle(.secondary)
            HStack {
                Spacer()
                Button(L.t("Cancel")) { center.decide(false) }
                Button(L.t("Do it")) { center.decide(true) }.keyboardShortcut(.defaultAction)
            }
        }
        .padding(10)
        .background(RoundedRectangle(cornerRadius: 10).strokeBorder(Color.accentColor.opacity(0.5)))
    }

    @ViewBuilder private var controls: some View {
        HStack(spacing: 8) {
            Button(L.t("Summarize the clipboard")) { summarizeClipboard() }.disabled(center.busy)
            Button(L.t("My day")) {
                note = L.t("Writing…")
                Task { note = await AssistantSummary.show(manual: true) ?? L.t("Shown in the notch.") }
            }
            .disabled(center.busy)
            Spacer()
            if center.canUndo { Button(L.t("Undo")) { center.undoLast() } }
            if center.busy { Button(L.t("Stop")) { center.stop() } }
        }
        .controlSize(.small)
    }

    private var input: some View {
        HStack(alignment: .bottom, spacing: 6) {
            TextField(L.t("Ask DockHub"), text: $question, axis: .vertical)
                .textFieldStyle(.roundedBorder)
                .lineLimit(1...4)
                .focused($focused)
                .onSubmit(send)
            Button(L.t("Send"), action: send)
                .disabled(center.busy || question.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
        }
    }

    private func send() {
        let text = question
        question = ""
        note = nil
        center.ask(text)
    }

    private func summarizeClipboard() {
        guard let text = NSPasteboard.general.string(forType: .string)?.trimmingCharacters(in: .whitespacesAndNewlines), !text.isEmpty else {
            note = L.t("The clipboard has no text.")
            return
        }
        note = nil
        center.ask(L.t("Summarize this in a few sentences:") + "\n\n" + String(text.prefix(8000)))
    }
}
