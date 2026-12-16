import Foundation

/// Baslatilacak komut: programin argumanlari ve istemin standart girdiden gidip gitmedigi.
public struct AssistantCliCommand: Equatable, Sendable {
    public let arguments: [String]
    public let promptOnStdin: Bool
}

/// Asistan, kullanicinin kendi aboneligiyle oturum actigi bir komut satiri uzerinden (1.6.1): Claude Code (claude -p),
/// Codex (codex exec), Antigravity (agy -p) ya da Gemini CLI (gemini -p). Her yanit icin program bos bir klasorde bir kez
/// baslatilir, kendi araclari bayraklarinin izin verdigi kadar kapalidir. Model DockHub eylemlerini yanitindaki
/// ```dockhub-actions blogunda ister; DockHub onlari API saglayicilarindaki gibi arac cagrisi olarak, kullanici onaylayinca
/// calistirir. Windows karsiligi: Core/AssistantCli.cs (ayni testler).
public enum AssistantCli {
    public static let actionsFence = "```dockhub-actions"
    public static let stdinInstruction = "Follow the instructions given on standard input."
    public static let maxPromptLength = 24_000

    public static func isCli(_ provider: AssistantProvider) -> Bool {
        switch provider {
        case .claudeCode, .codex, .antigravity, .geminiCli: return true
        default: return false
        }
    }

    public static func program(_ provider: AssistantProvider) -> String {
        switch provider {
        case .claudeCode: return "claude"
        case .codex: return "codex"
        case .antigravity: return "agy"
        default: return "gemini"
        }
    }

    public static func displayName(_ provider: AssistantProvider) -> String {
        switch provider {
        case .claudeCode: return "Claude Code"
        case .codex: return "Codex"
        case .antigravity: return "Antigravity"
        default: return "Gemini CLI"
        }
    }

    public static func installPage(_ provider: AssistantProvider) -> String {
        switch provider {
        case .claudeCode: return "https://code.claude.com/docs/en/quickstart"
        case .codex: return "https://developers.openai.com/codex/cli"
        case .antigravity: return "https://antigravity.google/docs/cli"
        default: return "https://github.com/google-gemini/gemini-cli"
        }
    }

    /// Yazilan model duz bir model adiysa kendisi; degilse nil (programin kendi varsayilani).
    public static func safeModel(_ model: String?) -> String? {
        let text = (model ?? "").trimmingCharacters(in: .whitespaces)
        guard let first = text.unicodeScalars.first, text.count <= 80, first.isASCII,
              CharacterSet.alphanumerics.contains(first) else { return nil }
        let allowed = CharacterSet(charactersIn: "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._:/@-")
        return text.unicodeScalars.allSatisfy { allowed.contains($0) } ? text : nil
    }

    /// Bir yanitin argumanlari. Claude Code, Codex ve Gemini CLI istemi standart girdiden okur; Antigravity -p'den sonra alir.
    public static func command(_ provider: AssistantProvider, model: String?) -> AssistantCliCommand {
        let m = safeModel(model)
        var args: [String] = []
        switch provider {
        case .claudeCode:
            args = ["-p", stdinInstruction, "--output-format", "text", "--tools", "", "--disallowedTools", "mcp__*",
                    "--strict-mcp-config", "--permission-mode", "dontAsk", "--max-turns", "1", "--no-session-persistence"]
            if let m { args += ["--model", m] }
            return AssistantCliCommand(arguments: args, promptOnStdin: true)
        case .codex:
            args = ["exec", "--sandbox", "read-only", "--skip-git-repo-check", "--ephemeral"]
            if let m { args += ["--model", m] }
            args.append("-")
            return AssistantCliCommand(arguments: args, promptOnStdin: true)
        case .antigravity:
            if let m { args += ["--model", m] }
            args += ["--output-format", "text", "-p"]
            return AssistantCliCommand(arguments: args, promptOnStdin: false)
        default:
            args = ["-p", stdinInstruction, "--output-format", "text", "--approval-mode", "default"]
            if let m { args += ["--model", m] }
            return AssistantCliCommand(arguments: args, promptOnStdin: true)
        }
    }

    // MARK: - Istem

