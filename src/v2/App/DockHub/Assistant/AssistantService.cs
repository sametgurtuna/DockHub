using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DockHub.Core.Assistant;
using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using DockHub.Platform;

namespace DockHub.Assistant;

/// <summary>A question's tool calls waiting for the user's yes: the chat shows them as a card.</summary>
internal sealed record AssistantPending(IReadOnlyList<AssistantToolCall> Calls)
{
    public IReadOnlyList<string> Lines => Calls.Select(AssistantTools.Describe).ToList();
}

/// <summary>The saved conversation (data\assistant-chat.json, 1.x's file): on this PC only, deletable from the chat.</summary>
internal sealed class AssistantHistory
{
    public List<AssistantMessage> Messages { get; set; } = [];
}

/// <summary>
/// 1.x's assistant in 2.0: talks to the provider the user chose with their own key (in Credential Manager, never in a
/// settings file), to a model on this PC, or through a command line signed in to the user's subscription; streams the
/// answer, runs DockHub's tools after the user agrees, and can undo the last question's changes. Nothing goes out
/// unless the assistant is turned on in the settings (off by default). The settings and the conversation are 1.x's, so
/// going back to 1.7 keeps them.
/// </summary>
internal sealed class AssistantService
{
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(3);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly AppHost _host;
    private readonly string _file;
    private readonly List<Action> _lastUndo = [];
    private readonly AssistantToolRunner _tools;
    private AssistantHistory _history;
    private CancellationTokenSource? _running;
    private TaskCompletionSource<bool>? _decision;

    public AssistantService(AppHost host)
    {
        _host = host;
        string data = Path.Combine(Program.Paths.Root, "data");
        AssistantCliRunner.DataDir = data;
        _file = Path.Combine(data, "assistant-chat.json");
        _history = Load(_file);
        _tools = new AssistantToolRunner(host);
    }

    /// <summary>The conversation changed (a message, a streamed piece, a cleared chat). Raised on the UI thread.</summary>
    public event Action? Changed;

    public IReadOnlyList<AssistantMessage> Messages => _history.Messages;

    /// <summary>The answer streaming in right now.</summary>
    public string Streaming { get; private set; } = "";

    public bool IsBusy => _running is not null;

    /// <summary>The last question's error, shown in the chat until the next question.</summary>
    public string? Error { get; private set; }

    public AssistantPending? Pending { get; private set; }

    public bool CanUndo => _lastUndo.Count > 0 && !IsBusy;

    private SharedConfig Config => _host.Shared;

    public static string? Key(AssistantProvider provider) => SecretStore.Get(AssistantWire.SecretName(provider));

    /// <summary>Why the assistant can't answer yet (off, or no key), or null when it can.</summary>
    public string? NotReady()
    {
        if (!Config.AssistantEnabled) return Strings.AssistantOff;
        if (AssistantWire.NeedsKey(Config.AssistantProvider) && string.IsNullOrEmpty(Key(Config.AssistantProvider))) return Strings.AssistantNeedsKey;
        return null;
    }

    private void Raise() => _host.Ui.TryEnqueue(() => Changed?.Invoke());

