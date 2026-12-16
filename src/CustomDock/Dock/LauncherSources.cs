using System.Globalization;
using System.Windows;
using CustomDock.Core;
using CustomDock.Native;
using CustomDock.Services;

namespace CustomDock.Dock;

/// <summary>Results the launcher gets right away while typing (apps, settings, commands, unit conversion...).</summary>
public interface ILauncherSource
{
    /// <summary>Whether it has results before anything is typed.</summary>
    bool WhenEmpty { get; }

    IEnumerable<LauncherResult> Results(string query);
}

/// <summary>
/// Results that take a while (files, exchange rates): asked once typing pauses, cancelled by the next keystroke. Each
/// result carries its own <see cref="LauncherResult.Score"/>.
/// </summary>
public interface IAsyncLauncherSource
{
    Task<IReadOnlyList<LauncherResult>> SearchAsync(string query, CancellationToken token);
}

/// <summary>A source made of a function (the launcher's lists of apps, pages and commands).</summary>
public sealed class LauncherSource(Func<IEnumerable<LauncherResult>> results, bool whenEmpty = false) : ILauncherSource
{
    public bool WhenEmpty => whenEmpty;

    public IEnumerable<LauncherResult> Results(string query) => results();
}

/// <summary>"10 km to mi", "20 c in f", "5 GB kaç MB": the converted value; Enter copies it.</summary>
public sealed class UnitSource : ILauncherSource
{
    public bool WhenEmpty => false;

    public IEnumerable<LauncherResult> Results(string query)
    {
        if (LauncherUnits.TryConvert(query) is not { } conversion) yield break;
        string value = LauncherUnits.Format(conversion.Value);
        string amount = LauncherUnits.Format(LauncherUnits.Parse(query)!.Amount);
        yield return new LauncherResult
        {
            Title = $"{amount} {conversion.From.Symbol} = {value} {conversion.To.Symbol}",
            Subtitle = L.T("Press Enter to copy the result"),
            Glyph = "\uE8EF",
            Score = 1000,
            Run = _ => Clipboard.SetText(value),
        };
    }
}

/// <summary>
/// "todo süt al yarın 18:00" adds a task to the To do widget (with a reminder when it has a time), "not ..." adds a line
/// to the sticky note used last. The row says what will happen before Enter.
/// </summary>
public static class QuickEntrySource
{
    public static IEnumerable<LauncherResult> Results(string query)
    {
        if (QuickEntryParser.Parse(query, DateTime.Now) is not { } entry) yield break;
        if (entry.Kind == QuickEntryKind.Note)
        {
            yield return new LauncherResult
            {
                Title = L.T("Note: {0}", entry.Text),
                Subtitle = L.T("Adds a line to your sticky note · Enter"),
                Glyph = "\uE70B",
                Score = 1100,
                Run = _ => Widgets.NotesWidget.AppendFromLauncher(entry.Text),
            };
            yield break;
        }
        string when = entry.Due is { } due ? Describe(due, entry.HasTime) : "";
        yield return new LauncherResult
        {
            Title = when.Length == 0 ? L.T("Task: {0}", entry.Text) : L.T("Task: {0} · {1}", entry.Text, when),
            Subtitle = entry.HasTime ? L.T("Adds it to your to-do list with a reminder · Enter") : L.T("Adds it to your to-do list · Enter"),
            Glyph = "\uE73A",
            Score = 1100,
            Run = _ => Add(entry),
        };
    }

    private static void Add(QuickEntry entry)
    {
        Widgets.TodoWidget.AddFromLauncher(entry.Text, entry.Due, entry.HasTime);
        if (entry.HasTime && entry.Due is { } due && due > DateTime.Now) AppServices.Reminders.Add(entry.Text, due);
    }

    /// <summary>"today 18:00", "tomorrow", "Friday 9:30", "24 December".</summary>
    public static string Describe(DateTime due, bool hasTime)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var today = DateTime.Today;
        string day = (due.Date - today).Days switch
        {
            0 => L.T("today"),
            1 => L.T("tomorrow"),
            > 1 and < 7 => culture.DateTimeFormat.GetDayName(due.DayOfWeek),
            _ => due.ToString(culture.DateTimeFormat.MonthDayPattern, culture),
        };
        return hasTime ? $"{day} {due.ToString("t", culture)}" : day;
    }
}

/// <summary>
/// "? move the dock to the left": asks the assistant. The answer shows in an assistant widget's panel when one is on a
/// dock, otherwise in the notch, where a change it wants to make waits for Allow.
/// </summary>
public static class AssistantSource
{
    public const char Prefix = '?';

    public static IEnumerable<LauncherResult> Results(string query)
    {
        if (query.Length == 0 || query[0] != Prefix) yield break;
        string question = query[1..].Trim();
        if (Services.AssistantService.NotReady() is { } problem)
        {
            yield return new LauncherResult { Title = L.T("Ask the assistant"), Subtitle = problem, Glyph = "\uE99A", Score = 1200,
                Run = _ => App.Instance.ShowSettings("assistant") };
            yield break;
        }
        if (question.Length == 0)
        {
            yield return new LauncherResult { Title = L.T("Ask the assistant"), Subtitle = L.T("Type your question after the ?"), Glyph = "\uE99A", Score = 1200,
                Run = _ => { } };
            yield break;
        }
        yield return new LauncherResult
        {
            Title = L.T("Ask: {0}", question),
            Subtitle = L.T("The assistant answers in its panel or in the notch · Enter"),
            Glyph = "\uE99A",
            Score = 1200,
            Run = alternate => { var task = AskAsync(question); },
        };
    }

