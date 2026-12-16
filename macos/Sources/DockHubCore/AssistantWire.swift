import Foundation

// Asistan (1.6): saglayicilarin tel bicimleri, ag olmadan. Windows karsiligi: Core/AssistantWire.cs (ayni testler).

/// Yanitlarin geldigi yer: kullanicinin kendi anahtari ya da bu Mac'te calisan bir model.
public enum AssistantProvider: String, Codable, Sendable, CaseIterable {
    case anthropic = "Anthropic"
    case openAI = "OpenAI"
    case openAICompatible = "OpenAICompatible"
    case ollama = "Ollama"
    /// Abonelikle oturum acilmis komut satirlari (1.6.1); bkz. AssistantCli.
    case claudeCode = "ClaudeCode"
    case codex = "Codex"
    case antigravity = "Antigravity"
    case geminiCli = "GeminiCli"
}

public enum ChatRole: String, Codable, Sendable { case user = "User", assistant = "Assistant", tool = "Tool" }

/// Modelin istedigi arac cagrisi; `arguments` bir JSON nesnesi.
public struct AssistantToolCall: Codable, Sendable, Equatable {
    public var id: String
    public var name: String
    public var arguments: String
    public init(id: String, name: String, arguments: String) { self.id = id; self.name = name; self.arguments = arguments }
}

/// Sohbetin bir adimi. Claude'un kendi icerik bloklari (dusunme bloklari dahil) `raw`da aynen saklanir; sonraki
/// istekte degismeden geri gitmeleri gerekir.
public struct AssistantMessage: Codable, Sendable, Equatable {
    public var role: ChatRole
    public var text: String
    public var toolCalls: [AssistantToolCall] = []
    public var toolCallId: String?
    public var toolName: String?
    public var isError = false
    public var raw: String?
    public var at = Date()

    public init(role: ChatRole, text: String, toolCalls: [AssistantToolCall] = [], raw: String? = nil) {
        self.role = role
        self.text = text
        self.toolCalls = toolCalls
        self.raw = raw
    }

    public static func user(_ text: String) -> AssistantMessage { AssistantMessage(role: .user, text: text) }

    public static func toolResult(_ call: AssistantToolCall, _ result: String, error: Bool = false) -> AssistantMessage {
        var m = AssistantMessage(role: .tool, text: result)
        m.toolCallId = call.id
        m.toolName = call.name
        m.isError = error
        return m
    }

    enum CodingKeys: String, CodingKey { case role, text, toolCalls, toolCallId, toolName, isError, raw, at }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        role = try c.decode(ChatRole.self, forKey: .role)
        text = try c.decodeIfPresent(String.self, forKey: .text) ?? ""
        toolCalls = try c.decodeIfPresent([AssistantToolCall].self, forKey: .toolCalls) ?? []
        toolCallId = try c.decodeIfPresent(String.self, forKey: .toolCallId)
        toolName = try c.decodeIfPresent(String.self, forKey: .toolName)
        isError = try c.decodeIfPresent(Bool.self, forKey: .isError) ?? false
        raw = try c.decodeIfPresent(String.self, forKey: .raw)
        at = (try? c.decodeIfPresent(Date.self, forKey: .at)) ?? Date()
    }
}

/// Modelin cagirabilecegi arac; `parameters` bir JSON Schema nesnesi.
public struct AssistantToolSpec: Sendable {
    public let name: String
    public let description: String
    public let parameters: String
    public init(_ name: String, _ description: String, _ parameters: String) {
        self.name = name
        self.description = description
        self.parameters = parameters
    }
}

/// Akan yanittan gelen bir parca.
public enum AssistantEvent: Sendable, Equatable {
    case text(String)
    case toolCall(AssistantToolCall)
    /// Yanit tamam. `raw`: Claude'un icerik bloklari.
    case done(stopReason: String, raw: String?)
    case failed(String)
}

/// Gonderilecek HTTP istegi.
public struct AssistantRequest: Sendable {
    public let url: String
    public let body: String
    public let headers: [(String, String)]
}

public enum AssistantWire {
    public static let anthropicVersion = "2026-10-21"

