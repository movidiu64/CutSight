using System.Globalization;
using System.Text;

namespace CutSight.Core.GCode;

/// <summary>Splits one line of G-code into address words and comments.</summary>
public static class Lexer
{
    /// <summary>The letters of the words ,C (chamfer), ,R (corner round) and, on a lathe, ,A (angle of a line): not the axes C and A, nor R.</summary>
    public const char CommaC = 'c', CommaR = 'r', CommaA = 'a';

    /// <summary>With more errors than this on a line, it is text and not a block with a slip in it.</summary>
    private const int MostErrorsInABlock = 2;

    public static Block Lex(string text, int line, ICollection<Diagnostic> diagnostics)
    {
        var found = new List<Diagnostic>();
        var block = LexLine(text, line, found);
        if (found.Count(d => d.Severity == DiagnosticSeverity.Error) > MostErrorsInABlock)
        {
            // One message for the line, not one for each letter of it.
            string shown = text.Trim();
            if (shown.Length > 40)
                shown = shown[..40] + "…";
            diagnostics.Add(new Diagnostic(line, DiagnosticSeverity.Error,
                $"This line is not G-code: \"{shown}\". It is left out; text belongs in parentheses or after ';'."));
            return new Block(line) { Unsupported = true };
        }
        foreach (var d in found)
            diagnostics.Add(d);
        return block;
    }

    private static Block LexLine(string text, int line, List<Diagnostic> diagnostics)
    {
        var block = new Block(line);
        int i = 0;
        SkipSpaces(text, ref i);

        if (i < text.Length && text[i] == '%')
        {
            block.IsProgramDelimiter = true;
            return block;
        }

        while (TakeSkip(text, ref i))
            block.BlockDelete = true;

        StringBuilder? comment = null;
        while (i < text.Length)
        {
            char c = text[i];
            // Spaces, and what punched tape and old controls leave in files: Ctrl-Z at the end,
            // NUL / DC2 / DC4 leaders, a byte-order mark.
            if (char.IsWhiteSpace(c) || char.IsControl(c) || c == '\uFEFF')
            {
                i++;
                continue;
            }

            if (c == '(')
            {
                int close = text.IndexOf(')', i + 1);
                string part = close < 0 ? text[(i + 1)..] : text[(i + 1)..close];
                AppendComment(ref comment, part);
                if (close < 0)
                {
                    diagnostics.Add(new Diagnostic(line, DiagnosticSeverity.Warning, "Comment is not closed with ')'."));
                    break;
                }
                i = close + 1;
                continue;
            }

            if (c == ';')
            {
                AppendComment(ref comment, text[(i + 1)..]);
                break;
            }

            if (c == '/')
            {
                block.SkipFrom ??= block.Words.Count;
                TakeSkip(text, ref i);
                continue;
            }

            if (c == '<' && block.ProgramName is null && text.IndexOf('>', i) is int end and > 0 && IsProgramName(text.AsSpan(i + 1, end - i - 1)))
            {
                block.ProgramName = text[(i + 1)..end];
                i = end + 1;
                continue;
            }

            if (char.IsAsciiLetter(c) && OutputLength(text, i) is int output and > 0)
            {
                i += output;
                continue;
            }

            if (c == '#' || (char.IsAsciiLetter(c) && block.Statement is null && (StartsStatement(text, i) || (block.Words.All(w => w.Letter is 'N' or 'O') && StartsWith(text, i, "DO")))))
            {
                try
                {
                    var parser = new MacroParser(text, i);
                    block.Statement = ParseStatement(parser);
                    i = parser.Position;
                    SkipSpaces(text, ref i);
                    if (i < text.Length && text[i] is not ('(' or ';'))
                        throw new SyntaxException($"Unexpected '{text[i]}' after the statement.");
                }
                catch (FormatException ex)
                {
                    return Broken(block, diagnostics, ex.Reason());
                }
                continue;
            }

            if (c == ':')
            {
                // ISO ":n": the program number on Fanuc (as O), a block number on Charmilles.
                int column = i;
                i++;
                SkipSpaces(text, ref i);
                if (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] == '.'))
                {
                    if (TryReadNumber(text, ref i, out double number, out bool point) && double.IsFinite(number))
                        block.Words.Add(new Word('O', number, point, column));
                    else
                        diagnostics.Add(new Diagnostic(line, DiagnosticSeverity.Error, "':' (program or block number) has no number."));
                    continue;
                }
                // Sodick 4-axis "XY : UV": the rest of the block is for the other face of the part. The
                // interpreter says so when it has no use for it.
                var second = LexLine(new string(' ', i) + text[i..], line, []);
                if (second.Comment is { } note)
                    AppendComment(ref comment, note);
                block.Second = second;
                break;
            }

