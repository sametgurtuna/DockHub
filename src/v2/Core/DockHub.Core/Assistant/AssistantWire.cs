using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DockHub.Core.Assistant;

/// <summary>Where the assistant's answers come from: the user's own key, or a model running on this PC.</summary>
public enum AssistantProvider
{
    /// <summary>Claude, with the user's Anthropic API key.</summary>
    Anthropic,
    /// <summary>OpenAI, with the user's API key.</summary>
    OpenAI,
    /// <summary>Any OpenAI-compatible server (LM Studio, llama.cpp, vLLM...): a local address, a key only if it asks for one.</summary>
    OpenAICompatible,
    /// <summary>Ollama on this PC.</summary>
    Ollama,
    /// <summary>Claude Code's command line (claude), signed in with the user's Claude subscription (1.6.1).</summary>
    ClaudeCode,
    /// <summary>OpenAI's Codex command line (codex), signed in with the user's ChatGPT subscription.</summary>
    Codex,
    /// <summary>Google's Antigravity command line (agy).</summary>
    Antigravity,
    /// <summary>Google's Gemini command line (gemini).</summary>
    GeminiCli,
}

public enum ChatRole { User, Assistant, Tool }

/// <summary>A tool call the model asked for: <see cref="Arguments"/> is a JSON object.</summary>
public sealed record AssistantToolCall(string Id, string Name, string Arguments);

/// <summary>
/// One turn of a conversation. An assistant turn may carry tool calls; a tool turn answers one of them. For Claude the
/// assistant's own content blocks are kept as they came (<see cref="Raw"/>), thinking blocks included, because they
/// must go back unchanged in the next request.
/// </summary>
public sealed record AssistantMessage(ChatRole Role, string Text)
{
    public IReadOnlyList<AssistantToolCall> ToolCalls { get; init; } = Array.Empty<AssistantToolCall>();

    /// <summary>For a tool turn: the call it answers.</summary>
    public string? ToolCallId { get; init; }

    public string? ToolName { get; init; }

    public bool IsError { get; init; }

    /// <summary>Claude's content blocks of an assistant turn, as JSON.</summary>
    public string? Raw { get; init; }

    public DateTime At { get; init; } = DateTime.Now;

    public static AssistantMessage User(string text) => new(ChatRole.User, text);

    public static AssistantMessage ToolResult(AssistantToolCall call, string result, bool error = false)
        => new(ChatRole.Tool, result) { ToolCallId = call.Id, ToolName = call.Name, IsError = error };
}

/// <summary>A tool the model may call. <see cref="Parameters"/> is a JSON Schema object.</summary>
public sealed record AssistantToolSpec(string Name, string Description, string Parameters);

/// <summary>Something that arrived while an answer streams in.</summary>
public abstract record AssistantEvent
{
    public sealed record Text(string Delta) : AssistantEvent;

    public sealed record ToolCall(AssistantToolCall Call) : AssistantEvent;

    /// <summary>The answer is complete. <see cref="Raw"/>: Claude's content blocks (see <see cref="AssistantMessage.Raw"/>).</summary>
    public sealed record Done(string StopReason, string? Raw) : AssistantEvent;

    public sealed record Failed(string Message) : AssistantEvent;
}

/// <summary>An HTTP request to send: the parts that differ between the providers.</summary>
public sealed record AssistantRequest(string Url, string Body, IReadOnlyList<KeyValuePair<string, string>> Headers);

/// <summary>
/// The wire formats of the providers, without any networking, so both platforms share the same tested logic:
/// requests (messages and tools), streamed answers (server-sent events or Ollama's lines), model lists and errors.
/// The Mac's AssistantWire.swift mirrors this file.
/// </summary>
public static class AssistantWire
{
    public const string AnthropicVersion = "2026-10-21";

