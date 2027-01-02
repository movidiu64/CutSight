using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.Geometry;

namespace CutSight.Core.GCode;

/// <summary>
/// What a Heidenhain ISO program sets outside its blocks: Q parameters per line, the blank
/// (G30 / G31, in the program's units; null when a corner is missing or not in plain numbers), labels.
/// </summary>
public sealed record HeidenhainSetup(
    IReadOnlyDictionary<int, IReadOnlyDictionary<int, double>> ParametersByLine,
    Vec3? BlankMin,
    Vec3? BlankMax)
{
    /// <summary>Label number → line of its G98 L… definition.</summary>
    public IReadOnlyDictionary<int, int> Labels { get; init; } = new Dictionary<int, int>();

    /// <summary>Q n = ±Q m in a cycle definition line: set from the other parameter when the line runs.</summary>
    public IReadOnlyDictionary<int, IReadOnlyDictionary<int, (int Source, bool Negative)>> ParameterReferences { get; init; } =
        new Dictionary<int, IReadOnlyDictionary<int, (int Source, bool Negative)>>();

    /// <summary>D00 Q5 SET UNDEFINED: the parameter that has no value from this line on.</summary>
    public IReadOnlyDictionary<int, int> Undefined { get; init; } = new Dictionary<int, int>();

    /// <summary>The contour of the SL cycles, per line: G37 (cycle 14) with labels; SEL CONTOUR and CONTOUR DEF in Klartext.</summary>
    internal IReadOnlyDictionary<int, ContourChoice> Contours { get; init; } = new Dictionary<int, ContourChoice>();

    /// <summary>Lines left out, with the reason (FN jumps, program calls…).</summary>
    public IReadOnlyDictionary<int, LocalText> NotSimulated { get; init; } = new Dictionary<int, LocalText>();

    /// <summary>Klartext: the words of a line that are incremental, whatever G90 / G91 says.</summary>
    public IReadOnlyDictionary<int, string> IncrementalByLine { get; init; } = new Dictionary<int, string>();

    /// <summary>Klartext APPR / DEP: how the contour is approached or left.</summary>
    public IReadOnlyDictionary<int, HeidenhainLead> LeadsByLine { get; init; } = new Dictionary<int, HeidenhainLead>();

    /// <summary>PLANE: the tilted working plane from this line on.</summary>
    internal IReadOnlyDictionary<int, PlaneFunction> Planes { get; init; } = new Dictionary<int, PlaneFunction>();

    /// <summary>M140 MB: the way back along the tool axis (in the program's units; null for MB MAX), and whether it is at feed.</summary>
    public IReadOnlyDictionary<int, (QValue? Length, bool AtFeed)> Retracts { get; init; } = new Dictionary<int, (QValue? Length, bool AtFeed)>();

    /// <summary>M120 LA: how many blocks the compensation looks ahead.</summary>
    internal IReadOnlyDictionary<int, int> LookAheads { get; init; } = new Dictionary<int, int>();

    /// <summary>Lines with FUNCTION TCPM … AXIS SPAT: from here on A, B and C are the angles of the plane the tool stands square on.</summary>
    internal IReadOnlySet<int> SpatialTips { get; init; } = new HashSet<int>();

    /// <summary>LN … TX TY TZ: the direction of the tool at the end of this line.</summary>
    internal IReadOnlyDictionary<int, IReadOnlyList<QValue>> Vectors { get; init; } = new Dictionary<int, IReadOnlyList<QValue>>();

    /// <summary>What else the lines of a Klartext program say; null in ISO.</summary>
    internal KlartextNotes? Klartext { get; init; }

    internal HeidenhainSetup With(IReadOnlyDictionary<int, LocalText> notes) =>
        this with { NotSimulated = NotSimulated.Where(n => !notes.ContainsKey(n.Key)).Concat(notes).ToDictionary() };

    internal HeidenhainSetup With(KlartextNotes notes)
    {
        var left = new Dictionary<int, LocalText>(notes.NotSimulated);
        foreach (var (line, why) in NotSimulated)
            left.TryAdd(line, why);
        var contours = new Dictionary<int, ContourChoice>(notes.Contours);
        foreach (var (line, contour) in Contours)
            contours.TryAdd(line, contour);
        return this with { NotSimulated = left, IncrementalByLine = notes.Incremental, LeadsByLine = notes.Leads, Contours = contours, Planes = Planes.Count > 0 ? Planes : notes.Planes, Vectors = notes.Vectors, Klartext = notes };
    }
}

