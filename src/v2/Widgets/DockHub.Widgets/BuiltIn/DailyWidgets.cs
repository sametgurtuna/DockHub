using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;
using DockHub.Core.Settings;

namespace DockHub.Widgets.BuiltIn;

/// <summary>
/// Dice and a wheel of choices (1.x's "chance": dice 1-3 and options, one per line, in settings). A press rolls; the
/// panel spins the wheel and edits the choices.
/// </summary>
public sealed class ChanceWidget : Widget
{
    private static readonly string[] Faces = ["⚀", "⚁", "⚂", "⚃", "⚄", "⚅"];
    private int[] _dice = [];
    private string? _pick;
    private string _last = "";

    private int DiceCount => Math.Clamp(Context.Settings.GetInt("dice", 1), 1, 3);

    /// <summary>The wheel's choices: lines (or commas) of the setting, at most 12.</summary>
    public static List<string> Options(string? text) =>
        [.. (text ?? "").Split(text?.Contains('\n') == true ? ['\n'] : [',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(12)];

    public override void Start()
    {
        _dice = [.. Enumerable.Repeat(6, DiceCount)];
        Render();
    }

    public override void OnAction(string action)
    {
        switch (action)
        {
            case "roll":
                _dice = [.. Enumerable.Range(0, DiceCount).Select(_ => Random.Shared.Next(1, 7))];
                _last = _dice.Length == 1 ? _dice[0].ToString(CultureInfo.InvariantCulture) : $"{string.Join(" + ", _dice)} = {_dice.Sum()}";
                break;
            case "spin":
                var options = Options(Context.Settings.GetString("options"));
                if (options.Count == 0) options = [T("Yes", "Evet"), T("No", "Hayır")];
                _pick = options[Random.Shared.Next(options.Count)];
                _last = _pick;
                break;
            default:
                if (action.StartsWith("dice:", StringComparison.Ordinal) && int.TryParse(action[5..], CultureInfo.InvariantCulture, out int n))
                {
                    Context.Settings["dice"] = Math.Clamp(n, 1, 3);
                    Context.SaveSettings();
                    _dice = [.. Enumerable.Repeat(6, DiceCount)];
                }
                break;
        }
        Render();
    }

    public override void OnInput(string action, string text)
    {
        if (action != "options") return;
        Context.Settings["options"] = string.Join("\n", Options(text.Contains(',') ? text.Replace(',', '\n') : text));
        Context.SaveSettings();
        _pick = null;
        Render();
    }

    private void Render()
    {
        string faces = string.Concat(_dice.Select(d => Faces[Math.Clamp(d, 1, 6) - 1]));
        var view = Context.Variant == "text" && !Context.Globals.Compact
            ? View.Row(6, View.Button("roll", View.Text(faces, "title", "accent")),
                View.Button(View.OpenPanel, View.Text(_last.Length > 0 ? Ui.Short(_last, 14) : T("Roll", "At"), "body")))
            : View.Button("roll", View.Text(faces, _dice.Length > 2 ? "body" : "title", "accent"));
        var options = Options(Context.Settings.GetString("options"));
        var panel = Ui.Panel(10,
            Ui.Header(T("Dice and wheel", "Zar ve çark")),
            View.Row(12, View.Text(faces, "display", "accent"), _dice.Length > 1 && _last.Length > 0 && _pick is null ? View.Text("= " + _dice.Sum(), "title") : null),
            View.Row(8, Ui.Action("roll", Ui.Dice, T("Roll", "At"), "accent"),
                Ui.Chips(new[] { 1, 2, 3 }.Select(n => Ui.Chip("dice:" + n, n == 1 ? T("1 die", "1 zar") : T($"{n} dice", $"{n} zar"), n == DiceCount)))),
            View.Text(T("Wheel", "Çark"), "caption", "dim"),
            _pick is not null ? View.Text("🎯 " + _pick, "title", "good") : null,
            options.Count > 0 ? View.Wrap(string.Join(" · ", options), "dim") : null,
            Ui.Action("spin", Ui.Reset, T("Spin", "Çevir"), "accent"),
            View.Input("options", "", T("Choices, separated by commas", "Seçenekler, virgülle ayırın")));
        Context.Show(view, Context.Variant == "text" && !Context.Globals.Compact ? 120 : Math.Max(44, 14 + faces.Length * 13), panel);
    }
}

/// <summary>
/// Glasses of water today against a goal. The count is 1.x's (data file "hydration": date, count, lastEvent), its
/// goal and glass size this widget's settings (dailyGoal, glassMl, intervalMinutes).
/// </summary>
public sealed class HydrationWidget : Widget
{
    private JsonObject _state = [];

    private int Goal => Math.Clamp(Context.Settings.GetInt("dailyGoal", 8), 1, 30);
    private int GlassMl => Math.Clamp(Context.Settings.GetInt("glassMl", 250), 50, 2000);
    private int Interval => Math.Clamp(Context.Settings.GetInt("intervalMinutes", 60), 5, 600);

    private int Count => Ui.Str(_state, "date") == Ui.Today ? Ui.Int(_state, "count", 0) : 0;

    private DateTime? Last => DateTime.TryParse(Ui.Str(_state, "lastEvent"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) && t > DateTime.MinValue.AddDays(1) ? t : null;

    public override void Start()
    {
        _state = Context.LoadData("hydration");
        Render();
        Context.Every(TimeSpan.FromMinutes(1), () =>
        {
            _state = Context.LoadData("hydration");
            Render();
        });
    }

    public override void OnAction(string action)
    {
        _state = Context.LoadData("hydration");
        int count = Count;
        if (action == "add") count = Math.Min(count + 1, 99);
        else if (action == "undo") count = Math.Max(0, count - 1);
        else if (action.StartsWith("goal:", StringComparison.Ordinal) && int.TryParse(action[5..], CultureInfo.InvariantCulture, out int goal))
        {
            Context.Settings["dailyGoal"] = Math.Clamp(goal, 1, 30);
            Context.SaveSettings();
            Render();
            return;
        }
        else return;
        _state["date"] = Ui.Today;
        _state["count"] = count;
        _state["lastEvent"] = DateTime.Now.ToString("o", CultureInfo.InvariantCulture);
        Context.SaveData(_state, "hydration");
        Render();
    }

    private void Render()
    {
        int count = Count, goal = Goal;
        double share = (double)count / goal;
        string tone = count >= goal ? "good" : "cyan";
        var next = (Last ?? DateTime.Now) + TimeSpan.FromMinutes(Interval) - DateTime.Now;
        string counted = $"{count}/{goal}";
        JsonObject view = Context.Globals.Compact
            ? View.Button("add", View.Ring(share, 34, tone, View.Text(counted, "caption")))
            : Context.Variant == "timer"
                ? View.Row(6, View.Button("add", View.Glyph(0xEB42, 20, "cyan")),
                    View.Button(View.OpenPanel, View.Lines(View.Text(next > TimeSpan.Zero ? Ui.Span(next, Context.Globals.Code) : T("Now", "Şimdi"), "body"), View.Text(counted, "caption", "dim"))))
                : View.Row(6, View.Button("add", View.Ring(share, 32, tone, View.Glyph(0xEB42, 13, tone))),
                    View.Button(View.OpenPanel, View.Lines(View.Row(1, View.Text(count.ToString(CultureInfo.InvariantCulture), "title"), View.Text("/" + goal, "body", "dim")), View.Text(T("glasses", "bardak"), "caption", "dim"))));
        double liters = count * GlassMl / 1000.0;
        var panel = Ui.Panel(10,
            Ui.Header(T("Water", "Su"), T($"{count} of {goal} glasses, {liters:0.##} L", $"{goal} bardağın {count} tanesi, {liters:0.##} L")),
            View.Row(12, View.Ring(share, 56, tone, View.Glyph(0xEB42, 22, tone)),
                count >= goal ? View.Text(T("Goal reached", "Hedefe ulaşıldı"), "title", "good") : View.Text(T($"{goal - count} to go", $"{goal - count} kaldı"), "title")),
            View.Row(8, Ui.Action("add", Ui.Add, T("A glass", "Bir bardak"), "accent"), Ui.Action("undo", Ui.Undo, T("Undo", "Geri al"))),
            View.Text(T("Daily goal", "Günlük hedef"), "caption", "dim"),
            Ui.Chips(new[] { 6, 8, 10, 12 }.Select(g => Ui.Chip("goal:" + g, g.ToString(CultureInfo.InvariantCulture), g == goal))));
        Context.Show(view, Context.Globals.Compact ? 44 : Context.Variant == "timer" ? 96 : 92, panel);
    }
}

/// <summary>A sticky note (1.x's data file "notes-&lt;id&gt;": text, updatedAt). The panel adds lines and removes them.</summary>
public sealed class NotesWidget : Widget
{
    private JsonObject _data = [];

    private List<string> Lines => [.. (Ui.Str(_data, "text") ?? "").Replace("\r", "").Split('\n')];

    public override void Start()
    {
        _data = Context.LoadData();
        Render();
    }

    /// <summary>The paper's color, 1.x's setting "color".</summary>
    private string Color => (Ui.Str(Context.Settings, "color") ?? "yellow").ToLowerInvariant() is var c && c == "red" ? "pink" : c;

    private static readonly string[] Colors = ["Yellow", "Orange", "Red", "Purple", "Blue", "Green"];

    private void Save(IEnumerable<string> lines)
    {
        _data["text"] = string.Join("\n", lines).Trim('\n');
        _data["updatedAt"] = DateTime.Now.ToString("o", CultureInfo.InvariantCulture);
        Context.SaveData(_data);
        Render();
    }

    public override void OnAction(string action)
    {
        _data = Context.LoadData();
        var lines = Lines;
        if (action.StartsWith("color:", StringComparison.Ordinal) && Colors.Contains(action[6..]))
        {
            Context.Settings["color"] = action[6..];
            Context.SaveSettings();
            Render();
        }
        else if (action == "clear") Save([]);
        else if (action.StartsWith("del:", StringComparison.Ordinal) && int.TryParse(action[4..], CultureInfo.InvariantCulture, out int i) && i >= 0 && i < lines.Count)
        {
            lines.RemoveAt(i);
            Save(lines);
        }
    }

    public override void OnInput(string action, string text)
    {
        if (action != "add" || text.Trim().Length == 0) return;
        _data = Context.LoadData();
        var lines = Lines.Where(l => l.Length > 0).ToList();
        lines.Add(text.Trim());
        Save(lines);
    }

    private void Render()
    {
        var lines = Lines.Where(l => l.Trim().Length > 0).ToList();
        string first = lines.FirstOrDefault() ?? T("Sticky note", "Yapışkan not");
        var view = Context.Globals.Compact
            ? View.Paper(Color, View.Button(View.OpenPanel, View.Glyph(Ui.Edit, 18)))
            : View.Paper(Color, View.Button(View.OpenPanel, View.Lines(
                View.Text(Ui.Short(first, 24), "body"), View.Text(lines.Count > 1 ? Ui.Short(lines[1], 28) : T("Click to write", "Yazmak için tıklayın"), "caption", "dim"))));
        var all = Lines;
        var rows = all.Select((line, i) => (line, i)).Where(p => p.line.Trim().Length > 0).Take(24)
            .Select(p => View.Row(6, View.Wrap(Ui.Short(p.line, 300)), View.Button("del:" + p.i, View.Glyph(Ui.Close, 10, "dim"))));
        var panel = Ui.Panel(8, new JsonObject?[] { Ui.Header(T("Note", "Not")) }
            .Concat(lines.Count == 0 ? [View.Text(T("Nothing written yet.", "Henüz bir şey yazılmadı."), "body", "dim")] : rows)
            .Append(View.Input("add", "", T("Add a line and press Enter", "Bir satır yazıp Enter'a basın")))
            .Append(Ui.Chips(Colors.Select(c => View.Button("color:" + c, View.Glyph(string.Equals(c == "Red" ? "pink" : c, Color, StringComparison.OrdinalIgnoreCase) ? 0xE73E : 0xE91F, 16, c == "Red" ? "pink" : c.ToLowerInvariant())))))
            .Append(lines.Count > 0 ? Ui.Action("clear", Ui.Delete, T("Clear the note", "Notu temizle")) : null));
        Context.Show(view, Context.Globals.Compact ? 44 : 170, panel);
    }
}

/// <summary>
/// A to do list on this PC (1.x's data file "todo-&lt;id&gt;": items [{ id, text, createdAt, due? }]). Ticking a task
/// removes it, as in 1.x; the last one can be brought back.
/// </summary>
public sealed class TodoWidget : Widget
{
    private JsonObject _data = [];
    private JsonObject? _undone;
    private int _undoneAt;

    private JsonArray Items => Ui.Array(_data, "items");

    public override void Start()
    {
        _data = Context.LoadData();
        Render();
        Context.Every(TimeSpan.FromMinutes(1), () =>
        {
            _data = Context.LoadData();
            Render();
        });
    }

    public override void OnAction(string action)
    {
        _data = Context.LoadData();
        var items = Items;
        if (action.StartsWith("done:", StringComparison.Ordinal))
        {
            string id = action[5..];
            for (int i = 0; i < items.Count; i++)
                if (items[i] is JsonObject task && Ui.Str(task, "id") == id)
                {
                    _undone = (JsonObject)task.DeepClone();
                    _undoneAt = i;
                    items.RemoveAt(i);
                    Context.SaveData(_data);
                    break;
                }
        }
        else if (action == "undo" && _undone is not null)
        {
            items.Insert(Math.Min(_undoneAt, items.Count), _undone);
            _undone = null;
            Context.SaveData(_data);
        }
        Render();
    }

    public override void OnInput(string action, string text)
    {
        if (action != "add" || text.Trim().Length == 0) return;
        _data = Context.LoadData();
        Items.Add(new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString("N"),
            ["text"] = Ui.Short(text.Trim(), 200),
            ["createdAt"] = DateTime.Now.ToString("o", CultureInfo.InvariantCulture),
        });
        Context.SaveData(_data);
        Render();
    }

    private string? DueText(JsonObject task)
    {
        if (!DateTime.TryParse(Ui.Str(task, "due"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var due)) return null;
        string day = due.Date == DateTime.Today ? T("Today", "Bugün") : due.Date == DateTime.Today.AddDays(1) ? T("Tomorrow", "Yarın") : due.ToString("d MMM", CultureInfo.CurrentCulture);
        return due.TimeOfDay == TimeSpan.Zero ? day : day + " " + due.ToString("t", CultureInfo.CurrentCulture);
    }

    private void Render()
    {
        var tasks = Items.OfType<JsonObject>().Where(t => (Ui.Str(t, "text") ?? "").Trim().Length > 0).ToList();
        string count = tasks.Count.ToString(CultureInfo.InvariantCulture);
        var view = Context.Globals.Compact || Context.Variant == "count"
            ? View.Button(View.OpenPanel, View.Column(0, View.Text(count, "title", tasks.Count > 0 ? "accent" : "dim"), View.Text(T("to do", "yapılacak"), "caption", "dim")))
            : View.Button(View.OpenPanel, View.Row(8, View.Glyph(Ui.Box, 14, "accent"),
                View.Lines(View.Text(tasks.Count > 0 ? Ui.Short(Ui.Str(tasks[0], "text")!, 22) : T("All done", "Hepsi bitti"), "body"),
                    View.Text(tasks.Count > 1 ? T($"{tasks.Count - 1} more", $"{tasks.Count - 1} tane daha") : T("To do", "Yapılacaklar"), "caption", "dim"))));
        var rows = tasks.Take(20).Select(task => View.Row(8,
            View.Button("done:" + Ui.Str(task, "id"), View.Glyph(Ui.Box, 16, "accent")),
            Ui.Panel(0, View.Wrap(Ui.Short(Ui.Str(task, "text")!, 200)), DueText(task) is { } due ? View.Text(due, "caption", "warn") : null)));
        var panel = Ui.Panel(8, new JsonObject?[] { Ui.Header(T("To do", "Yapılacaklar"), tasks.Count == 0 ? T("Nothing left", "Bir şey kalmadı") : T($"{tasks.Count} open", $"{tasks.Count} açık")) }
            .Concat(rows)
            .Append(_undone is not null ? Ui.Action("undo", Ui.Undo, T("Bring back ", "Geri getir: ") + Ui.Short(Ui.Str(_undone, "text") ?? "", 24)) : null)
            .Append(View.Input("add", "", T("Add a task and press Enter", "Bir görev yazıp Enter'a basın"))));
        Context.Show(view, Context.Globals.Compact || Context.Variant == "count" ? 56 : 160, panel);
    }
}

/// <summary>
/// Daily habits (1.x's data file "habits-&lt;id&gt;": habits [{ id, name, done: [yyyy-MM-dd] }]). Rings fill with the
/// last seven days; the panel ticks today, shows streaks and adds or removes habits.
/// </summary>
public sealed class HabitsWidget : Widget
{
    private JsonObject _data = [];

    private JsonArray Habits => Ui.Array(_data, "habits");

    public override void Start()
    {
        _data = Context.LoadData();
        Render();
        // The day turns at midnight: the ticks start over.
        Context.Every(TimeSpan.FromMinutes(5), Render);
    }

    private static HashSet<DateOnly> Days(JsonObject habit)
        => [.. Ui.Array(habit, "done").OfType<JsonValue>().Select(v => v.TryGetValue(out string? s) ? Ui.Day(s) : null).OfType<DateOnly>()];

    /// <summary>Days in a row up to today (or yesterday, while today isn't ticked yet).</summary>
    public static int Streak(HashSet<DateOnly> days, DateOnly today)
    {
        var day = days.Contains(today) ? today : today.AddDays(-1);
        int streak = 0;
        while (days.Contains(day))
        {
            streak++;
            day = day.AddDays(-1);
        }
        return streak;
    }

    public override void OnAction(string action)
    {
        _data = Context.LoadData();
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (action.StartsWith("tick:", StringComparison.Ordinal) && Find(action[5..]) is { } habit)
        {
            var done = Ui.Array(habit, "done");
            string key = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var existing = done.FirstOrDefault(v => v is JsonValue j && j.TryGetValue(out string? s) && s == key);
            if (existing is not null) done.Remove(existing);
            else done.Add(key);
            // A year is enough for the streaks and the rings.
            var old = done.Where(v => v is JsonValue j && j.TryGetValue(out string? s) && Ui.Day(s) is { } d && d < today.AddDays(-400)).ToList();
            foreach (var o in old) done.Remove(o);
            Context.SaveData(_data);
        }
        else if (action.StartsWith("del:", StringComparison.Ordinal) && Find(action[4..]) is { } gone)
        {
            Habits.Remove(gone);
            Context.SaveData(_data);
        }
        Render();
    }

    public override void OnInput(string action, string text)
    {
        if (action != "add" || text.Trim().Length == 0) return;
        _data = Context.LoadData();
        if (Habits.Count >= 12) return;
        Habits.Add(new JsonObject { ["id"] = Ui.NewId(), ["name"] = Ui.Short(text.Trim(), 40), ["done"] = new JsonArray() });
        Context.SaveData(_data);
        Render();
    }

    private JsonObject? Find(string id) => Habits.OfType<JsonObject>().FirstOrDefault(h => Ui.Str(h, "id") == id);

    private void Render()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var habits = Habits.OfType<JsonObject>().Select(h => (Id: Ui.Str(h, "id") ?? "", Name: Ui.Str(h, "name") ?? "", Days: Days(h))).Where(h => h.Id.Length > 0).ToList();
        double Week(HashSet<DateOnly> days) => Enumerable.Range(0, 7).Count(i => days.Contains(today.AddDays(-i))) / 7.0;
        int doneToday = habits.Count(h => h.Days.Contains(today));
        string[] tones = ["accent", "good", "warn"];

        JsonObject view;
        double width;
        if (habits.Count == 0)
        {
            view = View.Button(View.OpenPanel, View.Glyph(Ui.Checked, 18, "accent"));
            width = 44;
        }
        else if (Context.Variant == "list" && !Context.Globals.Compact)
        {
            view = View.Button(View.OpenPanel, View.Stack("v", 1, habits.Take(3).Select(h =>
                View.Row(4, View.Glyph(h.Days.Contains(today) ? Ui.Checked : Ui.Box, 10, h.Days.Contains(today) ? "good" : "dim"), View.Text(Ui.Short(h.Name, 12), "caption"))), "start"));
            width = 110;
        }
        else
        {
            var shown = habits.Take(Context.Globals.Compact ? 1 : 3).ToList();
            view = View.Button(View.OpenPanel, View.Row(4, [.. shown.Select((h, i) => View.Ring(Week(h.Days), 26, h.Days.Contains(today) ? "good" : tones[i % 3],
                View.Text(h.Days.Contains(today) ? "✓" : Ui.Short(h.Name, 1).ToUpperInvariant(), "caption")))]));
            width = Context.Globals.Compact ? 44 : 16 + shown.Count * 30;
        }

        var rows = habits.Select(h =>
        {
            bool done = h.Days.Contains(today);
            int streak = Streak(h.Days, today);
            string week = string.Concat(Enumerable.Range(0, 7).Reverse().Select(i => h.Days.Contains(today.AddDays(-i)) ? "●" : "○"));
            return View.Row(8,
                View.Button("tick:" + h.Id, View.Glyph(done ? Ui.Checked : Ui.Box, 18, done ? "good" : "accent")),
                Ui.Panel(0, View.Text(Ui.Short(h.Name, 30), "body"), View.Text(week + (streak > 1 ? T($"  {streak} days in a row", $"  {streak} gün üst üste") : ""), "caption", "dim")),
                View.Button("del:" + h.Id, View.Glyph(Ui.Close, 10, "dim")));
        });
        var panel = Ui.Panel(8, new JsonObject?[] { Ui.Header(T("Habits", "Alışkanlıklar"), habits.Count == 0 ? null : T($"{doneToday} of {habits.Count} done today", $"Bugün {habits.Count} alışkanlığın {doneToday} tanesi tamam")) }
            .Concat(rows)
            .Append(habits.Count < 12 ? View.Input("add", "", T("New habit, e.g. Read 20 pages", "Yeni alışkanlık, ör. 20 sayfa oku")) : null));
        Context.Show(view, width, panel);
    }
}

/// <summary>
/// Days until events (1.x's data file "event-countdown-&lt;id&gt;": events [{ id, name, date, added, emoji, color }]).
/// The panel adds one as "Name 2027-07-01" (or 1.7.2027) and removes them.
/// </summary>
public sealed class EventCountdownWidget : Widget
{
    private JsonObject _data = [];

    private JsonArray Events => Ui.Array(_data, "events");

    public override void Start()
    {
        _data = Context.LoadData();
        Render();
        Context.Every(TimeSpan.FromMinutes(10), Render);
    }

    /// <summary>"Holiday 2027-07-01", "Holiday 1.7.2027", "Holiday 07/01/2027": the name and the day at the end.</summary>
    public static (string Name, DateOnly Day)? Parse(string text, CultureInfo culture)
    {
        text = text.Trim();
        int space = text.LastIndexOf(' ');
        if (space <= 0) return null;
        string name = text[..space].Trim(), date = text[(space + 1)..];
        string[] formats = ["yyyy-MM-dd", "d.M.yyyy", "d/M/yyyy", "d-M-yyyy"];
        if (DateOnly.TryParseExact(date, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            || DateOnly.TryParse(date, culture, DateTimeStyles.None, out day))
            return name.Length > 0 ? (Ui.Short(name, 40), day) : null;
        return null;
    }

    public override void OnAction(string action)
    {
        if (!action.StartsWith("del:", StringComparison.Ordinal)) return;
        _data = Context.LoadData();
        if (Events.OfType<JsonObject>().FirstOrDefault(e => Ui.Str(e, "id") == action[4..]) is { } gone)
        {
            Events.Remove(gone);
            Context.SaveData(_data);
        }
        Render();
    }

    public override void OnInput(string action, string text)
    {
        if (action != "add" || Parse(text, CultureInfo.CurrentCulture) is not { } parsed) return;
        _data = Context.LoadData();
        if (Events.Count >= 20) return;
        Events.Add(new JsonObject
        {
            ["id"] = Ui.NewId(),
            ["name"] = parsed.Name,
            ["date"] = parsed.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["added"] = Ui.Today,
            ["emoji"] = "🎉",
            ["color"] = 0,
        });
        Context.SaveData(_data);
        Render();
    }

    private string Days(int days) => days switch
    {
        0 => T("Today", "Bugün"),
        1 => T("Tomorrow", "Yarın"),
        < 0 => T($"{-days} days ago", $"{-days} gün önce"),
        _ => T($"{days} days", $"{days} gün"),
    };

    private void Render()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var events = Events.OfType<JsonObject>()
            .Select(e => (Id: Ui.Str(e, "id") ?? "", Name: Ui.Str(e, "name") ?? "", Emoji: Ui.Str(e, "emoji") ?? "📅", Day: Ui.Day(Ui.Str(e, "date")), Added: Ui.Day(Ui.Str(e, "added"))))
            .Where(e => e.Day is not null && e.Id.Length > 0)
            .Select(e => (e.Id, e.Name, e.Emoji, Day: e.Day!.Value, Added: e.Added ?? today, Left: e.Day!.Value.DayNumber - today.DayNumber))
            .OrderBy(e => e.Left < 0 ? 1 : 0).ThenBy(e => Math.Abs(e.Left)).ToList();
        var next = events.FirstOrDefault(e => e.Left >= 0);

        JsonObject view;
        if (next.Id is null)
            view = View.Button(View.OpenPanel, View.Glyph(Ui.Calendar, 18, "accent"));
        else
        {
            double total = Math.Max(1, next.Day.DayNumber - next.Added.DayNumber);
            double share = 1 - next.Left / total;
            view = Context.Variant == "ring" || Context.Globals.Compact
                ? View.Button(View.OpenPanel, View.Ring(share, 36, next.Left == 0 ? "good" : "accent", View.Text(next.Left == 0 ? next.Emoji : next.Left.ToString(CultureInfo.InvariantCulture), "caption")))
                : View.Button(View.OpenPanel, View.Row(6, View.Text(next.Emoji, "title"),
                    View.Lines(View.Text(Days(next.Left), "body", next.Left == 0 ? "good" : "default"), View.Text(Ui.Short(next.Name, 16), "caption", "dim"))));
        }
        var rows = events.Select(e => View.Row(8,
            View.Text(e.Emoji, "title"),
            Ui.Panel(0, View.Text(Ui.Short(e.Name, 30), "body"), View.Text(e.Day.ToString("d MMM yyyy", CultureInfo.CurrentCulture), "caption", "dim")),
            View.Text(Days(e.Left), "body", e.Left == 0 ? "good" : e.Left < 0 ? "dim" : "accent"),
            View.Button("del:" + e.Id, View.Glyph(Ui.Close, 10, "dim"))));
        var panel = Ui.Panel(8, new JsonObject?[] { Ui.Header(T("Event countdown", "Etkinlik sayacı")) }
            .Concat(events.Count == 0 ? [View.Text(T("No events yet.", "Henüz etkinlik yok."), "body", "dim")] : rows)
            .Append(View.Input("add", "", T("Name and date, e.g. Holiday 2027-07-01", "Ad ve tarih, ör. Tatil 1.7.2027"))));
        Context.Show(view, next.Id is null ? 44 : Context.Variant == "ring" || Context.Globals.Compact ? 48 : 110, panel);
    }
}
