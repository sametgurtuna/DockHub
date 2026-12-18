using System.Text.Json.Nodes;

namespace DockHub.Core.Settings;

/// <summary>
/// 1.x's top bar ("topBar" in config.json): a second, thin dock on the dock's display that holds widgets and a clock,
/// like the menu bar on a Mac. Apps, Start and running apps stay on the dock. Off until turned on. A view over the
/// JSON object: fields this version doesn't use (its own backdrop) are kept. A change raises the shared settings'
/// Changed with "topBar." and the field's name.
/// </summary>
public sealed class TopBarSettings
{
    private readonly SharedConfig _shared;

    internal TopBarSettings(SharedConfig shared) => _shared = shared;

    private JsonObject? Node => _shared.Root["topBar"] as JsonObject;

    public bool Enabled { get => Node?.GetBool("enabled", false) ?? false; set => Set("enabled", JsonValue.Create(value)); }

    /// <summary>The bar's own edge; if the dock is there, the bar takes the opposite one (<see cref="EdgeFor"/>).</summary>
    public DockEdge Edge { get => Node?.GetEnum("edge", DockEdge.Top) ?? DockEdge.Top; set => Set("edge", JsonValue.Create(value.ToString())); }

    public DockSize Size { get => Node?.GetEnum("size", DockSize.Small) ?? DockSize.Small; set => Set("size", JsonValue.Create(value.ToString())); }

    public DockLayout Layout { get => Node?.GetEnum("layout", DockLayout.Attached) ?? DockLayout.Attached; set => Set("layout", JsonValue.Create(value.ToString())); }

    public bool AutoHide { get => Node?.GetBool("autoHide", false) ?? false; set => Set("autoHide", JsonValue.Create(value)); }

    public bool ShowClock { get => Node?.GetBool("showClock", true) ?? true; set => Set("showClock", JsonValue.Create(value)); }

    /// <summary>The edge the bar uses: its own, unless the dock is there; then the opposite one.</summary>
    public static DockEdge EdgeFor(DockEdge barEdge, DockEdge dockEdge) => barEdge != dockEdge ? barEdge : Opposite(barEdge);

    public static DockEdge Opposite(DockEdge edge) => edge switch
    {
        DockEdge.Top => DockEdge.Bottom,
        DockEdge.Bottom => DockEdge.Top,
        DockEdge.Left => DockEdge.Right,
        _ => DockEdge.Left,
    };

    private void Set(string name, JsonValue value)
    {
        var node = Node;
        if (node is null) _shared.Root["topBar"] = node = new JsonObject();
        if (node[name] is JsonValue old && JsonNode.DeepEquals(old, value)) return;
        node[name] = value;
        _shared.Raise("topBar." + name);
    }
}

/// <summary>Which window a dock item lives on.</summary>
public enum DockRole { Main, Bar }

/// <summary>
/// 1.x's rule for where an item shows: desktop widgets never on a dock; widgets placed on the top bar on the bar while
/// it is on, else on the dock; everything else on the dock.
/// </summary>
public static class WidgetPlacement
{
    public const string BarSurface = "bar";
    public const string DesktopSurface = "desktop";

    public static bool ShowsOn(DockItemNode node, DockRole role, bool barOn)
    {
        bool widget = node.Kind == DockItemKind.Widget;
        if (widget && string.Equals(node.Surface, DesktopSurface, StringComparison.OrdinalIgnoreCase)) return false;
        bool onBar = barOn && widget && string.Equals(node.Surface, BarSurface, StringComparison.OrdinalIgnoreCase);
        return role == DockRole.Bar ? onBar : !onBar;
    }

    public static bool OnBar(DockItemNode node) =>
        node.Kind == DockItemKind.Widget && string.Equals(node.Surface, BarSurface, StringComparison.OrdinalIgnoreCase);
}