/// <summary>
/// Heidenhain ISO words the G-code lexer does not know, rewritten or taken out of the lines
/// before they are read: the "%name G71" start and "N99999999 %name" end, the " *" block end
/// and "~" continuation of files saved on the control, cycle names after G2xx, Q parameter
/// assignments (Q200=2 per line; Q1 = formula and the FN functions D00–D08 and D13 as macro
/// assignments to #100000 + n; the jumps D09–D12 as IF … GOTO to the label's block), Q in coordinates (Z-Q5), label calls (L1,2), bare mirror axes (G28 X) and
/// the blank (G30 / G31 = BLK FORM).
/// </summary>
public static class HeidenhainIsoReader
{
    /// <summary>Q n is read as the macro variable #(QBase + n).</summary>
    public const int QBase = 100000;

    /// <summary>#(DefinedBase + n) is 1 when Q n has a value and 0 when it is undefined, for D09 P01 +Q5 IS DEFINED.</summary>
    public const int DefinedBase = 300000;

    /// <summary>A label G98 L n gets the block number LabelBase + n, so FN jumps (D09–D12) can GOTO it.</summary>
    public const int LabelBase = 900000;

    /// <summary>What Q… = FMAX stands for in a cycle's feeds: the highest feed the control takes.</summary>
    public const double MaxFeed = 99999;

    /// <summary>
    /// The key, in the line's parameters, of P0<i>n</i> of an older cycle (G83 P01 … P05): out of
    /// the range of Q numbers, so it never changes a Q parameter.
    /// </summary>
    public static int OldCycleParameter(int n) => -100 - n;

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Number = @"[+-]?(?:\d+\.?\d*|\.\d+)";

    private static readonly Regex StartOrEnd = new(@"^\s*(?:N\s*\d+\s*)?%[^\s*;]*", Options);
    private static readonly Regex ProgramCall = new(@"%[^\s*;]+", Options);
    private static readonly Regex Assignment = new(@"(?<![A-Z])Q\s*(\d+)\s*=\s*(" + Number + ")", Options);
    private static readonly Regex Formula = new(@"^\s*(N\s*\d+\s*)?Q\s*(\d+)\s*=\s*(.+?)\s*$", Options);
    private static readonly Regex PlainNumber = new(@"^" + Number + "$", Options);
    private static readonly Regex Fn = new(@"^\s*(N\s*\d+\s*)?D\s*(\d+)\s+Q\s*(\d+)\s+P\s*0?1\s+(\S+)(?:\s+P\s*0?2\s+(\S+))?(?:\s+P\s*0?3\s+(\S+))?\s*$", Options);
    private static readonly Regex FnUndefined = new(@"^\s*(N\s*\d+\s*)?D\s*0+\s+Q\s*(\d+)\s+SET\s+UNDEFINED\s*$", Options);
    private static readonly Regex FnJump = new(@"^\s*(N\s*\d+\s*)?D\s*0*(9|1[012])\s+P\s*0?1\s+(\S+)\s+P\s*0?2\s+(\S+)\s+P\s*0?3\s+(\d+)\s*$", Options);
    private static readonly Regex FnDefinedJump = new(@"^\s*(N\s*\d+\s*)?D\s*0*9\s+P\s*0?1\s+[+-]?\s*Q\s*(\d+)\s+IS\s+(UN)?DEFINED\s+P\s*0?3\s+(\d+)\s*$", Options);
    private static readonly Regex LeadingSequence = new(@"^\s*N\s*\d+", Options);
    private static readonly Regex FnAny = new(@"^\s*(N\s*\d+\s*)?D\s*\d+\b", Options);
    private static readonly Regex QOperand = new(@"^([+-]?)\s*Q\s*(\d+)$", Options);
    private static readonly Regex QInWord = new(@"(?<![A-Z])([XYZIJKRFHSTABC])\s*([+-]?)\s*Q\s*(\d+)", Options);
    private static readonly Regex CycleName = new(@"(?<![A-Z])(G\s*0*2\d\d)(?!\d)((?:\s+[A-Z][A-Z_]+)+)", Options);
    private static readonly Regex MirrorBlock = new(@"(?<![A-Z])G\s*0*28(?!\d)", Options);
    private static readonly Regex BareAxis = new(@"(?<![A-W])([XYZ])(?=\s|$|[XYZ])", Options);
    private static readonly Regex LabelCall = new(@"(?<![A-Z])L\s*(\d+)\s*,\s*(\d+)", Options);
    private static readonly Regex LabelDefinition = new(@"(?<![A-Z])G\s*0*98\s*L\s*(\d+)", Options);
    private static readonly Regex ContourList = new(@"(?<![A-Z])G\s*0*37(?!\d)(.*)$", Options);
    private static readonly Regex ContourLabel = new(@"\bP\s*\d+\s+(\d+)", Options);
    private static readonly Regex Blank = new(@"(?<![A-Z])G\s*0*3([01])(?!\d)", Options);
    private static readonly Regex BlankAxis = new(@"\b(I?)([XYZ])\s*(" + Number + @")(?=\s|$|I?[XYZ])", Options);
    private static readonly Regex Incremental = new(@"(?<![A-Z])G\s*0*91(?!\d)", Options);
    private static readonly Regex QReference = new(@"(?<![A-Z])Q\s*(\d+)\s*=\s*([+-]?)\s*Q\s*(\d+)", Options);
    private static readonly Regex NamedValue = new(@"(?<![A-Z])Q\s*(\d+)\s*=\s*(FMAX|FAUTO|FU|FZ|PREDEF)\b(\s*[+-]?[\d.]+)?", Options);
    private static readonly Regex OldCycle = new(@"(?<![A-Z])G\s*0*8[3-6](?!\d)", Options);
    private static readonly Regex OldParameter = new(@"\bP\s*0?([1-9])\s+F?\s*(" + Number + ")", Options);

