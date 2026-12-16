import XCTest
@testable import DockHubCore

/// Windows karsiligi: tests/CustomDock.Tests/AssistantCliTests.cs (ayni ornekler).
final class AssistantCliTests: XCTestCase {
    func testCommandsTurnTheProgramsOwnToolsOff() {
        let claude = AssistantCli.command(.claudeCode, model: "sonnet")
        XCTAssertTrue(claude.promptOnStdin)
        XCTAssertEqual(claude.arguments, ["-p", AssistantCli.stdinInstruction, "--output-format", "text", "--tools", "",
                                          "--disallowedTools", "mcp__*", "--strict-mcp-config", "--permission-mode", "dontAsk",
                                          "--max-turns", "1", "--no-session-persistence", "--model", "sonnet"])

        XCTAssertEqual(AssistantCli.command(.codex, model: nil).arguments,
                       ["exec", "--sandbox", "read-only", "--skip-git-repo-check", "--ephemeral", "-"])

        let agy = AssistantCli.command(.antigravity, model: "")
        XCTAssertFalse(agy.promptOnStdin)
        XCTAssertEqual(agy.arguments.last, "-p")

        XCTAssertEqual(AssistantCli.command(.geminiCli, model: "flash").arguments,
                       ["-p", AssistantCli.stdinInstruction, "--output-format", "text", "--approval-mode", "default", "--model", "flash"])
    }

    func testOnlyPlainModelNamesReachTheCommandLine() {
        let cases: [(String?, String?)] = [("claude-haiku-5-5", "claude-haiku-5-5"), (" gpt-5-mini ", "gpt-5-mini"),
                                           ("models/gemini-2.5-flash", "models/gemini-2.5-flash"), ("haiku & calc", nil),
                                           ("--dangerously-skip-permissions", nil), ("", nil), (nil, nil)]
        for (model, expected) in cases {
            XCTAssertEqual(AssistantCli.safeModel(model), expected, model ?? "nil")
        }
    }

    func testOnlyTheProgramsCountAsCommandLines() {
        XCTAssertTrue(AssistantCli.isCli(.geminiCli))
        XCTAssertFalse(AssistantCli.isCli(.anthropic))
        XCTAssertFalse(AssistantWire.needsKey(.claudeCode))
        XCTAssertFalse(AssistantWire.isLocal(.codex, ""))
        XCTAssertEqual(AssistantCli.fileNames(.antigravity, windows: true), ["agy.exe", "agy.cmd", "agy.bat"])
        XCTAssertEqual(AssistantCli.fileNames(.claudeCode, windows: false), ["claude"])
    }

    func testProvidersReadFromTheSettingsFile() throws {
        for raw in ["ClaudeCode", "Codex", "Antigravity", "GeminiCli"] {
            XCTAssertEqual(AssistantProvider(rawValue: raw)?.rawValue, raw)
        }
    }

