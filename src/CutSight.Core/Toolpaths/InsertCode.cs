using System.Globalization;
using System.Text.RegularExpressions;

namespace CutSight.Core.Toolpaths;

/// <summary>
/// The code of an indexable insert (ISO 1832): shape, clearance angle, tolerance, type, length of the edge, thickness and nose radius, as in
/// CNMG120408. The inch code (ANSI, CNMG-432) is read into the same.
/// </summary>
/// <param name="Size">The two digits of the edge: 12; of a round insert its diameter.</param>
/// <param name="Thickness">The two characters of the thickness: 04, T3.</param>
/// <param name="Radius">The two characters of the nose radius: 08; M0 for a round insert.</param>
public sealed record InsertCode(char Shape, char Clearance, char Tolerance, char Type, string Size, string Thickness, string Radius)
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Letters = @"\b([ABCDEHKLMOPRSTVW])([ABCDEFGNOP])([ACEFGHJKLMNU])([AFGJMNQRTUWX])\s*-?\s*";

    private static readonly Regex Iso = new(Letters + @"(\d{2})\s?([T\d]\d)\s?(\d{2}|M0)(?!\d)", Options);

    // Inscribed circle in 1/8", thickness in 1/16", corner radius in 1/64".
    private static readonly Regex Ansi = new(Letters + @"(\d(?:\.\d+)?|\(\d(?:\.\d+)?\))(\d|\(\d\.\d+\)|\.5\d?)([\dV])(?![\d])", Options);

    /// <summary>The corner angle of each shape, degrees; 360 for a round one.</summary>
    private static readonly Dictionary<char, double> Angles = new()
    {
        ['A'] = 85, ['B'] = 82, ['C'] = 80, ['D'] = 55, ['E'] = 75, ['H'] = 120, ['K'] = 55, ['L'] = 90, ['M'] = 86,
        ['O'] = 135, ['P'] = 108, ['R'] = 360, ['S'] = 90, ['T'] = 60, ['V'] = 35, ['W'] = 80,
    };

    private static readonly Dictionary<char, double> Clearances = new()
    {
        ['N'] = 0, ['A'] = 3, ['B'] = 5, ['C'] = 7, ['P'] = 11, ['D'] = 15, ['E'] = 20, ['F'] = 25, ['G'] = 30,
    };

    private static readonly Dictionary<string, double> Thicknesses = new()
    {
        ["01"] = 1.59, ["T1"] = 1.98, ["02"] = 2.38, ["T2"] = 2.78, ["03"] = 3.18, ["T3"] = 3.97, ["04"] = 4.76, ["05"] = 5.56, ["06"] = 6.35,
        ["07"] = 7.94, ["09"] = 9.52,
    };

    /// <summary>The usual inscribed circles, mm.</summary>
    private static readonly double[] Circles = [3.97, 4.76, 5.56, 6.35, 7.94, 9.525, 12.7, 15.875, 19.05, 25.4];

    /// <summary>The shapes that are common on a lathe.</summary>
    public static IReadOnlyList<char> CommonShapes { get; } = ['C', 'W', 'D', 'V', 'T', 'S', 'R', 'K'];

    /// <summary>The clearance angles that are common on a lathe: letter and degrees.</summary>
    public static IReadOnlyList<(char Letter, double Degrees)> CommonClearances { get; } = [.. "NBCPDE".Select(c => (c, Clearances[c]))];

    /// <summary>The nose radii that the code has, mm.</summary>
    public static IReadOnlyList<double> CommonRadii { get; } = [0.1, 0.2, 0.4, 0.8, 1.2, 1.6, 2, 2.4, 3.2];

    public static double AngleOf(char shape) => Angles[shape];

    /// <summary>The first code in a text, and where it stands.</summary>
    public static (InsertCode Code, Match Match)? Find(string text)
    {
        if (Iso.Match(text) is { Success: true } iso)
            return (new InsertCode(Letter(iso, 1), Letter(iso, 2), Letter(iso, 3), Letter(iso, 4), iso.Groups[5].Value, iso.Groups[6].Value.ToUpperInvariant(), iso.Groups[7].Value.ToUpperInvariant()), iso);
        if (Ansi.Match(text) is not { Success: true } ansi)
            return null;
        static double Number(Group g) => double.Parse(g.Value.Trim('(', ')'), NumberStyles.Float, CultureInfo.InvariantCulture);
        char shape = Letter(ansi, 1);
        double circle = Number(ansi.Groups[5]) * 25.4 / 8, radius = ansi.Groups[7].Value is "V" or "v" ? 0.1 : Number(ansi.Groups[7]) * 25.4 / 64;
        double thickness = Number(ansi.Groups[6]) * 25.4 / 16;
        return (new InsertCode(shape, Letter(ansi, 2), Letter(ansi, 3), Letter(ansi, 4), SizeOf(shape, circle), Thicknesses.MinBy(t => Math.Abs(t.Value - thickness)).Key, RadiusCode(radius))
        {
            Inch = ansi.Value.ToUpperInvariant(),
            Circle = circle,
            NoseRadius = radius,
        }, ansi);

        static char Letter(Match m, int group) => char.ToUpperInvariant(m.Groups[group].Value[0]);
    }

    public static InsertCode? Parse(string text) => Find(text)?.Code;

    /// <summary>The inch code it was read from; null for a metric one.</summary>
    public string? Inch { get; init; }

    /// <summary>The inscribed circle, mm.</summary>
    public double Circle
    {
        get => OwnCircle ?? CircleOf(Shape, Size);
        init => OwnCircle = value;
    }

    private double? OwnCircle { get; init; }

    public double Angle => Angles[Shape];

    public double ClearanceAngle => Clearances.GetValueOrDefault(Clearance);

    public double ThicknessMm => Thicknesses.GetValueOrDefault(Thickness, 4.76);

    /// <summary>The length of the cutting edge, mm: the digits of the code are only the whole millimetres of it.</summary>
    public double Edge => EdgeOf(Shape, Circle);

    /// <summary>The nose radius, mm; of a round insert half its diameter.</summary>
    public double NoseRadius
    {
        get => OwnRadius ?? (Shape == 'R' ? Circle / 2 : double.TryParse(Radius, NumberStyles.None, CultureInfo.InvariantCulture, out double tenths) ? tenths / 10 : 0);
        init => OwnRadius = value;
    }

    private double? OwnRadius { get; init; }

    /// <summary>The same insert with another nose radius; its code has only tenths of a millimetre.</summary>
    public InsertCode WithRadius(double radius) => this with { Radius = RadiusCode(radius), Inch = null, OwnRadius = null, OwnCircle = null };

    public InsertCode WithSize(string size) => this with { Size = size, Thickness = UsualThickness(Shape, Clearance, size), Inch = null, OwnRadius = null, OwnCircle = null };

    /// <summary>Another clearance: the type follows, as inserts with clearance have a screw through them and those without one a plain hole.</summary>
    public InsertCode WithClearance(char clearance) => this with
    {
        Clearance = clearance,
        Type = clearance == 'N' ? 'G' : 'T',
        Thickness = UsualThickness(Shape, clearance, Size),
        Inch = null,
        OwnRadius = null,
        OwnCircle = null,
    };

    /// <summary>A common insert of a shape.</summary>
    public static InsertCode Usual(char shape, bool clearance = false)
    {
        string size = (shape, clearance) switch
        {
            ('C', true) => "09", ('C', false) => "12", ('W', true) => "06", ('W', false) => "08", ('D', true) => "11", ('D', false) => "15",
            ('T', true) => "11", ('K' or 'T' or 'V', _) => "16", ('S', true) => "09", ('R', _) => "10", _ => "12",
        };
        char angle = clearance || shape == 'R' ? 'C' : 'N';
        return new InsertCode(shape, angle, 'M', angle == 'N' ? 'G' : 'T', size, UsualThickness(shape, angle, size), shape == 'R' ? "M0" : "08");
    }

    /// <summary>The sizes that a shape is made in, by the two digits of the code.</summary>
    public static IReadOnlyList<string> Sizes(char shape) => shape == 'R' ? ["06", "08", "10", "12", "16", "20", "25"]
        : [.. Circles.Where(c => EdgeOf(shape, c) is >= 4 and < 34).Select(c => SizeOf(shape, c)).Distinct()];

    // Whole millimetres of the edge; that of a triangle in a circle of 1/4" is 10.998 and has 11 in its code.
    private static int Digits(char shape, double circle) => (int)Math.Floor(EdgeOf(shape, circle) + 0.01);

    private static string SizeOf(char shape, double circle) => Digits(shape, circle).ToString("00", CultureInfo.InvariantCulture);

    private static double CircleOf(char shape, string size)
    {
        double digits = double.Parse(size, CultureInfo.InvariantCulture);
        if (shape == 'R')
            return digits;
        foreach (double circle in Circles)
        {
            if (Digits(shape, circle) == (int)digits)
                return circle;
        }
        return digits * 10 / EdgeOf(shape, 10); // not a usual one
    }

    /// <summary>The edge of a shape round a circle that touches all its sides.</summary>
    private static double EdgeOf(char shape, double circle)
    {
        static double Cot(double degrees) => 1 / Math.Tan(degrees * Math.PI / 180);
        return shape switch
        {
            'R' => circle,
            'T' => circle * Math.Sqrt(3),
            'W' => circle / 2 * (Cot(40) + Cot(80)), // from the corner of 80° to that of 160°
            'H' or 'O' or 'P' => circle * Cot(Angles[shape] / 2),
            'L' => 1.5 * circle, // the longer side, for which there is no rule
            'K' or 'A' or 'B' => circle * 1.6,
            _ => circle / Math.Sin(Angles[shape] * Math.PI / 180),
        };
    }

    private static string UsualThickness(char shape, char clearance, string size)
    {
        double circle = CircleOf(shape, size);
        return circle < 6 ? "02" : circle < 7 ? clearance == 'N' ? "03" : "02" : circle < 8 ? "03" : circle < 11 ? clearance == 'N' ? shape is 'V' or 'T' or 'W' ? "04" : "03" : "T3"
            : circle < 13 ? shape == 'D' && clearance == 'N' ? "06" : "04" : "06";
    }

    private static string RadiusCode(double radius) => ((int)Math.Round(radius * 10, MidpointRounding.AwayFromZero)).ToString("00", CultureInfo.InvariantCulture);

    public override string ToString() => Inch ?? $"{Shape}{Clearance}{Tolerance}{Type}{Size}{Thickness}{Radius}";
}
