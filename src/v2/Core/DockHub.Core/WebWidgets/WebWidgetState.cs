using System.Text.Json;
using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;

namespace DockHub.Core.WebWidgets;

/// <summary>The small files web widgets keep under %AppData%\DockHub\data, where 1.x keeps them (the same names).</summary>
public static class WebWidgetState
{
    public static T Load<T>(string folder, string name) where T : new()
    {
        string path = Path.Combine(folder, name + ".json");
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) is { } value) return value;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Warn($"{name}: {e.Message}");
        }
        return new T();
    }

    public static void Save<T>(string folder, string name, T value)
    {
        try { JsonFiles.WriteAtomic(Path.Combine(folder, name + ".json"), JsonSerializer.Serialize(value, Options)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"{name}: {e.Message}"); }
    }

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
}
