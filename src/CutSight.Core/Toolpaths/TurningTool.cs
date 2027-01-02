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
/// <param name="Edge">Length of the cutting edge; of a threading insert its size, 16 for 16ER.</param>
public sealed record TurningTool(TurningToolKind Kind, double? NoseRadius = null, int? Tip = null, double? Angle = null, double? Width = null, double? Edge = null)
{
    /// <summary>The whole tool is turned over along Z: see <see cref="ToolDefinition.TurnedOver"/>.</summary>
    internal bool Backward { get; init; }

    /// <summary>The longest lead that the program cuts with a threading tool, mm; 0 when it cuts none.</summary>
    internal double ThreadLead { get; init; }

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex Nose = new(@"(?:\bNOSE\s*(?:RAD(?:IUS)?\.?)?|\bNR|\bRAZA(?:\s*VARF(?:ULUI)?)?|\bRAD(?:IUS)?\.?|\bR)\s*[=:]?\s*(\d+(?:\.\d*)?|\.\d+)", Options);
    private static readonly Regex TipNumber = new(@"\bTIP\s*(?:DIR(?:ECTION)?\.?)?\s*[=:]?\s*([0-9])(?![\d.])", Options);
    private static readonly Regex CornerDegrees = new(@"(\d+(?:\.\d*)?)\s*(?:°|DEG\b|GRD\b|GRADE\b)", Options);
    private static readonly Regex GrooveWords = new(@"GROOV|\bPARTING|\bPART\s*-?\s*OFF|\bCUT\s*-?\s*OFF|\bCANEL|\bCANAL|\bDEBIT|\bRETEZ|\bRETE[ZȚŢT]", Options);
    private static readonly Regex ThreadWords = new(@"THREAD|\bFILET|\b(?:11|16|22|27)\s*(?:ER|IR|EL|IL|NR)\b", Options);
    private static readonly Regex ThreadSize = new(@"\b(11|16|22|27)\s*(?:ER|IR|EL|IL|NR)\b", Options);
    private static readonly Regex InsertWords = new(@"\bINSERT|\bPLACU|\bPLĂCU|\bTURNING\s+TOOL|\bCUTIT|\bCUȚIT|\b(?:OD|ID)\s+(?:ROUGH|FINISH|TURN)|\bBORING\s*BAR", Options);
    private static readonly Regex InsideWords = new(@"\bID\b|\bBOR(?:E|ING)|\bINSIDE|\bINTERNAL|\bINTERIOR|\bINT\b|\bINT\.|\bALEZ|\b(?:11|16|22|27)\s*(?:IR|IL|NR)\b", Options);
    private static readonly Regex FaceWord = new(@"\bFACE\b|\bFACING|\bFRONTAL", Options);
    private static readonly Regex WidthWord = new(@"(?:\bWIDTH|\bWIDE|\bLATIME|\bLĂȚIME|\bLAT|\bW)\s*[=:]?\s*(\d+(?:\.\d*)?|\.\d+)", Options);
    private static readonly Regex ShankWord = new(@"\bSH(?:ANK)?\s*[=:]?\s*(\d+(?:\.\d*)?|\.\d+)(?:\s*X\s*\d+(?:\.\d*)?)?", Options);
    private static readonly Regex StickOutWord = new(@"\bSO\s*[=:]?\s*(\d+(?:\.\d*)?|\.\d+)", Options);
    private static readonly Regex ApproachWord = new(@"\bKR\s*[=:]?\s*(\d+(?:\.\d*)?)", Options);
    private static readonly Regex HeadOffsetWord = new(@"\bWF\s*[=:]?\s*(\d+(?:\.\d*)?|\.\d+)", Options);
    private static readonly Regex HeadLengthWord = new(@"\bLH\s*[=:]?\s*(\d+(?:\.\d*)?|\.\d+)", Options);
    private static readonly Regex Millimetres = new(@"(\d+(?:\.\d*)?|\.\d+)\s*MM\b", Options);

