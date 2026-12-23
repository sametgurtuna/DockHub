using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using DockHub.UI.Widgets;
using DockHub.Core.Design;
using DockHub.Core.Designer;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DockHub.Settings;

/// <summary>
/// The no-code widget designer and the community store: pick an address, write lines with values from it, see the
/// widget as the dock draws it, then put it on the dock or the Start menu, or copy it as a code to share.
/// </summary>
internal sealed partial class SettingsWindow
{
    private sealed class LineDraft
    {
        public string Kind = "text", Text = "", Style = "body", Tone = "default";
        public double Max = 100;
    }

    private string _dName = Strings.DesignerNewName, _dUrl = "", _dLayout = "column";
    private int _dMinutes = 15;
    private List<LineDraft> _dLines = [new() { Text = "{@time}", Style = "title", Tone = "accent" }];
    private JsonNode? _dData;
    private string? _dStatus;
    private bool _dReading;
    private WidgetView? _dPreview, _dPanelPreview;
    private TextBox? _dFocused;
    private List<StoreEntry>? _store;
    private string? _storeStatus;

    /// <summary>The design as it stands, checked as every design is; null (with why) when it isn't one yet.</summary>
    private WidgetDesign? Draft(out string? error)
    {
        var o = new JsonObject { ["name"] = _dName, ["every"] = _dMinutes, ["layout"] = _dLayout };
        if (_dUrl.Trim().Length > 0) o["url"] = _dUrl.Trim();
        o["lines"] = new JsonArray([.. _dLines.Select(l => (JsonNode)new JsonObject { ["kind"] = l.Kind, ["text"] = l.Text, ["style"] = l.Style, ["tone"] = l.Tone, ["max"] = l.Max })]);
        return WidgetDesign.From(o, out error);
    }

    private void Load(WidgetDesign design)
    {
        _dName = design.Name;
        _dUrl = design.Url ?? "";
        _dMinutes = design.Minutes;
        _dLayout = design.Layout;
        _dLines = [.. design.Lines.Select(l => new LineDraft { Kind = l.Kind, Text = l.Text, Style = l.Style, Tone = l.Tone, Max = l.Max })];
        _dData = null;
        _dStatus = null;
        if (design.Url is not null) ReadDesignUrl();
    }

    /// <summary>Whether the designer can show what it needs (the measurement's check).</summary>
    public string DesignerSummary
    {
        get
        {
            var design = Draft(out string? error);
            string read = _dData is not null ? $"read: {DesignView.Paths(_dData, 200).Count} values" : _dReading ? "reading" : _dStatus is not null ? "problem: " + _dStatus : "nothing read";
            string shown = _dPreview?.Element is { } e ? $"{e.ActualWidth:0}x{e.ActualHeight:0}" : "none";
            return $"design {(design is null ? "invalid: " + error : "ok")}, lines {_dLines.Count}, {read}, preview {shown}, "
                + $"store {(_store is null ? _storeStatus ?? "not read" : _store.Count + " entries")}";
        }
    }

    /// <summary>Opens a design in the designer (the measurement's check, and the store's "Open in designer").</summary>
    public void TryDesign(WidgetDesign design)
    {
        Load(design);
        Show("designer");
        Build();
    }

    private void Designer(StackPanel p)
    {
        p.Children.Add(Header(Strings.PageDesigner));
        p.Children.Add(new TextBlock { Text = Strings.DesignerIntro, TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 0, 0, 12) });