    private let move = AssistantToolSpec("set_dock_position", "Moves the dock.",
                                         #"{"type":"object","properties":{"edge":{"type":"string"}},"required":["edge"]}"#)

    func testThePromptHoldsTheActionsAndTheWholeConversation() {
        let call = AssistantToolCall(id: "t1", name: "set_dock_position", arguments: #"{"edge":"Left"}"#)
        let messages: [AssistantMessage] = [
            .user("Move the dock left"),
            AssistantMessage(role: .assistant, text: "Sure.", toolCalls: [call]),
            .toolResult(call, "The dock is on the left."),
        ]
        let prompt = AssistantCli.prompt(system: "You are DockHub's assistant.", messages: messages, tools: [move])
        XCTAssertTrue(prompt.hasPrefix("You are DockHub's assistant."))
        XCTAssertTrue(prompt.contains(#"- set_dock_position: Moves the dock. Arguments: {"type":"object""#))
        XCTAssertTrue(prompt.contains("User: Move the dock left\nAssistant: Sure.\n```dockhub-actions\n[{\"name\":\"set_dock_position\",\"arguments\":{\"edge\":\"Left\"}}]\n```\nResult of set_dock_position: The dock is on the left."))
        XCTAssertTrue(prompt.hasSuffix("Write the assistant's next reply, in plain text."))
        XCTAssertFalse(AssistantCli.prompt(system: "S", messages: messages, tools: []).contains("## Actions"))
    }

    func testLongConversationsKeepTheNewestTurns() {
        let messages = (1...200).map { AssistantMessage.user("question \($0) " + String(repeating: "x", count: 100)) }
        let prompt = AssistantCli.prompt(system: "S", messages: messages, tools: [], maxLength: 2000)
        XCTAssertLessThanOrEqual(prompt.count, 2000)
        XCTAssertTrue(prompt.contains("question 200 "))
        XCTAssertFalse(prompt.contains("question 1 "))
    }

    func testActionsComeOutOfTheReply() {
        let reply = AssistantCli.parseReply("I'll move it.\n```dockhub-actions\n[{\"name\":\"set_dock_position\",\"arguments\":{\"edge\":\"Left\"}},{\"name\":\"set_mute\",\"arguments\":{\"muted\":true}}]\n```\n")
        XCTAssertEqual(reply.text, "I'll move it.")
        XCTAssertEqual(reply.calls.map(\.name), ["set_dock_position", "set_mute"])
        XCTAssertEqual(reply.calls[0].arguments, #"{"edge":"Left"}"#)
        XCTAssertNotEqual(reply.calls[0].id, reply.calls[1].id)
        XCTAssertTrue(reply.calls[0].id.hasPrefix("cli_"))
    }

    func testOneObjectAndAMissingClosingFenceStillWork() {
        let reply = AssistantCli.parseReply("Done soon\r\n```dockhub-actions\n{\"name\":\"open_app\",\"arguments\":{\"name\":\"Spotify\"}}")
        XCTAssertEqual(reply.text, "Done soon")
        XCTAssertEqual(reply.calls.count, 1)
        XCTAssertEqual(reply.calls.first?.arguments, #"{"name":"Spotify"}"#)
        XCTAssertEqual(AssistantCli.parseReply("```dockhub-actions\n[{\"name\":\"list_reminders\"}]\n```").calls.first?.arguments, "{}")
    }

    func testPlainAndBrokenRepliesAreText() {
        let plain = AssistantCli.parseReply("  Hello!\n")
        XCTAssertEqual(plain.text, "Hello!")
        XCTAssertTrue(plain.calls.isEmpty)
        let broken = "Here:\n```dockhub-actions\n[{\"name\": oops]\n```"
        XCTAssertEqual(AssistantCli.parseReply(broken).text, broken)
        XCTAssertTrue(AssistantCli.parseReply(broken).calls.isEmpty)
        let code = "Here is code:\n```json\n{}\n```"
        XCTAssertEqual(AssistantCli.parseReply(code).text, code)
    }

    func testFailuresAreToldApart() {
        let cases: [(Int32, String, String, AssistantCli.FailureKind)] = [
            (0, "The dock is on the left.", "", .none),
            (0, "You can sign in to Spotify from its menu.", "", .none),
            (0, "Invalid API key · Please run /login", "", .signedOut),
            (1, "", "Error: Not logged in. Run codex login.", .signedOut),
            (1, "", "authentication required", .signedOut),
            (1, "", "You've hit your usage limit. Try again at 5pm.", .limit),
            (1, "", "Segmentation fault", .other),
            (0, "", "", .other),
        ]
        for (exit, stdout, stderr, expected) in cases {
            XCTAssertEqual(AssistantCli.classify(exitCode: exit, stdout: stdout, stderr: stderr), expected, stdout + stderr)
        }
    }

    func testTheLastLineExplainsAFailure() {
        XCTAssertEqual(AssistantCli.lastLine(stdout: "", stderr: "warning\nboom\n\n"), "boom")
        XCTAssertEqual(AssistantCli.lastLine(stdout: String(repeating: "a", count: 500), stderr: "").count, 201)
        XCTAssertEqual(AssistantCli.lastLine(stdout: " ", stderr: "\n"), "")
    }

    func testTheInstallersFoldersAreSearched() {
        let mac = AssistantCli.extraFolders(home: "/Users/me", windows: false)
        XCTAssertTrue(mac.contains("/Users/me/.local/bin"))
        XCTAssertTrue(mac.contains("/opt/homebrew/bin"))
        let win = AssistantCli.extraFolders(home: #"C:\Users\me"#, windows: true, appData: #"C:\Users\me\AppData\Roaming"#,
                                            localAppData: #"C:\Users\me\AppData\Local"#)
        XCTAssertTrue(win.contains(#"C:\Users\me\.local\bin"#))
        XCTAssertTrue(win.contains(#"C:\Users\me\AppData\Roaming\npm"#))
        XCTAssertFalse(win.contains("/opt/homebrew/bin"))
    }
}
