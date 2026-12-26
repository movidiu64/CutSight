namespace CutSight.Core.Editing;

/// <summary>What a character of a program belongs to. The numbers are those of the plugin of Notepad++ (GCodeStyler.h).</summary>
public enum CodeStyle : byte
{
    Default,

    /// <summary>( … ) and ; …</summary>
    Comment,

    /// <summary>G0</summary>
    Rapid,

    /// <summary>G1</summary>
    Linear,

    /// <summary>G2, G3</summary>
    Arc,

    /// <summary>G40–G44, G49</summary>
    Compensation,

    /// <summary>Every other G code</summary>
    Other,

    /// <summary>M codes</summary>
    Auxiliary,

    /// <summary>X Y Z A B C U V W</summary>
    Axis,

    /// <summary>I J K R</summary>
    ArcCentre,

    /// <summary>F S</summary>
    FeedSpeed,

    /// <summary>T D H</summary>
    Tool,

    /// <summary>N…, and / of a line that can be skipped</summary>
    LineNumber,

    /// <summary>O…, %</summary>
    Program,

    /// <summary>P Q L E and the other letters</summary>
    Parameter,

    /// <summary>#100, [ ], =, IF, GOTO, WHILE …</summary>
    Macro,

    /// <summary>G28 G30 G53 G91: worth a second look</summary>
    Machine,

    /// <summary>M0 M1 M2 M30 M99</summary>
    Stop,
}

/// <summary>
/// The colours of a program, character by character, and where its blocks fold. The same rules as in the plugin of Notepad++
/// (GCodeStyler.cpp), so a program looks alike in both.
/// </summary>
public static class CodeStyler
{
    /// <summary>One style for each character of a line without its line end.</summary>
    public static CodeStyle[] Style(string line)
    {
        var styles = new CodeStyle[line.Length];
        int n = line.Length, i = 0;
        while (i < n && IsBlank(line[i])) i++;
        if (i < n && line[i] == '%')
        {
            Array.Fill(styles, CodeStyle.Program, i, n - i);
            return styles;
        }
        if (i < n && line[i] == '#')
        {
            // A variable is set (#100 = #1 * 2): the whole statement, up to a comment.
            int end = line.IndexOfAny(['(', ';'], i);
            if (end < 0) end = n;
            int last = end;
            while (last > i && IsBlank(line[last - 1])) last--;
            Array.Fill(styles, CodeStyle.Macro, i, last - i);
            i = end;
        }
        if (i < n && line[i] == '/')
        {
            styles[i++] = CodeStyle.LineNumber;
            while (i < n && char.IsAsciiDigit(line[i])) styles[i++] = CodeStyle.LineNumber; // /1 … /9
        }

        bool formula = IsFormula(line);
        while (i < n)
        {
            char c = line[i];
            if (formula && (c is '(' or ')'))
            {
                styles[i++] = CodeStyle.Macro;
            }
            else if (c == '(')
            {
                int end = line.IndexOf(')', i + 1);
                end = end < 0 ? n : end + 1;
                Array.Fill(styles, CodeStyle.Comment, i, end - i);
                i = end;
            }
            else if (c == ';')
            {
                Array.Fill(styles, CodeStyle.Comment, i, n - i);
                return styles;
            }
            else if (c == '#')
            {
                styles[i++] = CodeStyle.Macro;
                while (i < n && char.IsAsciiDigit(line[i])) styles[i++] = CodeStyle.Macro;
            }
            else if (c == '[')
            {
                int depth = 0;
                while (i < n)
                {
                    depth += line[i] switch { '[' => 1, ']' => -1, _ => 0 };
                    styles[i++] = CodeStyle.Macro;
                    if (depth == 0) break;
                }
            }
            else if (c == '=')
            {
                styles[i++] = CodeStyle.Macro;
            }
            else if (char.IsAsciiLetter(c) && i + 1 < n && char.IsAsciiLetter(line[i + 1]))
            {
                // Two letters or more together are a word: IF, GOTO, WHILE, EQ, SIN …
                while (i < n && char.IsAsciiLetter(line[i])) styles[i++] = CodeStyle.Macro;
            }
            else if (char.IsAsciiLetter(c))
            {
                char letter = char.ToUpperInvariant(c);
                int j = i + 1;
                while (j < n && IsBlank(line[j])) j++;
                int from = j, whole = 0;
                bool digits = false, point = false;
                if (j < n && (line[j] is '+' or '-')) j++;
                for (; j < n && char.IsAsciiDigit(line[j]); j++)
                {
                    digits = true;
                    if (whole < 100000) whole = whole * 10 + (line[j] - '0');
                }
                if (j < n && line[j] == '.')
                {
                    point = true;
                    for (j++; j < n && char.IsAsciiDigit(line[j]); j++) digits = true;
                }
                var style = letter == 'G' ? (digits ? OfG(whole) : CodeStyle.Other)
                    : letter == 'M' && digits && !point && (whole is <= 2 or 30 or 99) ? CodeStyle.Stop
                    : OfLetter(letter);
                if (!digits) j = from > i + 1 ? i + 1 : from; // the letter alone: X#1, X[…]
                Array.Fill(styles, style, i, j - i);
                i = j;
            }
            else
            {
                i++;
            }
        }
        return styles;
    }

