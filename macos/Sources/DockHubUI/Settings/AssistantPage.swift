import AppKit
import SwiftUI
import DockHubCore
import DockHubPlatform

/// Ayarlar > Asistan (1.6). Windows karsiligi: Settings/SettingsWindow.Assistant.cs.
/// Anahtar Anahtar Zinciri'nde durur; config.json'a, yedeklere ve esitlemeye hic girmez.
struct AssistantPage: View {
    @ObservedObject var store: SettingsStore
    @State private var key = ""
    @State private var keySaved = false
    @State private var models: [String] = []
    @State private var status: String?
    @State private var testing = false
    @State private var found: String?

    private var provider: AssistantProvider { store.config.assistantProvider }

    private static let providers: [AssistantProvider] = [.anthropic, .openAI, .ollama, .openAICompatible,
                                                                     .claudeCode, .codex, .geminiCli, .antigravity]

    private static func label(_ provider: AssistantProvider) -> String {
        switch provider {
        case .anthropic: L.t("Claude (Anthropic)")
        case .openAI: "OpenAI"
        case .ollama: L.t("Ollama (on this Mac)")
        case .openAICompatible: L.t("LM Studio or another OpenAI-compatible server")
        case .claudeCode: L.t("Claude Code (your Claude subscription)")
        case .codex: L.t("Codex (your ChatGPT subscription)")
        case .geminiCli: L.t("Gemini CLI (your Google account)")
        case .antigravity: L.t("Antigravity CLI (your Google account)")
        }
    }

    var body: some View {
        Form {
            Section {
                Toggle(L.t("Turn on the assistant"), isOn: store.binding(\.assistantEnabled))
                RowNote(L.t("Off by default. When on, your questions go only to the provider you choose below; with Ollama or LM Studio they stay on this Mac. DockHub has no server of its own."))
            }

            Section(L.t("Provider")) {
                Picker(L.t("Provider"), selection: Binding(get: { provider }, set: { value in
                    store.update { $0.assistantProvider = value; $0.assistantModel = ""; $0.assistantAddress = "" }
                    loadKey(value)
                    models = []
                    status = nil
                })) {
                    ForEach(Self.providers, id: \.self) { option in
                        Text(Self.label(option)).tag(option)
                    }
                }
                RowNote(L.t("Where the answers come from."))

                if AssistantWire.needsKey(provider) || provider == .openAICompatible {
                    LabeledContent {
                        HStack {
                            SecureField("", text: $key, prompt: Text(keySaved ? "••••••••" : ""))
                                .onSubmit(saveKey)
                                .frame(minWidth: 180)
                            Button(L.t("Save"), action: saveKey)
                            if let link = keyLink { Link(L.t("Get a key"), destination: link) }
                        }
                    } label: {
                        Text(provider == .openAICompatible ? L.t("API key (if the server asks for one)") : L.t("API key"))
                        RowNote(L.t("Kept in the macOS Keychain, never in DockHub's settings file, backups or sync. You pay the provider for what you use."))
                    }
                }

                if provider == .ollama || provider == .openAICompatible {
                    LabeledContent {
                        HStack {
                            TextField("", text: store.binding(\.assistantAddress), prompt: Text(AssistantWire.defaultAddress(provider)))
                                .frame(minWidth: 180)
                            Link(provider == .ollama ? L.t("Get Ollama") : L.t("Get LM Studio"),
                                 destination: URL(string: provider == .ollama ? "https://ollama.com/download" : "https://lmstudio.ai")!)
                        }
                    } label: {
                        Text(L.t("Server address"))
                        RowNote(L.t("Empty: {0}", AssistantWire.defaultAddress(provider)))
                    }
                }

                if AssistantCli.isCli(provider) { cliRows }

                LabeledContent {
                    HStack {
                        TextField("", text: store.binding(\.assistantModel), prompt: Text(AssistantWire.defaultModel(provider)))
                            .frame(minWidth: 180)
                        if !models.isEmpty {
                            Menu {
                                ForEach(models, id: \.self) { name in
                                    Button(name) { store.update { $0.assistantModel = name } }
                                }
                            } label: { Image(systemName: "chevron.down") }
                            .menuStyle(.borderlessButton).fixedSize()
                        }
                        if !AssistantCli.isCli(provider) { Button(L.t("List models"), action: listModels) }
                    }
                } label: {
                    Text(L.t("Model"))
                    let model = AssistantWire.defaultModel(provider)
                    RowNote(AssistantCli.isCli(provider) ? L.t("Empty: the program's own default. Or a model it knows, such as {0}.", Self.cliModelExample(provider))
                            : model.isEmpty ? L.t("The model the server has loaded.") : L.t("Empty: {0}, small, fast and cheap.", model))
                }

                LabeledContent {
                    Button(L.t("Test the connection"), action: test).disabled(testing)
                } label: {
                    Text(L.t("Try it"))
                    RowNote(L.t("Sends one short question to check the key, the address and the model."))
                }
                if let status { Text(status).font(.callout).foregroundStyle(.secondary) }
            }

            Section(L.t("Daily summary")) {
                Toggle(L.t("Summary of my day"), isOn: store.binding(\.assistantDailySummary))
                RowNote(L.t("Every morning, a few sentences about today's calendar, to-dos and reminders, in the notch and as a notification. Only those go to the provider."))
                if store.config.assistantDailySummary {
                    LabeledContent {
                        DatePicker("", selection: summaryTime, displayedComponents: .hourAndMinute).labelsHidden()
                    } label: {
                        Text(L.t("Time"))
                        RowNote(L.t("When it comes (HH:mm). If the Mac is off then, it comes when DockHub starts later that day."))
                    }
                    Toggle(L.t("Add news headlines"), isOn: store.binding(\.assistantSummaryNews))
                    RowNote(L.t("Three headlines from a news site in your language."))
                    LabeledContent(L.t("Try the summary")) {
                        Button(L.t("Show it now")) {
                            status = L.t("Writing…")
                            Task { status = await AssistantSummary.show(manual: true) ?? L.t("Shown in the notch.") }
                        }
                    }
                }
            }

            Section(L.t("Chat")) {
                LabeledContent {
                    Button(L.t("Delete the chat history")) {
                        AssistantCenter.shared.clear()
                        status = L.t("Chat history deleted.")
                    }
                } label: {
                    Text(L.t("Chat history"))
                    RowNote(L.t("Add the Assistant widget to the dock to chat. The history stays on this Mac. Changes are asked first and can be undone."))
                }
            }
        }
        .formStyle(.grouped)
        .onAppear { loadKey(provider) }
    }

