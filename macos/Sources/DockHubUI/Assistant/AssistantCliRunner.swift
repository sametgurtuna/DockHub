import Foundation
import DockHubCore

/// Asistani kullanicinin oturum actigi bir komut satiri uzerinden calistirir (Claude Code, Codex, Antigravity, Gemini CLI):
/// her yanit icin bir surec, DockHub verisinin altindaki bos bir klasorde, programin kendi araclari kapali
/// (`AssistantCli.command`). Yanittaki eylemler arac cagrisi olur; sohbet, onay ve geri alma API anahtariyla oldugu gibi
/// calisir. Windows karsiligi: Services/AssistantCliRunner.cs.
enum AssistantCliRunner {
    static let timeout: TimeInterval = 180

    /// Hicbir projenin ayarlari, kancalari ya da MCP sunuculari yuklenmesin diye bos bir klasor.
    private static var workDir: URL {
        let dir = AppPaths.dataDir.appendingPathComponent("assistant-cli", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }

    /// Programlarin aranacagi klasorler: giris kabugunun PATH'i, uygulamanin PATH'i ve kurucularin klasorleri.
    /// Finder'dan acilan uygulama kabugun PATH'ini gormez; npm ya da Homebrew ile kurulan programlar ancak boyle bulunur.
    static func searchPath() async -> [String] {
        let login = await LoginShellPath.shared.value()
        let own = ProcessInfo.processInfo.environment["PATH"] ?? ""
        var seen = Set<String>()
        let folders = (login.split(separator: ":") + own.split(separator: ":")).map(String.init)
            + AssistantCli.extraFolders(home: NSHomeDirectory(), windows: false)
        return folders.filter { !$0.isEmpty && seen.insert($0).inserted }
    }

    /// Programin dosyasi: Ayarlar'da secilen, yoksa aranan klasorlerde ilk bulunan.
    static func find(_ provider: AssistantProvider, chosen: String) async -> String? {
        let fm = FileManager.default
        let chosen = chosen.trimmingCharacters(in: .whitespaces)
        if !chosen.isEmpty { return fm.isExecutableFile(atPath: chosen) ? chosen : nil }
        for folder in await searchPath() {
            for name in AssistantCli.fileNames(provider, windows: false) {
                let path = (folder as NSString).appendingPathComponent(name)
                if fm.isExecutableFile(atPath: path) { return path }
            }
        }
        return nil
    }

    /// Bir yanit, API saglayicilarinin verdigi gibi: metni, eylemleri arac cagrisi olarak, sonra bitti; ya da duz sozlerle hata.
    @MainActor
    static func stream(_ provider: AssistantProvider, chosen: String, model: String, system: String, messages: [AssistantMessage],
                       tools: [AssistantToolSpec], onEvent: (AssistantEvent) -> Void) async throws {
        let name = AssistantCli.displayName(provider)
        guard let path = await find(provider, chosen: chosen) else {
            onEvent(.failed(L.t("Couldn't find {0}. Install it, or choose its program in Settings › Assistant.", name)))
            return
        }
        let command = AssistantCli.command(provider, model: model)
        let prompt = AssistantCli.prompt(system: system, messages: messages, tools: tools)
        var environment = ProcessInfo.processInfo.environment
        environment["PATH"] = await searchPath().joined(separator: ":")
        environment["NO_COLOR"] = "1"
        environment["CLAUDE_CODE_SKIP_PROMPT_HISTORY"] = "1"

        let result: ProcessResult
        do {
            result = try await ProcessResult.run(path: path, arguments: command.arguments + (command.promptOnStdin ? [] : [prompt]),
                                                 input: command.promptOnStdin ? prompt : nil, environment: environment,
                                                 directory: workDir, timeout: timeout)
        } catch is CancellationError {
            throw CancellationError()
        } catch {
            onEvent(.failed(L.t("Couldn't start {0}: {1}", name, error.localizedDescription)))
            return
        }
        if result.timedOut {
            onEvent(.failed(L.t("{0} gave no answer in time.", name)))
            return
        }
        switch AssistantCli.classify(exitCode: result.status, stdout: result.output, stderr: result.errors) {
        case .signedOut:
            onEvent(.failed(L.t("{0} isn't signed in. Open a terminal, run {1} once and sign in.", name, AssistantCli.program(provider))))
            return
        case .limit:
            onEvent(.failed(L.t("You've reached your plan's limit in {0} for now. Try again later.", name)))
            return
        case .other:
            let line = AssistantCli.lastLine(stdout: result.output, stderr: result.errors)
            Log.info("Asistan: \(name) \(result.status) ile cikti: \(line)")
            onEvent(.failed(line.isEmpty ? L.t("{0} answered with nothing.", name) : L.t("{0} stopped with an error: {1}", name, line)))
            return
        case .none:
            break
        }
        let reply = AssistantCli.parseReply(result.output)
        if !reply.text.isEmpty { onEvent(.text(reply.text)) }
        for call in reply.calls { onEvent(.toolCall(call)) }
        onEvent(.done(stopReason: reply.calls.isEmpty ? "end" : "tool_use", raw: nil))
    }
}

/// Giris kabugunun PATH'i, bir kez okunur (en cok 5 saniye).
private actor LoginShellPath {
    static let shared = LoginShellPath()
    private var reading: Task<String, Never>?

    func value() async -> String {
        if let reading { return await reading.value }
        let task = Task { await Self.read() }
        reading = task
        return await task.value
    }

    private static func read() async -> String {
        let shell = ProcessInfo.processInfo.environment["SHELL"].flatMap { $0.isEmpty ? nil : $0 } ?? "/bin/zsh"
        let marker = "__DOCKHUB_PATH__"
        guard let result = try? await ProcessResult.run(path: shell, arguments: ["-l", "-i", "-c", "printf '\\n\(marker)%s\\n' \"$PATH\""],
                                                        input: nil, environment: ProcessInfo.processInfo.environment,
                                                        directory: URL(fileURLWithPath: NSHomeDirectory()), timeout: 5),
              let line = result.output.split(separator: "\n").last(where: { $0.hasPrefix(marker) }) else { return "" }
        return String(line.dropFirst(marker.count))
    }
}

/// Bir surecin sonucu. Ciktilar geldikce toplanir ki dolu bir boru sureci kilitlemesin; surec bittikten sonra
/// ciktiyi acik tutan bir alt surec kalsa bile en cok 2 saniye beklenir.
struct ProcessResult: Sendable {
    let status: Int32
    let output: String
    let errors: String
    let timedOut: Bool

