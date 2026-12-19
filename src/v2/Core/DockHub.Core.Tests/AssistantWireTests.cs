using System.Text.Json.Nodes;
using DockHub.Core.Assistant;
using DockHub.Core.Settings;

namespace DockHub.Core.Tests;

public class AssistantWireTests
{
    private static readonly AssistantToolSpec Tool = new("set_dock_position", "Moves the dock.",
        """{"type":"object","properties":{"edge":{"type":"string","enum":["Bottom","Left","Right","Top"]}},"required":["edge"]}""");

    private static List<AssistantEvent> Feed(AssistantProvider provider, params string[] lines)
    {
        var parser = AssistantWire.Parser(provider);
        var events = new List<AssistantEvent>();
        foreach (var line in lines) events.AddRange(parser.Feed(line));
        events.AddRange(parser.Finish());
        return events;
    }

    private static string Text(IEnumerable<AssistantEvent> events) => string.Concat(events.OfType<AssistantEvent.Text>().Select(t => t.Delta));

    [Theory]
    [InlineData(AssistantProvider.Anthropic, "claude-haiku-5-5")]
    [InlineData(AssistantProvider.OpenAI, "gpt-5-mini")]
    public void The_default_models_are_the_small_fast_ones(AssistantProvider provider, string model)
        => Assert.Equal(model, AssistantWire.DefaultModel(provider));

    [Theory]
    [InlineData(AssistantProvider.Anthropic, null, false)]
    [InlineData(AssistantProvider.OpenAI, null, false)]
    [InlineData(AssistantProvider.Ollama, null, true)]
    [InlineData(AssistantProvider.Ollama, "http://192.168.1.20:11434", false)]
    [InlineData(AssistantProvider.OpenAICompatible, "http://127.0.0.1:1234/v1", true)]
    [InlineData(AssistantProvider.OpenAICompatible, "https://example.com/v1", false)]
    public void Only_a_server_on_this_PC_counts_as_local(AssistantProvider provider, string? address, bool local)
        => Assert.Equal(local, AssistantWire.IsLocal(provider, address));

    [Fact]
    public void Claude_requests_carry_the_key_the_version_and_the_tools()
    {
        var request = AssistantWire.Chat(AssistantProvider.Anthropic, null, "sk-test", "", "Be brief.",
            new[] { AssistantMessage.User("Move the dock left") }, new[] { Tool });
        Assert.Equal("https://api.anthropic.com/v1/messages", request.Url);
        Assert.Contains(request.Headers, h => h.Key == "x-api-key" && h.Value == "sk-test");
        Assert.Contains(request.Headers, h => h.Key == "anthropic-version" && h.Value == AssistantWire.AnthropicVersion);
        var body = JsonNode.Parse(request.Body)!;
        Assert.Equal("claude-haiku-5-5", (string)body["model"]!);
        Assert.True((bool)body["stream"]!);
        Assert.Equal("Be brief.", (string)body["system"]!);
        Assert.Equal("set_dock_position", (string)body["tools"]![0]!["name"]!);
        Assert.Equal("object", (string)body["tools"]![0]!["input_schema"]!["type"]!);
    }

    [Fact]
    public void Claude_gets_its_own_blocks_back_and_the_results_in_one_user_message()
    {
        const string raw = """[{"type":"thinking","thinking":"","signature":"sig"},{"type":"tool_use","id":"t1","name":"a","input":{}},{"type":"tool_use","id":"t2","name":"b","input":{}}]""";
        var messages = new[]
        {
            AssistantMessage.User("Do two things"),
            new AssistantMessage(ChatRole.Assistant, "") { Raw = raw, ToolCalls = new[] { new AssistantToolCall("t1", "a", "{}"), new AssistantToolCall("t2", "b", "{}") } },
            AssistantMessage.ToolResult(new AssistantToolCall("t1", "a", "{}"), "ok"),
            AssistantMessage.ToolResult(new AssistantToolCall("t2", "b", "{}"), "failed", error: true),
        };
        var body = JsonNode.Parse(AssistantWire.AnthropicBody("m", "s", messages, Array.Empty<AssistantToolSpec>(), 100))!;
        var list = body["messages"]!.AsArray();
        Assert.Equal(3, list.Count);
        Assert.Equal("sig", (string)list[1]!["content"]![0]!["signature"]!);
        var results = list[2]!["content"]!.AsArray();
        Assert.Equal(2, results.Count);
        Assert.Equal("t2", (string)results[1]!["tool_use_id"]!);
        Assert.True((bool)results[1]!["is_error"]!);
        Assert.Null(body["tools"]);
    }

