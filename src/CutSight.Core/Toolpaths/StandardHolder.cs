using System.Globalization;
using System.Text.RegularExpressions;

namespace CutSight.Core.Toolpaths;

/// <summary>What holds the tool.</summary>
public enum HolderKind
{
    /// <summary>A collet chuck, ER by ISO 15488 (DIN 6499).</summary>
    Collet,

    /// <summary>A holder with a screw on the flat of the shank, by DIN 6359.</summary>
    Weldon,

    /// <summary>A hydraulic chuck.</summary>
    Hydraulic,

    /// <summary>A shrink fit chuck, with its 4.5° cone.</summary>
    Shrink,

    /// <summary>An arbor for face mills, by DIN 6357; its size is that of the spigot.</summary>
    Arbor,
}

/// <summary>The end of a holder that goes into the spindle, and the flange under it, mm.</summary>
/// <param name="Flange">Diameter of the flange.</param>
/// <param name="FlangeEnd">From the gauge line at the nose of the spindle down to the lower face of the flange.</param>
public sealed record SpindleTaper(string Name, double Flange, double FlangeEnd)
{
    /// <summary>The tapers by their standards: JIS B 6339 (BT), ISO 7388-1 (SK), ASME B5.50 (CAT), DIN 69893 / ISO 12164 (HSK).</summary>
    public static IReadOnlyList<SpindleTaper> All { get; } =
    [
        new("BT30", 46, 22), new("BT40", 63, 27), new("BT50", 100, 38),
        new("SK30", 50, 19.1), new("SK40", 63.55, 19.1), new("SK50", 97.5, 19.1),
        new("CAT40", 63.5, 19.05), new("CAT50", 98.425, 19.05),
        new("HSK-A40", 40, 20), new("HSK-A50", 50, 26), new("HSK-A63", 63, 26), new("HSK-A80", 80, 26), new("HSK-A100", 100, 29),
        new("HSK-E32", 32, 20), new("HSK-E40", 40, 20), new("HSK-E50", 50, 26), new("HSK-F63", 63, 26),
    ];

    /// <summary>The nose of a spindle with a 40 taper, mm.</summary>
    public const double UsualNose = 88.882;

    /// <summary>
    /// Diameter of the nose of the spindle, mm: ISO 297 / DIN 2079 for the steep tapers. The standards leave that of an HSK spindle to its maker:
    /// taken as wide as that of the steep taper of its size. The housing behind it is wider still.
    /// </summary>
    public double Nose => Flange < 55 ? 69.832 : Flange < 90 ? UsualNose : 128.57;

    /// <summary>The taper by its name, also as HSK63A or HSK A63.</summary>
    public static SpindleTaper? Find(string name)
    {
        string plain = Plain(name);
        return All.FirstOrDefault(t => Plain(t.Name) == plain);

        static string Plain(string text)
        {
            text = text.Replace("-", "").Replace(" ", "").ToUpperInvariant();
            return text.StartsWith("HSK", StringComparison.Ordinal) && text.Length > 4 && char.IsLetter(text[^1]) ? "HSK" + text[^1] + text[3..^1] : text;
        }
    }
}

/// <summary>
/// A holder by its name, as in the catalogues: the taper, what holds the tool with its size, and the length from the nose of the
/// spindle to the end of the holder (A in the catalogues), such as BT40-ER32-70 or HSK-A63-SHRINK12-90. Its shape is that of the
/// standards; what they leave open is taken from makers, on the wide side.
/// </summary>
public sealed partial record StandardHolder(SpindleTaper Taper, HolderKind Kind, double Size, double Length)
{
    /// <summary>A size of a kind of holder, mm.</summary>
    /// <param name="Diameter">Beside the tool.</param>
    /// <param name="Body">Further up; the same where the holder is a cylinder.</param>
    /// <param name="From">Where a hydraulic chuck gets wide, from its end up.</param>
    private readonly record struct Shape(double Size, double Diameter, double Body, double From = 0);

    // Collet chucks: the nut; the body behind it is drawn as wide. The widest of the makers looked at.
    private static readonly Shape[] Nuts = [new(11, 19, 19), new(16, 28, 28), new(20, 35, 35), new(25, 42, 42), new(32, 50, 50), new(40, 63, 63)];

    private static readonly Shape[] Weldons =
    [
        new(6, 25, 25), new(8, 28, 28), new(10, 35, 35), new(12, 42, 42), new(14, 44, 44), new(16, 48, 48),
        new(18, 50, 50), new(20, 52, 52), new(25, 65, 65), new(32, 72, 72), new(40, 80, 80),
    ];

    // The slim end is as long as the shank goes in; from there on the wide body.
    private static readonly Shape[] Hydraulics =
    [
        new(6, 26, 50, 37), new(8, 28, 50, 37), new(10, 30, 50, 41), new(12, 32, 50, 46), new(14, 34, 50, 46), new(16, 38, 50, 49),
        new(18, 40, 50, 49), new(20, 42, 50, 51), new(25, 57, 63, 57), new(32, 63, 70, 61),
    ];

    private static readonly Shape[] Shrinks =
    [
        new(6, 21, 27), new(8, 21, 27), new(10, 24, 32), new(12, 24, 32), new(14, 27, 34), new(16, 27, 34),
        new(18, 33, 42), new(20, 33, 42), new(25, 44, 53), new(32, 44, 53),
    ];

    private static readonly Shape[] Arbors = [new(16, 38, 38), new(22, 48, 48), new(27, 58, 58), new(32, 78, 78), new(40, 88, 88), new(60, 129, 129)];

