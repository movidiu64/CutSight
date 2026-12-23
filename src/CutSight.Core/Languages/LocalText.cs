using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace CutSight.Core.Languages;

/// <summary>
/// A text for people, written in English in the code and shown in their language. It keeps the English pattern and the
/// values in it apart, so it can be translated when it is shown. An interpolated string becomes one by itself:
/// <code>LocalText text = $"T{tool}: {depth:0.##} mm deep";</code>
/// Its pattern, <c>T{0}: {1:0.##} mm deep</c>, is what the language files translate. A format with bars chooses a word by
/// a number: <c>{count:line|lines}</c>; a translation may have more forms (<see cref="Language.Plural"/>).
/// </summary>
[InterpolatedStringHandler]
public sealed class LocalText : IEquatable<LocalText>
{
    private readonly StringBuilder? _building;
    private readonly List<object?> _values;
    private string? _pattern, _english;

    public LocalText(int literalLength, int formattedCount)
    {
        _building = new StringBuilder(literalLength + 4 * formattedCount);
        _values = new List<object?>(formattedCount);
    }

    private LocalText(string pattern, List<object?> values) => (_pattern, _values) = (pattern, values);

    [return: NotNullIfNotNull(nameof(text))]
    public static implicit operator LocalText?(string? text) => text is null ? null : new(Escape(text), []);

    /// <summary>From a pattern as for <see cref="string.Format(string, object?[])"/>.</summary>
    public static LocalText Format(string pattern, params object?[] values) => new(pattern, [.. values]);

    /// <summary>The English pattern: the key of the language files.</summary>
    public string Pattern => _pattern ??= _building!.ToString();

    /// <summary>The values that are texts themselves.</summary>
    public IEnumerable<LocalText> TextsInside => _values.OfType<LocalText>();

    public string English => _english ??= Fill(Pattern, _values, null);

    /// <summary>In the language chosen, or in English when it is not translated.</summary>
    public string Local => In(Language.Current);

    public string In(Language language) =>
        Fill(language.Find(Pattern) ?? Pattern, _values, language);

    public override string ToString() => English;

    public bool Equals(LocalText? other) => other is not null && English == other.English;

    public static bool operator ==(LocalText? one, LocalText? other) => one is null ? other is null : one.Equals(other);

    public static bool operator !=(LocalText? one, LocalText? other) => !(one == other);

    public override bool Equals(object? obj) => Equals(obj as LocalText);

    public override int GetHashCode() => English.GetHashCode(StringComparison.Ordinal);

    public void AppendLiteral(string value) => _building!.Append(Escape(value));

    public void AppendFormatted<T>(T value, string? format = null)
    {
        _building!.Append(CultureInfo.InvariantCulture, $"{{{_values.Count}");
        if (format is not null) _building.Append(':').Append(format);
        _building.Append('}');
        _values.Add(value);
    }

    private static string Escape(string text) => text.Replace("{", "{{").Replace("}", "}}");

    /// <summary>Puts the values in their places. Numbers are written the same in all languages, as on the machine.</summary>
    private static string Fill(string pattern, List<object?> values, Language? language)
    {
        var text = new StringBuilder(pattern.Length + 16);
        foreach (var (literal, index, format) in Parts(pattern))
        {
            if (index < 0)
            {
                text.Append(literal);
                continue;
            }
            object? value = index < values.Count ? values[index] : null;
            if (format?.Contains('|') == true)
                text.Append((language ?? Language.English).Plural(format.Split('|'), Convert.ToDouble(value, CultureInfo.InvariantCulture)));
            else if (value is LocalText inner)
                text.Append(language is null ? inner.English : inner.In(language));
            else if (value is IFormattable formattable)
                text.Append(formattable.ToString(format, CultureInfo.InvariantCulture));
            else
                text.Append(value);
        }
        return text.ToString();
    }

    /// <summary>The pieces of a pattern: literal text (index −1), or the place of a value with its format.</summary>
    internal static IEnumerable<(string Literal, int Index, string? Format)> Parts(string pattern)
    {
        int from = 0;
        for (int at = 0; at < pattern.Length; at++)
        {
            char c = pattern[at];
            if (c is not ('{' or '}'))
                continue;
            if (at + 1 < pattern.Length && pattern[at + 1] == c)
            {
                yield return (pattern[from..(at + 1)], -1, null); // {{ is {
                from = ++at + 1;
                continue;
            }
            int end = pattern.IndexOf('}', at);
            string inside = c == '{' && end > at ? pattern[(at + 1)..end] : "";
            int colon = inside.IndexOf(':');
            if (!int.TryParse(colon < 0 ? inside : inside[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out int index))
                throw new FormatException($"Not a pattern: {pattern}");
            if (at > from)
                yield return (pattern[from..at], -1, null);
            yield return ("", index, colon < 0 ? null : inside[(colon + 1)..]);
            at = end;
            from = end + 1;
        }
        if (from < pattern.Length)
            yield return (pattern[from..], -1, null);
    }
}