    /// <summary>The model used when none is chosen: small, fast and cheap, enough for a dock assistant.</summary>
    public static string DefaultModel(AssistantProvider provider) => provider switch
    {
        AssistantProvider.Anthropic => "claude-haiku-5-5",
        AssistantProvider.OpenAI => "gpt-5-mini",
        AssistantProvider.Ollama => "llama3.2",
        _ => "",
    };

    public static string DefaultAddress(AssistantProvider provider) => provider switch
    {
        AssistantProvider.Anthropic => "https://api.anthropic.com/v1",
        AssistantProvider.OpenAI => "https://api.openai.com/v1",
        AssistantProvider.Ollama => "http://localhost:11434",
        _ => "http://localhost:1234/v1",
    };

    /// <summary>Whether the provider needs an API key (an OpenAI-compatible server may take one but rarely needs it).</summary>
    public static bool NeedsKey(AssistantProvider provider) => provider is AssistantProvider.Anthropic or AssistantProvider.OpenAI;

    /// <summary>The provider runs on this PC: nothing leaves it.</summary>
    public static bool IsLocal(AssistantProvider provider, string? address)
    {
        if (provider is AssistantProvider.Anthropic or AssistantProvider.OpenAI || AssistantCli.IsCli(provider)) return false;
        string text = string.IsNullOrWhiteSpace(address) ? DefaultAddress(provider) : address.Trim();
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return false;
        return uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The address with no trailing slash; the default when empty.</summary>
    public static string Address(AssistantProvider provider, string? address)
    {
        string text = string.IsNullOrWhiteSpace(address) ? DefaultAddress(provider) : address.Trim();
        return text.TrimEnd('/');
    }

    /// <summary>The account name of the key in the secret store (Credential Manager / Keychain).</summary>
    public static string SecretName(AssistantProvider provider) => "assistant-" + provider.ToString().ToLowerInvariant();

    private static readonly JsonSerializerOptions Compact = new() { WriteIndented = false };

    // ---------------------------------------------------------------- Requests

    public static AssistantRequest Chat(AssistantProvider provider, string? address, string? key, string model, string system,
        IReadOnlyList<AssistantMessage> messages, IReadOnlyList<AssistantToolSpec> tools, int maxTokens = 4096)
    {
        string url = Address(provider, address);
        if (string.IsNullOrWhiteSpace(model)) model = DefaultModel(provider);
        return provider switch
        {
            AssistantProvider.Anthropic => new(url + "/messages", AnthropicBody(model, system, messages, tools, maxTokens), AnthropicHeaders(key)),
            AssistantProvider.Ollama => new(url + "/api/chat", OllamaBody(model, system, messages, tools), Array.Empty<KeyValuePair<string, string>>()),
            _ => new(url + "/chat/completions", OpenAIBody(model, system, messages, tools, maxTokens), BearerHeaders(key)),
        };
    }

    public static AssistantRequest Models(AssistantProvider provider, string? address, string? key)
    {
        string url = Address(provider, address);
        return provider switch
        {
            AssistantProvider.Anthropic => new(url + "/models?limit=100", "", AnthropicHeaders(key)),
            AssistantProvider.Ollama => new(url + "/api/tags", "", Array.Empty<KeyValuePair<string, string>>()),
            _ => new(url + "/models", "", BearerHeaders(key)),
        };
    }

    private static IReadOnlyList<KeyValuePair<string, string>> AnthropicHeaders(string? key) => new[]
    {
        new KeyValuePair<string, string>("x-api-key", key?.Trim() ?? ""),
        new KeyValuePair<string, string>("anthropic-version", AnthropicVersion),
    };

    private static IReadOnlyList<KeyValuePair<string, string>> BearerHeaders(string? key)
        => string.IsNullOrWhiteSpace(key) ? Array.Empty<KeyValuePair<string, string>>()
            : new[] { new KeyValuePair<string, string>("Authorization", "Bearer " + key.Trim()) };

    private static JsonNode ParseObject(string json)
    {
        try
        {
            return JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            return new JsonObject();
        }
    }

    internal static string AnthropicBody(string model, string system, IReadOnlyList<AssistantMessage> messages, IReadOnlyList<AssistantToolSpec> tools, int maxTokens)
    {
        var list = new JsonArray();
        // Claude wants all the results of one turn's calls in a single user message.
        JsonArray? pendingResults = null;
        foreach (var message in messages)
        {
            if (message.Role == ChatRole.Tool)
            {
                pendingResults ??= new JsonArray();
                pendingResults.Add(new JsonObject
                {
                    ["type"] = "tool_result",
                    ["tool_use_id"] = message.ToolCallId,
                    ["content"] = message.Text,
                    ["is_error"] = message.IsError,
                });
                continue;
            }
            if (pendingResults is not null)
            {
                list.Add(new JsonObject { ["role"] = "user", ["content"] = pendingResults });
                pendingResults = null;
            }
            if (message.Role == ChatRole.User)
            {
                list.Add(new JsonObject { ["role"] = "user", ["content"] = message.Text });
                continue;
            }
            JsonNode content;
            if (message.Raw is { } raw && JsonNode.Parse(raw) is JsonArray blocks) content = blocks;
            else
            {
                var built = new JsonArray();
                if (!string.IsNullOrEmpty(message.Text)) built.Add(new JsonObject { ["type"] = "text", ["text"] = message.Text });
                foreach (var call in message.ToolCalls)
                    built.Add(new JsonObject { ["type"] = "tool_use", ["id"] = call.Id, ["name"] = call.Name, ["input"] = ParseObject(call.Arguments) });
                content = built;
            }
            list.Add(new JsonObject { ["role"] = "assistant", ["content"] = content });
        }
        if (pendingResults is not null) list.Add(new JsonObject { ["role"] = "user", ["content"] = pendingResults });

        var body = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = maxTokens,
            ["stream"] = true,
            ["system"] = system,
            ["messages"] = list,
        };
        if (tools.Count > 0)
        {
            var array = new JsonArray();
            foreach (var tool in tools)
                array.Add(new JsonObject { ["name"] = tool.Name, ["description"] = tool.Description, ["input_schema"] = ParseObject(tool.Parameters) });
            body["tools"] = array;
        }
        return body.ToJsonString(Compact);
    }

