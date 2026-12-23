using System.Globalization;
using System.Text;

namespace CutSight.Core.GCode;

/// <summary>What LinuxCNC expressions read besides the numbered parameters.</summary>
internal interface ILinuxCncParameters : IMacroVariables
{
    /// <summary>The value of #&lt;name&gt; (lower case, without blanks); throws when a local name has none.</summary>
    double GetNamed(string name);

    bool Exists(string name);
}

/// <summary>#&lt;name&gt;: a named parameter, local, or global when it starts with "_".</summary>
internal sealed record LinuxCncNamedExpr(string Name) : Expr
{
    public override double? Eval(IMacroVariables vars) => ((ILinuxCncParameters)vars).GetNamed(Name);
}

/// <summary>EXISTS of a numbered parameter: 1 for a number that a parameter can have, whether it got a value or not.</summary>
internal sealed record LinuxCncNumberExistsExpr(Expr Index) : Expr
{
    public override double? Eval(IMacroVariables vars) => Or0(Index.Eval(vars)) is >= 1 and <= 5601 ? 1 : 0;
}

/// <summary>EXISTS[#&lt;name&gt;].</summary>
internal sealed record LinuxCncExistsExpr(string Name) : Expr
{
    public override double? Eval(IMacroVariables vars) => ((ILinuxCncParameters)vars).Exists(Name) ? 1 : 0;
}

/// <summary>A LinuxCNC operator: AND, OR and XOR are logical (not bit by bit), equality has a tolerance of 0.000001.</summary>
internal sealed record LinuxCncBinaryExpr(string Op, Expr Left, Expr Right) : Expr
{
    private const double Tolerance = 1e-6;

    public override double? Eval(IMacroVariables vars)
    {
        double a = Or0(Left.Eval(vars)), b = Or0(Right.Eval(vars));
        double result = Op switch
        {
            "**" => Math.Pow(a, b),
            "*" => a * b,
            "/" => b == 0 ? throw new MacroException("Division by zero.") : a / b,
            "mod" => b == 0 ? throw new MacroException("MOD by zero.") : a - Math.Abs(b) * Math.Floor(a / Math.Abs(b)),
            "+" => a + b,
            "-" => a - b,
            "eq" => Bool(Math.Abs(a - b) < Tolerance),
            "ne" => Bool(Math.Abs(a - b) >= Tolerance),
            "gt" => Bool(a > b),
            "ge" => Bool(a >= b),
            "lt" => Bool(a < b),
            "le" => Bool(a <= b),
            "and" => Bool(a != 0 && b != 0),
            "or" => Bool(a != 0 || b != 0),
            _ => Bool((a != 0) != (b != 0)),
        };
        return double.IsFinite(result) ? result
            : throw new MacroException($"{Op} is not defined for {a.ToString(CultureInfo.InvariantCulture)} and {b.ToString(CultureInfo.InvariantCulture)}.");
    }

    private static double Bool(bool b) => b ? 1 : 0;
}

/// <summary>A LinuxCNC function: FIX rounds down and FUP up (also below zero), ATAN[y]/[x] covers four quadrants (±180°).</summary>
internal sealed record LinuxCncFunctionExpr(string Name, Expr Argument, Expr? Second = null) : Expr
{
    private const double Deg = Math.PI / 180;

    public override double? Eval(IMacroVariables vars)
    {
        double a = Or0(Argument.Eval(vars));
        double result = Name switch
        {
            "abs" => Math.Abs(a),
            "acos" => Math.Acos(a) / Deg,
            "asin" => Math.Asin(a) / Deg,
            "atan" => Math.Atan2(a, Or0(Second!.Eval(vars))) / Deg,
            "cos" => Math.Cos(a * Deg),
            "exp" => Math.Exp(a),
            "fix" => Math.Floor(a),
            "fup" => Math.Ceiling(a),
            "ln" => a <= 0 ? double.NaN : Math.Log(a),
            "round" => Math.Round(a, MidpointRounding.AwayFromZero),
            "sin" => Math.Sin(a * Deg),
            "sqrt" => Math.Sqrt(a),
            _ => Math.Tan(a * Deg),
        };
        return double.IsFinite(result) ? result
            : throw new MacroException($"{Name.ToUpperInvariant()} is not defined for {a.ToString(CultureInfo.InvariantCulture)}.");
    }
}

/// <summary>The O-word of a line: "o100 if [#1 GT 0]", "o&lt;hole&gt; call [10] [20]", or a program number alone (keyword empty).</summary>
/// <param name="Label">The number, or the name in angle brackets; null when it is worked out (o[#1 + 2] call).</param>
internal sealed record LinuxCncOWord(string? Label, Expr? LabelValue, string Keyword, IReadOnlyList<Expr> Arguments);

