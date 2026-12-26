using System.Text.RegularExpressions;
using CutSight.Core.GCode;

namespace CutSight.Core.Editing;

/// <summary>What an editor does with whole lines: into a comment and back, upper case.</summary>
public static partial class LineCommands
{
    /// <summary>A comment is "; …" up to the end of the line; otherwise ( … ).</summary>
    public static bool Semicolon(IReadOnlyList<string> program) => HeidenhainKlartext.StartLine([.. program]) is not null;

    /// <summary>
    /// Into comments, or back when all of them are comments already. The lines come back as they were: a comment inside
    /// a line, which would end the new one too early, is written with &lt; &gt; meanwhile.
    /// </summary>
    /// <param name="semicolon">See <see cref="Semicolon"/>.</param>
    public static string[] ToggleComment(IReadOnlyList<string> lines, bool semicolon)
    {
        var worth = lines.Where(CanBeComment).ToList();
        if (worth.Count == 0)
            return [.. lines];
        bool back = worth.All(IsWholeComment);
        // Notes among lines that were switched off stay notes: only what reads as code comes back, if there is any.
        bool onlyCode = back && worth.Any(l => ReadsAsCode(Inside(l)));
        return [.. lines.Select(l => !CanBeComment(l) ? l : back ? !onlyCode || ReadsAsCode(Inside(l)) ? Bare(l) : l : IsWholeComment(l) ? l : Covered(l, semicolon))];
    }

    /// <summary>The line in upper case, the comments too: an old control shows no others.</summary>
    public static string Upper(string line) => line.ToUpperInvariant();

    /// <summary>The line in lower case, but for its comments.</summary>
    public static string Lower(string line)
    {
        var styles = CodeStyler.Style(line);
        return string.Concat(line.Select((c, i) => styles[i] == CodeStyle.Comment ? c : char.ToLowerInvariant(c)));
    }

    /// <summary>Not empty lines, nor % (the start and the end of the tape), nor the settings of CutSight.</summary>
    private static bool CanBeComment(string line) => !string.IsNullOrWhiteSpace(line) && !line.TrimStart().StartsWith('%') && !ProgramSettings.Comment.IsMatch(line);

    /// <summary>Nothing but one comment.</summary>
    internal static bool IsWholeComment(string line)
    {
        string text = line.Trim();
        return text.StartsWith(';') || (text.StartsWith('(') && text.IndexOf(')') is var end && (end < 0 || end == text.Length - 1));
    }

    private static string Covered(string line, bool semicolon)
    {
        int at = line.Length - line.TrimStart().Length;
        string text = line[at..].TrimEnd();
        return semicolon ? $"{line[..at]}; {text}" : $"{line[..at]}({text.Replace('(', '<').Replace(')', '>')})";
    }

    private static string Inside(string line)
    {
        string text = line.Trim();
        return text.StartsWith(';') ? text[1..].Trim() : text.Trim('(', ')').Trim();
    }

    private static string Bare(string line)
    {
        int at = line.Length - line.TrimStart().Length;
        string text = line[at..].TrimEnd();
        if (text.StartsWith(';'))
            return line[..at] + (text.StartsWith("; ", StringComparison.Ordinal) ? text[2..] : text[1..]);
        text = text[1..].TrimEnd(')');
        // Only what this made of parentheses: < … > at the end of a word, and not the "less than" of a note.
        return line[..at] + (ReadsAsCode(text) ? Brackets().Replace(text, "($1)") : text);
    }

    /// <summary>Words of a program: a letter and a number, a macro, or a word of Klartext.</summary>
    private static bool ReadsAsCode(string text)
    {
        text = Brackets().Replace(text, " ");
        int semicolon = text.IndexOf(';');
        if (semicolon >= 0)
            text = text[..semicolon];
        return Code().IsMatch(text);
    }

    [GeneratedRegex(@"<([^<>]*)>")]
    private static partial Regex Brackets();

    [GeneratedRegex(@"^\s*(?:/\d?\s*)?(?:\d+\s+)?(?:(?:[A-Z]\s*[-+]?(?:\d+\.?\d*|\.\d+|#\d+|\[.*\])\s*,?\s*)+$|#\d+\s*=|(?:N\d+\s*)?(?:IF|WHILE|GOTO|END)\b|(?:L|C|CC|CR|CT|LN|RND|CHF|FN|TOOL (?:CALL|DEF)|CYCL|CALL|LBL|APPR|DEP|FL|FC|FCT|FLT|BLK|STOP)\s)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Code();
}