    private static JsonArray OpenAITools(IReadOnlyList<AssistantToolSpec> tools)
    {
        var array = new JsonArray();
        foreach (var tool in tools)
            array.Add(new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = tool.Name, ["description"] = tool.Description, ["parameters"] = ParseObject(tool.Parameters) },
            });
        return array;
    }

    internal static string OpenAIBody(string model, string system, IReadOnlyList<AssistantMessage> messages, IReadOnlyList<AssistantToolSpec> tools, int maxTokens)
    {
        var list = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = system } };
        foreach (var message in messages)
        {
            switch (message.Role)
            {
                case ChatRole.User:
                    list.Add(new JsonObject { ["role"] = "user", ["content"] = message.Text });
                    break;
                case ChatRole.Tool:
                    list.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = message.ToolCallId, ["content"] = message.Text });
                    break;
                default:
                    var entry = new JsonObject { ["role"] = "assistant", ["content"] = message.Text };
                    if (message.ToolCalls.Count > 0)
                    {
                        var calls = new JsonArray();
                        foreach (var call in message.ToolCalls)
                            calls.Add(new JsonObject
                            {
                                ["id"] = call.Id,
                                ["type"] = "function",
                                ["function"] = new JsonObject { ["name"] = call.Name, ["arguments"] = call.Arguments },
                            });
                        entry["tool_calls"] = calls;
                    }
                    list.Add(entry);
                    break;
            }
        }
        var body = new JsonObject
        {
            ["model"] = model,
            ["stream"] = true,
            ["max_completion_tokens"] = maxTokens,
            ["messages"] = list,
        };
        if (tools.Count > 0) body["tools"] = OpenAITools(tools);
        return body.ToJsonString(Compact);
    }

    internal static string OllamaBody(string model, string system, IReadOnlyList<AssistantMessage> messages, IReadOnlyList<AssistantToolSpec> tools)
    {
        var list = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = system } };
        foreach (var message in messages)
        {
            switch (message.Role)
            {
                case ChatRole.User:
                    list.Add(new JsonObject { ["role"] = "user", ["content"] = message.Text });
                    break;
                case ChatRole.Tool:
                    list.Add(new JsonObject { ["role"] = "tool", ["tool_name"] = message.ToolName, ["content"] = message.Text });
                    break;
                default:
                    var entry = new JsonObject { ["role"] = "assistant", ["content"] = message.Text };
                    if (message.ToolCalls.Count > 0)
                    {
                        var calls = new JsonArray();
                        foreach (var call in message.ToolCalls)
                            calls.Add(new JsonObject { ["function"] = new JsonObject { ["name"] = call.Name, ["arguments"] = ParseObject(call.Arguments) } });
                        entry["tool_calls"] = calls;
                    }
                    list.Add(entry);
                    break;
            }
        }
        var body = new JsonObject { ["model"] = model, ["stream"] = true, ["messages"] = list };
        if (tools.Count > 0) body["tools"] = OpenAITools(tools);
        return body.ToJsonString(Compact);
    }

    // ---------------------------------------------------------------- Answers

    /// <summary>Model names from a model list answer, newest first as the provider gives them.</summary>
    public static IReadOnlyList<string> ParseModels(AssistantProvider provider, string json)
    {
        try
        {
            var root = JsonNode.Parse(json);
            var items = provider == AssistantProvider.Ollama ? root?["models"] as JsonArray : root?["data"] as JsonArray;
            if (items is null) return Array.Empty<string>();
            string field = provider == AssistantProvider.Ollama ? "name" : "id";
            return items.Select(i => i?[field]?.GetValue<string>()).OfType<string>().Where(n => n.Length > 0).ToList();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>The message of an error answer (any of the providers' shapes), or null.</summary>
    public static string? ErrorMessage(string json)
    {
        try
        {
            var root = JsonNode.Parse(json);
            var error = root?["error"];
            if (error is JsonValue value && value.TryGetValue<string>(out var text)) return text;
            return error?["message"]?.GetValue<string>() ?? root?["message"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>A parser for one streamed answer of <paramref name="provider"/>: feed it the lines as they arrive.</summary>
    public static AssistantStreamParser Parser(AssistantProvider provider) => provider switch
    {
        AssistantProvider.Anthropic => new AnthropicStreamParser(),
        AssistantProvider.Ollama => new OllamaStreamParser(),
        _ => new OpenAIStreamParser(),
    };
}

/// <summary>Turns the lines of a streamed answer into <see cref="AssistantEvent"/>s.</summary>
public abstract class AssistantStreamParser
{
    public bool IsDone { get; protected set; }

    /// <summary>One line of the answer, without its line break. Returns what it completed.</summary>
    public abstract IEnumerable<AssistantEvent> Feed(string line);

    /// <summary>The answer ended: whatever is still open is finished.</summary>
    public virtual IEnumerable<AssistantEvent> Finish()
    {
        if (!IsDone)
        {
            IsDone = true;
            yield return new AssistantEvent.Done("end", null);
        }
    }

    protected static string? Data(string line)
    {
        if (!line.StartsWith("data:", StringComparison.Ordinal)) return null;
        return line[5..].TrimStart();
    }

    protected static string Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
}

/// <summary>Claude's server-sent events: content blocks (text, thinking, tool use) built from deltas.</summary>
public sealed class AnthropicStreamParser : AssistantStreamParser
{
    private sealed class Block
    {
        public string Type = "";
        public readonly StringBuilder Text = new();
        public readonly StringBuilder Json = new();
        public JsonObject Start = new();
        public string Signature = "";
    }

    private readonly SortedDictionary<int, Block> _blocks = new();
    private string _stop = "end_turn";

    public override IEnumerable<AssistantEvent> Feed(string line)
    {
        if (Data(line) is not { } data || data.Length == 0) yield break;
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(data);
        }
        catch (JsonException)
        {
            yield break;
        }
        if (node is null) yield break;
        string type = Str(node["type"]);
        int index = node["index"] is JsonValue iv && iv.TryGetValue<int>(out var i) ? i : 0;
        switch (type)
        {
            case "content_block_start":
            {
                var start = node["content_block"] as JsonObject ?? new JsonObject();
                var block = new Block { Type = Str(start["type"]), Start = (JsonObject)start.DeepClone() };
                if (block.Type == "text") block.Text.Append(Str(start["text"]));
                if (block.Type == "thinking") block.Text.Append(Str(start["thinking"]));
                _blocks[index] = block;
                if (block.Type == "text" && block.Text.Length > 0) yield return new AssistantEvent.Text(block.Text.ToString());
                break;
            }
            case "content_block_delta" when _blocks.TryGetValue(index, out var block):
            {
                var delta = node["delta"];
                switch (Str(delta?["type"]))
                {
                    case "text_delta":
                        string text = Str(delta?["text"]);
                        block.Text.Append(text);
                        if (text.Length > 0) yield return new AssistantEvent.Text(text);
                        break;
                    case "thinking_delta":
                        block.Text.Append(Str(delta?["thinking"]));
                        break;
                    case "signature_delta":
                        block.Signature += Str(delta?["signature"]);
                        break;
                    case "input_json_delta":
                        block.Json.Append(Str(delta?["partial_json"]));
                        break;
                }
                break;
            }
            case "content_block_stop" when _blocks.TryGetValue(index, out var block) && block.Type == "tool_use":
            {
                string args = block.Json.Length == 0 ? "{}" : block.Json.ToString();
                yield return new AssistantEvent.ToolCall(new AssistantToolCall(Str(block.Start["id"]), Str(block.Start["name"]), args));
                break;
            }
            case "message_delta":
                if (Str(node["delta"]?["stop_reason"]) is { Length: > 0 } stop) _stop = stop;
                break;
            case "message_stop":
                IsDone = true;
                yield return new AssistantEvent.Done(_stop, RawBlocks());
                break;
            case "error":
                IsDone = true;
                yield return new AssistantEvent.Failed(Str(node["error"]?["message"]) is { Length: > 0 } message ? message : "error");
                break;
        }
    }

    public override IEnumerable<AssistantEvent> Finish()
    {
        if (IsDone) yield break;
        IsDone = true;
        yield return new AssistantEvent.Done(_stop, RawBlocks());
    }

    /// <summary>The assistant's content blocks, rebuilt as the API would have sent them whole.</summary>
    private string RawBlocks()
    {
        var array = new JsonArray();
        foreach (var block in _blocks.Values)
        {
            var whole = (JsonObject)block.Start.DeepClone();
            switch (block.Type)
            {
                case "text":
                    whole["text"] = block.Text.ToString();
                    whole.Remove("citations");
                    break;
                case "thinking":
                    whole["thinking"] = block.Text.ToString();
                    if (block.Signature.Length > 0) whole["signature"] = block.Signature;
                    break;
                case "tool_use":
                    try
                    {
                        whole["input"] = JsonNode.Parse(block.Json.Length == 0 ? "{}" : block.Json.ToString());
                    }
                    catch (JsonException)
                    {
                        whole["input"] = new JsonObject();
                    }
                    break;
            }
            array.Add(whole);
        }
        return array.ToJsonString();
    }
}

/// <summary>OpenAI chat completions, streamed: text deltas and tool calls assembled by index, then "[DONE]".</summary>
public sealed class OpenAIStreamParser : AssistantStreamParser
{
    private sealed class Call
    {
        public string Id = "";
        public string Name = "";
        public readonly StringBuilder Arguments = new();
    }

    private readonly SortedDictionary<int, Call> _calls = new();
    private string _stop = "stop";

    public override IEnumerable<AssistantEvent> Feed(string line)
    {
        if (Data(line) is not { } data || data.Length == 0) yield break;
        if (data == "[DONE]")
        {
            foreach (var e in Finish()) yield return e;
            yield break;
        }
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(data);
        }
        catch (JsonException)
        {
            yield break;
        }
        if (node?["error"] is { } error)
        {
            IsDone = true;
            yield return new AssistantEvent.Failed(Str(error["message"]) is { Length: > 0 } m ? m : "error");
            yield break;
        }
        if (node?["choices"] is not JsonArray choices || choices.Count == 0) yield break;
        var choice = choices[0];
        var delta = choice?["delta"];
        string text = Str(delta?["content"]);
        if (text.Length > 0) yield return new AssistantEvent.Text(text);
        if (delta?["tool_calls"] is JsonArray calls)
        {
            foreach (var part in calls)
            {
                int index = part?["index"] is JsonValue iv && iv.TryGetValue<int>(out var i) ? i : 0;
                if (!_calls.TryGetValue(index, out var call)) _calls[index] = call = new Call();
                if (Str(part?["id"]) is { Length: > 0 } id) call.Id = id;
                if (Str(part?["function"]?["name"]) is { Length: > 0 } name) call.Name += name;
                call.Arguments.Append(Str(part?["function"]?["arguments"]));
            }
        }
        if (Str(choice?["finish_reason"]) is { Length: > 0 } finish) _stop = finish;
    }

    public override IEnumerable<AssistantEvent> Finish()
    {
        if (IsDone) yield break;
        IsDone = true;
        int n = 0;
        foreach (var call in _calls.Values)
        {
            n++;
            string id = call.Id.Length > 0 ? call.Id : "call_" + n;
            yield return new AssistantEvent.ToolCall(new AssistantToolCall(id, call.Name, call.Arguments.Length == 0 ? "{}" : call.Arguments.ToString()));
        }
        yield return new AssistantEvent.Done(_calls.Count > 0 ? "tool_calls" : _stop, null);
    }
}

/// <summary>Ollama's chat stream: one JSON object per line; tool calls come whole, the last line says done.</summary>
public sealed class OllamaStreamParser : AssistantStreamParser
{
    private int _calls;

    public override IEnumerable<AssistantEvent> Feed(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) yield break;
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(line);
        }
        catch (JsonException)
        {
            yield break;
        }
        if (node is null) yield break;
        if (node["error"] is { } error)
        {
            IsDone = true;
            yield return new AssistantEvent.Failed(Str(error) is { Length: > 0 } m ? m : "error");
            yield break;
        }
        var message = node["message"];
        string text = Str(message?["content"]);
        if (text.Length > 0) yield return new AssistantEvent.Text(text);
        if (message?["tool_calls"] is JsonArray calls)
        {
            foreach (var call in calls)
            {
                _calls++;
                var function = call?["function"];
                string args = function?["arguments"] switch
                {
                    JsonObject o => o.ToJsonString(),
                    JsonValue v when v.TryGetValue<string>(out var s) => s,
                    _ => "{}",
                };
                yield return new AssistantEvent.ToolCall(new AssistantToolCall(Str(call?["id"]) is { Length: > 0 } id ? id : "call_" + _calls, Str(function?["name"]), args));
            }
        }
        if (node["done"] is JsonValue done && done.TryGetValue<bool>(out var finished) && finished)
        {
            IsDone = true;
            yield return new AssistantEvent.Done(_calls > 0 ? "tool_calls" : Str(node["done_reason"]) is { Length: > 0 } r ? r : "stop", null);
        }
    }
}
