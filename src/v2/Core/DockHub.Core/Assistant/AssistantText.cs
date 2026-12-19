using System.Globalization;

namespace DockHub.Core.Assistant;

/// <summary>
/// The assistant's few user-facing sentences (the confirmation card), in English unless the app gives a translation.
/// 1.x read them from its string tables; 2.0's app sets <see cref="Translate"/> from its own strings.
/// </summary>
public static class AssistantText
{
    public static Func<string, string> Translate { get; set; } = text => text;

    public static string T(string text, params object[] args) =>
        args.Length == 0 ? Translate(text) : string.Format(CultureInfo.CurrentCulture, Translate(text), args);
}
