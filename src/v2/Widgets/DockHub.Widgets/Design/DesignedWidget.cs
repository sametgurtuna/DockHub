using System.Text.Json.Nodes;
using DockHub.Core.Designer;
using DockHub.Core.Protocol;
using DockHub.Widgets.BuiltIn;

namespace DockHub.Widgets.Design;

/// <summary>
/// A widget made in the designer (or installed from the store): its design is in its settings ("design"). It reads
/// the design's address every few minutes, keeps the numbers of spark lines in its data file, and draws the lines.
/// </summary>
public sealed class DesignedWidget : Widget
{
    private const int KeepPoints = 30;

    private WidgetDesign? _design;
    private string? _error;
    private JsonNode? _data;
    private DateTime? _readAt;
    private readonly Dictionary<int, List<double>> _history = [];
    private bool _reading;

    public override void Start()
    {
        // Added from a menu, with nothing designed yet: the starting design (a clock) until one is made.
        _design = Context.Settings["design"] is null ? WidgetDesign.Blank : WidgetDesign.From(Context.Settings["design"], out _error);
        if (_design is null)
        {
            Context.Show(View.Text(T("Invalid", "Geçersiz"), "caption", "warn"), 48,
                Ui.Panel(8, Ui.Header(T("Designed widget", "Tasarlanan widget")), View.Wrap(_error ?? "")));
            return;
        }
        var saved = Context.LoadData();
        if (saved["history"] is JsonObject history)
            foreach (var (key, values) in history)
                if (int.TryParse(key, out int line) && values is JsonArray list)
                    _history[line] = [.. list.Select(v => v is JsonValue jv && jv.TryGetValue(out double d) ? d : double.NaN).Where(double.IsFinite).TakeLast(KeepPoints)];
        Render();
        // The clock in templates moves; a design without one costs a cheap redraw that sends nothing new.
        Context.Every(TimeSpan.FromSeconds(30), () => Render());
        if (_design.Url is not null)
        {
            Read();
            Context.Every(TimeSpan.FromMinutes(_design.Minutes), () => Read());
        }
    }

    public override void OnAction(string action)
    {
        if (action == "refresh") Read(force: true);
    }

    private void Read(bool force = false)
    {
        if (_design?.Url is not { } url || _reading) return;
        _reading = true;
        var keep = force ? TimeSpan.Zero : TimeSpan.FromMinutes(Math.Max(1, _design.Minutes - 1));
        Context.Run(() => Net.Json(url, keep), root =>
        {
            _reading = false;
            _data = root;
            _error = null;
            _readAt = DateTime.Now;
            Remember();
            Render();
        }, e =>
        {
            _reading = false;
            _error = e.Message;
            Render();
        });
    }

    /// <summary>Each spark line's number, kept over time.</summary>
    private void Remember()
    {
        if (_design is null) return;
        bool changed = false;
        for (int i = 0; i < _design.Lines.Count; i++)
        {
            if (_design.Lines[i].Kind != "spark" || DesignView.Number(_design.Lines[i].Text, _data, DateTime.Now) is not double n) continue;
            var list = _history.TryGetValue(i, out var l) ? l : _history[i] = [];
            list.Add(n);
            if (list.Count > KeepPoints) list.RemoveRange(0, list.Count - KeepPoints);
            changed = true;
        }
        if (!changed) return;
        var history = new JsonObject();
        foreach (var (line, values) in _history) history[line.ToString(System.Globalization.CultureInfo.InvariantCulture)] = new JsonArray([.. values.Select(v => (JsonNode)v)]);
        Context.SaveData(new JsonObject { ["history"] = history });
    }

    private void Render()
    {
        if (_design is null) return;
        string? status = _error is not null
            ? T("Couldn't read: ", "Okunamadı: ") + _error
            : _readAt is { } at ? T("Read at ", "Okunma: ") + at.ToString("t") : _design.Url is null ? null : T("Reading…", "Okunuyor…");
        var (view, width, panel) = DesignView.Build(_design, _data, _history.ToDictionary(p => p.Key, p => (IReadOnlyList<double>)p.Value), DateTime.Now, status, T("Refresh", "Yenile"),
            compact: Context.Globals.Compact);
        Context.Show(view, width, panel);
    }
}
