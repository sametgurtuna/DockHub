using System.Text.Json.Nodes;

namespace DockHub.Core.Settings;

/// <summary>
/// One entry of config.json's "items": an app, a widget, a separator or a group. A view over the JSON object itself:
/// reading and writing go straight to it, so fields this version doesn't know are kept.
/// </summary>
public sealed class DockItemNode
{
    public DockItemNode(JsonObject node) => Node = node;

    public JsonObject Node { get; }

    public string Id
    {
        get => Node.GetString("id") ?? "";
        set => Node["id"] = value;
    }

    public DockItemKind Kind
    {
        get => Node.GetEnum("kind", DockItemKind.App);
        set => Node["kind"] = value.ToString();
    }

    public string? Path { get => Node.GetString("path"); set => Node.SetOrRemove("path", value); }

    public string? Arguments { get => Node.GetString("arguments"); set => Node.SetOrRemove("arguments", value); }

    public string? Name { get => Node.GetString("name"); set => Node.SetOrRemove("name", value); }

    /// <summary>A widget's type, such as "clock" or "weather".</summary>
    public string? Widget { get => Node.GetString("widget"); set => Node.SetOrRemove("widget", value); }

    public string? Variant { get => Node.GetString("variant"); set => Node.SetOrRemove("variant", value); }

    /// <summary>A widget's own settings, as the widget wrote them.</summary>
    public JsonObject? Settings => Node["settings"] as JsonObject;

    public void SetSetting(string key, JsonNode? value)
    {
        if (Node["settings"] is not JsonObject settings) Node["settings"] = settings = new JsonObject();
        settings[key] = value;
    }

    /// <summary>A widget's place: "bar" (the top bar), "desktop", or null for the dock (see WidgetPlacement).</summary>
    public string? Surface { get => Node.GetString("surface"); set => Node.SetOrRemove("surface", value); }

    /// <summary>
    /// Widgets only: the display (device name, "\\.\DISPLAY2") whose dock shows the widget while 1.x's "Show on all
    /// displays" is on. Null, or a display without a dock, means the main dock.
    /// </summary>
    public string? Display { get => Node.GetString("display"); set => Node.SetOrRemove("display", value); }

    // 1.x's desktop widgets: the corner in DIP from the work area's (null: not placed yet), the size (DesktopCells;
    // null: as on the dock), and the stack the widget is in.
    public double? DesktopX { get => Number("desktopX"); set => SetNumber("desktopX", value); }

    public double? DesktopY { get => Number("desktopY"); set => SetNumber("desktopY", value); }

    public string? DesktopSize { get => Node.GetString("desktopSize"); set => Node.SetOrRemove("desktopSize", value); }

    public string? StackId { get => Node.GetString("stackId"); set => Node.SetOrRemove("stackId", value); }

    public bool StackFront { get => Node.GetBool("stackFront", false); set => Node.SetOrRemove("stackFront", value ? true : null); }

    public bool StackSmart { get => Node.GetBool("stackSmart", false); set => Node.SetOrRemove("stackSmart", value ? true : null); }

    private double? Number(string name) => Node.GetDouble(name, double.NaN) is var v && double.IsNaN(v) ? null : v;

    private void SetNumber(string name, double? value)
    {
        if (value is { } v) Node[name] = v;
        else Node.Remove(name);
    }

    public bool PinnedEnd { get => Node.GetBool("pinnedEnd", false); set => Node.SetOrRemove("pinnedEnd", value ? true : null); }

    public string? GroupName { get => Node.GetString("groupName"); set => Node.SetOrRemove("groupName", value); }

    public IReadOnlyList<DockItemNode> Children =>
        Node["children"] is JsonArray children ? children.OfType<JsonObject>().Select(c => new DockItemNode(c)).ToList() : [];

    /// <summary>Ten hex digits, as 1.x makes them.</summary>
    public static string NewId() => Guid.NewGuid().ToString("N")[..10];

    public static DockItemNode App(string path, string? name = null, string? arguments = null)
    {
        var item = new DockItemNode(new JsonObject { ["id"] = NewId(), ["kind"] = nameof(DockItemKind.App) }) { Path = path };
        item.Name = name;
        item.Arguments = arguments;
        return item;
    }

    public static DockItemNode NewWidget(string widget, string? variant = null)
    {
        var item = new DockItemNode(new JsonObject { ["id"] = NewId(), ["kind"] = nameof(DockItemKind.Widget) }) { Widget = widget };
        item.Variant = variant;
        return item;
    }

    /// <summary>A group as 1.x makes one (its accent too, so 1.x draws it the same).</summary>
    public static DockItemNode Group(string name, IEnumerable<DockItemNode> children)
    {
        var item = new DockItemNode(new JsonObject
        {
            ["id"] = NewId(),
            ["kind"] = nameof(DockItemKind.Group),
            ["groupAccent"] = "AccentBlueBrush",
            ["children"] = new JsonArray([.. children.Select(c => (JsonNode)c.Node)]),
        });
        item.GroupName = name;
        return item;
    }

    public static DockItemNode Separator() => new(new JsonObject { ["id"] = NewId(), ["kind"] = nameof(DockItemKind.Separator) });

    public override string ToString() => $"{Kind} {Id} {Path ?? Widget ?? GroupName}";
}
