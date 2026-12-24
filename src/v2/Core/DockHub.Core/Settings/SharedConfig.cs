using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DockHub.Core.Appearance;
using DockHub.Core.Automations;
using DockHub.Core.Focus;
using DockHub.Core.Input;
using DockHub.Core.Media;
using DockHub.Core.Scenes;
using DockHub.Core.Shell;
using DockHub.Core.Windowing;

namespace DockHub.Core.Settings;

/// <summary>
/// config.json, the settings document DockHub 1.x, 2.0 and DockHub for Mac share. Kept as a JSON tree: 2.0 reads and
/// changes the settings it knows and writes every other one back untouched, so settings of features 2.0 hasn't
/// rebuilt yet, and of newer versions, are never lost. Defaults are 1.x's, so a missing name means what it meant there.
/// </summary>
public sealed class SharedConfig
{
    /// <summary>1.x writes 2. 2.0 writes 3: 1.7 and DockHub for Mac 1.7 read it, as neither refuses a higher number.</summary>
    public const int WrittenVersion = 3;

    public SharedConfig(JsonObject root) => Root = root;

    public JsonObject Root { get; }

    /// <summary>Raised with the setting's name whenever a setting changes through this class.</summary>
    public event Action<string>? Changed;

    /// <summary>The version that wrote the file: 0 before 0.3, 2 for 1.x, 3 for 2.0.</summary>
    public int FileVersion => Root.GetInt("version", 0);

    public static SharedConfig CreateDefault(IEnumerable<DockItemNode>? items = null)
    {
        var array = new JsonArray();
        foreach (var item in items ?? []) array.Add(item.Node);
        return new SharedConfig(new JsonObject { ["version"] = WrittenVersion, ["items"] = array });
    }

    // ------------------------------------------------------------------ Look

    public ThemePreference Theme { get => Root.GetEnum("theme", ThemePreference.Dark); set => SetEnum("theme", value); }

    /// <summary>1.x's accent color (#RRGGBB); null follows Windows' accent color. Written as 1.x writes it, left out when null.</summary>
    public string? ThemeAccent
    {
        get => DockHub.Core.Design.Accents.Parse(Root.GetString("themeAccent")) is { } color ? DockHub.Core.Design.Accents.Format(color) : null;
        set
        {
            if (DockHub.Core.Design.Accents.Parse(value) is { } color) SetString("themeAccent", DockHub.Core.Design.Accents.Format(color));
            else if (Root.Remove("themeAccent")) Changed?.Invoke("themeAccent");
        }
    }

    /// <summary>A theme's glass color (#RRGGBB); null keeps the design's own. 1.x's "themeTint".</summary>
    public string? ThemeTint
    {
        get => DockHub.Core.Design.Accents.Parse(Root.GetString("themeTint")) is { } color ? DockHub.Core.Design.Accents.Format(color) : null;
        set => SetText("themeTint", DockHub.Core.Design.Accents.Parse(value) is { } color ? DockHub.Core.Design.Accents.Format(color) : null);
    }

    /// <summary>The theme in use, by name, while its colors are on. 1.x's "themeName".</summary>
    public string? ThemeName { get => Root.GetString("themeName"); set => SetText("themeName", value); }

    /// <summary>Short sounds when an app opens and items come and go. 1.x's "dockSounds" (off).</summary>
    public bool DockSounds { get => Root.GetBool("dockSounds", false); set => SetBool("dockSounds", value); }

    /// <summary>The folder of the icon pack in use, or empty. 1.x's "iconPack".</summary>
    public string IconPack { get => Root.GetString("iconPack")?.Trim() ?? ""; set => SetString("iconPack", value.Trim()); }

    /// <summary>One button per app (Always) or per window (Never). 1.x's "combineButtons".</summary>
    public CombineButtons CombineButtons { get => Root.GetEnum("combineButtons", CombineButtons.Always); set => SetEnum("combineButtons", value); }

    // Settings sync, as 1.x writes it (SyncMerge).
    public string? SyncFolder { get => Root.GetString("syncFolder") is { Length: > 0 } folder ? folder : null; set => SetText("syncFolder", value); }