            if (char.IsAsciiLetter(c))
            {
                char letter = char.ToUpperInvariant(c);
                int column = i;
                i++;
                SkipSpaces(text, ref i);
                if (i < text.Length && (text[i] is '#' or '[' || (text[i] is '+' or '-' && i + 1 < text.Length && text[i + 1] is '#' or '[')))
                {
                    try
                    {
                        var parser = new MacroParser(text, i);
                        var expression = parser.ParseAddressValue();
                        i = parser.Position;
                        block.Words.Add(new Word(letter, 0, true, column, expression));
                    }
                    catch (FormatException ex)
                    {
                        return Broken(block, diagnostics, ex.Reason());
                    }
                    continue;
                }

                if (!TryReadNumber(text, ref i, out double value, out bool hasPoint))
                {
                    diagnostics.Add(new Diagnostic(line, DiagnosticSeverity.Error, $"Address {letter} has no value."));
                    continue;
                }

                if (!double.IsFinite(value))
                {
                    diagnostics.Add(new Diagnostic(line, DiagnosticSeverity.Error, $"Address {letter} has a value too large to use."));
                    continue;
                }
                block.Words.Add(new Word(letter, value, hasPoint, column));
                continue;
            }

            if (c == ',')
            {
                int column = i;
                int j = i + 1;
                SkipSpaces(text, ref j);
                char next = j < text.Length ? char.ToUpperInvariant(text[j]) : ' ';
                if (next is 'C' or 'R' or 'A')
                {
                    j++;
                    SkipSpaces(text, ref j);
                    if (j < text.Length && text[j] is '#' or '[')
                    {
                        try
                        {
                            var parser = new MacroParser(text, j);
                            var expression = parser.ParseAddressValue();
                            i = parser.Position;
                            block.Words.Add(new Word(char.ToLowerInvariant(next), 0, true, column, expression));
                        }
                        catch (FormatException ex)
                        {
                            return Broken(block, diagnostics, ex.Reason());
                        }
                        continue;
                    }
                    if (TryReadNumber(text, ref j, out double size, out bool point) && double.IsFinite(size))
                        block.Words.Add(new Word(char.ToLowerInvariant(next), size, point, column));
                    else
                        diagnostics.Add(new Diagnostic(line, DiagnosticSeverity.Error, $"',{next}' has no value."));
                    i = Math.Max(j, i + 1);
                    continue;
                }
                if (char.IsAsciiDigit(next) && i > 0 && char.IsAsciiDigit(text[i - 1]))
                {
                    diagnostics.Add(new Diagnostic(line, DiagnosticSeverity.Error,
                        "A decimal comma: numbers take a point (X10.5). The control stops here; what follows the comma is not read."));
                    i = j;
                    while (i < text.Length && char.IsAsciiDigit(text[i]))
                        i++;
                    continue;
                }
            }