    /// Secilmediginde kullanilan model: kucuk, hizli ve ucuz.
    public static func defaultModel(_ provider: AssistantProvider) -> String {
        switch provider {
        case .anthropic: "claude-haiku-5-5"
        case .openAI: "gpt-5-mini"
        case .ollama: "llama3.2"
        case .openAICompatible, .claudeCode, .codex, .antigravity, .geminiCli: ""
        }
    }

    public static func defaultAddress(_ provider: AssistantProvider) -> String {
        switch provider {
        case .anthropic: "https://api.anthropic.com/v1"
        case .openAI: "https://api.openai.com/v1"
        case .ollama: "http://localhost:11434"
        case .openAICompatible: "http://localhost:1234/v1"
        case .claudeCode, .codex, .antigravity, .geminiCli: ""
        }
    }

    public static func needsKey(_ provider: AssistantProvider) -> Bool { provider == .anthropic || provider == .openAI }

    /// Saglayici bu bilgisayarda: hicbir sey disari cikmaz.
    public static func isLocal(_ provider: AssistantProvider, _ address: String?) -> Bool {
        if provider == .anthropic || provider == .openAI || AssistantCli.isCli(provider) { return false }
        let text = (address ?? "").trimmingCharacters(in: .whitespaces).isEmpty ? defaultAddress(provider) : address!.trimmingCharacters(in: .whitespaces)
        guard let host = URL(string: text)?.host?.lowercased() else { return false }
        return host == "localhost" || host == "127.0.0.1" || host == "::1" || host == "[::1]"
    }

    public static func address(_ provider: AssistantProvider, _ address: String?) -> String {
        let trimmed = (address ?? "").trimmingCharacters(in: .whitespaces)
        var text = trimmed.isEmpty ? defaultAddress(provider) : trimmed
        while text.hasSuffix("/") { text.removeLast() }
        return text
    }

    /// Anahtarin Anahtar Zinciri'ndeki adi (Windows'ta Credential Manager'da ayni ad).
    public static func secretName(_ provider: AssistantProvider) -> String { "assistant-" + provider.rawValue.lowercased() }

    // MARK: - Istekler

    public static func chat(_ provider: AssistantProvider, address: String?, key: String?, model: String, system: String,
                            messages: [AssistantMessage], tools: [AssistantToolSpec], maxTokens: Int = 4096) -> AssistantRequest {
        let url = Self.address(provider, address)
        let model = model.trimmingCharacters(in: .whitespaces).isEmpty ? defaultModel(provider) : model
        switch provider {
        case .anthropic:
            return AssistantRequest(url: url + "/messages", body: anthropicBody(model, system, messages, tools, maxTokens), headers: anthropicHeaders(key))
        case .ollama:
            return AssistantRequest(url: url + "/api/chat", body: ollamaBody(model, system, messages, tools), headers: [])
        default:
            return AssistantRequest(url: url + "/chat/completions", body: openAIBody(model, system, messages, tools, maxTokens), headers: bearerHeaders(key))
        }
    }

    public static func models(_ provider: AssistantProvider, address: String?, key: String?) -> AssistantRequest {
        let url = Self.address(provider, address)
        switch provider {
        case .anthropic: return AssistantRequest(url: url + "/models?limit=100", body: "", headers: anthropicHeaders(key))
        case .ollama: return AssistantRequest(url: url + "/api/tags", body: "", headers: [])
        default: return AssistantRequest(url: url + "/models", body: "", headers: bearerHeaders(key))
        }
    }

    static func anthropicHeaders(_ key: String?) -> [(String, String)] {
        [("x-api-key", (key ?? "").trimmingCharacters(in: .whitespaces)), ("anthropic-version", anthropicVersion)]
    }

    static func bearerHeaders(_ key: String?) -> [(String, String)] {
        let k = (key ?? "").trimmingCharacters(in: .whitespaces)
        return k.isEmpty ? [] : [("Authorization", "Bearer " + k)]
    }