    /// Butun sohbet tek istemde: DockHub'in talimatlari, istenebilecek eylemler ve simdiye kadarki adimlar, en yenisi sonda.
    public static func prompt(system: String, messages: [AssistantMessage], tools: [AssistantToolSpec],
                              maxLength: Int = maxPromptLength) -> String {
        var head = system.trimmingCharacters(in: .whitespacesAndNewlines) + "\n\n"
        head += "You are answering inside DockHub through a command line. Don't use any tools of your own: don't run commands, read or edit files, or browse.\n"
        if !tools.isEmpty {
            head += "\n## Actions\n"
            head += "To change something in DockHub, end your reply with one block like this and nothing after it:\n"
            head += actionsFence + "\n"
            head += "[{\"name\": \"set_dock_position\", \"arguments\": {\"edge\": \"Left\"}}]\n"
            head += "```\n"
            head += "DockHub asks the user first and runs only what they allow; the results come back to you. Ask for an action only when the user wants it. Only these actions exist (arguments as JSON Schema):\n"
            for tool in tools { head += "- \(tool.name): \(tool.description) Arguments: \(tool.parameters)\n" }
        }
        head += "\n## Conversation\n"

        let tail = "\nWrite the assistant's next reply, in plain text."
        let turns = messages.map(turn).filter { !$0.isEmpty }
        let budget = maxLength - head.count - tail.count
        var start = turns.count
        var used = 0
        while start > 0 && (start == turns.count || used + turns[start - 1].count + 1 <= budget) {
            used += turns[start - 1].count + 1
            start -= 1
        }
        var body = turns[start...].map { $0 + "\n" }.joined()
        let room = max(budget, 0)
        if body.count > room { body = String(body.suffix(room)) }
        return head + body + tail
    }

    private static func turn(_ message: AssistantMessage) -> String {
        let text = message.text.trimmingCharacters(in: .whitespacesAndNewlines)
        switch message.role {
        case .user:
            return "User: " + text
        case .tool:
            return "Result of \(message.toolName ?? "action")\(message.isError ? " (failed)" : ""): \(text)"
        case .assistant:
            var line = "Assistant: " + text
            if !message.toolCalls.isEmpty {
                let calls = message.toolCalls.map { "{\"name\":\(jsonString($0.name)),\"arguments\":\(compact($0.arguments))}" }
                line += "\n" + actionsFence + "\n[" + calls.joined(separator: ",") + "]\n```"
            }
            return line.trimmingCharacters(in: .whitespacesAndNewlines)
        }
    }

    private static func jsonString(_ text: String) -> String {
        guard let data = try? JSONSerialization.data(withJSONObject: [text], options: [.withoutEscapingSlashes]) else { return "\"\"" }
        return String(String(decoding: data, as: UTF8.self).dropFirst().dropLast())
    }

    /// Bir JSON nesnesi tek satirda, anahtarlar sirali; gecersizse "{}".
    private static func compact(_ json: String) -> String {
        let object = AssistantWire.object(json)
        guard let data = try? JSONSerialization.data(withJSONObject: object, options: [.sortedKeys, .withoutEscapingSlashes]) else { return "{}" }
        return String(decoding: data, as: UTF8.self)
    }

    // MARK: - Yanit

    /// Yanitin eylem blogu cikarilmis metni ve istedigi eylemler (yeni kimliklerle). Gecersiz JSON metinde kalir.
    public static func parseReply(_ output: String) -> (text: String, calls: [AssistantToolCall]) {
        let text = output.replacingOccurrences(of: "\r\n", with: "\n").trimmingCharacters(in: .whitespacesAndNewlines)
        guard let open = text.range(of: actionsFence, options: .backwards) else { return (text, []) }
        let close = text.range(of: "```", range: open.upperBound..<text.endIndex)
        let json = String(text[open.upperBound..<(close?.lowerBound ?? text.endIndex)]).trimmingCharacters(in: .whitespacesAndNewlines)
        guard let data = json.data(using: .utf8), let node = try? JSONSerialization.jsonObject(with: data) else { return (text, []) }
        let items: [Any]
        if let array = node as? [Any] { items = array } else if let single = node as? [String: Any] { items = [single] } else { items = [] }
        var calls: [AssistantToolCall] = []
        for item in items {
            guard let object = item as? [String: Any], let name = object["name"] as? String else { continue }
            var arguments = "{}"
            if let args = object["arguments"] as? [String: Any],
               let data = try? JSONSerialization.data(withJSONObject: args, options: [.sortedKeys, .withoutEscapingSlashes]) {
                arguments = String(decoding: data, as: UTF8.self)
            }
            let id = "cli_" + UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased().prefix(16)
            calls.append(AssistantToolCall(id: id, name: name, arguments: arguments))
        }
        let rest = (String(text[..<open.lowerBound]) + (close.map { String(text[$0.upperBound...]) } ?? ""))
            .trimmingCharacters(in: .whitespacesAndNewlines)
        return (rest, calls)
    }

