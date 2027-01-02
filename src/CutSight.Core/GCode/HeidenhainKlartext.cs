using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CutSight.Core.GCode;

/// <summary>What a Klartext line says that an ISO block cannot: kept beside the rewritten line.</summary>
internal sealed class KlartextNotes
{
    public Dictionary<int, LocalText> NotSimulated { get; } = new();
    public Dictionary<int, string> Incremental { get; } = new();
    public Dictionary<int, HeidenhainLead> Leads { get; } = new();
    public KlartextFk? Fk { get; init; }

    /// <summary>CYCL DEF 14, SEL CONTOUR, CONTOUR DEF: the contour for the SL cycles from this line on.</summary>
    public Dictionary<int, ContourChoice> Contours { get; } = new();

    /// <summary>DECLARE CONTOUR QC n = …: a subcontour of the program SEL CONTOUR names.</summary>
    public Dictionary<int, ContourDeclaration> Declarations { get; } = new();

    /// <summary>QC n = formula.</summary>
    public Dictionary<int, (int Designator, ContourFormula Formula)> Formulas { get; } = new();

    /// <summary>LN … TX TY TZ: the direction of the tool at the end of the line.</summary>
    public Dictionary<int, IReadOnlyList<QValue>> Vectors { get; } = new();

    /// <summary>PLANE: the tilted working plane from this line on.</summary>
    public Dictionary<int, PlaneFunction> Planes { get; } = new();

    /// <summary>PATTERN DEF, SEL PATTERN: the points for CYCL CALL PAT from this line on.</summary>
    public Dictionary<int, PatternChoice> Patterns { get; } = new();

    /// <summary>CYCL CALL PAT, and whether the tool goes from point to point at rapid (FMAX).</summary>
    public Dictionary<int, bool> PatternCalls { get; } = new();
}

/// <summary>A part of CONTOUR DEF: the subprogram's label, pocket or island, and its own depth.</summary>
internal readonly record struct ContourPart(int Label, bool IsPocket, QValue Depth);

/// <summary>The contour of the SL cycles: labels with pockets and islands by RL / RR (cycle 14), the parts of CONTOUR DEF, or a program with a formula.</summary>
internal sealed record ContourChoice(IReadOnlyList<int> Labels, IReadOnlyList<ContourPart>? Parts = null, bool IsProgram = false);

/// <summary>DECLARE CONTOUR QC n = the subprogram with this label, DEPTH.</summary>
internal readonly record struct ContourDeclaration(int Designator, int Label, QValue Depth);

