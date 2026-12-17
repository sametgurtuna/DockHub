using DockHub.Widgets.BuiltIn;

namespace DockHub.Widgets;

/// <summary>
/// The widgets DockHub 2.0 has so far. Ids and variant ids are 1.x's, so items people already have on their dock
/// come up by themselves. Types 2.0 hasn't rebuilt yet stay in config.json and are skipped (plans/v2.0-yol-haritasi.md, Faz 5).
/// </summary>
public static class WidgetCatalog
{
    public static IReadOnlyList<WidgetKind> BuiltIn { get; } =
    [
        new("clock", "Clock", ["digital", "analog", "calendar"], () => new ClockWidget()),
        new("system", "CPU and memory", ["numbers", "rings", "bars"], () => new SystemWidget()),
    ];

    public static WidgetKind? Find(string? id) => BuiltIn.FirstOrDefault(k => k.Id == id);
}
