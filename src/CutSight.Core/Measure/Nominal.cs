using System.Globalization;
using System.Text.RegularExpressions;

namespace CutSight.Core.Measure;

/// <summary>
/// The size a dimension should have, as on the drawing: <c>30</c>, <c>30 ±0.02</c>, <c>30 +0.02 -0.01</c>, <c>30 H7</c>.
/// Without a tolerance only the deviation is told. Millimetres, or degrees for an angle.
/// </summary>
/// <param name="Upper">Largest allowed deviation; null without a tolerance.</param>
/// <param name="Lower">Smallest allowed deviation; null without a tolerance.</param>
/// <param name="Text">As typed, for showing and changing it again.</param>
public sealed record Nominal(double Size, double? Upper, double? Lower, string Text)
{
    private const string Number = @"(?:\d+(?:[.,]\d*)?|[.,]\d+)";

    private static readonly Regex Written = new(
        $@"^\s*[ØR]?\s*(?<size>[+-]?{Number})\s*(?:mm|°|in|"")?\s*(?:(?:±|\+\s*/?\s*-)\s*(?<both>{Number})|(?<fit>H|h|JS|js)\s*(?<grade>\d{{1,2}})"
        + $@"|(?<one>[+-]\s*{Number}|0)(?:\s*[/\s]\s*(?<two>[+-]?\s*{Number}))?)?\s*$", RegexOptions.CultureInvariant);

    // ISO 286-1: the standard tolerances IT5 to IT11 (µm), for sizes up to and including the first number (mm).
    private static readonly (double UpTo, int[] Grades)[] IsoTolerances =
    [
        (3, [4, 6, 10, 14, 25, 40, 60]), (6, [5, 8, 12, 18, 30, 48, 75]), (10, [6, 9, 15, 22, 36, 58, 90]),
        (18, [8, 11, 18, 27, 43, 70, 110]), (30, [9, 13, 21, 33, 52, 84, 130]), (50, [11, 16, 25, 39, 62, 100, 160]),
        (80, [13, 19, 30, 46, 74, 120, 190]), (120, [15, 22, 35, 54, 87, 140, 220]), (180, [18, 25, 40, 63, 100, 160, 250]),
        (250, [20, 29, 46, 72, 115, 185, 290]), (315, [23, 32, 52, 81, 130, 210, 320]), (400, [25, 36, 57, 89, 140, 230, 360]),
        (500, [27, 40, 63, 97, 155, 250, 400]),
    ];

    private const int FirstGrade = 5;

    /// <summary>What was typed, in the units shown (<paramref name="scale"/> = mm in one of them); null when it cannot be read.</summary>
    public static Nominal? Parse(string text, double scale = 1)
    {
        if (Written.Match(text) is not { Success: true } m)
            return null;
        double Value(string group) => double.Parse(m.Groups[group].Value.Replace(" ", "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture) * scale;
        double size = Value("size");
        text = text.Trim();
        if (m.Groups["both"].Success)
            return new Nominal(size, Value("both"), -Value("both"), text);
        if (m.Groups["fit"].Success)
        {
            int grade = int.Parse(m.Groups["grade"].Value, CultureInfo.InvariantCulture) - FirstGrade;
            var row = IsoTolerances.FirstOrDefault(r => Math.Abs(size) <= r.UpTo + 1e-9);
            if (row.Grades is null || grade < 0 || grade >= row.Grades.Length || size <= 0)
                return null;
            double width = row.Grades[grade] / 1000.0;
            return m.Groups["fit"].Value switch
            {
                "H" => new Nominal(size, width, 0, text),
                "h" => new Nominal(size, 0, -width, text),
                _ => new Nominal(size, width / 2, -width / 2, text),
            };
        }
        if (!m.Groups["one"].Success)
            return new Nominal(size, null, null, text);
        double one = Value("one"), two = m.Groups["two"].Success ? Value("two") : 0;
        return new Nominal(size, Math.Max(one, two), Math.Min(one, two), text);
    }

    public double Deviation(double value) => value - Size;

    /// <summary>Whether a value is within the tolerance; null without one.</summary>
    public bool? Accepts(double value) => Upper is double upper && Lower is double lower
        ? Deviation(value) <= upper + 1e-6 && Deviation(value) >= lower - 1e-6 : null;
}
