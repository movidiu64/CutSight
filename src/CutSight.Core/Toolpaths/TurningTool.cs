using System.Globalization;
using System.Text.RegularExpressions;

namespace CutSight.Core.Toolpaths;

public enum TurningToolKind
{
    /// <summary>An insert that turns, faces and bores.</summary>
    Insert,

    /// <summary>A grooving or parting blade.</summary>
    Groove,

    /// <summary>A threading insert.</summary>
    Thread,
}

/// <summary>A lathe tool that does not turn itself, in mm and degrees; what is not known is null.</summary>
/// <param name="NoseRadius">The radius of the corner that cuts.</param>
/// <param name="Tip">Direction of the imaginary tip, 0–9 as on the control: 3 outside, 2 inside, both towards the chuck.</param>
/// <param name="Angle">Corner angle of the insert (80 for C, 55 for D …); 360 for a round one, the thread angle for a threading insert.</param>
/// <param name="Width">Width of a grooving blade.</param>
/// <param name="Edge">Length of the cutting edge.</param>
public sealed record TurningTool(TurningToolKind Kind, double? NoseRadius = null, int? Tip = null, double? Angle = null, double? Width = null, double? Edge = null)
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>The corner angle of each insert shape (ISO 1832, first letter).</summary>
    private static readonly Dictionary<char, double> Angles = new()
    {
        ['A'] = 85, ['B'] = 82, ['C'] = 80, ['D'] = 55, ['E'] = 75, ['H'] = 120, ['K'] = 55, ['L'] = 90, ['M'] = 86,
        ['O'] = 135, ['P'] = 108, ['R'] = 360, ['S'] = 90, ['T'] = 60, ['V'] = 35, ['W'] = 80,
    };

    // ISO 1832: shape, clearance, tolerance, type, then edge length, thickness and corner radius in tenths: CNMG120408.
    private static readonly Regex IsoInsert = new(@"\b([ABCDEHKLMOPRSTVW])[ABCDEFGNOP][ACEFGHJKLMNU][AFGJMNQRTUWX]\s*-?\s*(\d{2})\s?([T\d]\d)\s?(\d{2}|M0)(?!\d)", Options);

    // The same in inches (ANSI): inscribed circle in 1/8", thickness in 1/16", corner radius in 1/64": CNMG-432.
    private static readonly Regex AnsiInsert = new(@"\b([ABCDEHKLMOPRSTVW])[ABCDEFGNOP][ACEFGHJKLMNU][AFGJMNQRTUWX]\s*-?\s*(\d(?:\.\d+)?|\(\d(?:\.\d+)?\))(\d|\(\d\.\d+\)|\.5\d?)([\dV])(?![\d])", Options);

    private static readonly Regex Nose = new(@"(?:\bNOSE\s*(?:RAD(?:IUS)?\.?)?|\bNR|\bRAZA(?:\s*VARF(?:ULUI)?)?|\bRAD(?:IUS)?\.?|\bR)\s*[=:]?\s*(\d+(?:\.\d*)?|\.\d+)", Options);
    private static readonly Regex TipNumber = new(@"\bTIP\s*(?:DIR(?:ECTION)?\.?)?\s*[=:]?\s*([0-9])(?![\d.])", Options);
    private static readonly Regex CornerDegrees = new(@"(\d+(?:\.\d*)?)\s*(?:°|DEG\b|GRD\b|GRADE\b)", Options);
    private static readonly Regex GrooveWords = new(@"GROOV|\bPARTING|\bPART\s*-?\s*OFF|\bCUT\s*-?\s*OFF|\bCANEL|\bCANAL|\bDEBIT|\bRETEZ|\bRETE[ZȚŢT]", Options);
    private static readonly Regex ThreadWords = new(@"THREAD|\bFILET|\b(?:11|16|22|27)\s*(?:ER|IR|EL|IL|NR)\b", Options);
    private static readonly Regex InsertWords = new(@"\bINSERT|\bPLACU|\bPLĂCU|\bTURNING\s+TOOL|\bCUTIT|\bCUȚIT|\b(?:OD|ID)\s+(?:ROUGH|FINISH|TURN)|\bBORING\s*BAR", Options);
    private static readonly Regex InsideWords = new(@"\bID\b|\bBOR(?:E|ING)|\bINSIDE|\bINTERNAL|\bINTERIOR|\bINT\b|\bINT\.|\bALEZ|\b(?:11|16|22|27)\s*(?:IR|IL|NR)\b", Options);
    private static readonly Regex WidthWord = new(@"(?:\bWIDTH|\bWIDE|\bLATIME|\bLĂȚIME|\bLAT|\bW)\s*[=:]?\s*(\d+(?:\.\d*)?|\.\d+)", Options);
    private static readonly Regex Millimetres = new(@"(\d+(?:\.\d*)?|\.\d+)\s*MM\b", Options);

    /// <summary>
    /// Reads a lathe tool from a comment: an insert code (CNMG120408, CNMG-432), or words such as "OD GROOVE W3 R0.2",
    /// "THREAD 60DEG", "R0.8 TIP3". Null when nothing in it is of a lathe tool.
    /// </summary>
    /// <param name="scale">Millimetres in the unit of the numbers.</param>
    public static TurningTool? FromComment(string comment, double scale = 1)
    {
        static double? Number(Regex pattern, string text) => pattern.Match(text) is { Success: true } m
            && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;

        int? tip = Number(TipNumber, comment) is double direction ? (int)direction : null;
        bool inside = InsideWords.IsMatch(comment);
        int guessedTip = inside ? 2 : 3;
        if (IsoInsert.Match(comment) is { Success: true } iso)
        {
            string rest = comment.Remove(iso.Index, iso.Length);
            double radius = double.TryParse(iso.Groups[4].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out double tenths) ? tenths / 10 : 0;
            return Insert(iso.Groups[1].Value, Number(Nose, rest) * scale ?? radius, double.Parse(iso.Groups[2].Value, CultureInfo.InvariantCulture));
        }
        if (AnsiInsert.Match(comment) is { Success: true } ansi)
        {
            string rest = comment.Remove(ansi.Index, ansi.Length);
            double radius = ansi.Groups[4].Value.Equals("V", StringComparison.OrdinalIgnoreCase) ? 0.1 : double.Parse(ansi.Groups[4].Value, CultureInfo.InvariantCulture) * 25.4 / 64;
            double circle = double.Parse(ansi.Groups[2].Value.Trim('(', ')'), CultureInfo.InvariantCulture) * 25.4 / 8;
            return Insert(ansi.Groups[1].Value, Number(Nose, rest) * scale ?? radius, circle);
        }
        if (GrooveWords.IsMatch(comment))
        {
            double? width = Number(WidthWord, comment) * scale ?? Number(Millimetres, comment);
            return new TurningTool(TurningToolKind.Groove, Number(Nose, comment) * scale, tip, Width: width is > 0 ? width : null) { Inside = inside };
        }
        if (ThreadWords.IsMatch(comment))
            return new TurningTool(TurningToolKind.Thread, Number(Nose, comment) * scale, tip, Number(CornerDegrees, comment)) { Inside = inside };
        if (tip is not null || InsertWords.IsMatch(comment))
            return new TurningTool(TurningToolKind.Insert, Number(Nose, comment) * scale, tip ?? guessedTip, Number(CornerDegrees, comment)) { Inside = inside };
        return null;

        TurningTool Insert(string shape, double radius, double edge) =>
            new(TurningToolKind.Insert, radius, tip ?? (inside ? 2 : null), Angles[char.ToUpperInvariant(shape[0])], Edge: edge) { Inside = inside };
    }

    /// <summary>The comment says that the tool works inside a hole.</summary>
    public bool Inside { get; init; }
}