    static func object(_ json: String) -> [String: Any] {
        guard let data = json.data(using: .utf8), let o = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return [:] }
        return o
    }

    static func serialize(_ value: Any) -> String {
        guard JSONSerialization.isValidJSONObject(value),
              let data = try? JSONSerialization.data(withJSONObject: value, options: [.withoutEscapingSlashes]) else { return "{}" }
        return String(decoding: data, as: UTF8.self)
    }

    static func anthropicBody(_ model: String, _ system: String, _ messages: [AssistantMessage], _ tools: [AssistantToolSpec], _ maxTokens: Int) -> String {
        var list: [[String: Any]] = []
        // Claude bir turun tum sonuclarini tek bir kullanici mesajinda ister.
        var pending: [[String: Any]]?
        for message in messages {
            if message.role == .tool {
                if pending == nil { pending = [] }
                pending!.append(["type": "tool_result", "tool_use_id": message.toolCallId ?? "", "content": message.text, "is_error": message.isError])
                continue
            }
            if let results = pending {
                list.append(["role": "user", "content": results])
                pending = nil
            }
            if message.role == .user {
                list.append(["role": "user", "content": message.text])
                continue
            }
            var content: [Any]
            if let raw = message.raw, let data = raw.data(using: .utf8), let blocks = try? JSONSerialization.jsonObject(with: data) as? [Any] {
                content = blocks
            } else {
                content = []
                if !message.text.isEmpty { content.append(["type": "text", "text": message.text]) }
                for call in message.toolCalls {
                    content.append(["type": "tool_use", "id": call.id, "name": call.name, "input": object(call.arguments)])
                }
            }
            list.append(["role": "assistant", "content": content])
        }
        if let results = pending { list.append(["role": "user", "content": results]) }
        var body: [String: Any] = ["model": model, "max_tokens": maxTokens, "stream": true, "system": system, "messages": list]
        if !tools.isEmpty {
            body["tools"] = tools.map { ["name": $0.name, "description": $0.description, "input_schema": object($0.parameters)] as [String: Any] }
        }
        return serialize(body)
    }

    static func openAITools(_ tools: [AssistantToolSpec]) -> [[String: Any]] {
        tools.map { ["type": "function", "function": ["name": $0.name, "description": $0.description, "parameters": object($0.parameters)] as [String: Any]] }
    }

    static func openAIBody(_ model: String, _ system: String, _ messages: [AssistantMessage], _ tools: [AssistantToolSpec], _ maxTokens: Int) -> String {
        var list: [[String: Any]] = [["role": "system", "content": system]]
        for message in messages {
            switch message.role {
            case .user: list.append(["role": "user", "content": message.text])
            case .tool: list.append(["role": "tool", "tool_call_id": message.toolCallId ?? "", "content": message.text])
            case .assistant:
                var entry: [String: Any] = ["role": "assistant", "content": message.text]
                if !message.toolCalls.isEmpty {
                    entry["tool_calls"] = message.toolCalls.map {
                        ["id": $0.id, "type": "function", "function": ["name": $0.name, "arguments": $0.arguments]] as [String: Any]
                    }
                }
                list.append(entry)
            }
        }
        var body: [String: Any] = ["model": model, "stream": true, "max_completion_tokens": maxTokens, "messages": list]
        if !tools.isEmpty { body["tools"] = openAITools(tools) }
        return serialize(body)
    }

    static func ollamaBody(_ model: String, _ system: String, _ messages: [AssistantMessage], _ tools: [AssistantToolSpec]) -> String {
        var list: [[String: Any]] = [["role": "system", "content": system]]
        for message in messages {
            switch message.role {
            case .user: list.append(["role": "user", "content": message.text])
            case .tool: list.append(["role": "tool", "tool_name": message.toolName ?? "", "content": message.text])
            case .assistant:
                var entry: [String: Any] = ["role": "assistant", "content": message.text]
                if !message.toolCalls.isEmpty {
                    entry["tool_calls"] = message.toolCalls.map { ["function": ["name": $0.name, "arguments": object($0.arguments)] as [String: Any]] }
                }
                list.append(entry)
            }
        }
        var body: [String: Any] = ["model": model, "stream": true, "messages": list]
        if !tools.isEmpty { body["tools"] = openAITools(tools) }
        return serialize(body)
    }

    // MARK: - Yanitlar

    public static func parseModels(_ provider: AssistantProvider, _ json: String) -> [String] {
        let root = object(json)
        let items = (provider == .ollama ? root["models"] : root["data"]) as? [[String: Any]] ?? []
        let field = provider == .ollama ? "name" : "id"
        return items.compactMap { $0[field] as? String }.filter { !$0.isEmpty }
    }

    /// Hata yanitinin iletisi (saglayicilarin her bicimi), yoksa nil.
    public static func errorMessage(_ json: String) -> String? {
        let root = object(json)
        if let text = root["error"] as? String { return text }
        if let error = root["error"] as? [String: Any], let text = error["message"] as? String { return text }
        return root["message"] as? String
    }

    public static func parser(_ provider: AssistantProvider) -> AssistantStreamParser {
        switch provider {
        case .anthropic: AnthropicStreamParser()
        case .ollama: OllamaStreamParser()
        default: OpenAIStreamParser()
        }
    }
}

