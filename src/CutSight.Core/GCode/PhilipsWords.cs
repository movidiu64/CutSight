using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CutSight.Core.GCode;

/// <summary>
/// The words of MAHO / Philips 432 with "=": E parameters (E1=E2+5, X=E12, X=-E1), words with a number of
/// their own (B1=, L1=, X1=, N1=…) and N= of the jumps and calls. They are read here; the rest of the line
/// goes to the <see cref="Lexer"/> as it is. Written after the Philips Programming Manual CNC 3460/700,
/// chapters 9.3 and 12.
/// </summary>
internal static class PhilipsWords
{
    /// <summary>E n is read as the variable EBase + n.</summary>
    public const int EBase = 200000;

    public const int LargestE = 9999;

    /// <summary>Words such as B1= get letters of their own, outside the ones a program can write.</summary>
    private const char FirstIndexed = '\uE000';

    private static readonly Regex WordWithEquals = new(@"\G([A-Z])\s*(\d*)\s*([+-]?)\s*=\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ProgramMemory = new(@"^\s*%\s*([PM])M(?![A-Z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The letter that stands for a word with its own number: B1= is Indexed('B', 1); N= is Indexed('N', 0).</summary>
    public static char Indexed(char letter, int index) => (char)(FirstIndexed + (letter - 'A') * 10 + index);

    /// <summary>A word's address as it is written.</summary>
    public static string Name(char letter)
    {
        int n = letter - FirstIndexed;
        if (n is < 0 or >= 260)
            return letter.ToString();
        return $"{(char)('A' + n / 10)}{(n % 10 == 0 ? "" : (n % 10).ToString(CultureInfo.InvariantCulture))}=";
    }

    /// <summary>One line of a Philips program. With <paramref name="verticalHead"/> its words are turned as in <see cref="PhilipsVerticalHead"/>.</summary>
    public static Block Lex(string text, int line, ICollection<Diagnostic> diagnostics, bool verticalHead = false)
    {
        if (ProgramMemory.Match(text) is { Success: true } memory)
        {
            var delimiter = Lexer.Lex(text, line, diagnostics);
            delimiter.ProgramMemory = char.ToUpperInvariant(memory.Groups[1].Value[0]);
            return delimiter;
        }
        if (!text.Contains('='))
            return Lexer.Lex(text, line, diagnostics);

        var rest = new StringBuilder(text);
        var words = new List<Word>();
        var parameters = new List<(int Number, Expr Value)>();
        var turn = verticalHead ? PhilipsVerticalHead.TurnOf(text) : PhilipsVerticalHead.Turning.None;
        LocalText? problem = null;
        int i = 0;
        while (i < text.Length && problem is null)
        {
            char c = text[i];
            if (c == ';')
                break;
            if (c == '(')
            {
                int close = text.IndexOf(')', i);
                if (close < 0)
                    break;
                i = close + 1;
                continue;
            }
            if (!char.IsAsciiLetter(c) || WordWithEquals.Match(text, i) is not { Success: true } word)
            {
                i++;
                continue;
            }
            char letter = char.ToUpperInvariant(c);
            string digits = word.Groups[2].Value;
            int end = i + word.Length;
            try
            {
                int index = digits.Length == 0 ? -1 : digits.Length > 4 ? int.MaxValue : int.Parse(digits, CultureInfo.InvariantCulture);
                var parser = new Parser(text, end);
                if (!parser.StartsValue())
                {
                    if (letter != 'P' || index < 0)
                        throw new SyntaxException($"{letter}{digits}= has no value.");
                    words.Add(new Word('P', index, true, i)); // G78 P1= X… Y…: the point's name
                }
                else
                {
                    var value = parser.ParseExpression();
                    end = parser.Position;
                    if (word.Groups[3].Value == "-")
                        value = new UnaryExpr('-', value); // the older X-=E1
                    if (letter == 'E')
                    {
                        if (index is < 0 or > LargestE)
                            throw new SyntaxException($"E{digits}= is not a parameter.");
                        parameters.Add((index, value));
                    }
                    else if (letter == 'P' && index >= 0)
                    {
                        words.Add(new Word('P', 0, true, i, value)); // P1=5: the first of several points
                    }
                    else if (index > 9)
                    {
                        throw new SyntaxException($"{letter}{digits}= is not a word of this control.");
                    }
                    else
                    {
                        PhilipsVerticalHead.Turn(turn, ref letter, index, ref value);
                        char address = index > 0 || (index == 0 && letter != 'N') ? Indexed(letter, index)
                            : letter == 'N' ? Indexed('N', 0) : letter;
                        words.Add(new Word(address, 0, true, i, value));
                    }
                }
            }
            catch (FormatException ex)
            {
                problem = ex.Reason();
            }
            for (int k = i; k < end; k++)
                rest[k] = ' ';
            i = end;
        }

        if (problem is not null)
        {
            diagnostics.Add(new Diagnostic(line, DiagnosticSeverity.Error, $"{problem} The block is left out."));
            return new Block(line) { Unsupported = true };
        }
        var block = Lexer.Lex(rest.ToString(), line, diagnostics);
        if (block.Unsupported)
            return block;
        block.Words.AddRange(words);
        if (parameters.Count > 0)
            block.Parameters = parameters;
        return block;
    }

    /// <summary>
    /// An expression of the control: + − * : and ^, relations (1 or 0), sin cos tan asin acos atan sqrt abs int,
    /// pi and parentheses. A space ends it, except inside parentheses.
    /// </summary>
    private sealed class Parser(string text, int start)
    {
        private const int DeepestNesting = 40;

        private int _i = start;
        private int _depth;
        private int _parentheses;

        public int Position => _i;

        private char Peek(int ahead = 0) => _i + ahead < text.Length ? text[_i + ahead] : '\0';

        /// <summary>Whether a value begins here (and not the next word).</summary>
        public bool StartsValue()
        {
            char c = Peek();
            return char.IsAsciiDigit(c) || c is '.' or '+' or '-' or '('
                || (c is 'E' or 'e' && char.IsAsciiDigit(Peek(1))) || FunctionName() is not null;
        }

        public Expr ParseExpression()
        {
            if (++_depth > DeepestNesting)
                throw new SyntaxException("The expression is nested too deep.");
            var left = ParseSum();
            Skip();
            string? op = (Peek(), Peek(1)) switch
            {
                ('<', '>') => "NE",
                ('>', '=') => "GE",
                ('<', '=') => "LE",
                ('>', _) => "GT",
                ('<', _) => "LT",
                ('=', _) => "EQ",
                _ => null,
            };
            if (op is not null)
            {
                _i += op is "NE" or "GE" or "LE" ? 2 : 1;
                left = new BinaryExpr(op, left, ParseSum());
            }
            _depth--;
            return left;
        }

        private Expr ParseSum()
        {
            var left = ParseProduct();
            while (true)
            {
                Skip();
                if (Peek() is not ('+' or '-'))
                    return left;
                left = new BinaryExpr(text[_i++].ToString(), left, ParseProduct());
            }
        }

        private Expr ParseProduct()
        {
            var left = ParseSigned();
            while (true)
            {
                Skip();
                if (Peek() is not ('*' or ':' or '/'))
                    return left;
                string op = text[_i++] == '*' ? "*" : "/";
                left = new BinaryExpr(op, left, ParseSigned());
            }
        }

        /// <summary>The sign comes after the power: −3^2 is −9.</summary>
        private Expr ParseSigned()
        {
            Skip();
            if (Peek() is not ('+' or '-'))
                return ParsePower();
            if (++_depth > DeepestNesting)
                throw new SyntaxException("The expression is nested too deep.");
            char op = text[_i++];
            var value = ParseSigned();
            _depth--;
            return op == '-' ? new UnaryExpr('-', value) : value;
        }

        private Expr ParsePower()
        {
            var left = ParsePrimary();
            while (true)
            {
                Skip();
                if (Peek() != '^')
                    return left;
                _i++;
                Skip();
                bool negative = Peek() == '-';
                if (Peek() is '+' or '-')
                    _i++;
                var exponent = ParsePrimary();
                left = new FunctionExpr("POW", left, negative ? new UnaryExpr('-', exponent) : exponent);
            }
        }

        private Expr ParsePrimary()
        {
            Skip();
            char c = Peek();
            if (c == '(')
            {
                Open();
                var inner = ParseExpression();
                Close();
                return inner;
            }
            if (c is 'E' or 'e' && char.IsAsciiDigit(Peek(1)))
            {
                int from = ++_i;
                while (char.IsAsciiDigit(Peek()))
                    _i++;
                if (_i - from > 4)
                    throw new SyntaxException($"E{text[from.._i]} is not a parameter.");
                return new VariableExpr(new NumberExpr(EBase + int.Parse(text.AsSpan(from, _i - from), CultureInfo.InvariantCulture)));
            }
            if (FunctionName() is { } name)
            {
                _i += name.Length;
                if (name == "pi")
                    return new NumberExpr(Math.PI);
                Skip();
                if (Peek() != '(')
                    throw new SyntaxException($"{name} needs its value in parentheses.");
                Open();
                var argument = ParseExpression();
                if (name is "sin" or "cos" or "tan")
                {
                    Skip();
                    if (string.Compare(text, _i, "rad", 0, 3, StringComparison.OrdinalIgnoreCase) == 0)
                    {
                        _i += 3;
                        argument = new BinaryExpr("*", argument, new NumberExpr(180 / Math.PI));
                    }
                }
                Close();
                return new FunctionExpr(name == "int" ? "FIX" : name.ToUpperInvariant(), argument);
            }
            if (char.IsAsciiDigit(c) || c == '.')
                return new NumberExpr(Number());
            throw new SyntaxException(c == '\0' ? "An expression is not complete." : (LocalText)$"'{c}' does not belong in an expression.");
        }

        /// <summary>A number, also 1.5e-3, or an angle in degrees, minutes and seconds: 44'12'33.5.</summary>
        private double Number()
        {
            double value = Plain();
            if (Peek() is 'e' or 'E')
            {
                int at = _i + 1;
                if (at < text.Length && text[at] is '+' or '-')
                    at++;
                int digits = at;
                while (at < text.Length && char.IsAsciiDigit(text[at]))
                    at++;
                // E13=… written right after a number is the next word.
                if (at > digits && at - digits <= 2 && !(at < text.Length && text[at] == '='))
                {
                    value *= Math.Pow(10, int.Parse(text.AsSpan(_i + 1, at - _i - 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
                    _i = at;
                }
            }
            if (Peek() == '\'' && char.IsAsciiDigit(Peek(1)))
            {
                _i++;
                value += Plain() / 60;
                if (Peek() is '\'' or '"' && char.IsAsciiDigit(Peek(1)))
                {
                    _i++;
                    value += Plain() / 3600;
                }
            }
            return value;
        }

        private double Plain()
        {
            int from = _i;
            bool point = false;
            while (char.IsAsciiDigit(Peek()) || (Peek() == '.' && !point))
                point |= text[_i++] == '.';
            if (!double.TryParse(text.AsSpan(from, _i - from), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
                throw new SyntaxException("A number in an expression cannot be read.");
            return value;
        }

        private static readonly string[] Names = ["asin", "acos", "atan", "sin", "cos", "tan", "sqrt", "abs", "int", "pi"];

        private string? FunctionName()
        {
            foreach (string name in Names)
            {
                if (string.Compare(text, _i, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0)
                    return name;
            }
            return null;
        }

        private void Open()
        {
            _i++;
            _parentheses++;
        }

        private void Close()
        {
            Skip();
            if (Peek() != ')')
                throw new SyntaxException("A ')' is missing in an expression.");
            _i++;
            _parentheses--;
        }

        /// <summary>Spaces count only inside parentheses; outside them they end the expression.</summary>
        private void Skip()
        {
            while (_parentheses > 0 && Peek() is (' ' or '\t'))
                _i++;
        }
    }
}
