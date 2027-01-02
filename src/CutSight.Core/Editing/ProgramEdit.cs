using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Editing;

/// <summary>Something to tell about one line of an edit: why it stays as it is.</summary>
/// <param name="Line">Zero-based source line.</param>
public sealed record EditNote(int Line, LocalText Text);

/// <summary>
/// What an editing tool would do to a program: the new text of the lines that change, or why it does nothing. It is
/// shown first and applied only when the user says so. Lines are added or taken away only for the settings of the
/// program (<see cref="SettingsComments"/>).
/// </summary>
public sealed partial class ProgramEdit
{
    private static readonly char[] LineEnds = ['\r', '\n'];

    private ProgramEdit(string source, SortedDictionary<int, string> lines, IReadOnlyList<EditNote> notes, LocalText? refusal) =>
        (Source, Lines, Notes, Refusal) = (source, lines, notes, refusal);

    /// <summary>The program the edit was made for.</summary>
    public string Source { get; }

    /// <summary>Zero-based line → its new text, without the line end. With \n in it, several lines take its place.</summary>
    public IReadOnlyDictionary<int, string> Lines { get; }

    /// <summary>Zero-based lines that are taken away whole.</summary>
    public IReadOnlySet<int> Removed { get; private init; } = new HashSet<int>();

    /// <summary>The program stays as it is.</summary>
    public bool IsEmpty => Lines.Count == 0 && Removed.Count == 0;

    public IReadOnlyList<EditNote> Notes { get; }

    /// <summary>Why nothing is changed, or null.</summary>
    public LocalText? Refusal { get; }

    /// <summary>Why an edit that knows only the words of a mill leaves a lathe program alone.</summary>
    internal static readonly LocalText NotForLathes = "This is not done for lathe programs: X is a diameter there, and the cycles have other words.";

    /// <summary>Why an edit that puts other numbers in the place of the old ones does nothing: it would find only a part of such a number.</summary>
    internal static LocalText? SpacedNumber(Toolpath path)
    {
        if (path.SpacedNumberLine is not int line)
            return null;
        return $"Line {line + 1} has a space inside a number. Take it out first, with \"Tidy the spaces\".";
    }

    internal static ProgramEdit Refuse(string source, LocalText why) => new(source, [], [], why);

    /// <summary>The edit between two texts with the same lines; only those that differ are kept.</summary>
    internal static readonly LocalText TemplateStays = "A template has its own places for the stock and the fixture, which do not go along: check them.";

    internal static bool NamesTemplate(string line) => ProgramSettings.Comment.Match(line) is { Success: true } comment
        && ProgramSettings.KeyOf(comment.Groups["text"].Value.Trim()) == SettingsComments.FromTemplate;

    internal static ProgramEdit Between(string source, string[] before, string[] after, IReadOnlyList<EditNote> notes)
    {
        var lines = new SortedDictionary<int, string>();
        for (int i = 0; i < before.Length; i++)
        {
            if (before[i] != after[i])
                lines[i] = after[i];
        }
        return new ProgramEdit(source, lines, [.. notes.OrderBy(n => n.Line)], null);
    }

    /// <summary>An edit that also adds and takes away lines.</summary>
    internal static ProgramEdit Of(string source, SortedDictionary<int, string> lines, IReadOnlySet<int> removed) =>
        new(source, lines, [], null) { Removed = removed };

    /// <summary>The program with the edit in it; line ends stay as they are.</summary>
    public string Apply() => Apply(Source);

    /// <summary>The same edit put into another copy of the program (as read from the file in its own encoding).</summary>
    public string Apply(string text)
    {
        var result = new StringBuilder(text.Length + 16 * Lines.Count);
        string usual = text.Contains("\r\n") || !text.Contains('\n') ? "\r\n" : "\n";
        int at = 0;
        for (int line = 0; at <= text.Length; line++)
        {
            int end = text.IndexOfAny(LineEnds, at);
            if (end < 0)
                end = text.Length;
            int next = end == text.Length ? end : text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? end + 2 : end + 1;
            if (!Removed.Contains(line))
            {
                if (Lines.TryGetValue(line, out var changed))
                    result.Append(changed.Replace("\n", next > end ? text[end..next] : usual));
                else
                    result.Append(text, at, end - at);
                result.Append(text, end, next - end);
            }
            if (end == text.Length)
                break;
            at = next;
        }
        return result.ToString();
    }