/// Akan yanitin satirlarini olaylara cevirir.
public class AssistantStreamParser {
    public internal(set) var isDone = false

    /// Bir satir (satir sonu olmadan); tamamladiklarini dondurur.
    public func feed(_ line: String) -> [AssistantEvent] { [] }

    /// Yanit bitti: acik kalan tamamlanir.
    public func finish() -> [AssistantEvent] {
        if isDone { return [] }
        isDone = true
        return [.done(stopReason: "end", raw: nil)]
    }

    static func data(_ line: String) -> String? {
        guard line.hasPrefix("data:") else { return nil }
        return String(line.dropFirst(5)).trimmingCharacters(in: .whitespaces)
    }

    static func json(_ text: String) -> [String: Any]? {
        guard let data = text.data(using: .utf8) else { return nil }
        return try? JSONSerialization.jsonObject(with: data) as? [String: Any]
    }
}

/// Claude'un sunucu olaylari: icerik bloklari (metin, dusunme, arac) parcalardan kurulur.
public final class AnthropicStreamParser: AssistantStreamParser {
    private final class Block {
        var type = ""
        var text = ""
        var json = ""
        var start: [String: Any] = [:]
        var signature = ""
    }

    private var blocks: [Int: Block] = [:]
    private var stop = "end_turn"

    public override func feed(_ line: String) -> [AssistantEvent] {
        guard let data = Self.data(line), !data.isEmpty, let node = Self.json(data) else { return [] }
        let type = node["type"] as? String ?? ""
        let index = (node["index"] as? NSNumber)?.intValue ?? 0
        switch type {
        case "content_block_start":
            let start = node["content_block"] as? [String: Any] ?? [:]
            let block = Block()
            block.type = start["type"] as? String ?? ""
            block.start = start
            if block.type == "text" { block.text = start["text"] as? String ?? "" }
            if block.type == "thinking" { block.text = start["thinking"] as? String ?? "" }
            blocks[index] = block
            if block.type == "text" && !block.text.isEmpty { return [.text(block.text)] }
        case "content_block_delta":
            guard let block = blocks[index], let delta = node["delta"] as? [String: Any] else { return [] }
            switch delta["type"] as? String ?? "" {
            case "text_delta":
                let text = delta["text"] as? String ?? ""
                block.text += text
                if !text.isEmpty { return [.text(text)] }
            case "thinking_delta": block.text += delta["thinking"] as? String ?? ""
            case "signature_delta": block.signature += delta["signature"] as? String ?? ""
            case "input_json_delta": block.json += delta["partial_json"] as? String ?? ""
            default: break
            }
        case "content_block_stop":
            if let block = blocks[index], block.type == "tool_use" {
                return [.toolCall(AssistantToolCall(id: block.start["id"] as? String ?? "", name: block.start["name"] as? String ?? "",
                                                    arguments: block.json.isEmpty ? "{}" : block.json))]
            }
        case "message_delta":
            if let reason = (node["delta"] as? [String: Any])?["stop_reason"] as? String, !reason.isEmpty { stop = reason }
        case "message_stop":
            isDone = true
            return [.done(stopReason: stop, raw: rawBlocks())]
        case "error":
            isDone = true
            let message = (node["error"] as? [String: Any])?["message"] as? String ?? ""
            return [.failed(message.isEmpty ? "error" : message)]
        default: break
        }
        return []
    }

    public override func finish() -> [AssistantEvent] {
        if isDone { return [] }
        isDone = true
        return [.done(stopReason: stop, raw: rawBlocks())]
    }