    public string? SyncDeviceId { get => Root.GetString("syncDeviceId") is { Length: > 0 } id ? id : null; set => SetText("syncDeviceId", value); }

    public DateTime? SyncAppliedAt
    {
        get => DateTime.TryParse(Root.GetString("syncAppliedAt"), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : null;
        set => SetText("syncAppliedAt", value?.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>A text left out of the file when null, as 1.x does.</summary>
    private void SetText(string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            if (Root.Remove(name)) Changed?.Invoke(name);
        }
        else SetString(name, value.Trim());
    }

    /// <summary>
    /// Several settings at once, by their names in the file (null removes one): a theme, or another PC's settings. Each
    /// one that changes is announced after all of them are in place.
    /// </summary>
    public IReadOnlyList<string> Lay(IEnumerable<KeyValuePair<string, JsonNode?>> settings)
    {
        var changed = new List<string>();
        foreach (var (name, value) in settings.ToList())
        {
            if (JsonNode.DeepEquals(Root[name], value)) continue;
            Root.Remove(name);
            if (value is not null) Root[name] = value.DeepClone();
            changed.Add(name);
        }
        foreach (string name in changed) Changed?.Invoke(name);
        return changed;
    }

    public BackdropKind Backdrop
    {
        // Before 0.3 "Transparent" meant a solid dock, and "Mica" became Blur.
        get => FileVersion < 2 && Root.GetString("backdrop") is { } old && old.Equals("Transparent", StringComparison.OrdinalIgnoreCase)
            ? BackdropKind.Solid
            : Root.GetEnum("backdrop", BackdropKind.Blur, ("Mica", BackdropKind.Blur));
        set => SetEnum("backdrop", value);
    }

    /// <summary>How strongly the dock's color covers the glass, 0 to 1.</summary>
    /// <summary>1.x's widget style: a card for each widget, or none with a thin line between them.</summary>
    public bool SeamlessWidgets
    {
        get => string.Equals(Root.GetString("widgetStyle"), "Seamless", StringComparison.OrdinalIgnoreCase);
        set => SetString("widgetStyle", value ? "Seamless" : "Cards");
    }

    /// <summary>A widget's card lights up under the pointer.</summary>
    public bool HoverEffect { get => Root.GetBool("hoverEffect", true); set => SetBool("hoverEffect", value); }

    /// <summary>Widget cards keep widths in even steps.</summary>
    public bool AlignWidgetWidths { get => Root.GetBool("alignWidgetWidths", true); set => SetBool("alignWidgetWidths", value); }

    public double TintOpacity { get => Math.Clamp(Root.GetDouble("tintOpacity", 0.55), 0, 1); set => SetNumber("tintOpacity", Math.Clamp(value, 0, 1)); }

    public DockSize Size { get => Root.GetEnum("size", DockSize.Small); set => SetEnum("size", value); }

    public DockEdge Edge { get => Root.GetEnum("edge", DockEdge.Bottom); set => SetEnum("edge", value); }

    public DockLayout Layout { get => Root.GetEnum("layout", DockLayout.Floating); set => SetEnum("layout", value); }

    public DockWidthMode WidthMode { get => Root.GetEnum("widthMode", DockWidthMode.Full); set => SetEnum("widthMode", value); }

    public DockAlignment Alignment { get => Root.GetEnum("alignment", DockAlignment.Center); set => SetEnum("alignment", value); }

    /// <summary>Space between the floating dock and the screen edge, in DIP.</summary>
    public double EdgeMargin { get => Math.Clamp(Root.GetDouble("edgeMargin", 6), 0, 64); set => SetNumber("edgeMargin", Math.Clamp(value, 0, 64)); }

    /// <summary>How much icons grow under the pointer, in percent (0 to 40). 1.x's default is 16.</summary>
    public double Magnification
    {
        get => Math.Clamp(Math.Round(Root.GetDouble("magnification", 16)), 0, 40);
        set => SetNumber("magnification", Math.Clamp(Math.Round(value), 0, 40));
    }

    public MotionPreference Motion { get => Root.GetEnum("motion", MotionPreference.System); set => SetEnum("motion", value); }

    public UiLanguage Language { get => Root.GetEnum("language", UiLanguage.System); set => SetEnum("language", value); }

    /// <summary>System, TwentyFourHour or TwelveHour, as 1.x writes it. Widgets get it as is.</summary>
    public string TimeFormat
    {
        get => Root.GetString("timeFormat") is "TwentyFourHour" or "TwelveHour" ? Root.GetString("timeFormat")! : "System";
        set => Set("timeFormat", JsonValue.Create(value));
    }

    // ------------------------------------------------------------------ Behavior

    public TaskbarMode TaskbarMode
    {
        get => Root.GetEnum("taskbarMode", TaskbarMode.Replace, ("HideTaskbar", TaskbarMode.Replace));
        set => SetEnum("taskbarMode", value);
    }

    public bool AutoHide { get => Root.GetBool("autoHide", false); set => SetBool("autoHide", value); }

    /// <summary>The display the dock stands on, by its device name as 1.x stores it (\\.\DISPLAY2); null is the primary display.</summary>
    public string? MonitorDevice
    {
        get => Root.GetString("monitorDevice") is { Length: > 0 } device ? device : null;
        set
        {
            string? device = string.IsNullOrWhiteSpace(value) ? null : value;
            if (string.Equals(MonitorDevice, device, StringComparison.OrdinalIgnoreCase) && (device is not null || Root["monitorDevice"] is null)) return;
            Root["monitorDevice"] = device;
            Changed?.Invoke("monitorDevice");
        }
    }

    public bool HideOnFullscreen { get => Root.GetBool("hideOnFullscreen", true); set => SetBool("hideOnFullscreen", value); }

    /// <summary>Resting on a window preview shows that window alone for a moment (Aero Peek). 1.x's "previewPeek".</summary>
    public bool PreviewPeek { get => Root.GetBool("previewPeek", true); set => SetBool("previewPeek", value); }

    public bool StartWithWindows { get => Root.GetBool("startWithWindows", true); set => SetBool("startWithWindows", value); }

    public DesktopWidgetLook DesktopWidgetLook { get => Root.GetEnum("desktopWidgetLook", DesktopWidgetLook.Glass); set => SetEnum("desktopWidgetLook", value); }

    /// <summary>How round the desktop widgets' corners are, in DIP.</summary>
    public double DesktopWidgetCorner { get => Math.Clamp(Root.GetDouble("desktopWidgetCorner", 18), 0, 32); set => SetNumber("desktopWidgetCorner", Math.Clamp(value, 0, 32)); }

    /// <summary>A desktop widget was moved or a stack turned: saved, without anything being built again.</summary>
    public void NotifyDesktopMoved() => Changed?.Invoke("desktopPlaces");

    /// <summary>Other apps' notification area icons on the dock while the taskbar is hidden. 1.x's "showTray" (on).</summary>
    public bool ShowTray { get => Root.GetBool("showTray", true); set => SetBool("showTray", value); }

    /// <summary>The tray icons always shown on the dock, and the ones seen before. 1.x's "pinnedTrayIcons" and "knownTrayIcons".</summary>
    public IReadOnlyList<string> PinnedTrayIcons => Texts("pinnedTrayIcons");

    public IReadOnlyList<string> KnownTrayIcons => Texts("knownTrayIcons");

    public void SetTrayIcons(IEnumerable<string> pinned, IEnumerable<string> known)
    {
        var p = new JsonArray([.. pinned.Select(k => (JsonNode?)JsonValue.Create(k))]);
        var k = new JsonArray([.. known.Select(x => (JsonNode?)JsonValue.Create(x))]);
        Root["pinnedTrayIcons"] = p;
        Root["knownTrayIcons"] = k;
        Changed?.Invoke("trayIcons");
    }

    private string[] Texts(string name) => Root[name] is JsonArray array
        ? [.. array.Select(n => n is JsonValue v && v.TryGetValue(out string? s) ? s : null).OfType<string>()]
        : [];

    /// <summary>Look for a newer DockHub on GitHub now and then. 1.x's "checkForUpdates".</summary>
    public bool CheckForUpdates { get => Root.GetBool("checkForUpdates", true); set => SetBool("checkForUpdates", value); }

    public bool ShowStartButton { get => Root.GetBool("showStartButton", true); set => SetBool("showStartButton", value); }

    /// <summary>1.x's switch for the control center's button (on the top bar).</summary>
    public bool HideControlCenterButton { get => Root.GetBool("hideControlCenterButton", false); set => SetBool("hideControlCenterButton", value); }

    public bool ShowRunningApps { get => Root.GetBool("showRunningApps", true); set => SetBool("showRunningApps", value); }

    /// <summary>The mark under a running app: a line, a dot per window, or none.</summary>
    public RunningIndicatorStyle RunningIndicator { get => Root.GetEnum("runningIndicator", RunningIndicatorStyle.Line); set => SetEnum("runningIndicator", value); }

    // ------------------------------------------------------------------ Items

    /// <summary>The dock's items, in order. Entries that aren't objects are skipped (and kept in the file).</summary>
    public IReadOnlyList<DockItemNode> Items => ItemsArray.OfType<JsonObject>().Select(o => new DockItemNode(o)).ToList();

    public JsonArray ItemsArray
    {
        get
        {
            if (Root["items"] is JsonArray array) return array;
            array = [];
            Root["items"] = array;
            return array;
        }
    }

    public void AddItem(DockItemNode item, int? index = null)
    {
        var array = ItemsArray;
        if (index is int i && i >= 0 && i <= array.Count) array.Insert(i, item.Node);
        else array.Add(item.Node);
        Changed?.Invoke("items");
    }

    public bool RemoveItem(string id)
    {
        var array = ItemsArray;
        for (int i = 0; i < array.Count; i++)
        {
            if (array[i] is JsonObject o && o.GetString("id") == id)
            {
                array.RemoveAt(i);
                Changed?.Invoke("items");
                return true;
            }
        }
        return false;
    }

    /// <summary>Where the item is in the array (entries that aren't objects count too), or -1.</summary>
    public int IndexOf(string id)
    {
        var array = ItemsArray;
        for (int i = 0; i < array.Count; i++)
            if (array[i] is JsonObject o && o.GetString("id") == id) return i;
        return -1;
    }

    /// <summary>Adds an item just before another one (at the end when that one isn't there).</summary>
    public void AddItemBefore(DockItemNode item, string? beforeId)
    {
        int index = beforeId is null ? -1 : IndexOf(beforeId);
        AddItem(item, index >= 0 ? index : null);
    }

    /// <summary>
    /// Moves an item just before <paramref name="beforeId"/>, or else just after <paramref name="afterId"/>, or else
    /// to the end. False when the item isn't there or nothing changed.
    /// </summary>
    public bool MoveItem(string id, string? beforeId, string? afterId = null)
    {
        var array = ItemsArray;
        int from = IndexOf(id);
        if (from < 0 || id == beforeId || id == afterId) return false;
        var node = array[from]!;
        array.RemoveAt(from);
        int to = beforeId is not null && IndexOf(beforeId) is >= 0 and var before ? before
            : afterId is not null && IndexOf(afterId) is >= 0 and var after ? after + 1
            : array.Count;
        array.Insert(to, node);
        if (to == from) return false;
        Changed?.Invoke("items");
        return true;
    }

    /// <summary>1.x's developer mode, set by hand in config.json: a page's developer tools, and widgets reload as their files change.</summary>
    public bool DebugLogging => Root.GetBool("debugLogging", false);

    /// <summary>1.x's setting: no live activities from widgets in the notch.</summary>
    public bool NotchNoAppActivities { get => Root.GetBool("notchNoAppActivities", false); set => SetBool("notchNoAppActivities", value); }

    /// <summary>For code that changed an item through its DockItemNode.</summary>
    public void NotifyItemsChanged() => Changed?.Invoke("items");

    // ------------------------------------------------------------------ Keyboard

    /// <summary>Win+1..9 and Win+0 open and switch the dock's apps while the taskbar is hidden. 1.x's "winNumberHotkeys".</summary>
    public bool WinNumberHotkeys { get => Root.GetBool("winNumberHotkeys", true); set => SetBool("winNumberHotkeys", value); }

    /// <summary>
    /// The shortcut for an action (<see cref="HotkeyActions"/>), from 1.x's "hotkeys" map: a missing entry means the
    /// default, an empty one that the shortcut is off.
    /// </summary>
    public Hotkey? HotkeyFor(string action)
    {
        if (Root["hotkeys"] is JsonObject map && map.ContainsKey(action))
            return map[action] is JsonValue value && value.TryGetValue<string>(out var text) ? Hotkey.Parse(text) : null;
        return Hotkey.Parse(HotkeyActions.All.FirstOrDefault(a => a.Id == action)?.DefaultShortcut);
    }

    /// <summary>Sets a shortcut; null turns it off (written as "", as 1.x does).</summary>
    public void SetHotkey(string action, Hotkey? hotkey)
    {
        if (Root["hotkeys"] is not JsonObject map)
        {
            map = new JsonObject();
            Root["hotkeys"] = map;
        }
        string text = hotkey?.ToString() ?? "";
        if (map[action] is JsonValue old && old.TryGetValue<string>(out var was) && was == text) return;
        map[action] = text;
        Changed?.Invoke("hotkeys");
    }

    /// <summary>Back to the default: the entry goes from the map.</summary>
    public void ResetHotkey(string action)
    {
        if (Root["hotkeys"] is JsonObject map && map.Remove(action)) Changed?.Invoke("hotkeys");
    }

    // ------------------------------------------------------------------ Scenes, automations and focus (1.x's keys)

    /// <summary>How 1.x writes scenes and automations: camelCase names, enums as text.</summary>
    private static readonly JsonSerializerOptions Lists = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The desktop scenes. An entry this version can't read is skipped, and kept in the file.</summary>
    public IReadOnlyList<Scene> Scenes => ReadList<Scene>("scenes");

    /// <summary>Adds a scene, or puts it in the place of the one with its id.</summary>
    public void SaveScene(Scene scene) => SaveInList("scenes", scene.Id, scene);

    public void RemoveScene(string id) => RemoveFromList("scenes", id);

    /// <summary>"When this happens, do that" rules.</summary>
    public IReadOnlyList<AutomationRule> Automations => ReadList<AutomationRule>("automations");

    public void SaveAutomation(AutomationRule rule) => SaveInList("automations", rule.Id, rule);

    public void RemoveAutomation(string id) => RemoveFromList("automations", id);

    /// <summary>
    /// Moves 1.2's profile rules, if any are left, into the automations and off the profiles, as 1.3 and later do. True
    /// if anything moved.
    /// </summary>
    public bool MoveProfileRules()
    {
        if (Root["profiles"] is not JsonArray profiles) return false;
        bool moved = false;
        foreach (var profile in profiles.OfType<JsonObject>())
        {
            var rules = AutomationLogic.FromProfile(profile);
            if (rules.Count == 0) continue;
            foreach (string name in new[] { "autoApp", "autoTimeFrom", "autoTimeTo", "autoWeekdaysOnly", "autoDisplayCount" }) profile.Remove(name);
            foreach (var rule in rules) SaveAutomation(rule);
            moved = true;
        }
        return moved;
    }

    private T[] ReadList<T>(string name) where T : class
    {
        if (Root[name] is not JsonArray array) return [];
        var list = new List<T>();
        foreach (var node in array)
        {
            if (node is not JsonObject) continue;
            try
            {
                if (node.Deserialize<T>(Lists) is { } item) list.Add(item);
            }
            catch (JsonException)
            {
                // A newer version's kind: not shown here, still in the file.
            }
        }
        return [.. list];
    }

    private void SaveInList<T>(string name, string id, T item)
    {
        if (Root[name] is not JsonArray array)
        {
            array = [];
            Root[name] = array;
        }
        var node = JsonSerializer.SerializeToNode(item, Lists);
        for (int i = 0; i < array.Count; i++)
        {
            if (array[i] is not JsonObject o || o.GetString("id") != id) continue;
            array[i] = node;
            Changed?.Invoke(name);
            return;
        }
        array.Add(node);
        Changed?.Invoke(name);
    }

    private void RemoveFromList(string name, string id)
    {
        if (Root[name] is not JsonArray array) return;
        for (int i = array.Count - 1; i >= 0; i--)
            if (array[i] is JsonObject o && o.GetString("id") == id) array.RemoveAt(i);
        if (array.Count == 0) Root.Remove(name);
        Changed?.Invoke(name);
    }

    /// <summary>The app in front has the screen, the others wait in a strip at the left edge (off). 1.x's "stageManager".</summary>
    public bool StageManager { get => Root.GetBool("stageManager", false); set => SetBool("stageManager", value); }

    /// <summary>Every focus timer session turns focus mode on. 1.x's "focusModeWithTimer" (off).</summary>
    public bool FocusModeWithTimer { get => Root.GetBool("focusModeWithTimer", false); set => SetBool("focusModeWithTimer", value); }

    /// <summary>The apps and the sites (words of a browser tab's title) focus mode pauses.</summary>
    public IReadOnlyList<string> FocusBlockedApps { get => Texts("focusBlockedApps"); set => SetTexts("focusBlockedApps", value); }

    public IReadOnlyList<string> FocusBlockedSites { get => Texts("focusBlockedSites"); set => SetTexts("focusBlockedSites", value); }

    /// <summary>DockHub's notifications show during focus too; by default they wait.</summary>
    public bool FocusKeepNotifications { get => Root.GetBool("focusKeepNotifications", false); set => SetBool("focusKeepNotifications", value); }

    public bool FocusHideDock { get => Root.GetBool("focusHideDock", false); set => SetBool("focusHideDock", value); }

    public FocusSound FocusSound { get => Root.GetEnum("focusSound", FocusSound.None); set => SetEnum("focusSound", value); }

    /// <summary>Volume of the focus sound, 5 to 100. 1.x writes 0 (or nothing) for its default, 40.</summary>
    public int FocusSoundVolume
    {
        get => Root.GetInt("focusSoundVolume", 0) is var v and > 0 ? Math.Clamp(v, 5, 100) : 40;
        set => Set("focusSoundVolume", JsonValue.Create(value == 40 ? 0 : Math.Clamp(value, 5, 100)));
    }

    /// <summary>The focus sound only plays when started by hand.</summary>
    public bool FocusSoundManual { get => Root.GetBool("focusSoundManual", false); set => SetBool("focusSoundManual", value); }

    /// <summary>Minutes of focus a week to aim for. 1.x writes 0 (or nothing) for its default, 300.</summary>
    public int FocusWeeklyGoal
    {
        get => Root.GetInt("focusWeeklyGoal", 0) is var v and > 0 ? Math.Clamp(v, 30, 6000) : 300;
        set => Set("focusWeeklyGoal", JsonValue.Create(value == 300 ? 0 : Math.Clamp(value, 30, 6000)));
    }

    /// <summary>Count how long each app is in front, on this PC only (off). 1.x's "screenTime".</summary>
    public bool ScreenTime { get => Root.GetBool("screenTime", false); set => SetBool("screenTime", value); }

    private void SetTexts(string name, IReadOnlyList<string> texts)
    {
        if (Texts(name).SequenceEqual(texts)) return;
        if (texts.Count == 0) Root.Remove(name);
        else Root[name] = new JsonArray([.. texts.Select(t => (JsonNode?)JsonValue.Create(t))]);
        Changed?.Invoke(name);
    }

    // ------------------------------------------------------------------ Assistant (1.x's keys; keys of services in Credential Manager)

    /// <summary>The assistant is on. Off by default: nothing goes to any AI service until the user turns it on. 1.x's "assistantEnabled".</summary>
    public bool AssistantEnabled { get => Root.GetBool("assistantEnabled", false); set => SetBool("assistantEnabled", value); }

    /// <summary>Where answers come from. 1.x's "assistantProvider" (Anthropic).</summary>
    public DockHub.Core.Assistant.AssistantProvider AssistantProvider
    {
        get => Root.GetEnum("assistantProvider", DockHub.Core.Assistant.AssistantProvider.Anthropic);
        set => SetEnum("assistantProvider", value);
    }

    /// <summary>The model's name; empty for the provider's default. 1.x's "assistantModel".</summary>
    public string AssistantModel { get => Root.GetString("assistantModel") ?? ""; set => SetString("assistantModel", value.Trim()); }

    /// <summary>A local server's address, or a command line program's file. 1.x's "assistantAddress".</summary>
    public string AssistantAddress { get => Root.GetString("assistantAddress") ?? ""; set => SetString("assistantAddress", value.Trim()); }

    /// <summary>A few sentences about the day every morning (off by default). 1.x's "assistantDailySummary".</summary>
    public bool AssistantDailySummary { get => Root.GetBool("assistantDailySummary", false); set => SetBool("assistantDailySummary", value); }

    /// <summary>When the summary comes, "HH:mm". 1.x's "assistantSummaryTime" (08:00).</summary>
    public string AssistantSummaryTime
    {
        get => DockHub.Core.Assistant.AssistantLogic.NormalizeTime(Root.GetString("assistantSummaryTime"));
        set => SetString("assistantSummaryTime", DockHub.Core.Assistant.AssistantLogic.NormalizeTime(value));
    }

    /// <summary>The summary also has a few headlines. 1.x's "assistantSummaryNews".</summary>
    public bool AssistantSummaryNews { get => Root.GetBool("assistantSummaryNews", false); set => SetBool("assistantSummaryNews", value); }

    /// <summary>The shaped glass bends what is behind the dock at its edges (off by default). 1.x's "liquidRefraction".</summary>
    public bool LiquidRefraction { get => Root.GetBool("liquidRefraction", false); set => SetBool("liquidRefraction", value); }

    // ------------------------------------------------------------------ Notch

    /// <summary>A dock on every display, not only the main one (off by default). 1.x's "showOnAllDisplays".</summary>
    public bool ShowOnAllDisplays { get => Root.GetBool("showOnAllDisplays", false); set => SetBool("showOnAllDisplays", value); }

    /// <summary>With docks on several displays, each lists only the apps whose windows are on it. 1.x's "runningAppsOnOwnDisplay" (on).</summary>
    public bool RunningAppsOnOwnDisplay { get => Root.GetBool("runningAppsOnOwnDisplay", true); set => SetBool("runningAppsOnOwnDisplay", value); }

    /// <summary>The media notch at the top of the screen (off by default). 1.x's "mediaNotch".</summary>
    public bool MediaNotch { get => Root.GetBool("mediaNotch", false); set => SetBool("mediaNotch", value); }

    public NotchSize MediaNotchSize { get => Root.GetEnum("mediaNotchSize", NotchSize.Medium); set => SetEnum("mediaNotchSize", value); }

    public NotchStyle MediaNotchStyle { get => Root.GetEnum("mediaNotchStyle", NotchStyle.CoverColor); set => SetEnum("mediaNotchStyle", value); }

    /// <summary>The expanded notch shows no lyrics (and asks LRCLIB for none). 1.x's "notchLyricsOff".</summary>
    public bool NotchLyricsOff { get => Root.GetBool("notchLyricsOff", false); set => SetBool("notchLyricsOff", value); }

    /// <summary>1.x's: no device, charger and battery notices in the notch (the wheel's volume still shows).</summary>
    public bool MediaNotchNoActivities { get => Root.GetBool("mediaNotchNoActivities", false); set => SetBool("mediaNotchNoActivities", value); }

    /// <summary>1.x's: the media part of the notch only while the desktop is in front (notices still come).</summary>
    public bool MediaNotchDesktopOnly { get => Root.GetBool("mediaNotchDesktopOnly", false); set => SetBool("mediaNotchDesktopOnly", value); }

    /// <summary>1.x's side indicator: a pill at the right edge shows volume, brightness and microphone changes (off by default).</summary>
    public bool VolumeIndicator { get => Root.GetBool("volumeIndicator", false); set => SetBool("volumeIndicator", value); }

    /// <summary>Windows' own volume indicator is kept out of sight while the side indicator stands in for it.</summary>
    public bool HideWindowsVolumeOsd { get => Root.GetBool("hideWindowsVolumeOsd", false); set => SetBool("hideWindowsVolumeOsd", value); }

    /// <summary>The display the notch is on (device name); null for the dock's display. 1.x's "mediaNotchDisplay".</summary>
    public string? MediaNotchDisplay
    {
        get => Root.GetString("mediaNotchDisplay") is { Length: > 0 } device ? device : null;
        set
        {
            if (MediaNotchDisplay == value) return;
            Root.SetOrRemove("mediaNotchDisplay", value);
            Changed?.Invoke("mediaNotchDisplay");
        }
    }

    // ------------------------------------------------------------------ Top bar

    /// <summary>1.x's top bar settings ("topBar").</summary>
    public TopBarSettings TopBar => _topBar ??= new TopBarSettings(this);

    private TopBarSettings? _topBar;

    internal void Raise(string name) => Changed?.Invoke(name);

    // ------------------------------------------------------------------ Control center

    /// <summary>The control center's tiles in order, from 1.x's "controlCenterTiles" (hidden ones with "!" in front).</summary>
    public IReadOnlyList<ControlCenterLayout.Entry> ControlCenterTiles =>
        ControlCenterLayout.Resolve(Root["controlCenterTiles"] is JsonArray array
            ? array.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var id) ? id : null).OfType<string>()
            : null);

