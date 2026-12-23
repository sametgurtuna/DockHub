using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace DockHub.Core.Language;

/// <summary>
/// A text with values in it, written as an ordinary interpolated string: $"{n} min left" is looked up as
/// "{0} min left", so its translation can put the values elsewhere. The compiler makes one where a parameter asks for it.
/// </summary>
[InterpolatedStringHandler]
public readonly struct Phrase
{
    private readonly StringBuilder _key;
    private readonly List<object?> _values;

    public Phrase(int literalLength, int formattedCount)
    {
        _key = new StringBuilder(literalLength + formattedCount * 3);
        _values = new List<object?>(formattedCount);
    }

    public void AppendLiteral(string text) => _key.Append(text.Replace("{", "{{").Replace("}", "}}"));

    public void AppendFormatted<T>(T value, string? format = null)
    {
        _key.Append('{').Append(_values.Count);
        if (format is not null) _key.Append(':').Append(format);
        _key.Append('}');
        _values.Add(value);
    }

    /// <summary>The words with {0}, {1} for the values: the key in the translation tables.</summary>
    public string Key => _key.ToString();

    /// <summary>As written, without a translation.</summary>
    public override string ToString() => string.Format(CultureInfo.CurrentCulture, Key, _values.ToArray());

    public string In(string code)
    {
        if (Phrases.Find(code, Key) is { } translated)
        {
            try
            {
                return string.Format(CultureInfo.CurrentCulture, translated, _values.ToArray());
            }
            catch (FormatException)
            {
                // A table with a mistake: English then.
            }
        }
        return ToString();
    }
}
