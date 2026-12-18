using System.Text.Json.Nodes;

namespace DockHub.Core.Settings;

/// <summary>
/// 1.x's top bar ("topBar" in config.json): a second, thin dock on the dock's display that holds widgets and a clock,
/// like the menu bar on a Mac. Apps, Start and running apps stay on the dock. Off until turned on. A view over the
/// JSON object: fields this version doesn't use are kept. A change raises the shared settings' Changed with "topBar."
/// and the field's name.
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

    /// <summary>The bar's own glass in 1.x's words; null: the dock's. 1.x and the Mac write null, so null is written.</summary>
    public BackdropKind? Backdrop
    {
        get => Node?["backdrop"] is JsonValue v && v.TryGetValue(out string? name)
            ? name.Equals("Mica", StringComparison.OrdinalIgnoreCase) ? BackdropKind.Blur
            : Enum.TryParse(name, ignoreCase: true, out BackdropKind kind) && Enum.IsDefined(kind) ? kind : null
            : null;
        set => Set("backdrop", value is { } kind ? JsonValue.Create(kind.ToString()) : null);
    }

    /// <summary>The edge the bar uses: its own, unless the dock is there; then the opposite one.</summary>
    public static DockEdge EdgeFor(DockEdge barEdge, DockEdge dockEdge) => barEdge != dockEdge ? barEdge : Opposite(barEdge);

    public static DockEdge Opposite(DockEdge edge) => edge switch
    {
        DockEdge.Top => DockEdge.Bottom,
        DockEdge.Bottom => DockEdge.Top,
        DockEdge.Left => DockEdge.Right,
        _ => DockEdge.Left,
    };

    private void Set(string name, JsonValue? value)
    {
        var node = Node;
        if (node is null) _shared.Root["topBar"] = node = new JsonObject();
        // A missing field and null are the same (the bar follows the dock): nothing is written.
        if (JsonNode.DeepEquals(node[name], value)) return;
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

    /// <summary>
    /// 1.x's rule with docks on several displays: a widget whose display has a dock of its own shows on that dock only;
    /// every other widget on the main dock. Items other than widgets show on every dock; the bar keeps its own.
    /// </summary>
    /// <param name="dockDevice">The dock's display; null for the main dock.</param>
    /// <param name="secondaryDocks">Displays that have (or are getting) a dock of their own.</param>
    public static bool ShowsOn(DockItemNode node, DockRole role, bool barOn, string? dockDevice, IReadOnlyCollection<string> secondaryDocks)
    {
        if (!ShowsOn(node, role, barOn)) return false;
        if (role == DockRole.Bar || node.Kind != DockItemKind.Widget) return true;
        // A bar widget while the bar is off: on the main dock, whatever display it had.
        if (string.Equals(node.Surface, BarSurface, StringComparison.OrdinalIgnoreCase)) return dockDevice is null;
        bool onSecondary = node.Display is { } display && secondaryDocks.Contains(display, StringComparer.OrdinalIgnoreCase);
        return dockDevice is null ? !onSecondary : onSecondary && string.Equals(node.Display, dockDevice, StringComparison.OrdinalIgnoreCase);
    }

    public static bool OnBar(DockItemNode node) =>
        node.Kind == DockItemKind.Widget && string.Equals(node.Surface, BarSurface, StringComparison.OrdinalIgnoreCase);
}