/// <summary>One line of a LinuxCNC program as read; values are worked out when it runs.</summary>
internal sealed class LinuxCncLine(int line)
{
    /// <summary>Zero-based line in the program shown (a file with a subroutine: the line that calls it).</summary>
    public int Line { get; } = line;

    public LinuxCncOWord? OWord { get; set; }

    public List<(char Letter, Expr Value, int Column)> Words { get; } = [];

    /// <summary>Parameters given a value on the line; they change when all values on it are read.</summary>
    public List<(Expr? Number, string? Name, Expr Value)> Settings { get; } = [];

    public string? Comment { get; set; }
    public bool BlockDelete { get; set; }

    /// <summary>A line with only "%".</summary>
    public bool Percent { get; set; }

    /// <summary>What cannot be read; the line does not run.</summary>
    public LocalText? Error { get; set; }

    /// <summary>The end of a file: comes back from a subroutine that did not end itself.</summary>
    public bool FileEnd { get; init; }
}

/// <summary>
/// Reads the lines of a LinuxCNC program (G-code overview and O-codes of the LinuxCNC documentation): letters in
/// any case, blanks anywhere, numbers, #parameters, [expressions] and functions as values.
/// </summary>
internal sealed class LinuxCncParser
{
    private const string Letters = "abcdefghijklmnpqrstuvwxyz@^$";

    private static readonly string[] Functions =
        ["abs", "acos", "asin", "atan", "cos", "exp", "fix", "fup", "ln", "round", "sin", "sqrt", "tan"];

    private static readonly string[] Keywords =
        ["endsub", "sub", "call", "return", "elseif", "else", "endif", "if", "endwhile", "while", "do", "endrepeat", "repeat", "break", "continue"];

    /// <summary>Operators by how tightly they bind, the tightest last.</summary>
    private static readonly string[][] Operators =
        [["and", "or", "xor"], ["eq", "ne", "gt", "ge", "lt", "le"], ["+", "-"], ["*", "/", "mod"], ["**"]];

    /// <summary>Brackets in brackets that are followed; a longer nest is an error, not a stack overflow.</summary>
    private const int DeepestNesting = 100;

    // The line without blanks and comments, in lower case, and the column each letter was in.
    private readonly StringBuilder _text = new();
    private readonly List<int> _columns = [];
    private int _i;
    private int _depth;

    private LinuxCncParser()
    {
    }

    public static LinuxCncLine Read(string text, int line)
    {
        var result = new LinuxCncLine(line);
        if (text.Trim() == "%")
        {
            result.Percent = true;
            return result;
        }
        var parser = new LinuxCncParser();
        try
        {
            result.Comment = parser.Strip(text);
            parser.ReadLine(result);
        }
        catch (FormatException ex)
        {
            result.Error = ex.Reason();
        }
        return result;
    }