    private static AssistantHistory Load(string file)
    {
        try
        {
            if (File.Exists(file)) return JsonSerializer.Deserialize<AssistantHistory>(File.ReadAllText(file), Json) ?? new AssistantHistory();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Warn("assistant chat not read: " + e.Message);
        }
        return new AssistantHistory();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            string temp = _file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_history, Json));
            File.Move(temp, _file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn("assistant chat not saved: " + e.Message);
        }
    }

    // ---------------------------------------------------------------- Networking

    /// <summary>Streams one answer for <paramref name="messages"/>.</summary>
    public async IAsyncEnumerable<AssistantEvent> StreamAsync(string system, IReadOnlyList<AssistantMessage> messages,
        IReadOnlyList<AssistantToolSpec> tools, [EnumeratorCancellation] CancellationToken cancellation)
    {
        var provider = Config.AssistantProvider;
        string address = Config.AssistantAddress, model = Config.AssistantModel;
        if (AssistantCli.IsCli(provider))
        {
            await foreach (var e in AssistantCliRunner.StreamAsync(provider, address, model, system, messages, tools, cancellation).ConfigureAwait(false))
                yield return e;
            yield break;
        }
        var spec = AssistantWire.Chat(provider, address, Key(provider), model, system, messages, tools);
        using var request = new HttpRequestMessage(HttpMethod.Post, spec.Url)
        {
            Content = new StringContent(spec.Body, Encoding.UTF8, "application/json"),
        };
        foreach (var (name, value) in spec.Headers) request.Headers.TryAddWithoutValidation(name, value);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(RequestTimeout);

        HttpResponseMessage? response = null;
        string? failure = null;
        try
        {
            response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            failure = AssistantWire.IsLocal(provider, address)
                ? string.Format(Strings.AssistantUnreachable, AssistantWire.Address(provider, address))
                : string.Format(Strings.AssistantCouldNotConnect, e.Message);
        }
        if (failure is not null || response is null)
        {
            yield return new AssistantEvent.Failed(failure ?? Strings.AssistantNoAnswer);
            yield break;
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                string body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                yield return new AssistantEvent.Failed(Explain((int)response.StatusCode, AssistantWire.ErrorMessage(body), model));
                yield break;
            }
            var parser = AssistantWire.Parser(provider);
            using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (!parser.IsDone && await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false) is { } line)
                foreach (var e in parser.Feed(line))
                    yield return e;
            foreach (var e in parser.Finish()) yield return e;
        }
    }

    /// <summary>An error answer in plain words: a bad key and a missing model say what to fix.</summary>
    public static string Explain(int status, string? message, string model) => status switch
    {
        401 or 403 => Strings.AssistantBadKey,
        404 => string.Format(Strings.AssistantNoModel, message ?? model),
        429 => Strings.AssistantTooMany,
        >= 500 => string.Format(Strings.AssistantProviderTrouble, status),
        _ => message ?? string.Format(Strings.AssistantFailed, status),
    };

    /// <summary>The models the provider offers (the settings' list); throws with a plain message when it can't be asked.</summary>
    public static async Task<IReadOnlyList<string>> ModelsAsync(AssistantProvider provider, string? address, string? key)
    {
        var spec = AssistantWire.Models(provider, address, key);
        using var request = new HttpRequestMessage(HttpMethod.Get, spec.Url);
        foreach (var (name, value) in spec.Headers) request.Headers.TryAddWithoutValidation(name, value);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var response = await Http.SendAsync(request, timeout.Token);
        string body = await response.Content.ReadAsStringAsync(timeout.Token);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException(Explain((int)response.StatusCode, AssistantWire.ErrorMessage(body), ""));
        return AssistantWire.ParseModels(provider, body);
    }

    /// <summary>Asks for a one-word answer; null when it worked, else what went wrong.</summary>
    public async Task<string?> TestAsync()
    {
        try
        {
            var text = new StringBuilder();
            await foreach (var e in StreamAsync("Reply with the single word: ready", new[] { AssistantMessage.User("Are you there?") }, [], CancellationToken.None))
            {
                switch (e)
                {
                    case AssistantEvent.Failed failed: return failed.Message;
                    case AssistantEvent.Text t: text.Append(t.Delta); break;
                }
            }
            return text.Length > 0 ? null : Strings.AssistantEmpty;
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException or IOException)
        {
            return e is OperationCanceledException ? Strings.AssistantNoAnswer : e.Message;
        }
    }

    /// <summary>One answer without tools or history (the daily summary); null when none came.</summary>
    public async Task<string?> CompleteAsync(string system, string prompt)
    {
        var text = new StringBuilder();
        await foreach (var e in StreamAsync(system, new[] { AssistantMessage.User(prompt) }, [], CancellationToken.None))
        {
            switch (e)
            {
                case AssistantEvent.Failed failed:
                    Log.Warn("assistant: " + failed.Message);
                    return null;
                case AssistantEvent.Text t:
                    text.Append(t.Delta);
                    break;
            }
        }
        return text.Length > 0 ? text.ToString().Trim() : null;
    }

    // ---------------------------------------------------------------- Conversation

    /// <summary>
    /// Sends a question and keeps going while the model calls tools: reading tools run at once, changes wait for the
    /// user's yes (<see cref="Decide"/>). Stops after <see cref="AssistantLogic.MaxToolRounds"/> rounds.
    /// </summary>
    public async Task AskAsync(string question)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(question)) return;
        Error = NotReady();
        if (Error is not null)
        {
            Raise();
            return;
        }
        var running = new CancellationTokenSource();
        _running = running;
        var cancellation = running.Token;
        _lastUndo.Clear();
        _history.Messages.Add(AssistantMessage.User(question.Trim()));
        Raise();
        var tools = AssistantTools.Supported(_tools.Supported);
        try
        {
            string system = await _tools.SystemPromptAsync();
            for (int round = 0; round < AssistantLogic.MaxToolRounds && !cancellation.IsCancellationRequested; round++)
            {
                var calls = new List<AssistantToolCall>();
                string? raw = null;
                Streaming = "";
                await foreach (var e in StreamAsync(system, AssistantLogic.Window(_history.Messages), tools, cancellation))
                {
                    switch (e)
                    {
                        case AssistantEvent.Text t:
                            Streaming += t.Delta;
                            Raise();
                            break;
                        case AssistantEvent.ToolCall call:
                            calls.Add(call.Call);
                            break;
                        case AssistantEvent.Done done:
                            raw = done.Raw;
                            break;
                        case AssistantEvent.Failed failed:
                            Error = failed.Message;
                            break;
                    }
                }
                if (Error is not null) break;
                _history.Messages.Add(new AssistantMessage(ChatRole.Assistant, Streaming.Trim()) { ToolCalls = calls, Raw = raw });
                Streaming = "";
                Raise();
                if (calls.Count == 0) break;

                bool allowed = true;
                var asking = calls.Where(c => AssistantTools.NeedsConfirmation(c.Name)).ToList();
                if (asking.Count > 0)
                {
                    var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _decision = decision;
                    Pending = new AssistantPending(asking);
                    Raise();
                    using (cancellation.Register(() => decision.TrySetResult(false)))
                        allowed = await decision.Task;
                    Pending = null;
                }
                foreach (var call in calls)
                {
                    if (!allowed && AssistantTools.NeedsConfirmation(call.Name))
                    {
                        _history.Messages.Add(AssistantMessage.ToolResult(call, "The user declined this change.", error: true));
                        continue;
                    }
                    var (result, error, undo) = await _tools.RunAsync(call);
                    if (undo is not null) _lastUndo.Add(undo);
                    _history.Messages.Add(AssistantMessage.ToolResult(call, result, error));
                }
                Raise();
                if (!allowed) break;
            }
        }
        catch (OperationCanceledException)
        {
            Error = Strings.AssistantStopped;
        }
        catch (Exception e)
        {
            Log.Error("assistant", e);
            Error = e.Message;
        }
        finally
        {
            if (Streaming.Length > 0) _history.Messages.Add(new AssistantMessage(ChatRole.Assistant, Streaming.Trim()));
            Streaming = "";
            Pending = null;
            running.Dispose();
            _running = null;
            Save();
            Raise();
        }
    }

    /// <summary>The user's answer to <see cref="Pending"/>.</summary>
    public void Decide(bool allow) => _decision?.TrySetResult(allow);

    public void Stop() => _running?.Cancel();

    /// <summary>Undoes the last question's changes, newest first.</summary>
    public void UndoLast()
    {
        for (int i = _lastUndo.Count - 1; i >= 0; i--)
        {
            try
            {
                _lastUndo[i]();
            }
            catch (Exception e)
            {
                Log.Error("undoing an assistant change", e);
            }
        }
        _lastUndo.Clear();
        _history.Messages.Add(new AssistantMessage(ChatRole.Assistant, Strings.AssistantUndone));
        Save();
        Raise();
    }

    /// <summary>Deletes the conversation (from the disk too).</summary>
    public void Clear()
    {
        if (IsBusy) Stop();
        _history = new AssistantHistory();
        _lastUndo.Clear();
        Error = null;
        Save();
        Raise();
    }
}