            diagnostics.Add(new Diagnostic(line, DiagnosticSeverity.Error, $"Unexpected character '{c}'."));
            i++;
        }

        block.Comment = comment?.ToString();
        return block;
    }

    private static readonly string[] StatementKeywords = ["IF", "GOTO", "WHILE", "END"];

    /// <summary>IF, GOTO, WHILE, END at a word boundary (also "GOTO10", "END1").</summary>
    private static bool StartsStatement(string text, int i)
    {
        if (i > 0 && char.IsAsciiLetter(text[i - 1]))
            return false;
        return StatementKeywords.Any(k => StartsWith(text, i, k));
    }

    /// <summary>This word stands here, and no letter after it.</summary>
    private static bool StartsWith(string text, int i, string word) =>
        i + word.Length <= text.Length && string.Compare(text, i, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0
        && (i + word.Length == text.Length || !char.IsAsciiLetter(text[i + word.Length]));

    /// <summary>Goes past "/", or "/1" to "/9": the switch for optional blocks, or one of several (Fanuc common manual p. 221–223).</summary>
    private static bool TakeSkip(string text, ref int i)
    {
        if (i >= text.Length || text[i] != '/')
            return false;
        i++;
        SkipSpaces(text, ref i);
        if (i < text.Length && text[i] is >= '1' and <= '9' && (i + 1 == text.Length || !(char.IsAsciiDigit(text[i + 1]) || text[i + 1] == '.')))
            i++;
        SkipSpaces(text, ref i);
        return true;
    }

    /// <summary>The name of a program in &lt; &gt; (Fanuc B-64484EN/05, 12.2). Controls take - and + in it as well.</summary>
    private static bool IsProgramName(ReadOnlySpan<char> name)
    {
        if (name.Length is 0 or > 32)
            return false;
        foreach (char c in name)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('_' or '.' or '-' or '+'))
                return false;
        }
        return true;
    }

    /// <summary>
    /// The length of a command that writes to a file or a printer: POPEN, PCLOS, BPRNT[…], DPRNT[…] (Fanuc common manual 16.11); 0 when there is none.
    /// </summary>
    private static int OutputLength(string text, int i)
    {
        if (i > 0 && char.IsAsciiLetter(text[i - 1]))
            return 0;
        if (StartsWith(text, i, "POPEN") || StartsWith(text, i, "PCLOS"))
            return 5;
        if (!StartsWith(text, i, "BPRNT") && !StartsWith(text, i, "DPRNT"))
            return 0;
        int k = i + 5, depth = 0;
        SkipSpaces(text, ref k);
        for (; k < text.Length && (depth > 0 || text[k] == '['); k++)
        {
            depth += text[k] switch { '[' => 1, ']' => -1, _ => 0 };
            if (depth == 0)
                return k + 1 - i;
        }
        return 0;
    }

    /// <summary>A line without what it writes to a file or a printer: that is text, not words.</summary>
    internal static string WithoutOutput(string code)
    {
        int at = code.IndexOf("PRNT", StringComparison.OrdinalIgnoreCase) - 1;
        return at >= 0 && OutputLength(code, at) is int length and > 0 ? code.Remove(at, length) : code;
    }

    private static MacroStatement ParseStatement(MacroParser p)
    {
        if (p.Peek() == '#')
            return ParseAssignment(p);
        if (p.TryKeyword("GOTO"))
            return new GotoStatement(p.ParseAddressValue());
        if (p.TryKeyword("IF"))
        {
            var condition = p.ParseBracketed();
            if (p.TryKeyword("GOTO"))
                return new IfGotoStatement(condition, p.ParseAddressValue());
            if (p.TryKeyword("THEN"))
                return new IfThenStatement(condition, ParseAssignment(p));
            throw new SyntaxException("IF needs GOTO or THEN.");
        }
        if (p.TryKeyword("WHILE"))
        {
            var condition = p.ParseBracketed();
            if (!p.TryKeyword("DO"))
                throw new SyntaxException("WHILE needs DO.");
            return new WhileStatement(condition, LoopNumber(p));
        }
        if (p.TryKeyword("DO"))
            return new WhileStatement(null, LoopNumber(p));
        if (p.TryKeyword("END"))
            return new EndStatement(LoopNumber(p));
        throw new SyntaxException("Unknown statement.");
    }

    private static int LoopNumber(MacroParser p)
    {
        if (p.ParseAddressValue() is not NumberExpr { Value: var n } || n < 1 || n > 3 || n != Math.Floor(n))
            throw new SyntaxException("DO / END needs a loop number 1, 2 or 3.");
        return (int)n;
    }

    private static AssignStatement ParseAssignment(MacroParser p)
    {
        var target = p.ParseVariable();
        p.Expect('=');
        return new AssignStatement(target, p.ParseExpression());
    }

    private static Block Broken(Block block, ICollection<Diagnostic> diagnostics, LocalText message)
    {
        block.Words.Clear();
        block.Statement = null;
        block.Unsupported = true;
        diagnostics.Add(new Diagnostic(block.Line, DiagnosticSeverity.Error, $"Macro: {message} The line is not executed."));
        return block;
    }

    private static void SkipSpaces(string text, ref int i)
    {
        while (i < text.Length && (text[i] == ' ' || char.IsControl(text[i]) || text[i] == '\uFEFF'))
            i++;
    }

    private static void AppendComment(ref StringBuilder? comment, string part)
    {
        comment ??= new StringBuilder();
        if (comment.Length > 0) comment.Append(' ');
        comment.Append(part.Trim());
    }

    /// <summary>Reads [+|-]digits[.digits]; ".5", "5." and "-.5" are valid.</summary>
    private static bool TryReadNumber(string text, ref int i, out double value, out bool hasPoint)
    {
        int start = i;
        int j = i;
        if (j < text.Length && text[j] is '+' or '-') j++;

        bool digits = false;
        hasPoint = false;
        while (j < text.Length)
        {
            char c = text[j];
            if (char.IsAsciiDigit(c))
            {
                digits = true;
            }
            else if (c == '.' && !hasPoint)
            {
                hasPoint = true;
            }
            else
            {
                break;
            }
            j++;
        }

        if (!digits)
        {
            value = 0;
            hasPoint = false;
            return false;
        }

        value = double.Parse(text.AsSpan(start, j - start), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        i = j;
        return true;
    }
}
