using System.Globalization;
using System.Text.RegularExpressions;

namespace CutSight.Core.GCode;

/// <summary>A program another one uses: the lines it stands on after the main program's, and the first line that names it.</summary>
/// <param name="FileName">The file's name, for messages.</param>
internal sealed record KlartextProgram(int First, int Last, string FileName, int UsedBy);

/// <summary>What a Klartext program without machining is for: other programs read it.</summary>
internal enum KlartextRole
{
    /// <summary>A program that machines something, or a part of one.</summary>
    Program,

    /// <summary>The path of a contour only: no tool, depth, feed or M function.</summary>
    Contour,

    /// <summary>DECLARE CONTOUR and a formula only (the program SEL CONTOUR names).</summary>
    Formula,
}

/// <summary>
/// The programs a Klartext program uses (CALL PGM, SEL CONTOUR, DECLARE CONTOUR and CONTOUR DEF with names in quotes),
/// read from the files beside it and put after its lines, each one once. They run as subprograms there; their Q
/// parameters are the caller's, as on the control.
/// </summary>
internal sealed class KlartextPrograms
{
    private const int MaxPrograms = 100;
    private const int MaxLines = 500_000;

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>What a line that names other programs begins with.</summary>
    private static readonly Regex Use = new(@"^\s*/?\s*(?:\d+\s+)?/?\s*(?:((?:CALL|SEL)\s+PGM|CYCL\s+DEF\s+12\.1\s+PGM)|SEL\s+CONTOUR|DECLARE\s+CONTOUR|CONTOUR\s+DEF)(?![A-Z])\s*(.*)$", Options);
    private static readonly Regex Quoted = new(@"(LBL\s*)?""([^""]*)""", Options);
    private static readonly Regex End = new(@"^\s*(?:\d+\s+)?END\s+PGM\b", Options);

    private readonly Dictionary<string, int> _numbers = new(StringComparer.OrdinalIgnoreCase); // name → index in Programs, or -1
    private readonly Dictionary<string, LocalText> _missing = new(StringComparer.OrdinalIgnoreCase);

    private readonly Func<string, (string Text, string Name)?>? _source;

    internal KlartextPrograms(int mainLines, Func<string, (string Text, string Name)?>? source) => (MainLines, _source) = (mainLines, source);

    public List<KlartextProgram> Programs { get; } = [];

    /// <summary>Lines of the program itself; the others come after them.</summary>
    public int MainLines { get; }

    /// <summary>Labels of the called programs begin here, out of the range of the control's; the programs themselves above them.</summary>
    public const int FirstOwnLabel = 1_000_000;

    /// <summary>The label a program is called by.</summary>
    public int ProgramLabel(int index) => 2_000_000 + index;

    /// <summary>What a label with a number of ours is called in the program.</summary>
    public Dictionary<int, string> LabelNames { get; } = [];

    /// <summary>What is to be said on a line about the program it names (ISO).</summary>
    public Dictionary<int, LocalText> Notes { get; } = [];

    /// <summary>%:PGM: / SEL PGM: the program selected from this line on, by its label; null when it is not there.</summary>
    public Dictionary<int, int?> Selected { get; } = [];

    /// <summary>%&lt;&gt;% / CALL SELECTED PGM: the lines that call the selected program.</summary>
    public HashSet<int> CallsSelected { get; } = [];

    /// <summary>The line is the first / the last one of a called program.</summary>
    public bool IsStart(int line) => line >= MainLines && Programs.Exists(p => p.First == line);

    public bool IsEnd(int line) => line >= MainLines && Programs.Exists(p => p.Last == line);