    /// <summary>
    /// Reads a lathe tool from a comment: an insert code (CNMG120408, CNMG-432), the code of its holder (PCLNR2525M12, A25R-SCLCR09), or words such
    /// as "OD GROOVE W3 R0.2", "THREAD 60DEG", "R0.8 TIP3". Null when nothing in it is of a lathe tool.
    /// </summary>
    /// <param name="scale">Millimetres in the unit of the numbers.</param>
    public static TurningTool? FromComment(string comment, double scale = 1)
    {
        double? Taken(Regex word, double unit)
        {
            double? value = Number(word, comment) * unit;
            comment = word.Replace(comment, " ");
            return value is > 0 ? value : null;
        }
        double? shank = Taken(ShankWord, scale), stickOut = Taken(StickOutWord, scale), offset = Taken(HeadOffsetWord, scale), head = Taken(HeadLengthWord, scale);
        double? approach = Taken(ApproachWord, 1);
        InsertHolder? holder = null;
        if (InsertHolder.Find(comment) is { } found)
        {
            holder = found.Holder;
            comment = comment.Remove(found.Match.Index, found.Match.Length).Insert(found.Match.Index, " ");
        }
        var tool = Read(comment, scale, holder?.IsBar == true);
        if (holder is not null && tool is null or { Kind: TurningToolKind.Insert, Insert: null })
        {
            // The holder says which insert it takes, all but its nose.
            var insert = holder!.InsertSize is { } size ? InsertCode.Usual(holder.Shape) with { Size = size } : null;
            double corner = InsertCode.AngleOf(holder.Shape);
            tool ??= Read("INSERT " + comment, scale, holder.IsBar)!;
            tool = tool with
            {
                Angle = corner, Edge = insert?.Edge, Inside = holder.IsBar || tool.Inside,
                Approach = tool.Angle is >= 45 and <= 120 and var degrees && Math.Abs(degrees - corner) > 0.5 ? degrees : null,
            };
        }
        return tool is null ? null : tool with
        {
            Holder = tool.Kind == TurningToolKind.Insert ? holder : null,
            Shank = shank ?? holder?.Shank, StickOut = stickOut, HeadOffset = offset, HeadLength = head,
            Approach = approach is > 20 and < 160 ? approach : tool.Approach,
        };
    }

    private static double? Number(Regex pattern, string text) => pattern.Match(text) is { Success: true } m
        && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;

    private static TurningTool? Read(string comment, double scale, bool bar)
    {
        int? tip = Number(TipNumber, comment) is double direction ? (int)direction : null;
        bool inside = bar || InsideWords.IsMatch(comment);
        int guessedTip = inside ? 2 : 3;
        if (InsertCode.Find(comment) is ({ } code, { } match))
        {
            string rest = comment.Remove(match.Index, match.Length);
            // Degrees beside the code can only be those of the holder: "DNMG150608 93DEG".
            double? approach = Number(CornerDegrees, rest) is double degrees && (degrees is >= 45 and <= 120) && Math.Abs(degrees - code.Angle) > 0.5 ? degrees : null;
            return new TurningTool(TurningToolKind.Insert, code.Shape == 'R' ? code.NoseRadius : Number(Nose, rest) * scale ?? code.NoseRadius, tip ?? (inside ? 2 : null), code.Angle, Edge: code.Edge)
            {
                Inside = inside, Insert = code, Approach = approach,
            };
        }
        if (GrooveWords.IsMatch(comment))
        {
            double? width = Number(WidthWord, comment) * scale ?? Number(Millimetres, comment);
            return new TurningTool(TurningToolKind.Groove, Number(Nose, comment) * scale, tip, Width: width is > 0 ? width : null) { Inside = inside, Face = FaceWord.IsMatch(comment) };
        }
        if (ThreadWords.IsMatch(comment))
            return new TurningTool(TurningToolKind.Thread, Number(Nose, comment) * scale, tip, Number(CornerDegrees, comment), Edge: Number(ThreadSize, comment)) { Inside = inside };
        if (tip is not null || InsertWords.IsMatch(comment))
            return new TurningTool(TurningToolKind.Insert, Number(Nose, comment) * scale, tip ?? guessedTip, Number(CornerDegrees, comment)) { Inside = inside };
        return null;
    }

    /// <summary>What holds the insert: the side of a square shank, or the diameter of a boring bar. Null when it is not known.</summary>
    public double? Shank { get; init; }

    /// <summary>How far a boring bar stands out of its holder, or a grooving blade out of its shank. Null when it is not known.</summary>
    public double? StickOut { get; init; }

