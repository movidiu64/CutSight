using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;

namespace CutSight.Core.Editing;

/// <summary>
/// The places in the CUTSIGHT comments of a mill, moved along with the program: the stock, the clamps, the vise, the chuck and the
/// rotary axes. One that the comment leaves out is 0, or the top of a bar, and is written when it is no longer that.
/// </summary>
internal static class SettingsPlaces
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>A number in a comment: also with a decimal comma, as <see cref="ProgramSettings"/> reads it.</summary>
    public const string Value = @"(?<value>[-+]?(?:\d+(?:[.,]\d*)?|[.,]\d+))";

    /// <summary>A place in a comment: X10, X=10, X0,5.</summary>
    public static readonly Regex Place = new(@"(?<![A-Z])(?<letter>[XYZ])\s*=?\s*" + Value, Options);

    private static readonly Regex Word = new(@"(?<![A-Z])(?<letter>[A-Z])\s*=?\s*" + Value, Options);
    private static readonly Regex VisePlaces = new(@"^(?<along>[XY])\s", Options);
    private static readonly Regex ReversedWord = new(@"\s*\bREVERSED?$", Options);

    public static double Number(string text) => double.Parse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>Whether a program says where its rotary table A is.</summary>
    public static bool HasRotary(IEnumerable<string> lines) =>
        lines.Any(l => l.Contains(ProgramSettings.Keyword, StringComparison.OrdinalIgnoreCase)
            && ProgramSettings.Comment.Matches(l).Any(m => ProgramSettings.KeyOf(m.Groups["text"].Value.Trim()) == SettingsComments.Rotary));

    /// <param name="shift">In the units of the program.</param>
    /// <param name="hasRotary">See <see cref="HasRotary"/>: a bar along X without Y and Z lies round that axis.</param>
    public static string Shifted(string line, Vec3 shift, bool hasRotary) => ProgramSettings.Comment.Replace(line, comment =>
    {
        var text = comment.Groups["text"];
        string trimmed = text.Value.Trim();
        if (ProgramSettings.Entry.Match(trimmed) is not { Success: true } entry)
            return comment.Value;
        var rest = entry.Groups["rest"];
        string now = ProgramSettings.KeyOf(trimmed) switch
        {
            SettingsComments.Stock => Piece(rest.Value, shift, hasRotary),
            SettingsComments.Clamp => Piece(rest.Value, shift, true),
            SettingsComments.Chuck => Moved(rest.Value, shift, ""),
            SettingsComments.Rotary => ReversedWord.Match(rest.Value) is { Success: true } reversed
                ? Moved(rest.Value[..reversed.Index], shift, "YZ") + rest.Value[reversed.Index..] : Moved(rest.Value, shift, "YZ"),
            SettingsComments.Axes => Axes(rest.Value, shift),
            SettingsComments.Vise => ViseMoved(rest.Value, shift),
            _ => rest.Value,
        };
        if (now == rest.Value)
            return comment.Value;
        int at = text.Index - comment.Index + (text.Length - text.Value.TrimStart().Length) + rest.Index;
        return comment.Value[..at] + now + comment.Value[(at + rest.Length)..];
    });

    private static string Piece(string text, Vec3 shift, bool onRotary)
    {
        var letters = Word.Matches(text).Select(m => char.ToUpperInvariant(m.Groups["letter"].Value[0])).ToList();
        if (!letters.Contains('D'))
            return Moved(text, shift, "");
        if (letters.Count(l => l == 'X') == 2)
            return Moved(text, shift, onRotary && !letters.Contains('Y') && !letters.Contains('Z') ? "" : "YZ"); // a bar along X
        return Moved(text, shift, letters.Contains('L') ? "XYZ" : "XY");
    }

    private static string Axes(string text, Vec3 shift)
    {
        var all = new StringBuilder();
        int at = 0;
        while (ProgramSettings.AxisOf.Match(text, at) is { Success: true } axis)
        {
            var places = axis.Groups["places"];
            // What is said of a head is no place: it turns about the tip of the tool.
            string now = axis.Groups["kind"].Value.Equals("HEAD", StringComparison.OrdinalIgnoreCase) ? places.Value
                : Moved(places.Value, shift, axis.Groups["letter"].Value.ToUpperInvariant() switch
                {
                    "A" => "YZ",
                    "B" => "XZ",
                    _ => Word.Matches(places.Value).Any(m => m.Groups["letter"].Value is "D" or "d") ? "XYZ" : "XY", // Z is the top of its disc
                });
            all.Append(text, at, places.Index - at).Append(now);
            at = axis.Index + axis.Length;
            all.Append(text, places.Index + places.Length, at - places.Index - places.Length);
        }
        return all.Append(text, at, text.Length - at).ToString();
    }

    private static string ViseMoved(string text, Vec3 shift)
    {
        if (VisePlaces.Match(text) is not { Success: true } vise)
            return text;
        // C is the middle of the jaws along the side of the stock.
        double centre = vise.Groups["along"].Value is "X" or "x" ? shift.Y : shift.X;
        return text[..vise.Length] + Word.Replace(text[vise.Length..], m => char.ToUpperInvariant(m.Groups["letter"].Value[0]) switch
        {
            'Z' => With(m, shift.Z),
            'C' => With(m, centre),
            _ => m.Value,
        });
    }

    /// <summary>The places of a text moved, and those of <paramref name="needed"/> written that are not there: they were 0.</summary>
    private static string Moved(string text, Vec3 shift, string needed)
    {
        var found = Place.Matches(text).Select(m => char.ToUpperInvariant(m.Groups["letter"].Value[0])).ToHashSet();
        string moved = Place.Replace(text, m => With(m, Along(shift, m.Groups["letter"].Value[0])));
        foreach (char axis in needed.Where(a => !found.Contains(a) && Along(shift, a) != 0))
            moved = $"{moved.TrimEnd()} {axis}{OriginShift.Add("0", Along(shift, axis), Dialect.Generic, inComment: true)}";
        return moved;
    }

    private static string With(Match word, double by)
    {
        var value = word.Groups["value"];
        return by == 0 ? word.Value : word.Value[..(value.Index - word.Index)] + OriginShift.Add(value.Value.Replace(',', '.'), by, Dialect.Generic, inComment: true);
    }

    private static double Along(Vec3 v, char axis) => char.ToUpperInvariant(axis) switch { 'X' => v.X, 'Y' => v.Y, _ => v.Z };
}
