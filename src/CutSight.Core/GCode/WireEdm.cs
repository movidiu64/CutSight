using System.Globalization;
using System.Text.RegularExpressions;

namespace CutSight.Core.GCode;

/// <summary>What kind of machine the program is for.</summary>
public enum MachineKind
{
    /// <summary>Decide from the program (a wire header, TP / TN, G92 with T84 / T91…).</summary>
    Auto,
    Mill,
    WireEdm,
    Lathe,
}

/// <summary>An offset register from a wire program's header: H001 = +0.172 (1ST).</summary>
public readonly record struct WireOffset(int Number, double Value, string? Comment);

/// <summary>
/// What a Sodick wire program sets outside its moves: offset registers, cutting conditions,
/// and the taper heights above the table (TP: where the size is held, TN: the other face).
/// </summary>
public sealed record WireSetup(
    IReadOnlyDictionary<int, WireOffset> Offsets,
    IReadOnlyList<int> Conditions,
    double? TableToProgram,
    double? TableToNext,
    IReadOnlyDictionary<int, double>? RotationAngles = null,
    double? Scale = null)
{
    /// <summary>FLAG7D by its line: what it adds to every H register from there on, until M02 (training manual p. 63).</summary>
    public IReadOnlyDictionary<int, double> OffsetChanges { get; init; } = new Dictionary<int, double>();

    /// <summary>
    /// TP and TN by the line that gives them, null for the one it does not give. <see cref="TableToProgram"/> and
    /// <see cref="TableToNext"/> are those of the first contour.
    /// </summary>
    public IReadOnlyDictionary<int, (double? Program, double? Next)> PlanesByLine { get; init; } = new Dictionary<int, (double?, double?)>();

    /// <summary>The same header with all its lengths in another unit.</summary>
    public WireSetup Times(double unit) => this with
    {
        Offsets = Offsets.ToDictionary(o => o.Key, o => o.Value with { Value = o.Value.Value * unit }),
        TableToProgram = TableToProgram * unit,
        TableToNext = TableToNext * unit,
        OffsetChanges = OffsetChanges.ToDictionary(c => c.Key, c => c.Value * unit),
        PlanesByLine = PlanesByLine.ToDictionary(p => p.Key, p => (p.Value.Program * unit, p.Value.Next * unit)),
    };

    /// <summary>Every H register with more (or less) in it, as FLAG7D makes it.</summary>
    public WireSetup WithOffsetsChanged(double by) =>
        this with { Offsets = Offsets.ToDictionary(o => o.Key, o => o.Value with { Value = o.Value.Value + by }) };

    /// <summary>Part thickness from TP / TN, when both are set and differ.</summary>
    public double? Thickness => TableToProgram is double tp && TableToNext is double tn && Math.Abs(tn - tp) > 1e-9 ? Math.Abs(tn - tp) : null;
}

