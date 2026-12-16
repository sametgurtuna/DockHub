using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using CustomDock.Core;

namespace CustomDock.Services;

/// <summary>A question's tool calls waiting for the user's yes: the chat shows them as a card.</summary>
public sealed record AssistantPending(IReadOnlyList<AssistantToolCall> Calls)
{
    public IReadOnlyList<string> Lines => Calls.Select(AssistantTools.Describe).ToList();
}

/// <summary>The saved conversation (data/assistant-chat.json): kept on this PC only, deletable from the chat.</summary>
public sealed class AssistantHistory
{
    public List<AssistantMessage> Messages { get; set; } = new();
}

/// <summary>
/// The assistant (1.6): talks to the provider the user chose with their own key (in Credential Manager), to a model
/// on this PC or, since 1.6.1, through a command line signed in to the user's subscription; streams the answer, runs DockHub tools after the user agrees, and can undo the last question's changes.
/// Nothing goes out unless the assistant is turned on in Settings › Assistant.
/// </summary>
public sealed class AssistantService
{
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(3);

    private AssistantHistory _history = JsonStore.LoadData<AssistantHistory>("assistant-chat");
    private readonly List<Action> _lastUndo = new();
    private CancellationTokenSource? _running;

    public static AssistantService Instance { get; } = new();

    private static AppConfig Config => AppServices.Config;

    /// <summary>The conversation changed (a message, a streamed piece, a cleared chat). Raised on the UI thread.</summary>
    public event Action? Changed;

    public IReadOnlyList<AssistantMessage> Messages => _history.Messages;

    /// <summary>The answer streaming in right now (shown under the messages until it's complete).</summary>
    public string Streaming { get; private set; } = "";

    public bool IsBusy => _running is not null;

    /// <summary>The last question's error, shown in the chat until the next question.</summary>
    public string? Error { get; private set; }

    /// <summary>Calls waiting for the user's yes; null when nothing waits.</summary>
    public AssistantPending? Pending { get; private set; }

    public bool CanUndo => _lastUndo.Count > 0 && !IsBusy;

    private TaskCompletionSource<bool>? _decision;

    public static bool Enabled => Config.AssistantEnabled;

    public static string? Key(AssistantProvider provider) => SecretStore.Get(AssistantWire.SecretName(provider));

    /// <summary>Why the assistant can't answer yet (off, or no key), or null when it can.</summary>
    public static string? NotReady()
    {
        if (!Config.AssistantEnabled) return L.T("The assistant is off. Turn it on in Settings › Assistant.");
        if (AssistantWire.NeedsKey(Config.AssistantProvider) && string.IsNullOrEmpty(Key(Config.AssistantProvider)))
            return L.T("Add your API key in Settings › Assistant.");
        return null;
    }

    private void Raise()
    {
        var app = System.Windows.Application.Current;
        if (app is null || app.Dispatcher.CheckAccess()) Changed?.Invoke();
        else app.Dispatcher.BeginInvoke(() => Changed?.Invoke());
    }

    private void Save() => JsonStore.SaveData("assistant-chat", _history);

    // ---------------------------------------------------------------- Networking