    /// <summary>Takes out blanks and comments; the comments' text.</summary>
    private string? Strip(string text)
    {
        StringBuilder? comment = null;
        void Add(ReadOnlySpan<char> part)
        {
            comment ??= new StringBuilder();
            if (comment.Length > 0)
                comment.Append(' ');
            comment.Append(part.Trim());
        }
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == ';')
            {
                Add(text.AsSpan(i + 1));
                break;
            }
            if (c == '(')
            {
                int close = text.IndexOf(')', i);
                if (close < 0)
                    throw new SyntaxException("The comment is not closed: ')' is missing.");
                Add(text.AsSpan(i + 1, close - i - 1));
                i = close;
                continue;
            }
            if (char.IsWhiteSpace(c) || char.IsControl(c) || c == '\uFEFF')
                continue;
            _text.Append(char.ToLowerInvariant(c));
            _columns.Add(i);
        }
        return comment?.ToString();
    }

    private char Peek(int ahead = 0) => _i + ahead < _text.Length ? _text[_i + ahead] : '\0';

    private bool Take(string what)
    {
        if (_i + what.Length > _text.Length)
            return false;
        for (int k = 0; k < what.Length; k++)
        {
            if (_text[_i + k] != what[k])
                return false;
        }
        _i += what.Length;
        return true;
    }

    private FormatException Unexpected(string expected) =>
        new(_i < _text.Length ? $"Column {_columns[_i] + 1}: {expected}, not '{_text[_i]}'." : $"{expected} at the end of the line.");

    private void ReadLine(LinuxCncLine result)
    {
        if (Take("/"))
            result.BlockDelete = true;
        if (Peek() == 'n' && (char.IsAsciiDigit(Peek(1)) || Peek(1) == '.'))
        {
            int column = _columns[_i++];
            result.Words.Add(('N', Number(), column));
        }
        if (Peek() == 'o')
        {
            _i++;
            result.OWord = ReadOWord();
            if (_i < _text.Length)
                throw Unexpected("The end of the line is expected after an O-word");
            return;
        }
        while (_i < _text.Length)
        {
            char c = Peek();
            int column = _columns[_i];
            if (c == '#')
            {
                _i++;
                string? name = Peek() == '<' ? Name() : null;
                var number = name is null ? Value() : null;
                if (!Take("="))
                    throw Unexpected("'=' is expected after the parameter");
                result.Settings.Add((number, name, Value()));
                continue;
            }
            if (!Letters.Contains(c))
                throw Unexpected("A letter is expected");
            _i++;
            result.Words.Add((char.ToUpperInvariant(c), Value(), column));
        }
    }

    private LinuxCncOWord ReadOWord()
    {
        string? label = null;
        Expr? labelValue = null;
        if (Peek() == '<')
        {
            label = $"<{Name()}>";
        }
        else if (char.IsAsciiDigit(Peek()))
        {
            int start = _i;
            while (char.IsAsciiDigit(Peek()))
                _i++;
            label = _text.ToString(start, _i - start).TrimStart('0');
            if (label.Length == 0)
                label = "0";
        }
        else
        {
            labelValue = Value();
        }
        if (_i >= _text.Length)
            return new LinuxCncOWord(label, labelValue, "", []);
        string keyword = Keywords.FirstOrDefault(Take) ?? throw Unexpected("sub, call, if, while… is expected after the O-word");
        var arguments = new List<Expr>();
        while (Peek() == '[')
            arguments.Add(Value());
        int needed = keyword is "if" or "elseif" or "while" or "repeat" ? 1 : 0;
        if (arguments.Count < needed)
            throw Unexpected($"'[' is expected after {keyword}");
        return new LinuxCncOWord(label, labelValue, keyword, arguments);
    }

    /// <summary>&lt;name&gt;; "[" and "]" may be in it (#&lt;_ini[section]name&gt;).</summary>
    private string Name()
    {
        int start = ++_i;
        while (Peek() is not ('>' or '\0'))
            _i++;
        string name = _text.ToString(start, _i - start);
        if (!Take(">"))
            throw Unexpected("'>' is expected after the name");
        if (name.Length == 0)
            throw new SyntaxException("The name between '<' and '>' is empty.");
        return name;
    }

    private NumberExpr Number()
    {
        int start = _i;
        if (Peek() is '+' or '-')
            _i++;
        bool digits = false, point = false;
        while (char.IsAsciiDigit(Peek()) || (Peek() == '.' && !point))
        {
            point |= Peek() == '.';
            digits |= Peek() != '.';
            _i++;
        }
        if (!digits)
        {
            _i = start;
            throw Unexpected("A number is expected");
        }
        return new NumberExpr(double.Parse(_text.ToString(start, _i - start), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture));
    }

    /// <summary>A number, #parameter, [expression] or function, with a sign perhaps.</summary>
    private Expr Value()
    {
        if (++_depth > DeepestNesting)
            throw new SyntaxException("The expression is nested too deep.");
        var value = ReadValue();
        _depth--;
        return value;
    }

    private Expr ReadValue()
    {
        switch (Peek())
        {
            case '[':
            {
                _i++;
                var inner = Expression(0);
                if (!Take("]"))
                    throw Unexpected("']' is expected");
                return inner;
            }
            case '#':
                _i++;
                return Peek() == '<' ? new LinuxCncNamedExpr(Name()) : new VariableExpr(Value());
            case '+' or '-' when !char.IsAsciiDigit(Peek(1)) && Peek(1) != '.':
                return new UnaryExpr(_text[_i++], Value());
            case '+' or '-' or '.' or (>= '0' and <= '9'):
                return Number();
        }
        if (Take("exists"))
        {
            if (!Take("[#"))
                throw Unexpected("EXISTS[#<name>] is expected");
            Expr exists = Peek() == '<' ? new LinuxCncExistsExpr(Name()) : new LinuxCncNumberExistsExpr(Value());
            return Take("]") ? exists : throw Unexpected("']' is expected");
        }
        if (Functions.FirstOrDefault(Take) is { } function)
        {
            if (Peek() != '[')
                throw Unexpected($"'[' is expected after {function.ToUpperInvariant()}");
            var argument = Value();
            if (function != "atan")
                return new LinuxCncFunctionExpr(function, argument);
            if (!Take("/") || Peek() != '[')
                throw Unexpected("ATAN[y]/[x] is expected");
            return new LinuxCncFunctionExpr(function, argument, Value());
        }
        throw Unexpected("A value is expected");
    }

    private Expr Expression(int level)
    {
        if (level == Operators.Length)
            return Value();
        var left = Expression(level + 1);
        while (Operator(level) is { } op)
            left = new LinuxCncBinaryExpr(op, left, Expression(level + 1));
        return left;
    }

    private string? Operator(int level)
    {
        if (Peek() == '*' && Peek(1) == '*' && level != Operators.Length - 1)
            return null; // "**", not "*"
        return Operators[level].FirstOrDefault(Take);
    }
}
