using System.Globalization;
using System.Text;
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
public sealed class ProgramEdit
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

    internal static Toolpath Read(string[] lines, InterpreterOptions? options) => Interpreter.Run(string.Join('\n', lines), options);
}