    /// Komut satiri saglayicilarinin satirlari: programin yeri (bulunan ya da secilen), nasil oturum acilir, ne yapabilir.
    @ViewBuilder private var cliRows: some View {
        let name = AssistantCli.displayName(provider)
        let chosen = store.config.assistantAddress
        LabeledContent {
            HStack {
                TextField("", text: store.binding(\.assistantAddress), prompt: Text(L.t("Empty: found on PATH")))
                    .frame(minWidth: 180)
                Button(L.t("Choose…"), action: chooseProgram)
                if let link = URL(string: AssistantCli.installPage(provider)) { Link(L.t("Get {0}", name), destination: link) }
            }
        } label: {
            Text(L.t("Program"))
            RowNote(found.map { L.t("Found: {0}", $0) }
                    ?? (chosen.trimmingCharacters(in: .whitespaces).isEmpty
                        ? L.t("{0} isn't installed, or it isn't on PATH. Install it, or choose its program.", name)
                        : L.t("There's no file there.")))
        }
        .task(id: "\(provider.rawValue)|\(chosen)") {
            found = await AssistantCliRunner.find(provider, chosen: chosen)
        }
        RowNote(L.t("Uses your own {0} subscription: sign in once by running {1} in a terminal. DockHub turns its tools off, so it can't run commands or change files; its use counts toward your plan.",
                    name, AssistantCli.program(provider))
                + (provider == .antigravity ? " " + L.t("If answers never come, update the Antigravity CLI: some versions hang when another program starts them.") : ""))
    }

    private static func cliModelExample(_ provider: AssistantProvider) -> String {
        switch provider {
        case .claudeCode: "haiku"
        case .codex: "gpt-5-mini"
        case .geminiCli: "flash"
        default: "gemini-flash"
        }
    }

    private func chooseProgram() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        panel.treatsFilePackagesAsDirectories = true
        panel.message = L.t("Program")
        if panel.runModal() == .OK, let url = panel.url {
            store.update { $0.assistantAddress = url.path }
        }
    }

    private var keyLink: URL? {
        switch provider {
        case .anthropic: URL(string: "https://console.anthropic.com/settings/keys")
        case .openAI: URL(string: "https://platform.openai.com/api-keys")
        default: nil
        }
    }

    /// Ozet saati "HH:mm" olarak saklanir; secici Date ister.
    private var summaryTime: Binding<Date> {
        Binding(get: {
            let minutes = AssistantLogic.minutes(store.config.assistantSummaryTime)
            return Calendar.current.date(bySettingHour: minutes / 60, minute: minutes % 60, second: 0, of: Date()) ?? Date()
        }, set: { date in
            let c = Calendar.current.dateComponents([.hour, .minute], from: date)
            store.update { $0.assistantSummaryTime = String(format: "%02d:%02d", c.hour ?? 8, c.minute ?? 0) }
        })
    }

    private func loadKey(_ provider: AssistantProvider) {
        key = ""
        keySaved = !(AssistantCenter.key(provider) ?? "").isEmpty
    }

    private func saveKey() {
        let value = key.trimmingCharacters(in: .whitespacesAndNewlines)
        KeychainStore.set(value.isEmpty ? nil : value, for: AssistantWire.secretName(provider))
        keySaved = !value.isEmpty
        key = ""
        status = value.isEmpty ? L.t("Key removed.") : L.t("Key saved in the Keychain.")
    }

    private func listModels() {
        let provider = provider
        let address = store.config.assistantAddress
        status = L.t("Asking…")
        Task {
            do {
                models = try await AssistantCenter.models(provider, address: address, key: AssistantCenter.key(provider))
                status = models.isEmpty ? L.t("No models found.") : L.t("{0} models", models.count)
            } catch {
                status = error.localizedDescription
            }
        }
    }

    private func test() {
        testing = true
        status = L.t("Asking…")
        Task {
            status = await AssistantCenter.shared.test() ?? L.t("It works.")
            testing = false
        }
    }
}