    internal static string[] Split(string text) => text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);

    /// <summary>
    /// The line with comments and names in quotes blanked out, so that what is searched is code; every character
    /// keeps its place.
    /// </summary>
    internal static string Code(string line, bool klartext)
    {
        var chars = line.ToCharArray();
        bool structure = klartext && line.TrimStart(' ', '\t', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9').StartsWith('*');
        char inside = structure ? ';' : '\0';
        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            if (inside == '\0' && (c == ';' || c == '"' || (c == '(' && !klartext)))
                inside = c;
            else if ((inside == '(' && c == ')') || (inside == '"' && c == '"'))
                inside = '\u0001'; // this one still belongs to it
            if (inside != '\0')
                chars[i] = ' ';
            if (inside == '\u0001')
                inside = '\0';
        }
        return new string(chars);
    }

    internal static bool IsKlartext(string[] lines) => HeidenhainKlartext.StartLine(lines) is not null;

    /// <summary>A number as programs write it: no exponent, a point even when it is whole.</summary>
    internal static string Number(double value, int decimals)
    {
        value = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
        string text = (value == 0 ? 0 : value).ToString("0." + new string('#', decimals), CultureInfo.InvariantCulture);
        return text.Contains('.') ? text : text + ".";
    }

    /// <summary>
    /// Where the "/" stands from which on the skip switch leaves a block out, or -1. On Fanuc and Haas it may stand anywhere; one in
    /// [ ] or in a formula is a division. Other controls have it only at the head of a block.
    /// </summary>
    /// <param name="code">The line without its comments (<see cref="Code"/>).</param>
    internal static int SkipAt(string code, bool onlyAtHead)
    {
        if (onlyAtHead)
            return SkipHead().Match(code) is { Success: true } head ? head.Length - 1 : -1;
        int depth = 0;
        for (int i = 0; i < code.Length; i++)
        {
            switch (code[i])
            {
                case '[': depth++; break;
                case ']': depth--; break;
                case '=': return -1;
                case '/' when depth <= 0: return i;
            }
        }
        return -1;
    }

    private static bool SkipsOnlyAtHead(Dialect dialect, bool klartext) => klartext || dialect.HeidenhainCycles || dialect.PhilipsCycles || dialect.LinuxCnc;

    /// <summary>Which lines the skip switch leaves out, whole or from some place on; null when there are none.</summary>
    internal static bool[]? Optional(string[] lines, Dialect dialect, bool klartext)
    {
        bool onlyAtHead = SkipsOnlyAtHead(dialect, klartext), goesOn = false;
        var optional = new bool[lines.Length];
        for (int i = 0; i < lines.Length; i++)
        {
            optional[i] = goesOn || (lines[i].Contains('/') && SkipAt(Code(lines[i], klartext), onlyAtHead) >= 0);
            goesOn = klartext && optional[i] && lines[i].TrimEnd().EndsWith('~');
        }
        return optional.Contains(true) ? optional : null;
    }

    /// <summary>The program as the machine runs it with the skip switch on.</summary>
    private static string[] WithSwitchOn(string[] lines, bool[] optional, Dialect dialect, bool klartext) =>
        [.. lines.Select((line, i) => !optional[i] ? line : klartext ? "" : line[..SkipAt(Code(line, false), SkipsOnlyAtHead(dialect, false))])];

    /// <summary>
    /// The proof once more for a machine with the skip switch on, which leaves out the blocks with a "/": both ways of the program
    /// have to stay right, for the operator chooses between them.
    /// </summary>
    /// <param name="check">What is wrong between the path before and the path after, or null.</param>
    internal static LocalText? CheckSkipped(string[] before, string[] after, Toolpath path, InterpreterOptions? options, InterpreterOptions? optionsAfter, Func<Toolpath, Toolpath, LocalText?> check)
    {
        bool klartext = IsKlartext(before);
        if (Optional(before, path.Dialect, klartext) is not { } optional)
            return null;
        var (a, b) = (Read(WithSwitchOn(before, optional, path.Dialect, klartext), options), Read(WithSwitchOn(after, optional, path.Dialect, klartext), optionsAfter));
        if (a.ProgrammedMoves.Count + b.ProgrammedMoves.Count == 0 || check(a, b) is not { } wrong)
            return null;
        return $"With the skip switch on, when the blocks with / are left out: {wrong}";
    }

    /// <summary>The lines between G10 L50 / L52 and G11: there N is the number of a parameter and R its value (Fanuc B-64604EN/01, 18.2).</summary>
    internal static bool[] ParameterLines(IReadOnlyList<string> code)
    {
        var lines = new bool[code.Count];
        bool inside = false;
        for (int i = 0; i < code.Count; i++)
        {
            if (ParametersEnd().IsMatch(code[i]))
                inside = false;
            lines[i] = inside;
            if (ParametersBegin().IsMatch(code[i]))
                inside = true;
        }
        return lines;
    }

    /// <summary>The lines that call a program or a part of one that is not there.</summary>
    internal static IEnumerable<int> MissingCalls(Toolpath path) =>
        path.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error
            && (d.Message.Contains("the call is skipped") || d.Message.Contains("the call is left out") || d.Message.Contains("there is neither N")))
            .Select(d => d.Line).Distinct().Order();

    /// <summary>
    /// An edit that moves places does not reach into a program that is not there, which is said at each call. Where such a call is handed
    /// places (G65 X50. Y30.), nobody knows what it makes of them, and nothing is changed.
    /// </summary>
    internal static LocalText? MissingCall(Toolpath path, string[] lines, List<EditNote> notes)
    {
        bool klartext = IsKlartext(lines);
        foreach (int line in MissingCalls(path).Where(l => l < lines.Length))
        {
            if (!klartext && PlacesForMacro().IsMatch(Code(lines[line], false)))
                return $"Line {line + 1} hands places to a program that is not found, so they cannot be changed with the rest: nothing is changed. Put that program beside this one first.";
            notes.Add(new EditNote(line, "The program that it calls is not found: what stands in there stays as it is. Check it."));
        }
        return null;
    }

    [GeneratedRegex(@"(?<![A-Z\d])G\s*6[56](?![\d.]).*(?<![A-Z])[XYZ]\s*[-+\d.#\[]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlacesForMacro();

    [GeneratedRegex(@"^\s*(?:N?\s*\d+\s*)?/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SkipHead();

    [GeneratedRegex(@"(?<![A-Z\d])G\s*0*10(?![\d.]).*(?<![A-Z])L\s*0*5[02](?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ParametersBegin();

    [GeneratedRegex(@"(?<![A-Z\d])G\s*0*11(?![\d.])|^\s*(?:%|:|O\s*\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ParametersEnd();

    internal static Toolpath Read(string[] lines, InterpreterOptions? options) => Interpreter.Run(string.Join('\n', lines), options);
}