    /// <summary>The comment says that the tool works inside a hole.</summary>
    public bool Inside { get; init; }

    /// <summary>A grooving tool that cuts into the face.</summary>
    public bool Face { get; init; }

    /// <summary>Nothing says what the insert looks like.</summary>
    public bool ShapeUnknown => Kind switch { TurningToolKind.Insert => Angle is null, TurningToolKind.Groove => Width is null, _ => false };

    /// <summary>The insert by its code, CNMG120408; null when only words say what it is.</summary>
    public InsertCode? Insert { get; init; }

    /// <summary>The ISO or ANSI code of the insert.</summary>
    public string? Code => Insert?.ToString();

    /// <summary>The holder by its code, PCLNR2525M12; null when it is not given.</summary>
    public InsertHolder? Holder { get; init; }

    /// <summary>The angle between the main edge and the feed, degrees, when it is given beside or instead of the holder.</summary>
    public double? Approach { get; init; }

    /// <summary>From the tip to the far side of the shank, or to the middle of a boring bar, mm; null for the usual one of its size.</summary>
    public double? HeadOffset { get; init; }

    /// <summary>From the tip to where the full shank begins, mm; null for a usual one.</summary>
    public double? HeadLength { get; init; }

    /// <summary>The holder takes another insert than this one.</summary>
    public bool HolderDoesNotFit => Holder is { } holder && Insert is { } insert
        && (holder.Shape != insert.Shape || (holder.InsertSize is { } size && size != insert.Size));

    /// <summary>The words that <see cref="FromComment"/> reads as this tool.</summary>
    internal string ToComment(Func<double, string> number)
    {
        var words = new List<string>();
        if (Code is not null)
            words.Add(Code);
        else
            words.Add(Kind switch { TurningToolKind.Groove => "GROOVE", TurningToolKind.Thread => "THREAD", _ => "INSERT" });
        if (Kind == TurningToolKind.Thread && Edge is double size)
            words.Add(FormattableString.Invariant($"{size:0}{(Inside ? "IR" : "ER")}"));
        if (Holder is not null)
            words.Add(Holder.ToString());
        if (Approach is double approach)
            words.Add(FormattableString.Invariant($"KR{approach:0.###}"));
        if (Face)
            words.Add("FACE");
        if (Inside && Holder?.IsBar != true)
            words.Add("ID");
        if (Kind == TurningToolKind.Groove && Width is double w)
            words.Add("W" + number(w));
        if (Code is null && Angle is double a)
            words.Add(FormattableString.Invariant($"{a:0.###}DEG"));
        if (NoseRadius is double r && (Insert is null || Math.Abs(Insert.NoseRadius - r) > 1e-6))
            words.Add("R" + number(r));
        if (Tip is int tip && tip != TurningOutline.DefaultTip(this))
            words.Add(FormattableString.Invariant($"TIP{tip}"));
        if (Shank is double shank && !(Holder?.Shank is double own && Math.Abs(own - shank) < 1e-6))
            words.Add("SH" + number(shank));
        if (StickOut is double stickOut)
            words.Add("SO" + number(stickOut));
        if (HeadOffset is double offset)
            words.Add("WF" + number(offset));
        if (HeadLength is double head)
            words.Add("LH" + number(head));
        return string.Join(' ', words);
    }

    /// <summary>The tool in a few words: "80° insert, R0.8", "grooving tool 3 mm".</summary>
    public LocalText Describe(bool inches)
    {
        double unit = inches ? 1 / 25.4 : 1;
        LocalText nose = NoseRadius is > 0 and var r ? (LocalText)$", R{r * unit:0.###}" : "";
        return Kind switch
        {
            TurningToolKind.Groove => Width is double w ? (LocalText)$"grooving tool {w * unit:0.###} {(inches ? "in" : "mm")}{nose}" : $"grooving tool{nose}",
            TurningToolKind.Thread => Angle is double a ? (LocalText)$"threading tool {a:0.#}°" : "threading tool",
            _ => Angle is >= 180 ? (LocalText)$"round insert{nose}" : Angle is double c ? (LocalText)$"{c:0.#}° insert{nose}" : $"turning tool{nose}",
        };
    }
}
