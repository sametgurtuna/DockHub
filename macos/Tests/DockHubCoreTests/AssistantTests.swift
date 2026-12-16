import XCTest
@testable import DockHubCore

/// Windows'taki AssistantWireTests ve AssistantLogicTests'in aynasi.
final class AssistantTests: XCTestCase {
    private let tool = AssistantToolSpec("set_dock_position", "Moves the dock.",
                                         #"{"type":"object","properties":{"edge":{"type":"string","enum":["Bottom","Left","Right","Top"]}},"required":["edge"]}"#)

    private func feed(_ provider: AssistantProvider, _ lines: [String]) -> [AssistantEvent] {
        let parser = AssistantWire.parser(provider)
        var events: [AssistantEvent] = []
        for line in lines { events += parser.feed(line) }
        return events + parser.finish()
    }

    private func text(_ events: [AssistantEvent]) -> String {
        events.compactMap { if case .text(let t) = $0 { return t } else { return nil } }.joined()
    }

    private func calls(_ events: [AssistantEvent]) -> [AssistantToolCall] {
        events.compactMap { if case .toolCall(let c) = $0 { return c } else { return nil } }
    }

    private func done(_ events: [AssistantEvent]) -> (String, String?)? {
        for e in events { if case .done(let stop, let raw) = e { return (stop, raw) } }
        return nil
    }

    private func json(_ text: String) -> [String: Any] { AssistantWire.object(text) }

    func testDefaultModelsAreTheSmallOnes() {
        XCTAssertEqual(AssistantWire.defaultModel(.anthropic), "claude-haiku-5-5")
        XCTAssertEqual(AssistantWire.defaultModel(.openAI), "gpt-5-mini")
    }

    func testOnlyAServerOnThisMacIsLocal() {
        XCTAssertFalse(AssistantWire.isLocal(.anthropic, nil))
        XCTAssertTrue(AssistantWire.isLocal(.ollama, nil))
        XCTAssertFalse(AssistantWire.isLocal(.ollama, "http://192.168.1.20:11434"))
        XCTAssertTrue(AssistantWire.isLocal(.openAICompatible, "http://127.0.0.1:1234/v1"))
    }

    func testClaudeRequestsCarryKeyVersionAndTools() {
        let r = AssistantWire.chat(.anthropic, address: nil, key: "sk-test", model: "", system: "Be brief.",
                                   messages: [.user("Move the dock left")], tools: [tool])
        XCTAssertEqual(r.url, "https://api.anthropic.com/v1/messages")
        XCTAssertTrue(r.headers.contains { $0.0 == "x-api-key" && $0.1 == "sk-test" })
        XCTAssertTrue(r.headers.contains { $0.0 == "anthropic-version" && $0.1 == AssistantWire.anthropicVersion })
        let body = json(r.body)
        XCTAssertEqual(body["model"] as? String, "claude-haiku-5-5")
        XCTAssertEqual(body["system"] as? String, "Be brief.")
        let tools = body["tools"] as? [[String: Any]]
        XCTAssertEqual(tools?.first?["name"] as? String, "set_dock_position")
    }

    func testClaudeGetsItsBlocksBackAndResultsInOneMessage() {
        let raw = #"[{"type":"thinking","thinking":"","signature":"sig"},{"type":"tool_use","id":"t1","name":"a","input":{}},{"type":"tool_use","id":"t2","name":"b","input":{}}]"#
        let a = AssistantToolCall(id: "t1", name: "a", arguments: "{}"), b = AssistantToolCall(id: "t2", name: "b", arguments: "{}")
        let messages: [AssistantMessage] = [.user("Do two things"), AssistantMessage(role: .assistant, text: "", toolCalls: [a, b], raw: raw),
                                            .toolResult(a, "ok"), .toolResult(b, "failed", error: true)]
        let body = json(AssistantWire.anthropicBody("m", "s", messages, [], 100))
        let list = body["messages"] as? [[String: Any]] ?? []
        XCTAssertEqual(list.count, 3)
        let blocks = list[1]["content"] as? [[String: Any]]
        XCTAssertEqual(blocks?.first?["signature"] as? String, "sig")
        let results = list[2]["content"] as? [[String: Any]] ?? []
        XCTAssertEqual(results.count, 2)
        XCTAssertEqual(results[1]["tool_use_id"] as? String, "t2")
        XCTAssertEqual(results[1]["is_error"] as? Bool, true)
    }

    func testOpenAIRequestsPutSystemFirst() {
        let call = AssistantToolCall(id: "call_1", name: "set_dock_position", arguments: #"{"edge":"Left"}"#)
        let r = AssistantWire.chat(.openAI, address: nil, key: "sk", model: "gpt-x", system: "sys",
                                   messages: [.user("left"), AssistantMessage(role: .assistant, text: "", toolCalls: [call]), .toolResult(call, "done")], tools: [tool])
        XCTAssertEqual(r.url, "https://api.openai.com/v1/chat/completions")
        XCTAssertTrue(r.headers.contains { $0.0 == "Authorization" && $0.1 == "Bearer sk" })
        let list = json(r.body)["messages"] as? [[String: Any]] ?? []
        XCTAssertEqual(list[0]["role"] as? String, "system")
        XCTAssertEqual(list[3]["tool_call_id"] as? String, "call_1")
    }

    func testLocalServerWithoutKeyHasNoAuthorization() {
        let r = AssistantWire.chat(.openAICompatible, address: "http://localhost:1234/v1/", key: nil, model: "qwen", system: "s", messages: [.user("hi")], tools: [])
        XCTAssertEqual(r.url, "http://localhost:1234/v1/chat/completions")
        XCTAssertTrue(r.headers.isEmpty)
    }

    func testOllamaSendsArgumentsAsObjects() {
        let call = AssistantToolCall(id: "c", name: "set_dock_position", arguments: #"{"edge":"Top"}"#)
        let r = AssistantWire.chat(.ollama, address: nil, key: nil, model: "", system: "s",
                                   messages: [.user("top"), AssistantMessage(role: .assistant, text: "", toolCalls: [call]), .toolResult(call, "ok")], tools: [tool])
        XCTAssertEqual(r.url, "http://localhost:11434/api/chat")
        let list = json(r.body)["messages"] as? [[String: Any]] ?? []
        let calls = list[2]["tool_calls"] as? [[String: Any]]
        let args = (calls?.first?["function"] as? [String: Any])?["arguments"] as? [String: Any]
        XCTAssertEqual(args?["edge"] as? String, "Top")
        XCTAssertEqual(list[3]["tool_name"] as? String, "set_dock_position")
    }

    func testClaudeStreamsTextAndAToolCall() {
        let events = feed(.anthropic, [
            #"data: {"type":"message_start","message":{"id":"msg_1"}}"#,
            #"data: {"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}"#,
            #"data: {"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"abc"}}"#,
            #"data: {"type":"content_block_stop","index":0}"#,
            #"data: {"type":"content_block_start","index":1,"content_block":{"type":"text","text":""}}"#,
            #"data: {"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"Moving "}}"#,
            #"data: {"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"it."}}"#,
            #"data: {"type":"content_block_stop","index":1}"#,
            #"data: {"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"toolu_1","name":"set_dock_position","input":{}}}"#,
            #"data: {"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"{\"edge\":"}}"#,
            #"data: {"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"\"Left\"}"}}"#,
            #"data: {"type":"content_block_stop","index":2}"#,
            #"data: {"type":"message_delta","delta":{"stop_reason":"tool_use"}}"#,
            #"data: {"type":"message_stop"}"#,
        ])
        XCTAssertEqual(text(events), "Moving it.")
        XCTAssertEqual(calls(events).first?.id, "toolu_1")
        XCTAssertEqual(json(calls(events).first?.arguments ?? "")["edge"] as? String, "Left")
        let (stop, raw) = done(events) ?? ("", nil)
        XCTAssertEqual(stop, "tool_use")
        let blocks = (try? JSONSerialization.jsonObject(with: Data((raw ?? "[]").utf8))) as? [[String: Any]] ?? []
        XCTAssertEqual(blocks.count, 3)
        XCTAssertEqual(blocks[0]["signature"] as? String, "abc")
        XCTAssertEqual(blocks[1]["text"] as? String, "Moving it.")
    }

    func testOpenAIAssemblesToolCalls() {
        let events = feed(.openAI, [
            #"data: {"choices":[{"index":0,"delta":{"role":"assistant","content":"Sure"}}]}"#,
            #"data: {"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"id":"call_9","type":"function","function":{"name":"set_dock_position","arguments":""}}]}}]}"#,
            #"data: {"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":"{\"edge\":\"Right\"}"}}]}}]}"#,
            #"data: {"choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}"#,
            "data: [DONE]",
        ])
        XCTAssertEqual(text(events), "Sure")
        XCTAssertEqual(calls(events), [AssistantToolCall(id: "call_9", name: "set_dock_position", arguments: #"{"edge":"Right"}"#)])
        XCTAssertEqual(done(events)?.0, "tool_calls")
    }

    func testOllamaStreamsLinesUntilDone() {
        let events = feed(.ollama, [
            #"{"message":{"role":"assistant","content":"Hel"},"done":false}"#,
            #"{"message":{"role":"assistant","content":"lo"},"done":false}"#,
            #"{"message":{"role":"assistant","content":"","tool_calls":[{"function":{"name":"set_dock_position","arguments":{"edge":"Bottom"}}}]},"done":false}"#,
            #"{"message":{"role":"assistant","content":""},"done":true,"done_reason":"stop"}"#,
        ])
        XCTAssertEqual(text(events), "Hello")
        XCTAssertEqual(calls(events).first?.arguments, #"{"edge":"Bottom"}"#)
        XCTAssertEqual(done(events)?.0, "tool_calls")
    }

    func testModelListsAndErrors() {
        XCTAssertEqual(AssistantWire.parseModels(.anthropic, #"{"data":[{"id":"claude-haiku-5-5"},{"id":"claude-opus-5-5"}]}"#), ["claude-haiku-5-5", "claude-opus-5-5"])
        XCTAssertEqual(AssistantWire.parseModels(.ollama, #"{"models":[{"name":"llama3.2:latest"}]}"#), ["llama3.2:latest"])
        XCTAssertEqual(AssistantWire.errorMessage(#"{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}"#), "invalid x-api-key")
        XCTAssertEqual(AssistantWire.errorMessage(#"{"error":"model 'x' not found"}"#), "model 'x' not found")
        XCTAssertNil(AssistantWire.errorMessage("<html>"))
    }

    func testToolsMatchWindows() {
        let names = AssistantTools.all.map(\.name)
        XCTAssertEqual(names.count, Set(names).count)
        XCTAssertEqual(names.count, 13)
        XCTAssertFalse(AssistantTools.needsConfirmation(AssistantTools.listReminders))
        XCTAssertTrue(AssistantTools.needsConfirmation(AssistantTools.setDockPosition))
        XCTAssertEqual(AssistantTools.supported([AssistantTools.addReminder, AssistantTools.setDockPosition]).map(\.name),
                       [AssistantTools.setDockPosition, AssistantTools.addReminder])
    }

    func testArgumentsAreReadLeniently() {
        let call = { (json: String) in AssistantToolCall(id: "c", name: "x", arguments: json) }
        XCTAssertEqual(AssistantTools.boolean(AssistantTools.args(call(#"{"on":true}"#)), "on"), true)
        XCTAssertEqual(AssistantTools.boolean(AssistantTools.args(call(#"{"on":"false"}"#)), "on"), false)
        XCTAssertNil(AssistantTools.boolean(AssistantTools.args(call("nope")), "on"))
        XCTAssertEqual(AssistantTools.integer(AssistantTools.args(call(#"{"p":39.6}"#)), "p"), 40)
        XCTAssertEqual(AssistantTools.integer(AssistantTools.args(call(#"{"p":"25"}"#)), "p"), 25)
    }

    func testTimesEdgesAndNames() {
        let at = AssistantTools.parseTime("2026-12-17T09:30")
        let c = Calendar.current.dateComponents([.year, .month, .day, .hour, .minute], from: at ?? Date())
        XCTAssertEqual([c.year, c.month, c.day, c.hour, c.minute], [2026, 12, 17, 9, 30])
        XCTAssertNil(AssistantTools.parseTime("tomorrow"))
        XCTAssertEqual(AssistantTools.edge("left"), .left)
        XCTAssertNil(AssistantTools.edge("Middle"))
        let apps = ["Spotify", "Visual Studio Code", "Visual Studio Installer", "Notepad"]
        XCTAssertEqual(AssistantTools.bestMatch(apps, "spotify"), "Spotify")
        XCTAssertEqual(AssistantTools.bestMatch(apps, "code"), "Visual Studio Code")
        XCTAssertEqual(AssistantTools.bestMatch(apps, "the Spotify app"), "Spotify")
        XCTAssertNil(AssistantTools.bestMatch(apps, "Photoshop"))
    }

    func testCallsAreDescribed() {
        XCTAssertEqual(AssistantTools.describe(AssistantToolCall(id: "c", name: AssistantTools.setDockPosition, arguments: #"{"edge":"Left"}"#)), "Move the dock to the left")
        XCTAssertEqual(AssistantTools.describe(AssistantToolCall(id: "c", name: AssistantTools.setVolume, arguments: #"{"percent":140}"#)), "Set the volume to 100%")
        XCTAssertEqual(AssistantTools.describe(AssistantToolCall(id: "c", name: AssistantTools.focus, arguments: #"{"minutes":0}"#)), "End focus")
    }

    func testSummaryTiming() {
        XCTAssertEqual(AssistantLogic.normalizeTime("8:5"), "08:05")
        XCTAssertEqual(AssistantLogic.normalizeTime("25:00"), "08:00")
        let calendar = Calendar.current
        let morning = calendar.date(from: DateComponents(year: 2026, month: 12, day: 16, hour: 7, minute: 59))!
        XCTAssertFalse(AssistantLogic.summaryDue(now: morning, time: "08:00", lastShown: nil))
        XCTAssertTrue(AssistantLogic.summaryDue(now: morning.addingTimeInterval(60), time: "08:00", lastShown: nil))
        XCTAssertFalse(AssistantLogic.summaryDue(now: morning.addingTimeInterval(3 * 3600), time: "08:00", lastShown: morning.addingTimeInterval(120)))
        XCTAssertTrue(AssistantLogic.summaryDue(now: morning.addingTimeInterval(3 * 3600), time: "08:00", lastShown: morning.addingTimeInterval(-86400)))
    }

    func testPromptsAndWindow() {
        let now = Calendar.current.date(from: DateComponents(year: 2026, month: 12, day: 16, hour: 9, minute: 5))!
        let prompt = AssistantLogic.systemPrompt(now: now, languageCode: "tr", platform: "macOS", profiles: ["Work", "Games"], scenes: [], pinnedApps: [])
        XCTAssertTrue(prompt.contains("Turkish"))
        XCTAssertTrue(prompt.contains("2026-12-16 09:05"))
        XCTAssertTrue(prompt.contains("Dock profiles: Work, Games."))
        XCTAssertFalse(prompt.contains("Saved scenes"))
        let request = AssistantLogic.summaryRequest(now: now, languageCode: "en", events: ["10:00 Standup"], todos: [], weather: "4°C, rain", reminders: [], headlines: [])
        XCTAssertTrue(request.contains("Calendar today:\n- 10:00 Standup"))
        XCTAssertFalse(request.contains("To-dos"))

        let call = AssistantToolCall(id: "t", name: "x", arguments: "{}")
        var history: [AssistantMessage] = []
        for i in 0..<10 {
            history += [.user("q\(i)"), AssistantMessage(role: .assistant, text: "", toolCalls: [call]), .toolResult(call, "ok"), AssistantMessage(role: .assistant, text: "a\(i)")]
        }
        let window = AssistantLogic.window(history, max: 6)
        XCTAssertEqual(window.first?.role, .user)
        XCTAssertEqual(window.first?.text, "q9")
    }

    func testHistoryRoundTrips() throws {
        var m = AssistantMessage.toolResult(AssistantToolCall(id: "c", name: "x", arguments: "{}"), "ok", error: true)
        m.raw = "[]"
        let back = try JSONStore.decoder.decode([AssistantMessage].self, from: JSONStore.encoder.encode([m])).first
        XCTAssertEqual(back?.toolCallId, "c")
        XCTAssertEqual(back?.isError, true)
        XCTAssertEqual(back?.role, .tool)
    }

    func testToolTimesGoBackInTheSameForm() {
        let date = AssistantTools.parseTime("2026-12-17T09:05")!
        XCTAssertEqual(AssistantLogic.invariantTime(date), "2026-12-17T09:05")
    }
}