        // Preview first: every change below shows here at once, drawn as the dock draws it.
        _dPreview = new WidgetView(card: true);
        _dPanelPreview = new WidgetView(interactive: false);
        var previews = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24 };
        previews.Children.Add(_kit.Card(new Grid { MinWidth = 60, MinHeight = 44, Children = { _dPreview.Element } }, 12));
        previews.Children.Add(_kit.Card(new Grid { MinWidth = 200, Children = { _dPanelPreview.Element } }, 12));
        p.Children.Add(previews);
        var problem = new TextBlock { Opacity = 0.8, Margin = new Thickness(2, 6, 0, 8), TextWrapping = TextWrapping.Wrap };
        p.Children.Add(problem);

        void Preview()
        {
            var design = Draft(out string? error);
            problem.Text = design is null ? Strings.DesignerProblem(error ?? "") : _dStatus ?? "";
            if (design is null) return;
            var history = new Dictionary<int, IReadOnlyList<double>>();
            for (int i = 0; i < design.Lines.Count; i++)
                if (design.Lines[i].Kind == "spark" && DesignView.Number(design.Lines[i].Text, _dData, DateTime.Now) is double n)
                    history[i] = new[] { n * 0.96, n * 1.02, n * 0.99, n };
            var (view, width, panel) = DesignView.Build(design, _dData, history, DateTime.Now, _dStatus, Strings.Refresh);
            _dPreview.Element.Width = width;
            _dPreview.Show(view, _host.Dock.Palette);
            _dPanelPreview.Show(panel, _host.Dock.Palette);
        }

        p.Children.Add(Row(Strings.DesignerName, null, Live(_dName, 260, v => { _dName = v; Preview(); })));
        var source = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        source.Children.Add(Live(_dUrl, 300, v => _dUrl = v, Strings.DesignerUrlHint));
        source.Children.Add(Button(Strings.DesignerRead, ReadDesignUrl));
        p.Children.Add(Row(Strings.DesignerUrl, Strings.DesignerUrlDetail, source));
        p.Children.Add(Row(Strings.DesignerEvery, null, Choice(_dMinutes, [(5, Strings.Minutes(5)), (15, Strings.Minutes(15)), (30, Strings.Minutes(30)), (60, Strings.Hours(1)), (180, Strings.Hours(3)), (1440, Strings.Hours(24))],
            v => { _dMinutes = v; Preview(); })));
        p.Children.Add(Row(Strings.DesignerLayout, null, Choice(_dLayout, [("column", Strings.DesignerColumn), ("row", Strings.DesignerRow)], v => { _dLayout = v; Preview(); })));

        // The lines: what each shows, and how.
        p.Children.Add(_kit.Subheading(Strings.DesignerLines));
        foreach (var line in _dLines.ToArray())
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(Choice(line.Kind, [("text", Strings.DesignerText), ("bar", Strings.DesignerBar), ("spark", Strings.DesignerSpark)], v => { line.Kind = v; Build(); }, 110));
            var text = Live(line.Text, 260, v => { line.Text = v; Preview(); }, "{main.temp|0.0} °C");
            text.GotFocus += (_, _) => _dFocused = text;
            row.Children.Add(text);
            if (line.Kind == "text")
                row.Children.Add(Choice(line.Style, [("display", Strings.DesignerHuge), ("title", Strings.DesignerBig), ("body", Strings.DesignerNormal), ("caption", Strings.DesignerSmall)],
                    v => { line.Style = v; Preview(); }, 110));
            else if (line.Kind == "bar")
                row.Children.Add(Live(line.Max.ToString(CultureInfo.InvariantCulture), 80, v =>
                {
                    if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double max) && max > 0) line.Max = max;
                    Preview();
                }, Strings.DesignerMax));
            row.Children.Add(Choice(line.Tone, [("default", Strings.DesignerToneDefault), ("dim", Strings.DesignerToneDim), ("accent", Strings.DesignerToneAccent),
                ("good", Strings.DesignerToneGood), ("warn", Strings.DesignerToneWarn), ("bad", Strings.DesignerToneBad)], v => { line.Tone = v; Preview(); }, 110));
            row.Children.Add(IconButton(Glyphs.Remove, Strings.Remove, _dLines.Count > 1, () => { _dLines.Remove(line); Build(); }));
            p.Children.Add(_kit.Row(new ScrollViewer { Content = row, HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollMode = ScrollMode.Disabled }));
        }
        if (_dLines.Count < WidgetDesign.MaxLines)
            p.Children.Add(Button(Strings.DesignerAddLine, () => { _dLines.Add(new LineDraft { Text = "{@date}" }); Build(); }));
        p.Children.Add(new TextBlock { Text = Strings.DesignerTemplateHelp, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7, Margin = new Thickness(2, 6, 0, 0) });

        // The values the address gave: a click puts one in the line being written.
        if (_dData is not null)
        {
            p.Children.Add(_kit.Subheading(Strings.DesignerFields));
            var fields = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 260, ItemHeight = 34 };
            foreach (var (path, sample) in DesignView.Paths(_dData, 40))
                fields.Children.Add(_kit.Pill($"{path} = {sample}", () =>
                {
                    var box = _dFocused;
                    if (box is null)
                    {
                        if (_dLines.Count >= WidgetDesign.MaxLines) return;
                        _dLines.Add(new LineDraft { Text = "{" + path + "}" });
                        Build();
                        return;
                    }
                    int at = Math.Clamp(box.SelectionStart, 0, box.Text.Length);
                    box.Text = box.Text.Insert(at, "{" + path + "}");
                    box.SelectionStart = at + path.Length + 2;
                    box.Focus(FocusState.Programmatic);
                }));
            p.Children.Add(fields);
        }

        // Where it goes, and how it travels.
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 16, 0, 0) };
        actions.Children.Add(_kit.Pill(Strings.DesignerToDock, () => Install(Draft(out _), start: false), accent: true));
        actions.Children.Add(_kit.Pill(Strings.DesignerToStart, () => Install(Draft(out _), start: true)));
        actions.Children.Add(_kit.Pill(Strings.DesignerCopyCode, () =>
        {
            if (Draft(out _) is not { } design) return;
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(design.ShareCode());
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            problem.Text = Strings.DesignerCopied;
        }));
        actions.Children.Add(_kit.Pill(Strings.DesignerPasteCode, () => _ = PasteDesignAsync(problem)));
        actions.Children.Add(_kit.Pill(Strings.DesignerStartOver, () =>
        {
            Load(WidgetDesign.Blank with { Name = Strings.DesignerNewName });
            Build();
        }));
        p.Children.Add(actions);

        Store(p);
        Preview();
    }

    private void Store(StackPanel p)
    {
        p.Children.Add(_kit.Heading(Strings.StoreTitle));
        p.Children.Add(new TextBlock { Text = Strings.StoreIntro, TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 0, 0, 8) });
        if (_store is null)
        {
            p.Children.Add(new TextBlock { Text = _storeStatus ?? Strings.StoreLoading, Opacity = 0.7 });
            if (_storeStatus is null) _ = LoadStoreAsync();
            else p.Children.Add(Button(Strings.Refresh, () => { _storeStatus = null; Build(); }));
            return;
        }
        if (_store.Count == 0) p.Children.Add(new TextBlock { Text = Strings.StoreEmpty, Opacity = 0.7 });
        foreach (var entry in _store)
        {
            var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            tools.Children.Add(Button(Strings.StoreAdd, () => Install(entry.Design, start: false)));
            tools.Children.Add(Button(Strings.StoreEdit, () =>
            {
                Load(entry.Design);
                Build();
                _scroll.ChangeView(null, 0, null);
            }));
            string detail = entry.Description + (entry.Author.Length > 0 ? " · " + entry.Author : "") + (entry.Design.Url is { } url && Uri.TryCreate(url, UriKind.Absolute, out var u) ? " · " + u.Host : "");
            p.Children.Add(Row(entry.Name, detail, tools));
        }
    }

    private async Task LoadStoreAsync()
    {
        _storeStatus = Strings.StoreLoading;
        try
        {
            _store = await DesignStore.LoadAsync();
            _storeStatus = null;
        }
        catch (Exception e)
        {
            Log.Warn("widget store: " + e.Message);
            _storeStatus = Strings.StoreFailed;
        }
        if (_page == "designer") Build();
    }

    private void ReadDesignUrl()
    {
        string url = _dUrl.Trim();
        if (url.Length == 0)
        {
            _dData = null;
            _dStatus = null;
            Build();
            return;
        }
        if (!WidgetDesign.SafeUrl(url, out string? why))
        {
            _dStatus = Strings.DesignerProblem(why ?? "");
            Build();
            return;
        }
        _dStatus = Strings.DesignerReading;
        _dReading = true;
        _ = Task.Run(async () =>
        {
            JsonNode? data = null;
            string? status;
            try
            {
                data = await DesignFetch.JsonAsync(url);
                status = Strings.DesignerReadOk(DesignView.Paths(data, 200).Count);
            }
            catch (Exception e)
            {
                status = Strings.DesignerProblem(e.Message);
            }
            _host.Ui.TryEnqueue(() =>
            {
                if (_dUrl.Trim() != url) return;
                _dReading = false;
                _dData = data;
                _dStatus = status;
                if (_page == "designer") Build();
            });
        });
    }

    private async Task PasteDesignAsync(TextBlock problem)
    {
        try
        {
            var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (!content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)) return;
            string text = await content.GetTextAsync();
            if (WidgetDesign.FromShareCode(text, out string? error) is { } design)
            {
                Load(design);
                Build();
            }
            else problem.Text = Strings.DesignerProblem(error ?? "");
        }
        catch (Exception e)
        {
            Log.Warn("paste design: " + e.Message);
        }
    }

    /// <summary>Puts a design on the dock (at its end) or in the Start menu's widget area.</summary>
    private void Install(WidgetDesign? design, bool start)
    {
        if (design is null) return;
        var settings = new JsonObject { ["design"] = design.ToJson() };
        if (start) _host.AddStartWidget("designed", settings);
        else
        {
            var node = DockItemNode.NewWidget("designed", "design");
            node.Node["settings"] = settings;
            Write(() => Shared.AddItem(node));
        }
        _dStatus = start ? Strings.DesignerAddedStart : Strings.DesignerAddedDock;
        if (_page == "designer") Build();
    }

    /// <summary>A text box that hands every change on as it is typed (the designer's preview follows).</summary>
    private static TextBox Live(string value, double width, Action<string> changed, string? hint = null)
    {
        var box = new TextBox { Text = value, Width = width, PlaceholderText = hint ?? "" };
        box.TextChanged += (_, _) => changed(box.Text);
        return box;
    }
}