    /// <summary>Puts the program with this name after <paramref name="all"/>, once.</summary>
    /// <param name="own">Its lines without what stands around them; null when it is not a program that can be read here.</param>
    /// <param name="otherKind">What is said then, from the file's name.</param>
    public void Add(string key, int usedAt, List<string> all, Func<string[], string[]?> own, Func<string, LocalText> otherKind)
    {
        if (!_numbers.TryAdd(key, -1))
            return;
        if (Programs.Count >= MaxPrograms || all.Count > MaxLines)
        {
            _missing[key] = $"Program {key} is left out: this program uses too many others.";
            return;
        }
        if (_source?.Invoke(key) is not { } found)
        {
            _missing[key] = $"Program {key} is not in the folder of this one: it is left out.";
            return;
        }
        if (own(found.Text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None)) is not { } texts)
        {
            _missing[key] = otherKind(found.Name);
            return;
        }
        int first = all.Count;
        all.AddRange(texts);
        all.Add("END PGM");
        _numbers[key] = Programs.Count;
        Programs.Add(new KlartextProgram(first, all.Count - 1, found.Name, usedAt < MainLines ? usedAt : Programs[At(usedAt)].UsedBy));
    }

    /// <summary>Reads the programs; <paramref name="lines"/> is the program with them after it.</summary>
    public static KlartextPrograms Read(ref string[] lines, Func<string, (string Text, string Name)?>? source)
    {
        var result = new KlartextPrograms(lines.Length, source);
        List<string>? all = null;
        for (int i = 0; i < (all?.Count ?? lines.Length); i++)
        {
            string line = all?[i] ?? lines[i];
            if (line.IndexOfAny(['T', 't']) < 0 && line.IndexOfAny(['P', 'p']) < 0)
                continue;
            var use = Use.Match(Code(line));
            if (!use.Success)
                continue;
            string text = use.Groups[2].Value;
            // A block over several lines, each but the last ending in "~".
            for (int k = i; Code(all?[k] ?? lines[k]).TrimEnd().EndsWith('~') && k + 1 < (all?.Count ?? lines.Length); k++)
                text += " " + Code(all?[k + 1] ?? lines[k + 1]);
            var names = Quoted.Matches(text).Where(m => !m.Groups[1].Success).Select(m => m.Groups[2].Value).ToList();
            if (use.Groups[1].Success && names.Count == 0)
                names.Add(text.Trim());
            foreach (string name in names)
            {
                string key = Stem(name);
                if (key.Length == 0 || result._numbers.ContainsKey(key))
                    continue;
                all ??= [.. lines];
                result.Add(key, i, all, texts =>
                {
                    if (HeidenhainKlartext.StartLine(texts) is not int start)
                        return null;
                    int end = Array.FindIndex(texts, l => End.IsMatch(l));
                    return texts[start..(end < 0 ? texts.Length : end)];
                }, file => $"{file} is not a Klartext program (BEGIN PGM …): it is left out.");
            }
        }
        if (all is not null)
            lines = [.. all];
        return result;
    }

    private static readonly Regex Machining = new(@"^\s*/?\s*(?:\d+\s+)?/?\s*(?:TOOL|CYCL|CALL|SEL|CONTOUR|BLK|STOP)(?![A-Z])|(?<![A-Z])(?:I?Z|M|MB)\s*[+-]?\s*[\d.Q]|(?<![A-Z])F\s*(?:AUTO|[\d.Q])|(?<![A-Z])F[UZT](?![A-Z])", Options);
    private static readonly Regex Path = new(@"^\s*/?\s*(?:\d+\s+)?/?\s*(?:L|LP|C|CP|CR|CT|CTP|FL|FC|FLT|FCT|APPR)(?![A-Z])", Options);
    private static readonly Regex Declares = new(@"^\s*/?\s*(?:\d+\s+)?/?\s*DECLARE\s+CONTOUR(?![A-Z])", Options);
    private static readonly Regex BeginOrEnd = new(@"^\s*(?:\d+\s+)?(?:BEGIN|END)\s+PGM\b", Options);
    private static readonly Regex Heading = new(@"^\s*(?:\d+\s+)?\*", Options);
    private static readonly Regex Names = new(@"""[^""]*""", Options);
    private static readonly Regex Assigned = new(@"(?<![A-Z])Q\s*(\d+)\s*=", Options);
    private static readonly Regex Parameter = new(@"(?<![A-Z])Q\s*(\d+)", Options);

    /// <summary>What a program is for, told from its lines.</summary>
    public static KlartextRole RoleOf(string[] lines)
    {
        bool hasPath = false, declares = false;
        foreach (string line in lines)
        {
            string code = Words(line);
            if (Machining.IsMatch(code))
                return KlartextRole.Program;
            hasPath |= Path.IsMatch(code);
            declares |= Declares.IsMatch(code);
        }
        return declares ? KlartextRole.Formula : hasPath ? KlartextRole.Contour : KlartextRole.Program;
    }

    /// <summary>A line without its comment and the names in it.</summary>
    private static string Words(string line) => BeginOrEnd.IsMatch(line) || Heading.IsMatch(line) ? "" : Names.Replace(Code(line), " ");

    /// <summary>The Q parameters a program uses but never sets, and the first line with one of them.</summary>
    public static (IReadOnlyList<int> Numbers, int Line) ParametersFromOutside(string[] lines)
    {
        var assigned = new HashSet<string>();
        foreach (string line in lines)
            assigned.UnionWith(Assigned.Matches(Words(line)).Select(m => m.Groups[1].Value.TrimStart('0')));
        var numbers = new SortedSet<int>();
        int first = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            foreach (Match m in Parameter.Matches(Words(lines[i])))
            {
                if (assigned.Contains(m.Groups[1].Value.TrimStart('0')) || !int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
                    continue;
                if (numbers.Count == 0)
                    first = i;
                numbers.Add(number);
            }
        }
        return ([.. numbers], first);
    }

    /// <summary>The program a line belongs to; -1 for the main one.</summary>
    public int At(int line) => line < MainLines ? -1 : Programs.FindIndex(p => line >= p.First && line <= p.Last);

    /// <summary>The program with this name, or null and why it is not there.</summary>
    public int? Find(string name, out LocalText? why)
    {
        string key = Stem(name);
        why = _missing.GetValueOrDefault(key);
        return _numbers.TryGetValue(key, out int number) && number >= 0 ? number : null;
    }

    /// <summary>The points of a table (SEL PATTERN "NAME.PNT"), or null and why they are not there.</summary>
    public PointTable? Points(string name, out LocalText? why)
    {
        string file = Stem(name) + ".PNT";
        why = null;
        if (_source?.Invoke(file) is not { } found)
            why = $"Point table {file} is not in the folder of this program: CYCL CALL PAT has no points.";
        else if (PointTable.Read(found.Text, found.Name) is { } table)
            return table;
        else
            why = $"{found.Name} is not read as a point table (a line with the columns NR X Y Z, then the points).";
        return null;
    }

    /// <summary>TNC:\PARTS\POCKET.H → POCKET.</summary>
    public static string Stem(string name)
    {
        name = name.Trim().Trim('"');
        name = name[(name.LastIndexOfAny(['\\', '/', ':']) + 1)..];
        int dot = name.LastIndexOf('.');
        return (dot > 0 ? name[..dot] : name).Trim();
    }

    private static string Code(string line)
    {
        int cut = HeidenhainKlartext.CommentStart(line);
        return cut < 0 ? line : line[..cut];
    }
}