    // MARK: - Hatalar

    public enum FailureKind: Sendable { case none, signedOut, limit, other }

    private static let signedOutSure = ["not logged in", "please run /login", "invalid api key", "authentication required",
                                        "not authenticated", "login required"]
    private static let signedOutLikely = ["/login", "log in", "sign in", "unauthorized", "auth login", "codex login", "401"]
    private static let limitWords = ["usage limit", "rate limit", "limit reached", "limit exceeded", "quota", "too many requests",
                                     "out of credits", "429"]

    /// Calismanin ne tur bir hata oldugu: sifirdan farkli cikis ya da bos cikti, veya aslinda hata olan kisa bir yanit.
    public static func classify(exitCode: Int32, stdout: String, stderr: String) -> FailureKind {
        let output = stdout.trimmingCharacters(in: .whitespacesAndNewlines)
        let failed = exitCode != 0 || output.isEmpty
        if !failed {
            let short = output.count <= 200 ? output.lowercased() : ""
            return !short.isEmpty && signedOutSure.contains(where: { short.contains($0) }) ? .signedOut : .none
        }
        let probe = (output + "\n" + stderr).lowercased()
        if signedOutSure.contains(where: { probe.contains($0) }) || signedOutLikely.contains(where: { probe.contains($0) }) { return .signedOut }
        if limitWords.contains(where: { probe.contains($0) }) { return .limit }
        return .other
    }

    /// Basarisiz bir calismanin yazdigi son anlamli satir (en cok 200 karakter).
    public static func lastLine(stdout: String, stderr: String) -> String {
        let lines = (stderr + "\n" + stdout).replacingOccurrences(of: "\r", with: "").split(separator: "\n", omittingEmptySubsequences: false)
        guard let line = lines.map({ $0.trimmingCharacters(in: .whitespaces) }).last(where: { !$0.isEmpty }) else { return "" }
        return line.count > 200 ? String(line.prefix(200)) + "…" : line
    }

    // MARK: - Programi bulmak

    /// PATH disinda kurucularin programlari koydugu klasorler.
    public static func extraFolders(home: String, windows: Bool, appData: String? = nil, localAppData: String? = nil) -> [String] {
        let sep = windows ? "\\" : "/"
        func j(_ parts: String...) -> String { parts.joined(separator: sep) }
        var folders = [j(home, ".local", "bin"), j(home, ".bun", "bin")]
        if windows {
            if let appData, !appData.isEmpty { folders.append(j(appData, "npm")) }
            if let localAppData, !localAppData.isEmpty {
                folders += [j(localAppData, "pnpm"), j(localAppData, "Volta", "bin"), j(localAppData, "Microsoft", "WinGet", "Links"),
                            j(localAppData, "Programs", "agy")]
            }
            folders.append(j(home, "scoop", "shims"))
        } else {
            folders += ["/opt/homebrew/bin", "/usr/local/bin", j(home, ".npm-global", "bin"), j(home, ".volta", "bin"),
                        j(home, "Library", "pnpm"), j(home, ".antigravity", "bin")]
        }
        return folders
    }

    public static func fileNames(_ provider: AssistantProvider, windows: Bool) -> [String] {
        let name = program(provider)
        return windows ? [name + ".exe", name + ".cmd", name + ".bat"] : [name]
    }
}