/// <summary>
/// HEIDENHAIN Klartext (conversational) programs, rewritten line by line as the ISO blocks they stand
/// for (L X+10 R0 FMAX is G00 G40 X+10), so that the ISO reader and the cycles do the rest. The number
/// of lines stays the same. What ISO cannot say goes into the notes: single incremental axes (IX+5
/// beside Y+10), the ways on and off the contour of APPR / DEP, and contours by formula.
/// </summary>
public static class HeidenhainKlartext
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Value = @"[+-]?\s*(?:Q\s*\d+|\d+\.?\d*|\.\d+)";

    private static readonly Regex LookAhead = new(@"\G\s*LA\s*\+?(\d+)", Options);

    /// <summary>The words that belong to an M function, not to the block: M103 F20, M118 X1 Y1 (the handwheel's range), M120 LA5, M124 T0.01, M128 F1000, M197 DL2.</summary>
    private static readonly Regex OwnWords = new(
        @"\G(?:(?<=M\s*118)(?:\s*[XYZABCUVW]\s*" + Value + @")+|(?<=M\s*1(?:03|28))\s*F\s*" + Value + @"|(?<=M\s*120)\s*LA\s*" + Value
        + @"|(?<=M\s*124)\s*T\s*" + Value + @"|(?<=M\s*197)\s*DL\s*" + Value + ")", Options);
    private static readonly Regex Start = new(@"^\s*(?:\d+\s+)?BEGIN\s+PGM\b", Options);
    private static readonly Regex CommentLine = new(@"^\s*(?:(?:\d+\s*)?;.*)?$", Options | RegexOptions.Singleline);
    private static readonly Regex Number = new(@"^\s*(/?)\s*\d+(?=\s|$)\s*(/?)", Options);
    private static readonly Regex QLine = new(@"^\s*Q\s*\d+\s*=", Options);
    private static readonly Regex QTool = new(@"\bQS\s*(\d+)\s*=\s*""([^""]*)""", Options);
    private static readonly Regex CycleStart = new(@"^CYCL\s+DEF\b", Options);
    private static readonly Regex CalledTool = new(@"\bTOOL\s+(?:CALL|DEF)\s+(\d+)", Options);

    /// <summary>Label names get numbers from here on, above those of the control.</summary>
    private const int FirstNamedLabel = 65_536;
    private const int FirstNamedTool = 1000;

    private static readonly Regex Statement = new(@"^(BEGIN\s+PGM|END\s+PGM|BLK\s+FORM|TOOL\s+CALL|TOOL\s+DEF|CYCL\s+DEF|CYCL\s+CALL|CALL\s+LBL|CALL\s+PGM|SEL\s+PGM|CALL\s+SELECTED\s+PGM|SEL\s+CONTOUR|DECLARE\s+CONTOUR|CONTOUR\s+DEF|PATTERN\s+DEF|SEL\s+PATTERN|QC|LBL|FN|FUNCTION|PLANE|APPR|DEP|RND|CHF|CC|CP|CR|CTP|CT|LP|LN|L|C|STOP|M|Q)(?![A-Z])\s*", Options);

    /// <summary>One word of a path block; what does not fit any of them is not read.</summary>
    private static readonly Regex PathWord = new(
        @"\G\s*(?:(?<fmax>F\s*MAX)|(?<fauto>F\s*AUTO)|(?<comp>R0(?![\d.])|RL|RR)(?![A-Z])|DR\s*(?<dr>[+-])(?![\d.])"
        + @"|M\s*(?<m>\d+)|(?<limit>MB)\s*(?<mb>MAX|" + Value + ")"
        + @"|(?<name>IPR|IPA|PR|PA|LEN|CCA|LA|FU|FZ|FT|I[XYZABC]|[XYZABCFRST])\s*(?<value>" + Value + "))", Options);

    private static readonly Regex SpaceVector = new(@"(?<![A-Z])(?<kind>[NT])(?<axis>[XYZ])\s*(?<value>" + Value + ")", Options);
    private static readonly Regex Label = new(@"^\s*(?:(\d+)|""([^""]*)"")", Options);
    private static readonly Regex Repeat = new(@"\bREP\s*(\d+)", Options);
    private static readonly Regex Cycle = new(@"^(\d+)(?:\.(\d+))?\s*", Options);
    private static readonly Regex Axis = new(@"\b(I?)([XYZ])\s*(" + Value + ")", Options);
    private static readonly Regex ContourLabel = new(@"(\d+)|""([^""]*)""", Options);
    private static readonly Regex FirstQ = new(@"\bQ\s*\d+\s*=", Options);
    private static readonly Regex Function = new(@"^(\d+)\s*:\s*(.*)$", Options);
    private static readonly Regex Assign = new(@"^(Q\s*\d+)\s*=\s*(.*)$", Options);
    private static readonly Regex DefinedJump = new(@"^IF\s*([+-]?\s*Q\s*\d+)\s+IS\s+((?:UN)?DEFINED)\s+GOTO\s+LBL\s*(.*)$", Options);
    private static readonly Regex Jump = new(@"^IF\s*(\S+?)\s*(EQU|NEQ?|GT|LT)\s*(\S+)\s+GOTO\s+LBL\s*(.*)$", Options);
    private static readonly Regex ToolNumber = new(@"^\s*(?:(\d+(?:\.\d+)?|QS?\s*\d+)(?![\d.])|""([^""]*)"")?(?:\s*([XYZUVW])(?![A-Z]))?", Options);

    /// <summary>A contour's source in DECLARE CONTOUR and CONTOUR DEF: a program's name or a label, and DEPTH.</summary>
    private const string ContourSource = @"\s*=?\s*(?:LBL\s*(?:(?<label>\d+)|""(?<name>[^""]*)"")|""(?<program>[^""]*)"")\s*(?:DEPTH\s*(?<depth>" + Value + "))?";
    private static readonly Regex Declaration = new(@"^QC\s*(?<number>\d{1,6})" + ContourSource + @"\s*$", Options);
    private static readonly Regex ContourItem = new(@"\G\s*(?<kind>[PI])\s*\d+" + ContourSource, Options);
    private static readonly Regex Selection = new(@"^(?:LBL\s*(?:(?<label>\d+)|""(?<name>[^""]*)"")|""(?<program>[^""]*)"")\s*$", Options);

    /// <summary>The line a Klartext program starts on, after empty lines and comments, or null for any other program.</summary>
    public static int? StartLine(string[] lines)
    {
        int first = Array.FindIndex(lines, l => !CommentLine.IsMatch(l));
        return first >= 0 && Start.IsMatch(lines[first]) ? first : null;
    }

    /// <param name="programs">The programs it uses, whose lines follow its own.</param>
    internal static KlartextNotes Rewrite(string[] lines, KlartextPrograms programs)
    {
        var c = CultureInfo.InvariantCulture;
        var fk = KlartextFk.Find(lines); // found before the lines are rewritten
        var notes = new KlartextNotes { Fk = fk };
        var (notSimulated, incremental, leads) = (notes.NotSimulated, notes.Incremental, notes.Leads);
        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // label and tool names get numbers
        double toolFeed = 0;
        int lastPathLine = -1;
        char lastTurn = '+';

        int program = -1; // which of the programs a line belongs to; -1 the main one
        string? unit = null;
        bool inCycle = false, goesOn = false; // in the lines of a cycle definition, each but the last ending in "~"

        // Names of tools get numbers that the program does not call itself.
        var toolNumbers = lines.Select(l => CalledTool.Match(l)).Where(m => m.Success && m.Groups[1].Length < 9).Select(m => int.Parse(m.Groups[1].Value, c)).ToHashSet();
        int ToolNumberOf(string name)
        {
            string key = "T" + name;
            if (names.TryGetValue(key, out int known))
                return known;
            int n = FirstNamedTool + names.Count;
            while (!toolNumbers.Add(n))
                n++;
            return names[key] = n;
        }
        int Named(string name, int from) => names.TryGetValue("L" + name, out int n) ? n : names["L" + name] = from + names.Count;

        // A label's number. Every program has labels of its own.
        int LabelNumber(Group number, Group name)
        {
            string id = number.Success ? number.Value : name.Value;
            if (number.Success && int.TryParse(id, NumberStyles.None, c, out int n) && (program < 0 || n == 0))
                return n;
            int own = program < 0 ? Named(id, FirstNamedLabel) : Named($"{program}:{(number.Success ? "" : "\"")}{id}", KlartextPrograms.FirstOwnLabel);
            programs.LabelNames[own] = id;
            return own;
        }
        int ProgramLabel(int index) => programs.ProgramLabel(index);

        // The label of a contour's subprogram, in this program or in another one; null and the reason when it is not there.
        int? ContourSourceLabel(Match m, ref LocalText? why)
        {
            if (!m.Groups["program"].Success)
                return LabelNumber(m.Groups["label"], m.Groups["name"]);
            if (programs.Find(m.Groups["program"].Value, out LocalText? missing) is int index)
                return ProgramLabel(index);
            why = missing;
            return null;
        }

        for (int i = 0; i < lines.Length; i++)
        {
            if (i >= programs.MainLines && (program < 0 || i > programs.Programs[program].Last))
                program++;
            string line = lines[i];
            int cut = CommentStart(line);
            string comment = cut < 0 ? "" : " " + line[cut..];
            string code = (cut < 0 ? line : line[..cut]).Replace('~', ' ');
            var number = Number.Match(code);
            string skip = "";
            if (number.Success)
            {
                skip = number.Groups[1].Length > 0 || number.Groups[2].Length > 0 ? "/" : "";
                code = code[number.Length..];
            }
            code = code.Trim();
            if (code.Length == 0)
            {
                lines[i] = comment;
                continue;
            }
            // QS13="D10 MILL": a tool by name in a cycle; the name has the number its tool call gives it. Elsewhere QS13 is a string, and has nothing to do with Q13.
            inCycle = CycleStart.IsMatch(code) || (inCycle && goesOn);
            goesOn = (cut < 0 ? line : line[..cut]).TrimEnd().EndsWith('~') || line.TrimEnd().EndsWith('~'); // before the comment or after it
            if (inCycle)
                code = QTool.Replace(code, m => $"Q{m.Groups[1].Value}={ToolNumberOf(m.Groups[2].Value).ToString(c)}");
            if (QLine.IsMatch(code))
            {
                lines[i] = code + comment; // a cycle's parameter or Q1 = formula: the same in ISO
                continue;
            }
            if (code[0] == '*')
            {
                lines[i] = " ;" + code[1..] + comment.Replace(';', ' '); // a structure item: a heading
                continue;
            }

            if (fk is not null && fk.Blocks.TryGetValue(i, out var element))
            {
                lines[i] = (element is null ? "" : skip + FkBlock(element, i)) + comment;
                continue;
            }

            var statement = Statement.Match(code);
            string word = statement.Success ? Regex.Replace(statement.Groups[1].Value.ToUpperInvariant(), @"\s+", " ") : "";
            string rest = statement.Success ? code[statement.Length..] : code;
            if (word is "M" or "Q" or "QC")
                rest = code;
            string? iso = null;
            LocalText? why = null;
            switch (word)
            {
                case "BEGIN PGM":
                {
                    string here = Regex.IsMatch(rest, @"\bINCH\s*$", Options) ? "G70" : "G71";
                    if (program >= 0 && here != unit)
                        notSimulated[programs.Programs[program].UsedBy] = $"{programs.Programs[program].FileName} is in {(here == "G70" ? (LocalText)"inches" : "mm")}, the program that uses it is not: it is read in the units of that one.";
                    if (program < 0)
                        unit = here;
                    iso = program < 0 ? $"%PGM {here} *" : $"G98 L{ProgramLabel(program).ToString(c)}";
                    break;
                }
                case "END PGM" when program >= 0:
                    iso = "";
                    break;
                case "END PGM":
                    iso = "N99999999 %PGM G71 *";
                    break;
                case "BLK FORM" when program >= 0:
                    iso = ""; // the blank is the main program's
                    break;
                case "BLK FORM":
                {
                    var axes = string.Concat(Axis.Matches(rest).Select(m => $" {m.Groups[1].Value}{m.Groups[2].Value}{Tight(m.Groups[3].Value)}"));
                    if (rest.StartsWith("0.1", StringComparison.Ordinal))
                        iso = "G30 G17" + axes;
                    else if (rest.StartsWith("0.2", StringComparison.Ordinal))
                        iso = "G31" + axes;
                    else
                        iso = ""; // a cylinder or another form: not read, the stock is estimated or set in the viewer
                    break;
                }
                case "TOOL CALL":
                {
                    var tool = ToolNumber.Match(rest);
                    var values = PathValues(rest[tool.Length..]);
                    var block = new StringBuilder();
                    if (tool.Groups[1].Success)
                        block.Append('T').Append(Tight(tool.Groups[1].Value));
                    else if (tool.Groups[2].Success)
                    {
                        // A tool called by its name: it gets a number here, and its name is read as its comment.
                        block.Append('T').Append(ToolNumberOf(tool.Groups[2].Value));
                        comment = $" ;{tool.Groups[2].Value} {comment.TrimStart(' ', ';')}";
                    }
                    if (tool.Groups[3].Success && !tool.Groups[3].Value.Equals("Z", StringComparison.OrdinalIgnoreCase))
                        why = $"The tool axis {tool.Groups[3].Value.ToUpperInvariant()} is not simulated: the program is drawn with the tool along Z.";
                    if (rest[tool.Length..].TrimStart() is { Length: > 0 } left && (char.IsAsciiDigit(left[0]) || left[0] is '.' or ',' or '"' or 'Q' or 'q'))
                        why ??= $"\"{left}\" in this line is not read.";
                    foreach (var (name, value) in values)
                    {
                        if (name is "S" or "F" or "DL" or "DR" or "DR2")
                            block.Append(' ').Append(name).Append(value);
                        if (name == "F" && double.TryParse(value, NumberStyles.Float, c, out double f))
                            toolFeed = f;
                    }
                    iso = block.ToString();
                    break;
                }
                case "TOOL DEF":
                {
                    var values = PathValues(rest);
                    var tool = ToolNumber.Match(rest);
                    string? radius = values.FirstOrDefault(v => v.Name == "R").Value;
                    iso = tool.Groups[1].Success && radius is not null ? $"G99 T{tool.Groups[1].Value} L+0 R{radius}" : ""; // alone: the next tool, prepared
                    break;
                }
                case "L" or "LP" or "C" or "CP" or "CR" or "CT" or "CTP" or "APPR" or "DEP" or "M" or "CC":
                    iso = Path(word, rest, i, ref why);
                    if (iso is not null && word is not ("M" or "CC"))
                        lastPathLine = i;
                    break;
                case "RND" or "CHF":
                {
                    var values = PathValues(word == "CHF" && !rest.StartsWith("R", StringComparison.OrdinalIgnoreCase) ? "R" + rest : rest);
                    iso = (word == "RND" ? "G25" : "G24") + string.Concat(values.Where(v => v.Name is "R" or "F").Select(v => $" {v.Name}{v.Value}"));
                    break;
                }
                case "CYCL CALL":
                {
                    string call = Regex.Replace(rest, @"^POS\b", "", Options);
                    if (Regex.IsMatch(rest, @"^PAT\b", Options))
                    {
                        string words = rest[3..];
                        notes.PatternCalls[i] = Regex.IsMatch(words, @"\bF\s*MAX\b", Options);
                        iso = "G79 " + Path("M", words, i, ref why);
                        break;
                    }
                    string? move = call.Trim().Length == 0 ? "" : Path("L", call, i, ref why);
                    iso = move is null ? null : "G79 " + move;
                    break;
                }
                case "CYCL DEF":
                    iso = CycleDefinition(rest, i, ref why);
                    break;
                case "LBL" or "CALL LBL":
                {
                    var label = Label.Match(rest);
                    if (!label.Success)
                    {
                        why = "This label is not read.";
                        break;
                    }
                    string id = LabelNumber(label.Groups[1], label.Groups[2]).ToString(c);
                    var repeat = Repeat.Match(rest);
                    iso = word == "LBL" ? $"G98 L{id}" : $"L{id},{(repeat.Success ? repeat.Groups[1].Value : "0")}";
                    break;
                }
                case "CALL PGM":
                    if (programs.Find(rest, out why) is int called)
                        iso = $"L{ProgramLabel(called).ToString(c)},0";
                    break;
                case "SEL PGM":
                    programs.Selected[i] = programs.Find(rest, out why) is int chosen ? ProgramLabel(chosen) : null;
                    iso = "";
                    break;
                case "CALL SELECTED PGM":
                    programs.CallsSelected.Add(i);
                    iso = "";
                    break;
                case "SEL CONTOUR":
                {
                    var selection = Selection.Match(rest);
                    if (selection.Success && ContourSourceLabel(selection, ref why) is int label)
                    {
                        notes.Contours[i] = new ContourChoice([label], IsProgram: true);
                        iso = "";
                    }
                    break;
                }
                case "DECLARE CONTOUR":
                {
                    var declaration = Declaration.Match(rest);
                    if (declaration.Success && ContourSourceLabel(declaration, ref why) is int label)
                    {
                        notes.Declarations[i] = new ContourDeclaration(int.Parse(declaration.Groups["number"].Value, c), label, Depth(declaration));
                        iso = "";
                    }
                    break;
                }
                case "CONTOUR DEF":
                {
                    notes.Contours[i] = ContourParts(WithNextLines(rest, i), ref why);
                    iso = "";
                    break;
                }
                case "PATTERN DEF":
                {
                    var parts = PatternDefinition.Read(WithNextLines(rest, i), out string? unread);
                    if (unread is not null)
                        why = $"\"{unread}\" in this PATTERN DEF is not read.";
                    notes.Patterns[i] = new PatternChoice(parts);
                    iso = "";
                    break;
                }
                case "SEL PATTERN":
                    notes.Patterns[i] = new PatternChoice([], programs.Points(rest, out why)); // none, too, when it is missing: the points before do not hold
                    iso = "";
                    break;
                case "QC":
                {
                    int equals = rest.IndexOf('=');
                    if (equals > 0 && int.TryParse(rest.AsSpan(2, equals - 2).Trim(), NumberStyles.None, c, out int designator)
                        && ContourFormula.Read(rest[(equals + 1)..], out bool isMixed) is { } formula)
                    {
                        notes.Formulas[i] = (designator, formula);
                        iso = "";
                        if (isMixed)
                            why = "This contour formula has different operators without brackets between them: it is read from left to right here. Check it on the control.";
                    }
                    break;
                }
                case "FN":
                    iso = Fn(rest);
                    if (iso is null)
                        why = "This FN function is not simulated: the line is left out.";
                    break;
                case "FUNCTION" when Regex.IsMatch(rest, @"^(?:RESET\s+)?TCPM\b", Options):
                    iso = code; // read with the ISO programs, which have it too
                    break;
                case "LN":
                {
                    // The normal of the surface (NX NY NZ) is for the compensation in space; the direction of the tool is TX TY TZ.
                    var direction = new Dictionary<char, QValue>();
                    bool normal = false;
                    string words = SpaceVector.Replace(rest, m =>
                    {
                        if (m.Groups["kind"].Value is "N" or "n")
                            normal = true;
                        else if (QValue.Read(Tight(m.Groups["value"].Value)) is { } value)
                            direction[char.ToUpperInvariant(m.Groups["axis"].Value[0])] = value;
                        return " ";
                    });
                    iso = Path("L", words, i, ref why);
                    if (direction.Count > 0)
                        notes.Vectors[i] = [direction.GetValueOrDefault('X'), direction.GetValueOrDefault('Y'), direction.GetValueOrDefault('Z')];
                    if (normal && Regex.IsMatch(rest, @"(?<![A-Z])R[LR](?![A-Z])", Options))
                        why ??= "Compensation in space (LN with RL or RR) is not simulated: the path is drawn as programmed.";
                    lastPathLine = i;
                    break;
                }
                case "PLANE":
                    if (PlaneFunction.Read("PLANE " + WithNextLines(rest, i)) is { } plane)
                    {
                        notes.Planes[i] = plane;
                        iso = "";
                    }
                    break;
                case "STOP":
                    iso = "M0 " + string.Concat(Regex.Matches(rest, @"M\s*\d+", Options).Select(m => m.Value + " "));
                    break;
            }
            if (iso is null)
                why ??= $"\"{(code.Length > 40 ? code[..40] + "…" : code)}\" is not simulated: the line is left out.";
            if (why is not null)
                notSimulated[i] = why;
            lines[i] = (iso is null ? "" : skip + iso) + comment;
        }
        return notes;

        // A block may go on over the next lines, each but the last ending in "~".
        string WithNextLines(string text, int at)
        {
            int cut = CommentStart(lines[at]);
            bool goesOn = (cut < 0 ? lines[at] : lines[at][..cut]).TrimEnd().EndsWith('~');
            for (int k = at + 1; goesOn && k < lines.Length; k++)
            {
                int end = CommentStart(lines[k]);
                string more = end < 0 ? lines[k] : lines[k][..end];
                goesOn = more.TrimEnd().EndsWith('~');
                text += " " + more.Replace('~', ' ');
                lines[k] = end < 0 ? "" : " " + lines[k][end..];
            }
            return text;
        }

        static QValue Depth(Match m) =>
            m.Groups["depth"].Success ? QValue.Read(Tight(m.Groups["depth"].Value)) ?? default : default;

        // P1 = "POCKET" I2 = LBL 5 DEPTH4 …
        ContourChoice ContourParts(string text, ref LocalText? why)
        {
            var parts = new List<ContourPart>();
            int at = 0;
            for (var m = ContourItem.Match(text); m.Success; m = ContourItem.Match(text, at))
            {
                at = m.Index + m.Length;
                if (ContourSourceLabel(m, ref why) is int label)
                    parts.Add(new ContourPart(label, m.Groups["kind"].Value is "P" or "p", Depth(m)));
            }
            if (text[at..].Trim().Length > 0)
                why = $"\"{text[at..].Trim()}\" in this CONTOUR DEF is not read.";
            return new ContourChoice(parts.Select(p => p.Label).ToList(), parts);
        }

        // An FK element as a line or an arc about its centre; its coordinates are worked out when the program comes to it.
        string FkBlock(FkBlock block, int at)
        {
            LocalText? why = null;
            string turn = block.Turn == ' ' ? "" : $" DR{block.Turn}";
            string iso = Path(block.IsArc ? "C" : "L", $"X1 Y1 {block.Rest}{turn}", at, ref why) ?? "";
            string Variable(int word) => "#" + KlartextFk.Variable(at, word).ToString(c);
            iso = iso.Replace(" X1 Y1", $" X{Variable(0)} Y{Variable(1)}") + (block.IsArc ? $" I{Variable(2)} J{Variable(3)}" : "");
            lastPathLine = at;
            return iso;
        }

        // L, LP, C, CP, CR, CT, CTP, APPR, DEP, CC and lines of M functions only.
        string? Path(string kind, string text, int at, ref LocalText? why)
        {
            string form = "";
            bool isPolar = false;
            if (kind is "APPR" or "DEP")
            {
                var m = Regex.Match(text, @"^(P?L?[NC]?T|P?LN)\b\s*", Options);
                form = m.Groups[1].Value.ToUpperInvariant();
                text = text[m.Length..];
                if (form.Length == 0)
                {
                    why = $"This {kind} is not read: the line is left out.";
                    return null;
                }
                isPolar = form[0] == 'P'; // PLT, PLN, PCT, PLCT: the same with the point by PR and PA
                if (isPolar)
                    form = form[1..];
            }
            var words = new StringBuilder();
            string increments = "", comp = "", feed = "", functions = "";
            string? radius = null, length = null, angle = null, retract = null;
            bool rapid = false, moves = false;
            char turn = ' ';
            int i = 0;
            while (i < text.Length)
            {
                var m = PathWord.Match(text, i);
                if (!m.Success)
                {
                    if (text[i..].Trim().Length == 0)
                        break;
                    why = $"\"{text[i..].Trim()}\" in this line is not read.";
                    break;
                }
                i = m.Index + m.Length;
                if (m.Groups["fmax"].Success)
                    rapid = true;
                else if (m.Groups["fauto"].Success)
                    feed = toolFeed > 0 ? FormattableString.Invariant($" F{toolFeed}") : "";
                else if (m.Groups["comp"].Success)
                    comp = m.Groups["comp"].Value.ToUpperInvariant() switch { "RL" => "G41 ", "RR" => "G42 ", _ => "G40 " };
                else if (m.Groups["dr"].Success)
                    turn = m.Groups["dr"].Value[0];
                else if (m.Groups["m"].Success)
                {
                    int function = int.TryParse(m.Groups["m"].Value, out int f) ? f : -1;
                    if (function != 140)
                        functions += $" M{function}";
                    if (function == 120 && LookAhead.Match(text, i) is { Success: true } ahead)
                        functions += $" LA{ahead.Groups[1].Value}";
                    i += OwnWords.Match(text, i).Length;
                }
                else if (m.Groups["limit"].Success)
                    retract = Tight(m.Groups["mb"].Value).ToUpperInvariant();
                else
                {
                    string name = m.Groups["name"].Value.ToUpperInvariant(), value = Tight(m.Groups["value"].Value);
                    bool step = name.Length > 1 && name[0] == 'I';
                    switch (name)
                    {
                        case "F":
                            feed = $" F{value}";
                            break;
                        case "FU" or "FZ" or "FT":
                            why = $"The feed {name} is not simulated: the feed before it stays in force.";
                            break;
                        case "S":
                            functions += $" S{value}";
                            break;
                        case "R":
                            radius = value;
                            break;
                        case "PR" or "IPR" or "PA" or "IPA":
                        {
                            char iso = name[^1] == 'R' ? 'R' : 'H';
                            words.Append(' ').Append(iso).Append(value);
                            if (step)
                                increments += iso;
                            moves = true;
                            break;
                        }
                        case "LEN":
                            length = value;
                            break;
                        case "CCA":
                            angle = value;
                            break;
                        case "LA" or "T":
                            break;
                        default:
                        {
                            char axis = name[^1];
                            if (kind == "CC")
                                axis = axis switch { 'X' => 'I', 'Y' => 'J', _ => 'K' };
                            words.Append(' ').Append(axis).Append(value);
                            if (step)
                                increments += axis;
                            moves |= axis is 'X' or 'Y' or 'Z' or 'A' or 'B' or 'C';
                            break;
                        }
                    }
                }
            }
            if (retract is not null)
                functions += $" M140 MB{retract}"; // back along the tool axis, by a length or to the end of its travel
            if (increments.Length > 0)
                incremental[at] = increments;
            // DR left out: the direction of the last arc.
            if (turn == ' ')
                turn = lastTurn;
            lastTurn = turn;
            string tail = words + feed + functions;
            string straight = isPolar ? rapid ? "G10 " : "G11 " : rapid ? "G00 " : "G01 ";
            switch (kind)
            {
                case "CC":
                    return words.Length == 0 ? "G29" : tail;
                case "M":
                    return comp + tail;
                case "L":
                    return !moves ? comp + tail : straight + comp + tail;
                case "LP":
                    return (rapid ? "G10 " : "G11 ") + comp + tail;
                case "C":
                    return (turn == '-' ? "G02 " : "G03 ") + comp + tail;
                case "CP":
                    return (turn == '-' ? "G12 " : "G13 ") + comp + tail;
                case "CR":
                    return (turn == '-' ? "G02 " : "G03 ") + comp + tail + (radius is null ? "" : $" R{radius}");
                case "CT":
                    return "G06 " + comp + tail;
                case "CTP":
                    return "G16 " + comp + tail;
                case "APPR":
                    if (Lead(true) is { } leadIn)
                        leads[at] = leadIn;
                    else
                        why = $"APPR {form} is drawn as a straight move to the first contour point.";
                    return straight + comp + tail;
                default: // DEP
                    if (form is "LCT" && moves)
                    {
                        if (Lead(false) is { } arcOut && lastPathLine >= 0)
                            leads[at] = arcOut;
                        return straight + "G40 " + tail;
                    }
                    if (form is not "LCT" && Lead(false) is { } leadOut)
                    {
                        leads[at] = leadOut;
                        return "G40" + feed + functions;
                    }
                    why = $"DEP {form} is not simulated: the tool stays at the last contour point and the compensation ends.";
                    return "G40" + functions;
            }

            // LEN, or R and CCA: null when they are missing.
            HeidenhainLead? Lead(bool approach) => (form, QValue.Read(radius), QValue.Read(length), QValue.Read(angle)) switch
            {
                ("LCT", { } r, _, _) => new HeidenhainLead(approach, LeadShape.LineAndArc, r),
                ("LT", _, { } l, _) => new HeidenhainLead(approach, LeadShape.Tangent, l),
                ("LN", _, { } l, _) => new HeidenhainLead(approach, LeadShape.Normal, l),
                ("CT", { } r, _, { } a) => new HeidenhainLead(approach, LeadShape.Arc, r, a),
                _ => null,
            };
        }

        string? CycleDefinition(string text, int at, ref LocalText? why)
        {
            var m = Cycle.Match(text);
            if (!m.Success || !int.TryParse(m.Groups[1].Value, out int cycle))
                return null;
            string rest = text[m.Length..];
            if (cycle is >= 200 and < 300)
            {
                var q = FirstQ.Match(rest); // the name goes, its Q parameters may stand on the same line
                return $"G{cycle} {(q.Success ? rest[q.Index..] : "")}";
            }
            if (cycle is >= 20 and <= 25)
            {
                // Contour data and SL cycles: the same Q parameters as G120 – G125, also on the lines 20.1, 20.2 … of older programs.
                var q = FirstQ.Match(rest);
                string values = q.Success ? rest[q.Index..] : "";
                return m.Groups[2].Success && m.Groups[2].Value != "0" ? values : $"G{100 + cycle} {values}";
            }
            if (cycle == 14)
            {
                if (!m.Groups[2].Success || m.Groups[2].Value == "0")
                    return "";
                int count = 0;
                return "G37" + string.Concat(ContourLabel.Matches(rest).Select(l => $" P{++count:00} {LabelNumber(l.Groups[1], l.Groups[2]).ToString(c)}"));
            }
            bool heading = !m.Groups[2].Success || m.Groups[2].Value == "0";
            var axes = Axis.Matches(rest);
            string words = string.Concat(axes.Select(a => $" {a.Groups[2].Value.ToUpperInvariant()}{Tight(a.Groups[3].Value)}"));
            var single = Regex.Match(rest, @"(I?)(?:ROT|SCL|DWELL|DW\.?\s*TIME|V\.?\s*ZEIT)\s*(" + Value + ")", Options);
            switch (cycle)
            {
                case 7 or 8 or 9 or 10 or 11 or 12 or 19 when heading:
                    return "";
                case 12:
                    // A program as a cycle: runs at the cycle calls (M99, CYCL CALL).
                    return "G39" + (programs.Find(Regex.Replace(rest, @"^\s*PGM\s", "", Options), out why) is int asCycle ? $" L{ProgramLabel(asCycle).ToString(c)}" : "");
                case 7:
                    if (axes.Count == 0)
                    {
                        why = "A datum shift from the datum table is not simulated: the table is not known.";
                        return null;
                    }
                    if (axes.Any(a => a.Groups[1].Length > 0))
                        incremental[at] = string.Concat(axes.Where(a => a.Groups[1].Length > 0).Select(a => a.Groups[2].Value.ToUpperInvariant()));
                    return "G54" + words;
                case 8:
                    return "G28" + string.Concat(Regex.Matches(rest, @"\b[XYZ]\b", Options).Select(a => " " + a.Value.ToUpperInvariant()));
                case 9:
                    return single.Success ? $"G04 F{Tight(single.Groups[2].Value)}" : null;
                case 10:
                    if (single.Success && single.Groups[1].Length > 0)
                        incremental[at] = "H";
                    return single.Success ? $"G73 H{Tight(single.Groups[2].Value)}" : null;
                case 11:
                    return single.Success ? $"G72 F{Tight(single.Groups[2].Value)}" : null;
                case 19:
                    return "G80" + string.Concat(Regex.Matches(rest, @"\b([ABC])\s*(" + Value + ")", Options).Select(a => $" {a.Groups[1].Value}{Tight(a.Groups[2].Value)}"));
                case 13 or 32:
                    return ""; // spindle orientation, tolerance: nothing to draw
                default:
                    if (heading)
                        why = $"Cycle {cycle} (an older cycle or one that is not known) is not simulated.";
                    return "";
            }
        }

        string? Fn(string text)
        {
            var m = Function.Match(text);
            if (!m.Success || !int.TryParse(m.Groups[1].Value, out int fn))
                return null;
            string body = m.Groups[2].Value.Trim();
            var jump = Jump.Match(body);
            if (jump.Success && fn is >= 9 and <= 12)
            {
                var label = Label.Match(jump.Groups[4].Value);
                if (!label.Success)
                    return null;
                int number = jump.Groups[2].Value.ToUpperInvariant() switch { "EQU" => 9, "NE" or "NEQ" => 10, "GT" => 11, _ => 12 };
                string id = LabelNumber(label.Groups[1], label.Groups[2]).ToString(c);
                return $"D{number:00} P01 {jump.Groups[1].Value} P02 {jump.Groups[3].Value} P03 {id}";
            }
            if (fn == 9 && DefinedJump.Match(body) is { Success: true } state && Label.Match(state.Groups[3].Value) is { Success: true } to)
                return $"D09 P01 {state.Groups[1].Value} IS {state.Groups[2].Value.ToUpperInvariant()} P03 {LabelNumber(to.Groups[1], to.Groups[2]).ToString(c)}";
            if (fn == 0 && Regex.Match(body, @"^(Q\s*\d+)\s*(?:=\s*)?SET\s+UNDEFINED$", Options) is { Success: true } none)
                return $"D00 {Tight(none.Groups[1].Value)} SET UNDEFINED";
            var assign = Assign.Match(body);
            if (!assign.Success || fn is not ((>= 0 and <= 8) or 13))
                return null;
            string q = Tight(assign.Groups[1].Value), right = assign.Groups[2].Value.Trim();
            string? op = fn switch { 1 => "+", 2 => "-", 3 => "*", 4 => "DIV", 5 => "SQRT", 6 => "SIN", 7 => "COS", 8 => "LEN", 13 => "ANG", _ => null };
            if (op is null)
                return $"D00 {q} P01 {Tight(right)}";
            if (fn is 5 or 6 or 7)
                return $"D{fn:00} {q} P01 {Tight(Regex.Replace(right, "^" + op, "", Options))}";
            var two = Regex.Match(right, $@"^({Value})\s*{Regex.Escape(op)}\s*({Value})$", Options);
            return two.Success ? $"D{fn:00} {q} P01 {Tight(two.Groups[1].Value)} P02 {Tight(two.Groups[2].Value)}" : null;
        }
    }

    private static List<(string Name, string Value)> PathValues(string text) =>
        Regex.Matches(text, @"(?<![A-Z])(FMAX|FAUTO|DR2|DR|DL|[SFRL])\s*(" + Value + ")", Options)
            .Select(m => (m.Groups[1].Value.ToUpperInvariant(), Tight(m.Groups[2].Value))).ToList();

    private static string Tight(string value) => Regex.Replace(value, @"\s+", "");

    /// <summary>Where the comment starts: at a ';' outside a name in quotes.</summary>
    internal static int CommentStart(string line)
    {
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"')
                quoted = !quoted;
            else if (line[i] == ';' && !quoted)
                return i;
        }
        return -1;
    }
}