    [Fact]
    public void OpenAI_requests_put_the_system_first_and_answer_calls_by_id()
    {
        var call = new AssistantToolCall("call_1", "set_dock_position", """{"edge":"Left"}""");
        var request = AssistantWire.Chat(AssistantProvider.OpenAI, null, "sk", "gpt-x", "sys",
            new[] { AssistantMessage.User("left"), new AssistantMessage(ChatRole.Assistant, "") { ToolCalls = new[] { call } }, AssistantMessage.ToolResult(call, "done") },
            new[] { Tool });
        Assert.Equal("https://api.openai.com/v1/chat/completions", request.Url);
        Assert.Contains(request.Headers, h => h.Key == "Authorization" && h.Value == "Bearer sk");
        var list = JsonNode.Parse(request.Body)!["messages"]!.AsArray();
        Assert.Equal("system", (string)list[0]!["role"]!);
        Assert.Equal("""{"edge":"Left"}""", (string)list[2]!["tool_calls"]![0]!["function"]!["arguments"]!);
        Assert.Equal("call_1", (string)list[3]!["tool_call_id"]!);
    }

    [Fact]
    public void A_local_server_without_a_key_gets_no_authorization_header()
    {
        var request = AssistantWire.Chat(AssistantProvider.OpenAICompatible, "http://localhost:1234/v1/", null, "qwen", "s",
            new[] { AssistantMessage.User("hi") }, Array.Empty<AssistantToolSpec>());
        Assert.Equal("http://localhost:1234/v1/chat/completions", request.Url);
        Assert.Empty(request.Headers);
    }

    [Fact]
    public void Ollama_requests_send_arguments_as_objects()
    {
        var call = new AssistantToolCall("c", "set_dock_position", """{"edge":"Top"}""");
        var request = AssistantWire.Chat(AssistantProvider.Ollama, null, null, "", "s",
            new[] { AssistantMessage.User("top"), new AssistantMessage(ChatRole.Assistant, "") { ToolCalls = new[] { call } }, AssistantMessage.ToolResult(call, "ok") },
            new[] { Tool });
        Assert.Equal("http://localhost:11434/api/chat", request.Url);
        var list = JsonNode.Parse(request.Body)!["messages"]!.AsArray();
        Assert.Equal("Top", (string)list[2]!["tool_calls"]![0]!["function"]!["arguments"]!["edge"]!);
        Assert.Equal("set_dock_position", (string)list[3]!["tool_name"]!);
    }

    [Fact]
    public void Claude_streams_text_and_a_tool_call()
    {
        var events = Feed(AssistantProvider.Anthropic,
            "event: message_start",
            """data: {"type":"message_start","message":{"id":"msg_1"}}""",
            """data: {"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}""",
            """data: {"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"abc"}}""",
            """data: {"type":"content_block_stop","index":0}""",
            """data: {"type":"content_block_start","index":1,"content_block":{"type":"text","text":""}}""",
            """data: {"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"Moving "}}""",
            """data: {"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"it."}}""",
            """data: {"type":"content_block_stop","index":1}""",
            """data: {"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"toolu_1","name":"set_dock_position","input":{}}}""",
            """data: {"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"{\"edge\":"}}""",
            """data: {"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"\"Left\"}"}}""",
            """data: {"type":"content_block_stop","index":2}""",
            """data: {"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":20}}""",
            """data: {"type":"message_stop"}""");
        Assert.Equal("Moving it.", Text(events));
        var call = Assert.Single(events.OfType<AssistantEvent.ToolCall>()).Call;
        Assert.Equal("toolu_1", call.Id);
        Assert.Equal("Left", (string)JsonNode.Parse(call.Arguments)!["edge"]!);
        var done = Assert.Single(events.OfType<AssistantEvent.Done>());
        Assert.Equal("tool_use", done.StopReason);
        var raw = JsonNode.Parse(done.Raw!)!.AsArray();
        Assert.Equal("abc", (string)raw[0]!["signature"]!);
        Assert.Equal("Moving it.", (string)raw[1]!["text"]!);
        Assert.Equal("Left", (string)raw[2]!["input"]!["edge"]!);
    }