    private static readonly Regex Retract = new(@"(?<![A-Z])M\s*140(?!\d)\s*(?:MB\s*(MAX|[+-]?\s*Q\s*\d+|" + Number + "))?", Options);
    private static readonly Regex FeedWord = new(@"(?<![A-Z])F\s*[\d.Q]", Options);

    /// <summary>The words that belong to an M function, not to the block: M103 F20, M118 X1 Y1 B5, M120 LA10, M124 T0.01, M128 F1000, M197 DL2.</summary>
    private static readonly Regex OwnWords = new(@"(?<![A-Z])(M\s*(?:103|118|120|124|128|197))(?!\d)((?:\s*(?:LA|DL|F|(?<=M\s*124\s*)T|(?<=M\s*118.*)[XYZABCUVW])\s*[+-]?\s*(?:Q\s*\d+|[\d.]+))+)", Options);

    /// <summary>What a tool call adds to the length and the radius of the tool.</summary>
    private static readonly Regex Oversize = new(@"(?<![A-Z])(?<name>DR2|DR|DL)\s*(?<value>[+-]?\s*(?:Q\s*\d+|\d+\.?\d*|\.\d+))", Options);

    /// <summary>T5.1, a step of a tool in the tool table, and T QS5, its name in a string parameter.</summary>
    private static readonly Regex IndexedTool = new(@"(?<![A-Z])T\s*(?:(?<number>\d+)\.(?<index>\d+)|QS\s*(?<name>\d+))", Options);

    private static readonly Regex Tcpm = new(@"^\s*(?<number>(?:N\s*\d+\s*)?)FUNCTION\s+(?<reset>RESET\s+)?TCPM\b(?<rest>.*)$", Options);
    private static readonly Regex TcpmSpatial = new(@"\bAXIS\s+SPAT\b", Options);

    private static readonly Regex LookAheadWord = new(@"(?<![A-Z])M\s*120\s*LA\s*\+?(\d+)", Options);

