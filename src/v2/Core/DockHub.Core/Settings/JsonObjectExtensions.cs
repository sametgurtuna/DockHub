using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DockHub.Core.Settings;

/// <summary>Typed, forgiving reads from settings objects: a missing or wrong value gives the default, never an exception.</summary>
public static class JsonObjectExtensions
{
    public static string? GetString(this JsonObject o, string name)
        => o[name] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    public static bool GetBool(this JsonObject o, string name, bool fallback)
        => o[name] is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? v.GetValue<bool>() : fallback;

    public static double GetDouble(this JsonObject o, string name, double fallback)
    {
        if (o[name] is not JsonValue v) return fallback;
        if (v.GetValueKind() == JsonValueKind.Number && Number(v) is double n && double.IsFinite(n)) return n;
        double d;
        // Numbers written as text (by hand) are accepted too.
        return v.GetValueKind() == JsonValueKind.String && double.TryParse(v.GetValue<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out d) && double.IsFinite(d)
            ? d : fallback;
    }

    /// <summary>A number from parsed JSON or one set in code (an int stays an int inside a JsonValue).</summary>
    private static double? Number(JsonValue v)
    {
        if (v.TryGetValue(out double d)) return d;
        if (v.TryGetValue(out int i)) return i;
        if (v.TryGetValue(out long l)) return l;
        if (v.TryGetValue(out float f)) return f;
        if (v.TryGetValue(out decimal m)) return (double)m;
        return null;
    }

    public static int GetInt(this JsonObject o, string name, int fallback)
    {
        double d = o.GetDouble(name, double.NaN);
        return double.IsNaN(d) || d < int.MinValue || d > int.MaxValue ? fallback : (int)Math.Round(d);
    }

    /// <summary>Enums are written by name; reading ignores case, as 1.x does. Unknown names give the default.</summary>
    public static T GetEnum<T>(this JsonObject o, string name, T fallback, params (string From, T To)[] aliases) where T : struct, Enum
    {
        string? text = o.GetString(name);
        if (text is null) return fallback;
        foreach (var (from, to) in aliases)
            if (string.Equals(text, from, StringComparison.OrdinalIgnoreCase)) return to;
        return Enum.TryParse(text, ignoreCase: true, out T value) && Enum.IsDefined(value) ? value : fallback;
    }

    /// <summary>Sets the value; null removes the name, as 1.x leaves out empty optional fields.</summary>
    public static void SetOrRemove(this JsonObject o, string name, string? value)
    {
        if (value is null) o.Remove(name);
        else o[name] = value;
    }

    public static void SetOrRemove(this JsonObject o, string name, bool? value)
    {
        if (value is null) o.Remove(name);
        else o[name] = value.Value;
    }
}
