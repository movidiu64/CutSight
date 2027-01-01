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
        bool onlyCode = back && worth.Any(WasCode);
        return [.. lines.Select(l => !CanBeComment(l) ? l : back ? !onlyCode || WasCode(l) ? Bare(l) : l : IsWholeComment(l) ? l : Covered(l, semicolon))];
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
        return line[..at] + (ReadsAsCode(text, false) ? Brackets().Replace(text, "($1)") : text);
    }

    /// <summary>A comment that holds a line of a program, and not a note.</summary>
    private static bool WasCode(string line) => ReadsAsCode(Inside(line), line.TrimStart().StartsWith(';'));

    /// <summary>Words of a program: a letter and a number, a macro, or a word of Klartext, whose comments begin with a semicolon.</summary>
    private static bool ReadsAsCode(string text, bool klartext)
    {
        if (NamedCall().IsMatch(text))
            return true;
        text = Brackets().Replace(text, " ");
        int semicolon = text.IndexOf(';');
        if (semicolon >= 0)
            text = text[..semicolon];
        return Code().IsMatch(text) || (klartext && Klartext().IsMatch(text));
    }

    /// <summary>What was a comment inside the line, and not a name that the line has in &lt; &gt; itself.</summary>
    [GeneratedRegex(@"(?<!(?:M\s*98|G\s*6[56]|#|(?<![A-Z])O)\s*)<([^<>]*)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Brackets();

    private const string Start = @"^\s*(?:/\d?\s*)*(?:\d+\s+)?(?:/\s*)?";

    /// <summary>Blocks of words, and of macros: also after a block number, and with a "/" in the middle.</summary>
    [GeneratedRegex(Start + @"(?:(?:/\d?\s*)?[A-Z]\s*[-+]?(?:\d+\.?\d*|\.\d+|#+\d+|#?\[.*\])\s*,?\s*)+$|"
        + Start + @"(?:N\s*\d+\s*)?(?:#+(?:\d+|\[.*\]|<\w+>)\s*=|(?:IF|WHILE)\s*\[|GOTO\s*[\d#\[]|(?:DO|END)\s*\d+\s*$|(?:POPEN|PCLOS)\s*$|[BD]PRNT\s*\[|Q[LRS]?\d+\s*=|O\s*\d+\s+(?:SUB|ENDSUB|CALL|IF|ELSEIF|ELSE|ENDIF|WHILE|ENDWHILE|DO|REPEAT|ENDREPEAT|BREAK|CONTINUE|RETURN)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Code();

    /// <summary>A name in &lt; &gt; is no comment there: M98 &lt;NAME&gt;, #&lt;depth&gt; = 5, o&lt;name&gt; call.</summary>
    [GeneratedRegex(@"^\s*(?:/\d?\s*)*(?:N\s*\d+\s*)?(?:(?:[A-Z]\s*[-+]?[\d.]+\s*)*(?:M\s*98|G\s*6[56])\s*<|#<\w+>\s*=|O\s*<\w+>\s*[A-Z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NamedCall();

    [GeneratedRegex(Start + @"(?:(?:L|LP|C|CC|CP|CR|CT|CTP|LN|RND|CHF|FN|TOOL (?:CALL|DEF)|CYCL|CALL|LBL|APPR|DEP|FL|FC|FCT|FLT|FPOL|BLK|BEGIN PGM|END PGM|PATTERN DEF|CONTOUR DEF|SEL (?:PATTERN|CONTOUR|TABLE|PGM)|TCH PROBE|PLANE|FUNCTION|TRANS)\s|STOP\s*(?:M|$))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Klartext();
}