    public static HeidenhainSetup Read(string[] lines)
    {
        var parameters = new Dictionary<int, IReadOnlyDictionary<int, double>>();
        var labels = new Dictionary<int, int>();
        var notSimulated = new Dictionary<int, LocalText>();
        var parameterReferences = new Dictionary<int, IReadOnlyDictionary<int, (int Source, bool Negative)>>();
        var contours = new Dictionary<int, ContourChoice>();
        var planes = new Dictionary<int, PlaneFunction>();
        var retracts = new Dictionary<int, (QValue? Length, bool AtFeed)>();
        var lookAheads = new Dictionary<int, int>();
        var spatialTips = new HashSet<int>();
        var undefined = new Dictionary<int, int>();
        Vec3? min = null, max = null;
        var c = CultureInfo.InvariantCulture;

        for (int i = 0; i < lines.Length; i++)
        {
            try
            {
                var (code, comment) = Split(lines[i]);
                code = code.Replace('~', ' ').Replace(':', ' ').TrimEnd(); // G79:G01 …: a cycle call and a move in one block
                if (code.EndsWith('*'))
                    code = code[..^1];
                if (code.Contains('%'))
                {
                    if (StartOrEnd.IsMatch(code))
                    {
                        code = StartOrEnd.Replace(code, " ");
                    }
                    if (ProgramCall.IsMatch(code))
                    {
                        notSimulated[i] = "Program calls (%name) are not simulated: the called program is left out.";
                        code = ProgramCall.Replace(code, " ");
                    }
                }

                // FUNCTION TCPM F TCP AXIS POS PATHCTRL AXIS is M128 with its ways written out; FUNCTION RESET TCPM is M129.
                if (Tcpm.Match(code) is { Success: true } tcpm)
                {
                    if (TcpmSpatial.IsMatch(tcpm.Groups["rest"].Value))
                        spatialTips.Add(i);
                    lines[i] = $"{tcpm.Groups["number"].Value}M{(tcpm.Groups["reset"].Success ? 129 : 128)}" + Comment(comment);
                    continue;
                }
                if (PlaneFunction.Read(code) is { } plane)
                {
                    planes[i] = plane;
                    lines[i] = comment;
                    continue;
                }
                var contour = ContourList.Match(code);
                if (contour.Success)
                {
                    // G37 P01 1 P02 5 …: the label numbers of the subcontours.
                    var labelNumbers = ContourLabel.Matches(contour.Groups[1].Value).Select(m => int.Parse(m.Groups[1].Value, c)).ToList();
                    if (labelNumbers.Count > 0)
                        contours[i] = new ContourChoice(labelNumbers);
                    lines[i] = code[..contour.Groups[1].Index] + comment;
                    continue;
                }

                var blank = Blank.Match(code);
                if (blank.Success)
                {
                    // G30 = BLK FORM min point, G31 = max point (with G91, or IX in Klartext, from the min point).
                    bool isMax = blank.Groups[1].Value == "1";
                    var from = min ?? new Vec3(double.NaN, double.NaN, double.NaN);
                    bool allIncremental = isMax && Incremental.IsMatch(code);
                    double x = double.NaN, y = double.NaN, z = double.NaN; // a word missing, or a Q parameter: no blank
                    foreach (Match m in BlankAxis.Matches(code))
                    {
                        double v = double.Parse(m.Groups[3].Value, c);
                        bool incremental = isMax && (allIncremental || m.Groups[1].Length > 0);
                        switch (char.ToUpperInvariant(m.Groups[2].Value[0]))
                        {
                            case 'X': x = incremental ? from.X + v : v; break;
                            case 'Y': y = incremental ? from.Y + v : v; break;
                            default: z = incremental ? from.Z + v : v; break;
                        }
                    }
                    Vec3? corner = double.IsFinite(x + y + z) ? new Vec3(x, y, z) : null;
                    if (isMax) max = corner;
                    else min = corner;
                    lines[i] = comment;
                    continue;
                }

                // FN functions: D00 Q1 P01 a (P02 b): Q1 = a, a + b, a − b, a × b, a ÷ b, √a, sin, cos, √(a²+b²).
                var fn = Fn.Match(code);
                if (fn.Success)
                {
                    string a = Operand(fn.Groups[4].Value), b = fn.Groups[5].Success ? Operand(fn.Groups[5].Value) : "[0]";
                    string? expression = int.Parse(fn.Groups[2].Value, c) switch
                    {
                        0 => a,
                        1 => $"{a}+{b}",
                        2 => $"{a}-{b}",
                        3 => $"{a}*{b}",
                        4 => $"{a}/{b}",
                        5 => $"SQRT[{a}]",
                        6 => $"SIN[{a}]",
                        7 => $"COS[{a}]",
                        8 => $"SQRT[{a}*{a}+{b}*{b}]",
                        13 => $"ATAN[{a}]/[{b}]",
                        _ => null,
                    };
                    if (expression is not null)
                    {
                        lines[i] = $"{fn.Groups[1].Value}#{QBase + int.Parse(fn.Groups[3].Value, c)}=[{expression}]" + Comment(comment);
                        continue;
                    }
                }
                if (FnUndefined.Match(code) is { Success: true } none)
                {
                    undefined[i] = int.Parse(none.Groups[2].Value, c);
                    lines[i] = Comment(comment);
                    continue;
                }
                // D09–D12: IF P01 = / ≠ / > / < P02, jump to label P03 (labels carry the block number LabelBase + n).
                var jump = FnJump.Match(code);
                if (jump.Success)
                {
                    string op = int.Parse(jump.Groups[2].Value, c) switch { 9 => "EQ", 10 => "NE", 11 => "GT", _ => "LT" };
                    string a = Operand(jump.Groups[3].Value), b = Operand(jump.Groups[4].Value);
                    int target = LabelBase + int.Parse(jump.Groups[5].Value, c);
                    lines[i] = $"{jump.Groups[1].Value}IF[{a} {op} {b}]GOTO{target}" + Comment(comment);
                    continue;
                }
                // D09 P01 +Q5 IS UNDEFINED P03 7 (TNC 640 ISO programming 34059x-09, p. 267).
                if (FnDefinedJump.Match(code) is { Success: true } state)
                {
                    int asked = DefinedBase + int.Parse(state.Groups[2].Value, c), target = LabelBase + int.Parse(state.Groups[4].Value, c);
                    lines[i] = $"{state.Groups[1].Value}IF[#{asked} EQ {(state.Groups[3].Success ? 0 : 1)}]GOTO{target}" + Comment(comment);
                    continue;
                }
                if (FnAny.IsMatch(code))
                {
                    notSimulated[i] = "This FN function (D…) is not simulated: the line is left out.";
                    lines[i] = Comment(comment);
                    continue;
                }

                // Q253=FMAX, Q207=FAUTO …: a feed by name. FAUTO is the feed of the tool call, as 0 is here.
                code = NamedValue.Replace(code, m =>
                {
                    string name = m.Groups[2].Value.ToUpperInvariant();
                    if (name is "FMAX" or "FAUTO")
                        return $"Q{m.Groups[1].Value}={(name == "FMAX" ? MaxFeed : 0).ToString(c)}";
                    notSimulated[i] = name == "PREDEF"
                        ? (LocalText)$"Q{m.Groups[1].Value}=PREDEF: GLOBAL DEF is not read, the value is taken as 0."
                        : $"Q{m.Groups[1].Value}={name}: a feed per turn or tooth is not read here; the feed in force is taken.";
                    return $"Q{m.Groups[1].Value}=0";
                });

                // Q1 = formula on a line of its own (a plain number is kept as a parameter of the line).
                var formula = Formula.Match(code);
                if (formula.Success && !formula.Groups[3].Value.Contains('=') && !PlainNumber.IsMatch(formula.Groups[3].Value.Trim()))
                {
                    if (HeidenhainFormula.ToMacro(formula.Groups[3].Value) is not { } rhs)
                    {
                        notSimulated[i] = $"The formula of Q{formula.Groups[2].Value} is not simulated: the line is left out.";
                        lines[i] = Comment(comment);
                        continue;
                    }
                    lines[i] = $"{formula.Groups[1].Value}#{QBase + int.Parse(formula.Groups[2].Value, c)}=[{rhs}]" + Comment(comment);
                    continue;
                }

                // Older cycles: G83 P01 a P02 b … (P05 F…): the values kept as the line's parameters.
                if (OldCycle.IsMatch(code) && OldParameter.IsMatch(code))
                {
                    var values = new Dictionary<int, double>();
                    foreach (Match m in OldParameter.Matches(code))
                        values[OldCycleParameter(int.Parse(m.Groups[1].Value, c))] = double.Parse(m.Groups[2].Value, c);
                    parameters[i] = values;
                    lines[i] = OldParameter.Replace(code, " ") + comment;
                    continue;
                }

                if (LookAheadWord.Match(code) is { Success: true } ahead)
                    lookAheads[i] = Math.Min(99, int.Parse(ahead.Groups[1].Value, c));
                code = OwnWords.Replace(code, "$1");
                code = ToolCall(code, i, notSimulated);
                var retract = Retract.Match(code);
                if (retract.Success)
                {
                    string way = retract.Groups[1].Value;
                    if (way.Length == 0)
                        notSimulated[i] = "M140 without MB: how far the tool goes back is not said; it stays where it is.";
                    else
                        retracts[i] = (way.StartsWith("MAX", StringComparison.OrdinalIgnoreCase) ? null : QValue.Read(way.Replace(" ", "")), FeedWord.IsMatch(code));
                    code = Retract.Replace(code, " M140");
                }

                var references = new Dictionary<int, (int Source, bool Negative)>();
                foreach (Match m in QReference.Matches(code))
                    references[int.Parse(m.Groups[1].Value, c)] = (int.Parse(m.Groups[3].Value, c), m.Groups[2].Value == "-");
                if (references.Count > 0)
                {
                    parameterReferences[i] = references;
                    code = QReference.Replace(code, " ");
                }
                var found = new Dictionary<int, double>();
                foreach (Match m in Assignment.Matches(code))
                    found[int.Parse(m.Groups[1].Value, c)] = double.Parse(m.Groups[2].Value, c);
                if (found.Count > 0)
                {
                    parameters[i] = found;
                    code = Assignment.Replace(code, " ");
                }

                code = CycleName.Replace(code, "$1");
                code = QInWord.Replace(code, m => $"{m.Groups[1].Value}{(m.Groups[2].Value == "-" ? "-" : "")}#{QBase + int.Parse(m.Groups[3].Value, c)}");
                if (MirrorBlock.IsMatch(code))
                    code = BareAxis.Replace(code, "${1}0");
                code = LabelCall.Replace(code, "L$1 K$2");
                var label = LabelDefinition.Match(code);
                if (label.Success && int.Parse(label.Groups[1].Value, c) is int n && n > 0)
                {
                    labels.TryAdd(n, i);
                    string number = "N" + (LabelBase + n).ToString(c) + " ";
                    code = LeadingSequence.IsMatch(code) ? LeadingSequence.Replace(code, number.TrimEnd(), 1) : number + code;
                }
                lines[i] = code + comment;
            }
            catch (Exception ex) when (ex is OverflowException or FormatException)
            {
                notSimulated[i] = "A number in this line is out of range; the line is left out.";
                lines[i] = "";
            }
        }

        return new HeidenhainSetup(parameters, min, max) { Undefined = undefined, Labels = labels, Contours = contours, Planes = planes, Retracts = retracts, SpatialTips = spatialTips, LookAheads = lookAheads, NotSimulated = notSimulated, ParameterReferences = parameterReferences };
    }