    /// <summary>Streams one answer for <paramref name="messages"/>.</summary>
    public static async IAsyncEnumerable<AssistantEvent> StreamAsync(string system, IReadOnlyList<AssistantMessage> messages,
        IReadOnlyList<AssistantToolSpec> tools, [EnumeratorCancellation] CancellationToken cancellation)
    {
        var provider = Config.AssistantProvider;
        if (AssistantCli.IsCli(provider))
        {
            await foreach (var e in AssistantCliRunner.StreamAsync(provider, Config.AssistantAddress, Config.AssistantModel, system, messages, tools, cancellation)
                               .ConfigureAwait(false))
                yield return e;
            yield break;
        }
        var spec = AssistantWire.Chat(provider, Config.AssistantAddress, Key(provider), Config.AssistantModel, system, messages, tools);
        using var request = new HttpRequestMessage(HttpMethod.Post, spec.Url)
        {
            Content = new StringContent(spec.Body, Encoding.UTF8, "application/json"),
        };
        foreach (var (name, value) in spec.Headers) request.Headers.TryAddWithoutValidation(name, value);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(RequestTimeout);

        HttpResponseMessage response;
        string? failure = null;
        try
        {
            response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            response = null!;
            failure = AssistantWire.IsLocal(provider, Config.AssistantAddress)
                ? L.T("Couldn't reach {0}. Is it running?", AssistantWire.Address(provider, Config.AssistantAddress))
                : L.T("Couldn't connect: {0}", ex.Message);
        }
        if (failure is not null)
        {
            yield return new AssistantEvent.Failed(failure);
            yield break;
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                string body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                yield return new AssistantEvent.Failed(Explain((int)response.StatusCode, AssistantWire.ErrorMessage(body)));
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
    public static string Explain(int status, string? message) => status switch
    {
        401 or 403 => L.T("The provider didn't accept the API key."),
        404 => L.T("Model not found: {0}", message ?? Config.AssistantModel),
        429 => L.T("Too many requests or no credit left. Try again later."),
        >= 500 => L.T("The provider is having trouble ({0}). Try again later.", status),
        _ => message ?? L.T("The request failed ({0}).", status),
    };

    /// <summary>The models the provider offers (for the settings' list); empty when it can't be asked.</summary>
    public static async Task<IReadOnlyList<string>> ModelsAsync(AssistantProvider provider, string? address, string? key)
    {
        var spec = AssistantWire.Models(provider, address, key);
        using var request = new HttpRequestMessage(HttpMethod.Get, spec.Url);
        foreach (var (name, value) in spec.Headers) request.Headers.TryAddWithoutValidation(name, value);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var response = await Http.SendAsync(request, timeout.Token);
        string body = await response.Content.ReadAsStringAsync(timeout.Token);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException(Explain((int)response.StatusCode, AssistantWire.ErrorMessage(body)));
        return AssistantWire.ParseModels(provider, body);
    }

    /// <summary>Asks for a one-word answer; returns null when it worked, else what went wrong.</summary>
    public static async Task<string?> TestAsync()
    {
        try
        {
            var text = new StringBuilder();
            await foreach (var e in StreamAsync("Reply with the single word: ready", new[] { AssistantMessage.User("Are you there?") },
                               Array.Empty<AssistantToolSpec>(), CancellationToken.None))
            {
                switch (e)
                {
                    case AssistantEvent.Failed failed: return failed.Message;
                    case AssistantEvent.Text t: text.Append(t.Delta); break;
                }
            }
            return text.Length > 0 ? null : L.T("The model answered with nothing.");
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException)
        {
            return ex is OperationCanceledException ? L.T("No answer in time.") : ex.Message;
        }
    }

    /// <summary>One answer as plain text, without tools (the daily summary). Null on failure.</summary>
    public static async Task<string?> CompleteAsync(string system, string prompt, CancellationToken cancellation = default)
    {
        var text = new StringBuilder();
        await foreach (var e in StreamAsync(system, new[] { AssistantMessage.User(prompt) }, Array.Empty<AssistantToolSpec>(), cancellation))
        {
            if (e is AssistantEvent.Failed failed)
            {
                Log.Warn($"Assistant: {failed.Message}");
                return null;
            }
            if (e is AssistantEvent.Text t) text.Append(t.Delta);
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
        _running = new CancellationTokenSource();
        var cancellation = _running.Token;
        _lastUndo.Clear();
        _history.Messages.Add(AssistantMessage.User(question.Trim()));
        Raise();
        var runner = AssistantToolRunner.Instance;
        var tools = AssistantTools.Supported(runner.Supported);
        try
        {
            for (int round = 0; round < AssistantLogic.MaxToolRounds && !cancellation.IsCancellationRequested; round++)
            {
                var calls = new List<AssistantToolCall>();
                string? raw = null;
                Streaming = "";
                await foreach (var e in StreamAsync(runner.SystemPrompt(), AssistantLogic.Window(_history.Messages), tools, cancellation))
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
                    _decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    Pending = new AssistantPending(asking);
                    Raise();
                    using (cancellation.Register(() => _decision.TrySetResult(false)))
                        allowed = await _decision.Task.ConfigureAwait(true);
                    Pending = null;
                }
                foreach (var call in calls)
                {
                    if (!allowed && AssistantTools.NeedsConfirmation(call.Name))
                    {
                        _history.Messages.Add(AssistantMessage.ToolResult(call, "The user declined this change.", error: true));
                        continue;
                    }
                    var (result, error, undo) = await runner.RunAsync(call).ConfigureAwait(true);
                    if (undo is not null) _lastUndo.Add(undo);
                    _history.Messages.Add(AssistantMessage.ToolResult(call, result, error));
                }
                Raise();
                if (!allowed) break;
            }
        }
        catch (OperationCanceledException)
        {
            Error = L.T("Stopped.");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Assistant failed");
            Error = ex.Message;
        }
        finally
        {
            if (Streaming.Length > 0) _history.Messages.Add(new AssistantMessage(ChatRole.Assistant, Streaming.Trim()));
            Streaming = "";
            Pending = null;
            _running.Dispose();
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
            try { _lastUndo[i](); }
            catch (Exception ex) { Log.Error(ex, "Undoing an assistant change failed"); }
        }
        _lastUndo.Clear();
        _history.Messages.Add(new AssistantMessage(ChatRole.Assistant, L.T("Undone.")));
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