    // ------------------------------------------------------------------ Drag zones

    /// <summary>Holding Shift while dragging a window shows no zones. 1.x's "dragZonesOff".</summary>
    public bool DragZonesOff { get => Root.GetBool("dragZonesOff", false); set => SetBool("dragZonesOff", value); }

    /// <summary>
    /// The drag zone layout of a display by device name, from 1.x's "zoneLayouts" map (local only); a display without
    /// one uses <see cref="WindowLayout.DefaultLayout"/>.
    /// </summary>
    public ZoneLayout ZoneLayoutFor(string device, ScreenBox screen)
    {
        if (Root["zoneLayouts"] is JsonObject map)
            foreach (var (name, value) in map)
                if (string.Equals(name, device, StringComparison.OrdinalIgnoreCase) && value is JsonValue v &&
                    v.TryGetValue<string>(out var text) && Enum.TryParse<ZoneLayout>(text, true, out var layout) &&
                    Enum.IsDefined(layout))
                    return layout;
        return WindowLayout.DefaultLayout(screen);
    }

    /// <summary>Sets a display's drag zone layout, written as 1.x does ("Halves", "Thirds", ...).</summary>
    public void SetZoneLayout(string device, ZoneLayout layout)
    {
        if (Root["zoneLayouts"] is not JsonObject map)
        {
            map = new JsonObject();
            Root["zoneLayouts"] = map;
        }
        var key = map.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, device, StringComparison.OrdinalIgnoreCase)) ?? device;
        if (map[key] is JsonValue old && old.TryGetValue<string>(out var was) && was == layout.ToString()) return;
        map[key] = layout.ToString();
        Changed?.Invoke("zoneLayouts");
    }

    // ------------------------------------------------------------------ Writing

    /// <summary>The text to write: the whole tree, stamped with 2.0's version.</summary>
    public string ToJson()
    {
        Root["version"] = WrittenVersion;
        return Root.ToJsonString(JsonFiles.Indented);
    }

    private void SetEnum<T>(string name, T value) where T : struct, Enum => Set(name, JsonValue.Create(value.ToString()));

    private void SetBool(string name, bool value) => Set(name, JsonValue.Create(value));

    private void SetString(string name, string value) => Set(name, JsonValue.Create(value));

    private void SetNumber(string name, double value) => Set(name, JsonValue.Create(value));

    private void Set(string name, JsonValue value)
    {
        if (Root[name] is JsonValue old && JsonNode.DeepEquals(old, value)) return;
        Root[name] = value;
        Changed?.Invoke(name);
    }
}