    /// <summary>A tool call without its allowances DL, DR, DR2 and the index of the tool, and what is to be said about them.</summary>
    private static string ToolCall(string code, int line, Dictionary<int, LocalText> notes)
    {
        var allowances = new List<string>();
        code = Oversize.Replace(code, m =>
        {
            if (m.Groups["value"].ValueSpan.IndexOfAnyInRange('1', '9') >= 0 || m.Groups["value"].Value.Contains('Q', StringComparison.OrdinalIgnoreCase))
                allowances.Add(m.Groups["name"].Value.ToUpperInvariant());
            return " ";
        });
        if (allowances.Count > 0)
            notes[line] = $"The tool oversize {string.Join(", ", allowances)} is not simulated: the tool is drawn with its own length and radius.";
        return IndexedTool.Replace(code, m =>
        {
            notes[line] = m.Groups["name"].Success ? (LocalText)$"The name of the tool in QS{m.Groups["name"].Value} is not known here: the tool call is left out, the tool before stays."
                : $"T{m.Groups["number"].Value}.{m.Groups["index"].Value} is a step of T{m.Groups["number"].Value} in the tool table of the control, with its own length and radius, which are not known here: T{m.Groups["number"].Value} is used.";
            return m.Groups["name"].Success ? " " : "T" + m.Groups["number"].Value;
        });
    }

    /// <summary>An FN operand: a number or ±Q n.</summary>
    private static string Operand(string text)
    {
        var q = QOperand.Match(text.Trim());
        if (q.Success)
            return $"[{(q.Groups[1].Value == "-" ? "-" : "")}#{QBase + int.Parse(q.Groups[2].Value, CultureInfo.InvariantCulture)}]";
        return $"[{text.Trim().TrimStart('+')}]";
    }

    /// <summary>A ';' comment as a '(' comment, so it does not end a macro line early.</summary>
    private static string Comment(string comment) =>
        comment.Length == 0 ? "" : comment.StartsWith(';') ? " (" + comment[1..].Replace("(", "").Replace(")", "") + ")" : " " + comment;

    /// <summary>The line's code and its comment (from ';': parentheses belong to Q formulas here).</summary>
    internal static (string Code, string Comment) Split(string line)
    {
        int cut = line.IndexOf(';');
        return cut < 0 ? (line, "") : (line[..cut], line[cut..]);
    }
}