    private func rawBlocks() -> String {
        var array: [Any] = []
        for key in blocks.keys.sorted() {
            guard let block = blocks[key] else { continue }
            var whole = block.start
            switch block.type {
            case "text":
                whole["text"] = block.text
                whole.removeValue(forKey: "citations")
            case "thinking":
                whole["thinking"] = block.text
                if !block.signature.isEmpty { whole["signature"] = block.signature }
            case "tool_use":
                whole["input"] = AssistantWire.object(block.json.isEmpty ? "{}" : block.json)
            default: break
            }
            array.append(whole)
        }
        guard let data = try? JSONSerialization.data(withJSONObject: array, options: [.withoutEscapingSlashes]) else { return "[]" }
        return String(decoding: data, as: UTF8.self)
    }
}

/// OpenAI sohbet tamamlamalari, akarak: metin parcalari ve sirayla birlesen arac cagrilari, sonra "[DONE]".
public final class OpenAIStreamParser: AssistantStreamParser {
    private final class Call {
        var id = ""
        var name = ""
        var arguments = ""
    }

    private var calls: [Int: Call] = [:]
    private var stop = "stop"

    public override func feed(_ line: String) -> [AssistantEvent] {
        guard let data = Self.data(line), !data.isEmpty else { return [] }
        if data == "[DONE]" { return finish() }
        guard let node = Self.json(data) else { return [] }
        if let error = node["error"] as? [String: Any] {
            isDone = true
            let message = error["message"] as? String ?? ""
            return [.failed(message.isEmpty ? "error" : message)]
        }
        guard let choice = (node["choices"] as? [[String: Any]])?.first else { return [] }
        var events: [AssistantEvent] = []
        let delta = choice["delta"] as? [String: Any] ?? [:]
        if let text = delta["content"] as? String, !text.isEmpty { events.append(.text(text)) }
        for part in delta["tool_calls"] as? [[String: Any]] ?? [] {
            let index = (part["index"] as? NSNumber)?.intValue ?? 0
            let call = calls[index] ?? Call()
            calls[index] = call
            if let id = part["id"] as? String, !id.isEmpty { call.id = id }
            let function = part["function"] as? [String: Any] ?? [:]
            if let name = function["name"] as? String, !name.isEmpty { call.name += name }
            call.arguments += function["arguments"] as? String ?? ""
        }
        if let finish = choice["finish_reason"] as? String, !finish.isEmpty { stop = finish }
        return events
    }

    public override func finish() -> [AssistantEvent] {
        if isDone { return [] }
        isDone = true
        var events: [AssistantEvent] = []
        var n = 0
        for key in calls.keys.sorted() {
            guard let call = calls[key] else { continue }
            n += 1
            events.append(.toolCall(AssistantToolCall(id: call.id.isEmpty ? "call_\(n)" : call.id, name: call.name,
                                                      arguments: call.arguments.isEmpty ? "{}" : call.arguments)))
        }
        events.append(.done(stopReason: calls.isEmpty ? stop : "tool_calls", raw: nil))
        return events
    }
}

/// Ollama'nin sohbet akisi: satir basina bir JSON nesnesi; arac cagrilari butun gelir, son satir bitti der.
public final class OllamaStreamParser: AssistantStreamParser {
    private var callCount = 0

    public override func feed(_ line: String) -> [AssistantEvent] {
        guard !line.trimmingCharacters(in: .whitespaces).isEmpty, let node = Self.json(line) else { return [] }
        if let error = node["error"] {
            isDone = true
            let message = error as? String ?? ""
            return [.failed(message.isEmpty ? "error" : message)]
        }
        var events: [AssistantEvent] = []
        let message = node["message"] as? [String: Any] ?? [:]
        if let text = message["content"] as? String, !text.isEmpty { events.append(.text(text)) }
        for call in message["tool_calls"] as? [[String: Any]] ?? [] {
            callCount += 1
            let function = call["function"] as? [String: Any] ?? [:]
            var args = "{}"
            if let object = function["arguments"] as? [String: Any] { args = AssistantWire.serialize(object) }
            else if let text = function["arguments"] as? String { args = text }
            let id = (call["id"] as? String).flatMap { $0.isEmpty ? nil : $0 } ?? "call_\(callCount)"
            events.append(.toolCall(AssistantToolCall(id: id, name: function["name"] as? String ?? "", arguments: args)))
        }
        if let done = node["done"] as? Bool, done {
            isDone = true
            let reason = node["done_reason"] as? String ?? ""
            events.append(.done(stopReason: callCount > 0 ? "tool_calls" : (reason.isEmpty ? "stop" : reason), raw: nil))
        }
        return events
    }
}