    [Fact]
    public void Claude_stream_errors_are_reported()
    {
        var events = Feed(AssistantProvider.Anthropic, """data: {"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""");
        Assert.Equal("Overloaded", Assert.Single(events.OfType<AssistantEvent.Failed>()).Message);
    }

    [Fact]
    public void OpenAI_streams_text_and_assembles_tool_calls()
    {
        var events = Feed(AssistantProvider.OpenAI,
            """data: {"choices":[{"index":0,"delta":{"role":"assistant","content":"Sure"}}]}""",
            """data: {"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"id":"call_9","type":"function","function":{"name":"set_dock_position","arguments":""}}]}}]}""",
            """data: {"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":"{\"edge\":\"Right\"}"}}]}}]}""",
            """data: {"choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}""",
            "data: [DONE]");
        Assert.Equal("Sure", Text(events));
        var call = Assert.Single(events.OfType<AssistantEvent.ToolCall>()).Call;
        Assert.Equal("call_9", call.Id);
        Assert.Equal("""{"edge":"Right"}""", call.Arguments);
        Assert.Equal("tool_calls", Assert.Single(events.OfType<AssistantEvent.Done>()).StopReason);
    }

    [Fact]
    public void Ollama_streams_lines_until_done()
    {
        var events = Feed(AssistantProvider.Ollama,
            """{"message":{"role":"assistant","content":"Hel"},"done":false}""",
            """{"message":{"role":"assistant","content":"lo"},"done":false}""",
            """{"message":{"role":"assistant","content":"","tool_calls":[{"function":{"name":"set_dock_position","arguments":{"edge":"Bottom"}}}]},"done":false}""",
            """{"message":{"role":"assistant","content":""},"done":true,"done_reason":"stop"}""");
        Assert.Equal("Hello", Text(events));
        Assert.Equal("""{"edge":"Bottom"}""", Assert.Single(events.OfType<AssistantEvent.ToolCall>()).Call.Arguments);
        Assert.Equal("tool_calls", Assert.Single(events.OfType<AssistantEvent.Done>()).StopReason);
    }

    [Fact]
    public void Model_lists_are_read_for_each_provider()
    {
        Assert.Equal(new[] { "claude-haiku-5-5", "claude-opus-5-5" },
            AssistantWire.ParseModels(AssistantProvider.Anthropic, """{"data":[{"id":"claude-haiku-5-5"},{"id":"claude-opus-5-5"}]}"""));
        Assert.Equal(new[] { "llama3.2:latest" }, AssistantWire.ParseModels(AssistantProvider.Ollama, """{"models":[{"name":"llama3.2:latest"}]}"""));
        Assert.Empty(AssistantWire.ParseModels(AssistantProvider.OpenAI, "not json"));
    }

    [Theory]
    [InlineData("""{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}""", "invalid x-api-key")]
    [InlineData("""{"error":{"message":"Incorrect API key provided"}}""", "Incorrect API key provided")]
    [InlineData("""{"error":"model 'x' not found"}""", "model 'x' not found")]
    [InlineData("<html>", null)]
    public void Error_answers_are_read_in_every_shape(string json, string? message)
        => Assert.Equal(message, AssistantWire.ErrorMessage(json));
}