    private static async Task AskAsync(string question)
    {
        var chat = Services.AssistantService.Instance;
        bool inPanel = Widgets.AssistantWidget.OpenOnDock();
        void OnChanged()
        {
            if (chat.Pending is { } pending)
                LiveActivities.Raise(new LiveAlert("\uE99A", L.T("The assistant wants to:"), string.Join("\n", pending.Lines), TimeSpan.FromSeconds(60), new[]
                {
                    new LiveAction("\uE73E", L.T("Allow"), () => chat.Decide(true)),
                    new LiveAction("\uE711", L.T("Don't"), () => chat.Decide(false)),
                }));
        }
        if (!inPanel) chat.Changed += OnChanged;
        try
        {
            await chat.AskAsync(question);
        }
        finally
        {
            chat.Changed -= OnChanged;
        }
        if (inPanel) return;
        string answer = chat.Error ?? chat.Messages.LastOrDefault(m => m.Role == ChatRole.Assistant && m.Text.Length > 0)?.Text ?? "";
        if (answer.Length == 0) return;
        string shown = answer.Length > 280 ? answer[..280] + "…" : answer;
        LiveActivities.Raise(new LiveAlert("\uE99A", L.T("Assistant"), shown, TimeSpan.FromSeconds(20), new[]
        {
            new LiveAction("\uE8C8", L.T("Copy"), () => System.Windows.Clipboard.SetText(answer)),
        }));
    }
}

/// <summary>":heart", ":kalp": emoji by name in the display language or English; Enter copies the emoji.</summary>
public sealed class EmojiSource
{
    public const char Prefix = ':';

    /// <summary>More than the other results: the list scrolls, and many emoji share a word ("heart").</summary>
    public const int MaxResults = 24;

    public static bool IsEmojiQuery(string query) => query.Length > 0 && query[0] == Prefix;

    public static IEnumerable<LauncherResult> Results(string query, int max)
    {
        string term = query.TrimStart(Prefix);
        int score = 1000;
        foreach (var entry in EmojiIndex.Search(EmojiIndex.Entries, term, L.Code, max))
        {
            string emoji = entry.Emoji;
            yield return new LauncherResult
            {
                Title = entry.NameIn(L.Code),
                Subtitle = L.T("Press Enter to copy the emoji"),
                Emoji = emoji,
                Score = score--,
                Run = _ => Clipboard.SetText(emoji),
            };
        }
    }
}

/// <summary>Files and folders from the Windows Search index; Enter opens, Ctrl+Enter shows it in its folder.</summary>
public sealed class FileSource : IAsyncLauncherSource
{
    public async Task<IReadOnlyList<LauncherResult>> SearchAsync(string query, CancellationToken token)
    {
        if (!AppServices.Config.LauncherFileSearch || query.Length < WindowsSearchQuery.MinLength) return Array.Empty<LauncherResult>();
        // A calculation or a conversion is not a file name.
        if (LauncherMath.TryEvaluate(query, out _) || LauncherUnits.Parse(query) is not null) return Array.Empty<LauncherResult>();

        var hits = await FileSearchService.SearchAsync(query, token).ConfigureAwait(true);
        var results = new List<LauncherResult>();
        foreach (var hit in hits)
        {
            string path = hit.Path;
            string folder = Path.GetDirectoryName(path) ?? "";
            // A match in the text only (not in the name) still shows, after the others.
            int score = LauncherMatch.Score(hit.Name, null, query);
            results.Add(new LauncherResult
            {
                Title = hit.Name,
                Subtitle = hit.Modified is { } date ? $"{folder} · {date.ToString("g", CultureInfo.CurrentCulture)}" : folder,
                Glyph = hit.IsFolder ? "\uE8B7" : "\uE8A5",
                Icon = () => ShellIcons.GetIcon(path, 64),
                Score = Math.Max(score, 25) - 20,
                Run = reveal =>
                {
                    if (reveal) LauncherWindow.Open("explorer.exe", $"/select,\"{path}\"");
                    else LauncherWindow.Open(path);
                },
            });
        }
        return results;
    }
}

/// <summary>"100 usd to try", "0.5 btc in eur": the amount at the latest rate; Enter copies it.</summary>
public sealed class CurrencySource : IAsyncLauncherSource
{
    public async Task<IReadOnlyList<LauncherResult>> SearchAsync(string query, CancellationToken token)
    {
        if (LauncherUnits.TryParseCurrency(query, CurrencyConversion.Codes) is not { } request) return Array.Empty<LauncherResult>();
        var (baseCurrency, targets) = CurrencyConversion.Request(request.From, request.To);
        var quotes = await CurrencyService.GetAsync(baseCurrency, targets).ConfigureAwait(true);
        token.ThrowIfCancellationRequested();
        if (CurrencyConversion.Convert(request.Amount, request.From, request.To, quotes) is not { } converted)
            return Array.Empty<LauncherResult>();

        string value = LauncherUnits.Format(converted);
        var date = quotes.Select(q => q.Date).DefaultIfEmpty(DateTime.Today).Min();
        return new[]
        {
            new LauncherResult
            {
                Title = $"{LauncherUnits.Format(request.Amount)} {request.From} = {value} {request.To}",
                Subtitle = L.T("Rate of {0}. Press Enter to copy the result.", date.ToString("d", CultureInfo.CurrentCulture)),
                Glyph = "\uE8C7",
                Score = 1000,
                Run = _ => Clipboard.SetText(value),
            },
        };
    }
}