    /// <summary>A tool change: M6, or the tool call T… G17 of Heidenhain. There the text folds, one block for each tool.</summary>
    public static bool IsToolChange(string line)
    {
        bool change = false, tool = false, plane = false;
        foreach (var (letter, value) in Words(line))
        {
            change |= letter == 'M' && value == 6;
            tool |= letter == 'T';
            plane |= letter == 'G' && value is >= 17 and <= 19;
        }
        return change || (tool && plane) || line.AsSpan().TrimStart(" \t0123456789").StartsWith("TOOL CALL", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The end of the program (M2, M30): the block of the last tool ends there.</summary>
    public static bool IsProgramEnd(string line) => Words(line).Any(w => w.Letter == 'M' && (w.Value is 2 or 30));

    /// <summary>
    /// The G or M code at a place in a line, as "G98", "M6" or "G54.1" (without zeros in front), and where it stands; null for
    /// none, and in comments.
    /// </summary>
    public static (string Code, int Start, int Length)? CodeAt(string line, int position)
    {
        bool comment = false;
        for (int i = 0; i < line.Length && i <= position; i++)
        {
            char c = char.ToUpperInvariant(line[i]);
            if (c == '(') comment = true;
            if (c == ')')
            {
                comment = false;
                continue;
            }
            if (comment) continue;
            if (c == ';') break;
            if (c is not ('G' or 'M') || (i > 0 && char.IsAsciiLetter(line[i - 1]))) continue;
            int end = i + 1;
            while (end < line.Length && IsBlank(line[end])) end++;
            int digits = end, value = 0;
            for (; end < line.Length && char.IsAsciiDigit(line[end]); end++)
            {
                if (value < 100000) value = value * 10 + line[end] - '0';
            }
            if (end == digits) continue;
            string code = FormattableString.Invariant($"{c}{value}");
            if (end + 1 < line.Length && line[end] == '.' && char.IsAsciiDigit(line[end + 1]))
            {
                int point = end++;
                while (end < line.Length && char.IsAsciiDigit(line[end])) end++;
                code += line[point..end];
            }
            if (position < end) return (code, i, end - i);
        }
        return null;
    }

    private static bool IsBlank(char c) => c is ' ' or '\t';

    private static CodeStyle OfG(int number) => number switch
    {
        0 => CodeStyle.Rapid,
        1 => CodeStyle.Linear,
        2 or 3 => CodeStyle.Arc,
        >= 40 and <= 44 or 49 => CodeStyle.Compensation,
        28 or 30 or 53 or 91 => CodeStyle.Machine,
        _ => CodeStyle.Other,
    };

    private static CodeStyle OfLetter(char letter) => letter switch
    {
        'M' => CodeStyle.Auxiliary,
        'X' or 'Y' or 'Z' or 'A' or 'B' or 'C' or 'U' or 'V' or 'W' => CodeStyle.Axis,
        'I' or 'J' or 'K' or 'R' => CodeStyle.ArcCentre,
        'F' or 'S' => CodeStyle.FeedSpeed,
        'T' or 'D' or 'H' => CodeStyle.Tool,
        'N' => CodeStyle.LineNumber,
        'O' => CodeStyle.Program,
        _ => CodeStyle.Parameter,
    };

    /// <summary>Q1 = (Q2 + 3) * 2, QC10 = (QC1 | QC2): a formula of Heidenhain, where parentheses are not a comment.</summary>
    private static bool IsFormula(string line)
    {
        int i = 0, n = line.Length;
        Blanks();
        if (i < n && (line[i] is 'N' or 'n')) i++;
        Digits();
        Blanks();
        if (i >= n || line[i] is not ('Q' or 'q')) return false;
        i++;
        if (i < n && (line[i] is 'C' or 'c')) i++;
        Blanks();
        if (!Digits()) return false;
        Blanks();
        return i < n && line[i] == '=';

        void Blanks()
        {
            while (i < n && IsBlank(line[i])) i++;
        }

        bool Digits()
        {
            int from = i;
            while (i < n && char.IsAsciiDigit(line[i])) i++;
            return i > from;
        }
    }

    /// <summary>The words of a line outside comments: a letter and a whole number (M06 → 'M', 6).</summary>
    internal static IEnumerable<(char Letter, int Value)> Words(string line)
    {
        int i = 0, n = line.Length;
        while (i < n)
        {
            char c = line[i];
            if (c == ';') yield break;
            if (c == '(')
            {
                int end = line.IndexOf(')', i + 1);
                if (end < 0) yield break;
                i = end + 1;
                continue;
            }
            if (!char.IsAsciiLetter(c) || (i + 1 < n && char.IsAsciiLetter(line[i + 1])) || (i > 0 && char.IsAsciiLetter(line[i - 1])))
            {
                i++;
                continue;
            }
            int j = i + 1, value = 0;
            while (j < n && IsBlank(line[j])) j++;
            bool digits = false;
            for (; j < n && char.IsAsciiDigit(line[j]); j++)
            {
                digits = true;
                if (value < 100000) value = value * 10 + (line[j] - '0');
            }
            bool fraction = j + 1 < n && line[j] == '.' && char.IsAsciiDigit(line[j + 1]);
            if (digits && !fraction) yield return (char.ToUpperInvariant(c), value);
            i = j;
        }
    }
}
