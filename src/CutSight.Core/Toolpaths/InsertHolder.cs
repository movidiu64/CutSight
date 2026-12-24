using System.Globalization;
using System.Text.RegularExpressions;

namespace CutSight.Core.Toolpaths;

/// <summary>How a holder sets its insert (the third letter of its code).</summary>
/// <param name="Angle">The tool cutting edge angle: between the main edge and the feed, degrees.</param>
/// <param name="End">The main edge is at the end of the shank, for facing with a tool that turns the outside.</param>
/// <param name="Offset">The corner stands out beside the shank.</param>
public sealed record HolderStyle(char Letter, double Angle, bool End = false, bool Offset = true);

/// <summary>
/// The code of a holder for indexable inserts: with a square shank (ISO 5608) as PCLNR2525M12, or a boring bar (ISO 6261) as A25R-SCLCR09.
/// The inch codes MCLNR-164D and A16S-SCLCR3 are read too.
/// </summary>
public sealed record InsertHolder(char Clamping, char Shape, HolderStyle Style, char Clearance, char Hand)
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>The styles with their angles, ISO 5608:2012, table 3; Q is not in it, makers give it 107.5° (Tungaloy).</summary>
    public static IReadOnlyList<HolderStyle> Styles { get; } =
    [
        new('A', 90, Offset: false), new('B', 75, Offset: false), new('C', 90, End: true, Offset: false), new('D', 45, Offset: false), new('E', 60, Offset: false),
        new('F', 90, End: true), new('G', 90), new('H', 107.5), new('J', 93), new('K', 75, End: true), new('L', 95), new('M', 50, Offset: false), new('N', 63, Offset: false),
        new('P', 117.5), new('Q', 107.5), new('R', 75), new('S', 45), new('T', 60), new('U', 93, End: true), new('V', 72.5, Offset: false), new('W', 60, End: true), new('Y', 85, End: true),
    ];

    private const string Five = @"([CDMPSTWAE])([CDEKRSTVWHLMABOP])([A-HJ-NP-WY])([ABCDEFGNP])([RLN])";
    private static readonly Regex Bar = new(@"\b([A-HJ-LS])(\d{2})([A-Z])?\s*-?\s*" + Five + @"(?:\s*-?\s*(\d{1,2})(?!\d))?(?![A-Z])", Options);
    private static readonly Regex Metric = new(@"\b" + Five + @"\s*-?\s*(\d{2})\s?X?\s?(\d{2})(?!\d)(?:\s?([A-Z])(?=\d|\b))?(?:\s?(\d{2})(?!\d))?", Options);
    private static readonly Regex Inches = new(@"\b" + Five + @"\s*-?\s*(\d{2})\s?-?\s?(\d)([A-Z])?(?![A-Z\d])", Options);

    // Without a size only what no other word looks like (STEEL, WATER, METAL).
    private static readonly Regex Alone = new(@"\b([CDMPSTW])([CDEKRSTVW])([A-HJ-NP-WY])([BCNP])([RLN])\b", Options);

    /// <summary>The size of the shank as the drawing sees it, or the diameter of the bar, mm.</summary>
    public double? Shank { get; init; }

    /// <summary>A bar for work inside a hole.</summary>
    public bool IsBar { get; init; }

    /// <summary>The first character of a bar: S steel, A steel with coolant, E carbide with coolant …</summary>
    public char Material { get; init; } = 'A';

    /// <summary>The letter of the length: M is 150 mm.</summary>
    public char? Length { get; init; }

    /// <summary>The size of the insert it takes: the two digits of its edge.</summary>
    public string? InsertSize { get; init; }

    /// <summary>The code in inches that it was read from.</summary>
    private string? Inch { get; init; }

    public static (InsertHolder Holder, Match Match)? Find(string text)
    {
        if (Bar.Match(text) is { Success: true } bar && Of(bar, 4) is { } b)
        {
            bool inch = bar.Groups[9].Length == 1;
            double size = Number(bar.Groups[2]);
            return (b with
            {
                IsBar = true, Material = Letter(bar.Groups[1]), Length = bar.Groups[3].Success ? Letter(bar.Groups[3]) : null,
                Shank = inch ? size * 25.4 / 16 : size, InsertSize = bar.Groups[9].Length == 2 ? bar.Groups[9].Value : null, Inch = inch ? Tidy(bar) : null,
            }, bar);
        }
        if (Metric.Match(text) is { Success: true } metric && Of(metric, 1) is { } m)
        {
            return (m with
            {
                Height = Number(metric.Groups[6]), Shank = Number(metric.Groups[7]), Length = metric.Groups[8].Success ? Letter(metric.Groups[8]) : null,
                InsertSize = metric.Groups[9].Success ? metric.Groups[9].Value : null,
            }, metric);
        }
        if (Inches.Match(text) is { Success: true } inches && Of(inches, 1) is { } i)
        {
            // Sixteenths for a square shank; otherwise eighths of the width and quarters of the height.
            double size = Number(inches.Groups[6]);
            return (i with { Shank = (size <= 32 ? size / 16 : Math.Floor(size / 10) / 8) * 25.4, Inch = Tidy(inches) }, inches);
        }
        return Alone.Match(text) is { Success: true } alone && Of(alone, 1) is { } a ? (a, alone) : null;

        static InsertHolder? Of(Match match, int first) =>
            Styles.FirstOrDefault(s => s.Letter == Letter(match.Groups[first + 2])) is { } style
                ? new InsertHolder(Letter(match.Groups[first]), Letter(match.Groups[first + 1]), style, Letter(match.Groups[first + 3]), Letter(match.Groups[first + 4])) : null;
        static char Letter(Group g) => char.ToUpperInvariant(g.Value[0]);
        static double Number(Group g) => double.Parse(g.Value, CultureInfo.InvariantCulture);
        static string Tidy(Match match) => Regex.Replace(match.Value.ToUpperInvariant(), @"\s+", "");
    }

    /// <summary>The height of a square shank, which the drawing does not see.</summary>
    public double? Height { get; init; }

    public static InsertHolder? Parse(string text) => Find(text)?.Holder;

    /// <summary>The angle between the main edge and a line across the axis for an insert with this corner angle, degrees: positive leans away from the part.</summary>
    public double Lean(double corner) => Style.End && !IsBar ? 180 - Style.Angle - corner : Style.Angle - 90;

    /// <summary>
    /// Whether an insert of this corner angle can cut in a style of holder: its other edge must be free behind the nose. A bar has its shank
    /// along the axis, so the edge at its end is the one that turns.
    /// </summary>
    public static bool Fits(HolderStyle style, double corner, bool bar) => corner >= 180
        ? style.Letter is 'D' or 'S' or 'G' or 'C'
        : 180 - style.Angle - corner >= 0 && (!bar || style.Letter is 'F' or 'K' or 'L' or 'Q' or 'S' or 'U' or 'W' or 'Y');

    /// <summary>Another insert, style, hand or size: what was read in inches is written in millimetres.</summary>
    public InsertHolder Changed(HolderStyle? style = null, char? hand = null, double? shank = null) => this with
    {
        Style = style ?? Style, Hand = hand ?? Hand, Shank = shank ?? Shank, Height = shank ?? Height, Length = shank is null ? Length : null, Inch = null,
    };

    /// <summary>The holder of an insert in a style: P holds one without clearance, S one with a screw.</summary>
    public static InsertHolder For(InsertCode insert, HolderStyle style, char hand, bool bar, double shank) =>
        new(insert.Clearance == 'N' ? bar || insert.Shape is 'C' or 'S' or 'T' or 'W' ? 'P' : insert.Shape == 'V' ? 'M' : 'D' : 'S', insert.Shape, style, insert.Clearance, hand)
        {
            IsBar = bar, Shank = shank, Height = bar ? null : shank, InsertSize = insert.Size,
        };

    public override string ToString()
    {
        if (Inch is not null)
            return Inch;
        static string Two(double? size) => size is double v ? v.ToString("00", CultureInfo.InvariantCulture) : "";
        string five = $"{Clamping}{Shape}{Style.Letter}{Clearance}{Hand}";
        return IsBar ? $"{Material}{Two(Shank)}{Length}-{five}{InsertSize}"
            : Shank is null ? five : $"{five}{Two(Height ?? Shank)}{Two(Shank)}{Length}{(Length is null ? null : InsertSize)}";
    }
}