    private static readonly double ShrinkSlope = Math.Tan(4.5 * Math.PI / 180);

    [GeneratedRegex(@"^\s*(?<taper>(?:BT|SK|CAT)\s?\d+|HSK[\s-]?[A-Z]\d+|HSK\d+[A-Z])-(?<kind>ER|WELDON|HYDRO|SHRINK|ARBOR)\s?(?<size>\d+(?:\.\d+)?|\.\d+)-(?<length>\d+(?:\.\d+)?|\.\d+)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Name();

    private static Shape[] Shapes(HolderKind kind) => kind switch
    {
        HolderKind.Weldon => Weldons,
        HolderKind.Hydraulic => Hydraulics,
        HolderKind.Shrink => Shrinks,
        HolderKind.Arbor => Arbors,
        _ => Nuts,
    };

    private static string WordOf(HolderKind kind) => kind switch
    {
        HolderKind.Weldon => "WELDON",
        HolderKind.Hydraulic => "HYDRO",
        HolderKind.Shrink => "SHRINK",
        HolderKind.Arbor => "ARBOR",
        _ => "ER",
    };

    /// <summary>The sizes there are of a kind: of the collet, of the shank or of the spigot, mm.</summary>
    public static IReadOnlyList<double> Sizes(HolderKind kind) => [.. Shapes(kind).Select(s => s.Size)];

    /// <summary>The thickest shank that goes into it, mm; null for an arbor.</summary>
    public double? Capacity => Kind switch
    {
        HolderKind.Arbor => null,
        HolderKind.Collet => Size switch { <= 11 => 7, <= 16 => 10, <= 20 => 13, <= 25 => 16, <= 32 => 20, _ => 30 },
        _ => Size,
    };

    /// <summary>The shank that a tool in it must have: that of the hole. Null where the holder does not say.</summary>
    public double? Shank => Kind is HolderKind.Weldon or HolderKind.Shrink or HolderKind.Hydraulic ? Size : null;

    /// <summary>A usual holder of a kind for a shank or, on an arbor, for a face mill of this diameter.</summary>
    public static StandardHolder Usual(SpindleTaper taper, HolderKind kind, double diameter)
    {
        double size = kind == HolderKind.Arbor
            ? diameter switch { < 45 => 16, < 71 => 22, < 90 => 27, < 115 => 32, _ => 40 }
            : Shapes(kind).Select(s => new StandardHolder(taper, kind, s.Size, 0)).FirstOrDefault(h => h.Capacity >= diameter - 1e-6)?.Size ?? Shapes(kind)[^1].Size;
        double length = kind switch { HolderKind.Arbor => 50, HolderKind.Weldon => size >= 25 ? 100 : 63, HolderKind.Collet => 70, HolderKind.Shrink => size >= 25 ? 100 : 80, _ => 90 };
        return new(taper, kind, size, taper.FlangeEnd > 28 ? Math.Max(length, 100) : length);
    }

    /// <summary>Reads its name. Null when it is not one, or there is no such size.</summary>
    /// <param name="unitScale">Millimetres in a unit of its lengths; the sizes of ER collets are names and stay.</param>
    public static StandardHolder? Parse(string text, double unitScale = 1)
    {
        if (Name().Match(text) is not { Success: true } match || SpindleTaper.Find(match.Groups["taper"].Value) is not { } taper)
            return null;
        string word = match.Groups["kind"].Value.ToUpperInvariant();
        var kind = Enum.GetValues<HolderKind>().First(k => WordOf(k) == word);
        double size = Number("size") * (kind == HolderKind.Collet ? 1 : unitScale), length = Number("length") * unitScale;
        bool known = kind == HolderKind.Collet ? Nuts.Any(n => n.Size == size) : size > 0 && size <= Shapes(kind)[^1].Size + 1e-6;
        return known && length > taper.FlangeEnd && length < 1000 ? new(taper, kind, size, length) : null;

        double Number(string group) => double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>Its name, as <see cref="Parse"/> reads it.</summary>
    public string Write(bool inch)
    {
        double unit = inch ? 25.4 : 1;
        string number = inch ? "0.####" : "0.###";
        return $"{Taper.Name}-{WordOf(Kind)}{(Kind == HolderKind.Collet ? Size : Size / unit).ToString(number, CultureInfo.InvariantCulture)}-{(Length / unit).ToString(number, CultureInfo.InvariantCulture)}";
    }

    /// <summary>Its cylinders and cones from the tool up to the nose of the spindle. A size between two of the standard has the shape of the larger one.</summary>
    public IReadOnlyList<HolderStep> Steps()
    {
        var shape = Shapes(Kind).First(s => s.Size >= Size - 1e-6);
        double body = Length - Taper.FlangeEnd;
        // The slim part, as far as there is room for it under the flange.
        double slim = Math.Min(body, Kind switch
        {
            HolderKind.Shrink => (shape.Body - shape.Diameter) / 2 / ShrinkSlope,
            HolderKind.Hydraulic => shape.From,
            _ => body,
        });
        double end = Kind == HolderKind.Shrink ? shape.Diameter + 2 * slim * ShrinkSlope : shape.Diameter;
        var steps = new List<HolderStep> { new(shape.Diameter, slim, end) };
        if (body - slim > 1e-6)
            steps.Add(new(shape.Body, body - slim));
        steps.Add(new(Taper.Flange, Taper.FlangeEnd));
        return steps;
    }
}
