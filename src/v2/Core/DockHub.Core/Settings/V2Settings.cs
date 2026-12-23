using System.Text.Json;
using System.Text.Json.Serialization;

namespace DockHub.Core.Settings;

/// <summary>How the glass behind the dock is made (plans/v2.0-yol-haritasi.md, Faz 0).</summary>
public enum GlassKind
{
    /// <summary>The blurred desktop cut to the bar's shape; the rest of the window is see-through.</summary>
    Shaped,
    /// <summary>Windows Acrylic over the whole window.</summary>
    Acrylic,
    /// <summary>1.x's blur.</summary>
    Accent,
    /// <summary>No blur, a translucent color. Works everywhere.</summary>
    Color,
}

/// <summary>When DockHub saves power: fewer effects, slower widget updates.</summary>
public enum BatterySaving
{
    /// <summary>On battery, or when Windows' energy saver is on.</summary>
    Auto,
    Always,
    Never,
}

/// <summary>A widget in the Start menu: its own id ("start-…"), type, look and settings, as a dock item has them.</summary>
public sealed class StartWidget
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public string? Variant { get; set; }
    public System.Text.Json.Nodes.JsonObject? Settings { get; set; }

    public static StartWidget New(string type, string? variant) => new() { Id = "start-" + Guid.NewGuid().ToString("N")[..8], Type = type, Variant = variant };
}

/// <summary>
/// A workspace: a name, the dock's items, the Start menu's pins and widgets, a wallpaper, and optionally the Windows
/// virtual desktop it follows. The workspace in use keeps nothing here: its items live in config.json as always.
/// </summary>
public sealed class Workspace
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>The virtual desktop (its id as Windows keeps it) whose turn switches to this workspace.</summary>
    public string? DesktopId { get; set; }

    /// <summary>A picture file set as the wallpaper when it comes in; null leaves the wallpaper alone.</summary>
    public string? Wallpaper { get; set; }

    /// <summary>The dock's items as they were when it was left (config.json's "items" array).</summary>
    public System.Text.Json.Nodes.JsonArray? Items { get; set; }

    public List<string>? StartPinned { get; set; }

    public List<StartWidget>? StartWidgets { get; set; }
}

/// <summary>What the Start button and the Windows key open.</summary>
/// <summary>A paired phone as the settings keep it.</summary>
public sealed class PhoneEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTimeOffset PairedAt { get; set; }
}

public enum StartMenuChoice { DockHub, Windows }

/// <summary>config.v2.json: settings only DockHub 2.0 has. Names it doesn't know (from a newer 2.x) are kept.</summary>
public sealed class V2Settings
{
    public const int CurrentSchema = 1;

    public int Schema { get; set; } = CurrentSchema;

    /// <summary>Set once, when 2.0 first started over 1.x's settings.</summary>
    public MigrationRecord? Migration { get; set; }

    public GlassKind Glass { get; set; } = GlassKind.Shaped;

    public BatterySaving BatterySaving { get; set; } = BatterySaving.Auto;

    public StartMenuChoice StartMenu { get; set; } = StartMenuChoice.DockHub;

    /// <summary>The Start menu's pinned apps, by id (StartApp.Id), in order.</summary>
    public List<string> StartPinned { get; set; } = [];

    /// <summary>Folders among the pinned apps (StartFolders); each sits in StartPinned as "folder:&lt;id&gt;".</summary>
    public List<DockHub.Core.Start.StartFolder> StartFolders { get; set; } = [];

    /// <summary>How often each app was opened from the Start menu lately (StartUsage), by id.</summary>
    public Dictionary<string, double> StartUsage { get; set; } = [];

    /// <summary>When an app was last opened from the Start menu: the counts fade from then.</summary>
    public DateTimeOffset StartUsageAt { get; set; }

    /// <summary>The latest openings from the Start menu, with their time: the suggestions for this time of day.</summary>
    public List<DockHub.Core.Start.StartOpen> StartOpens { get; set; } = [];

    /// <summary>The widgets in the Start menu's widget area, in order. They run as the dock's widgets do.</summary>
    public List<StartWidget> StartWidgets { get; set; } = [];

    /// <summary>The first-run tour was finished or skipped.</summary>
    public bool TourDone { get; set; }

    /// <summary>Workspaces (Workspaces): each its own dock items, Start menu and wallpaper. Empty until the first is made.</summary>
    public List<Workspace> Workspaces { get; set; } = [];

    /// <summary>The workspace in use; its items are the ones in config.json, so 1.x sees the dock as it is now.</summary>
    public string? ActiveWorkspace { get; set; }

    /// <summary>Voice commands: off until turned on (Windows' speech recognition may use Microsoft's online service).</summary>
    public bool VoiceEnabled { get; set; }

    /// <summary>The phone link (off until turned on): DockHub listens on the local network only while it's on.</summary>
    public bool PhoneEnabled { get; set; }

    public int PhonePort { get; set; } = DockHub.Core.Phone.PhoneProtocol.DefaultPort;

    /// <summary>Paired phones. Their keys are in the secret store ("phone-&lt;id&gt;"), never here.</summary>
    public List<PhoneEntry> Phones { get; set; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; set; }

    public V2Settings Clone() => JsonSerializer.Deserialize(JsonSerializer.Serialize(this, V2SettingsJson.Default.V2Settings), V2SettingsJson.Default.V2Settings)!;
}

/// <summary>When and from what 1.x's settings were taken over, and where the copy made before it is.</summary>
public sealed class MigrationRecord
{
    public DateTimeOffset At { get; set; }

    /// <summary>config.json's version before 2.0 touched it (2 for 1.x).</summary>
    public int FromVersion { get; set; }

    /// <summary>The copy of config.json made before anything changed, relative to the settings folder.</summary>
    public string? Backup { get; set; }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    UseStringEnumConverter = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(V2Settings))]
internal sealed partial class V2SettingsJson : JsonSerializerContext;
