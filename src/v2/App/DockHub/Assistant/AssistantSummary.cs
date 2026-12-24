using System.Text.Json;
using System.Text.Json.Nodes;
using DockHub.Core.Assistant;
using DockHub.Core.Diagnostics;
using DockHub.Core.Hosting;
using DockHub.Core.Settings;
using DockHub.Notifications;
using Microsoft.UI.Dispatching;

namespace DockHub.Assistant;

/// <summary>
/// 1.x's morning summary (off by default, like the assistant): at the chosen time, or once DockHub runs later that
/// day, the assistant writes a few sentences from today's calendar, to-dos, weather and reminders. The widgets say what
/// they know (WidgetProtocol.Facts); only that goes to the chosen provider. UI thread.
/// </summary>
internal sealed class AssistantSummary
{
    private static readonly TimeSpan FactsLimit = TimeSpan.FromSeconds(45);

    private readonly AppHost _host;
    private readonly DispatcherQueueTimer _minute;
    private readonly string _file = Path.Combine(Program.Paths.Data, "assistant-summary.json");
    private TaskCompletionSource<WidgetFactsEvent>? _facts;
    private JsonObject? _state;
    private bool _busy;

    public AssistantSummary(AppHost host)
    {
        _host = host;
        _minute = host.Ui.CreateTimer();
        _minute.Interval = TimeSpan.FromMinutes(1);
        _minute.Tick += (_, _) => Check();
    }

    private static readonly WidgetFactsEvent Nothing = new([], [], null, [], []);

    private bool Wanted => _host.Shared.AssistantEnabled && _host.Shared.AssistantDailySummary;

    /// <summary>1.x's data file: lastShown and lastText.</summary>
    private JsonObject State => _state ??= Load();

    private JsonObject Load()
    {
        try
        {
            if (File.Exists(_file) && JsonNode.Parse(File.ReadAllText(_file)) is JsonObject saved) return saved;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Warn("daily summary not read: " + e.Message);
        }
        return [];
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            string temp = _file + ".tmp";
            File.WriteAllText(temp, State.ToJsonString());
            File.Move(temp, _file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn("daily summary not saved: " + e.Message);
        }
    }

    /// <summary>Looks once a minute while it is on; nothing runs while it is off.</summary>
    public void Sync()
    {
        if (Wanted) _minute.Start();
        else _minute.Stop();
    }

    public void Stop() => _minute.Stop();

    private void Check()
    {
        if (!Wanted || _busy) return;
        DateTime? last = State["lastShown"] is JsonValue v && v.TryGetValue(out DateTime shown) ? shown : null;
        if (AssistantLogic.SummaryDue(DateTime.Now, _host.Shared.AssistantSummaryTime, last)) _ = ShowAsync(manual: false);
    }

    /// <summary>What the widgets know about today.</summary>
    public void OnFacts(WidgetFactsEvent facts) => _facts?.TrySetResult(facts);

    public async Task<WidgetFactsEvent> FactsAsync()
    {
        var asked = new TaskCompletionSource<WidgetFactsEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        _facts = asked;
        _host.Widgets.AskFacts(_host.Shared.AssistantSummaryNews);
        // No widget process, or one that doesn't answer: nothing is known.
        return await Task.WhenAny(asked.Task, Task.Delay(FactsLimit)) == asked.Task ? await asked.Task : Nothing;
    }

    /// <summary>Writes and shows it now; what went wrong, for the settings page, or null.</summary>
    public async Task<string?> ShowAsync(bool manual)
    {
        if (_busy) return null;
        if (_host.Assistant.NotReady() is { } reason) return manual ? reason : null;
        _busy = true;
        try
        {
            // The day is marked first: a failure isn't tried again every minute.
            State["lastShown"] = DateTime.Now;
            Save();
            var facts = await FactsAsync();
            if (facts.Empty) return Strings.L("Add a calendar, to-do, weather or reminders widget first: the summary is written from them.");
            string request = AssistantLogic.SummaryRequest(DateTime.Now, Strings.Code, facts.Calendar, facts.Todos, facts.Weather, facts.Reminders, facts.Headlines);
            string? text = await _host.Assistant.CompleteAsync("You write short, warm daily summaries for a dock app. No markdown.", request);
            if (text is null) return Strings.L("The summary couldn't be written. Check Settings › Assistant.");
            State["lastText"] = text;
            Save();
            Show(text);
            return null;
        }
        catch (Exception e)
        {
            Log.Error("daily summary", e);
            return e.Message;
        }
        finally
        {
            _busy = false;
        }
    }

    private void Show(string text)
    {
        string title = Strings.L("Your day");
        // Focus mode: kept in the notification center, and the notch says so when focus ends.
        if (_host.FocusIfStarted is { HoldsNotifications: true } focus)
        {
            _host.Notifications.AddOwn(title, text);
            focus.Hold(title);
            return;
        }
        Notifier.Show(_host, title, text);
        if (!_host.Notifications.DoNotDisturb)
            _host.Notch?.ShowMessage("\uE706", title, text.ReplaceLineEndings(" "), new Notch.NotchAction(Strings.L("Read it"), () => NotificationCenterWindow.Open(_host)));
    }
}