/// <summary>Reading the Sodick wire dialect (as in the LN2W manual): header lines and two-letter words.</summary>
public static class WireEdmDialect
{
    private static readonly Regex OffsetLine = new(@"^\s*H\s*(\d+)\s*=\s*([+-]?)\s*([\d.]+)\s*(?:\((.*?)\))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ConditionLine = new(@"^\s*C\s*(\d+)\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex TaperHeight = new(@"\bT([PN])\s*([+-]?[\d.]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex WireMove = new(@"(?<![A-Z])[XYUV]\s*[-+.\d#\[]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Flag7D = new(@"\bFLAG\s*7\s*D\s*([+-]?[\d.]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Flag3D = new(@"\bFLAG\s*3\s*D\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex OtherFlag = new(@"\bFLAG\s*\d+\s*[A-Z]?\s*[+-]?[\d.]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Rotation = new(@"(?<![A-Z])RA\s*([+-]?[\d.]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex OtherRotationWord = new(@"(?<![A-Z])(?:R[XYIJ]|K[AXY])\s*[+-]?[\d.]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex EdgeFinding = new(@"(?<![A-Z])G\s*0*8[0-2](?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex BareAxis = new(@"(?<![A-Z])([XYUVZ])\s*([+-]?)(?=\s*(?:[A-Z(;]|$))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex QRoutine = new(@"^\s*(?:N\d+\s*)?Q\s*([A-Za-z_][\w]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex MachineFunction = new(@"^\s*(?:N\d+\s*)?([A-Za-z]{2,}\w*)\s*[+-]?[\d.]*\s*$", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Statements = new(StringComparer.OrdinalIgnoreCase) { "IF", "GOTO", "WHILE", "END", "DO" };
    private static readonly Regex Marks = new(@"^\s*(?:N\d+\s*)?(?:G0*(?:92|29)|T0*(?:8[45]|9[01]))(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ToolChange = new(@"M\s*0*6(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Whether the text looks like a wire program: a header (H000 = …, C001 = …), TP / TN, or G92 with wire codes.</summary>
    public static bool Detect(IReadOnlyList<string> lines)
    {
        int marks = 0;
        bool millToolChange = false;
        foreach (string line in lines.Take(400))
        {
            string code = StripComments(line);
            if (OffsetLine.IsMatch(code) || ConditionLine.IsMatch(code) || TaperHeight.IsMatch(code))
                return true;
            // A mill can use T84, T85, T90 and T91 as ordinary tool numbers.
            millToolChange |= ToolChange.IsMatch(code);
            if (Marks.IsMatch(code))
                marks++;
        }
        return !millToolChange && marks >= 2;
    }

    /// <summary>
    /// Takes the header and the words the G-code lexer does not know out of the lines (in
    /// place) and returns what they set. Comments are kept, so the lines still show them.
    /// </summary>
    public static WireSetup Read(string[] lines, Action<int, LocalText> warn, Action<int, LocalText>? info = null)
    {
        var offsets = new Dictionary<int, WireOffset>();
        var conditions = new List<int>();
        double? tp = null, tn = null;
        bool firstPlanesDone = false; // both are known and the wire has moved since: others belong to a later contour
        var planes = new Dictionary<int, (double? Program, double? Next)>();
        var offsetChanges = new Dictionary<int, double>();
        double? scale = null;
        var rotations = new Dictionary<int, double>();
        var c = CultureInfo.InvariantCulture;
        bool Number(string field, string token, int line, out double value)
        {
            if (double.TryParse(token, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, c, out value)
                && double.IsFinite(value))
                return true;
            warn(line, $"Invalid {field} value '{token}'.");
            return false;
        }

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string code = StripComments(line);
            var h = OffsetLine.Match(line);
            if (h.Success)
            {
                if (!int.TryParse(h.Groups[1].Value, NumberStyles.None, c, out int n))
                    warn(i, "Invalid H register number.");
                else if (Number("H offset", h.Groups[2].Value + h.Groups[3].Value, i, out double value))
                    offsets[n] = new WireOffset(n, value, h.Groups[4].Success ? h.Groups[4].Value.Trim() : null);
                lines[i] = CommentsOnly(line);
                continue;
            }
            var cond = ConditionLine.Match(line);
            if (cond.Success)
            {
                if (int.TryParse(cond.Groups[1].Value, NumberStyles.None, c, out int number))
                    conditions.Add(number);
                else
                    warn(i, "Invalid C condition number.");
                lines[i] = CommentsOnly(line);
                continue;
            }
            if (QRoutine.Match(code) is { Success: true } q && !q.Groups[1].Value.All(char.IsDigit))
            {
                if (q.Groups[1].Value.Equals("AIC", StringComparison.OrdinalIgnoreCase))
                    info?.Invoke(i, "QAIC (corner control) changes the cutting conditions, not the path; left out.");
                else
                    warn(i, $"Q routine {q.Groups[1].Value} (another program) is not simulated yet.");
                lines[i] = CommentsOnly(line);
                continue;
            }

            string changed = code;
            foreach (Match m in TaperHeight.Matches(code))
            {
                if (!Number("T" + m.Groups[1].Value, m.Groups[2].Value, i, out double v))
                    continue;
                bool program = char.ToUpperInvariant(m.Groups[1].Value[0]) == 'P';
                var given = planes.GetValueOrDefault(i);
                planes[i] = program ? given with { Program = v } : given with { Next = v };
                if (firstPlanesDone)
                    continue;
                if (program) tp = v;
                else tn = v;
            }
            firstPlanesDone |= tp is not null && tn is not null && WireMove.IsMatch(code);
            changed = TaperHeight.Replace(changed, "");
            if (Flag7D.Match(changed) is { Success: true } f)
            {
                if (Number("FLAG7D", f.Groups[1].Value, i, out double delta))
                    offsetChanges[i] = delta;
                changed = Flag7D.Replace(changed, "");
            }
            if (Flag3D.Match(changed) is { Success: true } f3)
            {
                // FLAG3D2000: the scale factor in thousandths, 1000 = full size (Mark 25 manual, p. 10-13).
                if (Number("FLAG3D", f3.Groups[1].Value, i, out double thousandths) && thousandths > 0)
                    scale = thousandths / 1000;
                changed = Flag3D.Replace(changed, "");
            }
            if (OtherFlag.Match(changed) is { Success: true } other)
            {
                info?.Invoke(i, $"{Regex.Replace(other.Value, @"\s+", " ").Trim().ToUpperInvariant()} is a machine setting; it does not change the path and is left out.");
                changed = OtherFlag.Replace(changed, "");
            }
            if (OtherRotationWord.IsMatch(changed))
            {
                // RX / RY / RI / RJ (figure rotation about other axes or a centre), KA / KX / KY (G126).
                warn(i, "RX, RY, RI, RJ and the coordinate rotation words KA, KX, KY (G126) are not simulated: a G26 rotation turns about the G92 point.");
                changed = OtherRotationWord.Replace(changed, "");
            }
            if (EdgeFinding.IsMatch(changed))
            {
                // G80 X-, G81 X- Y-, G82 X: an axis named without a value (a direction or "this axis").
                changed = BareAxis.Replace(changed, "${1}${2}0");
            }
            if (Rotation.Match(changed) is { Success: true } rot)
            {
                // RA is read here (two letters); G26 on the same line adds it to the rotation.
                if (Number("RA", rot.Groups[1].Value, i, out double angle))
                    rotations[i] = angle;
                changed = Rotation.Replace(changed, "");
            }
            if (MachineFunction.Match(changed) is { Success: true } fn
                && !Statements.Any(st => fn.Groups[1].Value.StartsWith(st, StringComparison.OrdinalIgnoreCase)))
            {
                // CRT( … ), BSA0. and the like: machine functions with a name, no motion.
                info?.Invoke(i, $"{fn.Groups[1].Value.ToUpperInvariant()} is a machine function; it does not change the path and is left out.");
                lines[i] = CommentsOnly(line);
                continue;
            }
            if (!ReferenceEquals(changed, code) && changed != code)
                lines[i] = changed + CommentsOnly(line);
        }

        return new WireSetup(offsets, conditions, tp, tn, rotations, scale) { OffsetChanges = offsetChanges, PlanesByLine = planes };
    }

    /// <summary>The line without its (comments) and anything after ';'.</summary>
    private static string StripComments(string line)
    {
        var sb = new System.Text.StringBuilder(line.Length);
        bool inComment = false;
        foreach (char ch in line)
        {
            if (inComment)
            {
                if (ch == ')') inComment = false;
                continue;
            }
            if (ch == '(') { inComment = true; continue; }
            if (ch == ';') break;
            sb.Append(ch);
        }
        return sb.ToString();
    }

    private static string CommentsOnly(string line)
    {
        var parts = Regex.Matches(line, @"\([^)]*\)?").Select(m => m.Value);
        return string.Join(" ", parts);
    }
}