    private final class Box: @unchecked Sendable {
        let lock = NSLock()
        let process = Process()
        let out = Pipe(), err = Pipe(), input = Pipe()
        var output = Data(), errors = Data()
        var openStreams = 2
        var exited = false, forced = false, timedOut = false
        var continuation: CheckedContinuation<Void, Never>?

        func append(_ data: Data, errors isError: Bool) {
            lock.lock()
            if data.isEmpty { openStreams -= 1 } else if isError { errors.append(data) } else { output.append(data) }
            lock.unlock()
            if data.isEmpty { finishIfReady() }
        }

        func finishIfReady() {
            lock.lock()
            guard exited, openStreams <= 0 || forced, let c = continuation else { lock.unlock(); return }
            continuation = nil
            lock.unlock()
            c.resume()
        }

        func snapshot() -> (Data, Data, Bool) {
            lock.lock()
            defer { lock.unlock() }
            return (output, errors, timedOut)
        }

        func update(_ change: (Box) -> Void) {
            lock.lock()
            change(self)
            lock.unlock()
            finishIfReady()
        }
    }

    static func run(path: String, arguments: [String], input: String?, environment: [String: String], directory: URL,
                    timeout: TimeInterval) async throws -> ProcessResult {
        // Erken biten surece yazmak SIGPIPE ile uygulamayi kapatmasin.
        signal(SIGPIPE, SIG_IGN)
        let box = Box()
        let process = box.process
        process.executableURL = URL(fileURLWithPath: path)
        process.arguments = arguments
        process.environment = environment
        process.currentDirectoryURL = directory
        process.standardOutput = box.out
        process.standardError = box.err
        process.standardInput = box.input
        box.out.fileHandleForReading.readabilityHandler = { handle in
            let data = handle.availableData
            if data.isEmpty { handle.readabilityHandler = nil }
            box.append(data, errors: false)
        }
        box.err.fileHandleForReading.readabilityHandler = { handle in
            let data = handle.availableData
            if data.isEmpty { handle.readabilityHandler = nil }
            box.append(data, errors: true)
        }
        process.terminationHandler = { _ in
            box.update { $0.exited = true }
            DispatchQueue.global().asyncAfter(deadline: .now() + 2) { box.update { $0.forced = true } }
        }
        try process.run()

        let data = Data((input ?? "").utf8)
        DispatchQueue.global().async {
            let writer = box.input.fileHandleForWriting
            if !data.isEmpty { try? writer.write(contentsOf: data) }
            try? writer.close()
        }
        DispatchQueue.global().asyncAfter(deadline: .now() + timeout) {
            guard box.process.isRunning else { return }
            box.update { $0.timedOut = true }
            box.process.terminate()
        }

        await withTaskCancellationHandler {
            await withCheckedContinuation { (c: CheckedContinuation<Void, Never>) in
                box.update { $0.continuation = c }
            }
        } onCancel: {
            if box.process.isRunning { box.process.terminate() }
        }
        box.out.fileHandleForReading.readabilityHandler = nil
        box.err.fileHandleForReading.readabilityHandler = nil
        try Task.checkCancellation()
        let (output, errors, timedOut) = box.snapshot()
        return ProcessResult(status: box.process.terminationStatus, output: String(decoding: output, as: UTF8.self),
                             errors: String(decoding: errors, as: UTF8.self), timedOut: timedOut)
    }
}
