using System.Globalization;

namespace CutSight.Core.GCode;

/// <summary>Where macro expressions read variables (Fanuc custom macro B).</summary>
public interface IMacroVariables
{
    /// <summary>Value of #n; null when the variable is vacant.</summary>
    double? Get(int number);
}

/// <summary>A macro expression problem found while evaluating (division by zero, bad variable…).</summary>
public sealed class MacroException(LocalText text) : Exception(text.English), IHasText
{
    public LocalText Text => text;
}

/// <summary>A line that cannot be read, with the reason.</summary>
public sealed class SyntaxException(LocalText text) : FormatException(text.English), IHasText
{
    public LocalText Text => text;
}

/// <summary>An arithmetic expression of custom macro B. Vacant (null) reads as 0 in arithmetic.</summary>
public abstract record Expr
{
    public abstract double? Eval(IMacroVariables vars);

    protected static double Or0(double? v) => v ?? 0;
}

public sealed record NumberExpr(double Value) : Expr
{
    public override double? Eval(IMacroVariables vars) => Value;
}

/// <summary>#n or #[expression].</summary>
public sealed record VariableExpr(Expr Index) : Expr
{
    public override double? Eval(IMacroVariables vars)
    {
        double index = Or0(Index.Eval(vars));
        if (index < 0 || Math.Abs(index - Math.Round(index)) > 1e-9)
            throw new MacroException($"#{index.ToString(CultureInfo.InvariantCulture)} is not a variable number.");
        return vars.Get((int)Math.Round(index));
    }

    public int? Constant => Index is NumberExpr n ? (int)Math.Round(n.Value) : null;
}

public sealed record UnaryExpr(char Op, Expr Operand) : Expr
{
    public override double? Eval(IMacroVariables vars)
    {
        double? v = Operand.Eval(vars);
        if (v is null)
            return null; // -#0 stays vacant, as on the control
        return Op == '-' ? -v : v;
    }
}

public sealed record BinaryExpr(string Op, Expr Left, Expr Right) : Expr
{
    public override double? Eval(IMacroVariables vars)
    {
        double? l = Left.Eval(vars), r = Right.Eval(vars);
        switch (Op)
        {
            case "EQ": return Bool(l is null || r is null ? l is null && r is null : Math.Abs(l.Value - r.Value) < 1e-9);
            case "NE": return Bool(l is null || r is null ? !(l is null && r is null) : Math.Abs(l.Value - r.Value) >= 1e-9);
        }
        double a = Or0(l), b = Or0(r);
        return Op switch
        {
            "+" => a + b,
            "-" => a - b,
            "*" => a * b,
            "/" => b == 0 ? throw new MacroException("Division by zero.") : a / b,
            "MOD" => b == 0 ? throw new MacroException("MOD by zero.") : a - b * Math.Truncate(a / b),
            "GT" => Bool(a > b + 1e-12),
            "GE" => Bool(a >= b - 1e-12),
            "LT" => Bool(a < b - 1e-12),
            "LE" => Bool(a <= b + 1e-12),
            "AND" => (long)Math.Round(a) & (long)Math.Round(b),
            "OR" => (long)Math.Round(a) | (long)Math.Round(b),
            "XOR" => (long)Math.Round(a) ^ (long)Math.Round(b),
            _ => throw new MacroException($"Unknown operator {Op}."),
        };
    }

    private static double Bool(bool b) => b ? 1 : 0;
}

public sealed record FunctionExpr(string Name, Expr Argument, Expr? Second = null) : Expr
{
    private const double Deg = Math.PI / 180;

    public override double? Eval(IMacroVariables vars)
    {
        double a = Or0(Argument.Eval(vars));
        double b = Second is null ? 0 : Or0(Second.Eval(vars));
        double result = Name switch
        {
            "SIN" => Math.Sin(a * Deg),
            "COS" => Math.Cos(a * Deg),
            "TAN" => Math.Tan(a * Deg),
            "ASIN" => Math.Asin(a) / Deg,
            "ACOS" => Math.Acos(a) / Deg,
            "ATAN" or "ATN" => Second is null ? Math.Atan(a) / Deg : Normalize(Math.Atan2(a, b) / Deg),
            "SQRT" or "SQR" => a < 0 ? throw new MacroException("SQRT of a negative number.") : Math.Sqrt(a),
            "ABS" => Math.Abs(a),
            "ROUND" or "RND" => Math.Round(a, MidpointRounding.AwayFromZero),
            "FIX" => Math.Truncate(a),
            "FUP" => a >= 0 ? Math.Ceiling(a) : Math.Floor(a),
            "LN" => a <= 0 ? throw new MacroException("LN of a number not above 0.") : Math.Log(a),
            "EXP" => Math.Exp(a),
            "POW" => Math.Pow(a, b),
            _ => throw new MacroException($"Unknown function {Name}."),
        };
        if (double.IsNaN(result))
            throw new MacroException($"{Name} is not defined for {a.ToString(CultureInfo.InvariantCulture)}.");
        return result;
    }

    /// <summary>Two-argument ATAN gives 0–360 on Fanuc.</summary>
    private static double Normalize(double degrees) => degrees < 0 ? degrees + 360 : degrees;
}

/// <summary>A line that is a macro statement rather than (only) address words.</summary>
public abstract record MacroStatement;

/// <summary>#target = value.</summary>
public sealed record AssignStatement(VariableExpr Target, Expr Value) : MacroStatement;

/// <summary>GOTO n.</summary>
public sealed record GotoStatement(Expr Target) : MacroStatement;

/// <summary>IF [condition] GOTO n.</summary>
public sealed record IfGotoStatement(Expr Condition, Expr Target) : MacroStatement;

/// <summary>IF [condition] THEN #a = b.</summary>
public sealed record IfThenStatement(Expr Condition, AssignStatement Then) : MacroStatement;

/// <summary>WHILE [condition] DO m; DO m alone goes round until a GOTO leaves it.</summary>
public sealed record WhileStatement(Expr? Condition, int Id) : MacroStatement;

/// <summary>END m.</summary>
public sealed record EndStatement(int Id) : MacroStatement;

/// <summary>Parses macro expressions and statements from a line of text.</summary>
public sealed class MacroParser
{
    private static readonly HashSet<string> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        "SIN", "COS", "TAN", "ASIN", "ACOS", "ATAN", "ATN", "SQRT", "SQR", "ABS", "ROUND", "RND", "FIX", "FUP", "LN", "EXP", "POW",
    };

    private readonly string _text;
    private int _i;

    public MacroParser(string text, int start)
    {
        _text = text;
        _i = start;
    }

    public int Position => _i;

    /// <summary>The value of an address: a number, #n, #[…], […], each with an optional sign.</summary>
    public Expr ParseAddressValue()
    {
        Skip();
        if (Peek() is '+' or '-')
        {
            char op = _text[_i++];
            var operand = ParseAddressValue();
            return op == '-' ? new UnaryExpr('-', operand) : operand;
        }
        return ParsePrimary();
    }

    /// <summary>A whole expression (to the end of what belongs to it).</summary>
    public Expr ParseExpression() => ParseRelation();

    /// <summary>#n or #[expr], the left side of an assignment.</summary>
    public VariableExpr ParseVariable()
    {
        Skip();
        if (Peek() != '#')
            throw Error("A variable (#) is expected.");
        return (VariableExpr)ParsePrimary();
    }

    /// <summary>[ expression ]: the condition of IF and WHILE.</summary>
    public Expr ParseBracketed()
    {
        Skip();
        if (Peek() != '[')
            throw Error("'[' is expected.");
        _i++;
        var e = ParseExpression();
        Expect(']');
        return e;
    }

    /// <summary>A keyword at the current place (letters only), or null; the position moves past it when it matches.</summary>
    public bool TryKeyword(string keyword)
    {
        Skip();
        if (_i + keyword.Length > _text.Length || string.Compare(_text, _i, keyword, 0, keyword.Length, StringComparison.OrdinalIgnoreCase) != 0)
            return false;
        int after = _i + keyword.Length;
        if (after < _text.Length && char.IsAsciiLetter(_text[after]))
            return false;
        _i = after;
        return true;
    }

    public void Expect(char c)
    {
        Skip();
        if (Peek() != c)
            throw Error($"'{c}' is expected.");
        _i++;
    }

    public void Skip()
    {
        while (_i < _text.Length && _text[_i] is ' ' or '\t')
            _i++;
    }

    public char Peek() => _i < _text.Length ? _text[_i] : '\0';

    private Expr ParseRelation()
    {
        var left = ParseSum();
        foreach (string op in new[] { "EQ", "NE", "GT", "GE", "LT", "LE" })
        {
            if (TryKeyword(op))
                return new BinaryExpr(op, left, ParseSum());
        }
        return left;
    }

    private Expr ParseSum()
    {
        var left = ParseProduct();
        while (true)
        {
            Skip();
            if (Peek() is '+' or '-')
                left = new BinaryExpr(_text[_i++].ToString(), left, ParseProduct());
            else if (TryKeyword("OR"))
                left = new BinaryExpr("OR", left, ParseProduct());
            else if (TryKeyword("XOR"))
                left = new BinaryExpr("XOR", left, ParseProduct());
            else
                return left;
        }
    }

    private Expr ParseProduct()
    {
        var left = ParseUnary();
        while (true)
        {
            Skip();
            if (Peek() is '*' or '/' && !IsAtanDivision())
                left = new BinaryExpr(_text[_i++].ToString(), left, ParseUnary());
            else if (TryKeyword("AND"))
                left = new BinaryExpr("AND", left, ParseUnary());
            else if (TryKeyword("MOD"))
                left = new BinaryExpr("MOD", left, ParseUnary());
            else
                return left;
        }
    }

    private bool IsAtanDivision() => false;

    private Expr ParseUnary()
    {
        Skip();
        if (Peek() is '+' or '-')
        {
            char op = _text[_i++];
            var operand = ParseUnary();
            return op == '-' ? new UnaryExpr('-', operand) : operand;
        }
        return ParsePrimary();
    }

    private Expr ParsePrimary()
    {
        Skip();
        char c = Peek();
        if (c == '#')
        {
            _i++;
            Skip();
            if (Peek() == '[')
            {
                _i++;
                var index = ParseExpression();
                Expect(']');
                return new VariableExpr(index);
            }
            if (!TryNumber(out double n))
                throw Error("A variable number is expected after '#'.");
            return new VariableExpr(new NumberExpr(n));
        }
        if (c == '[')
        {
            _i++;
            var e = ParseExpression();
            Expect(']');
            return e;
        }
        if (char.IsAsciiDigit(c) || c == '.')
        {
            if (!TryNumber(out double n))
                throw Error("A number is expected.");
            return new NumberExpr(n);
        }
        if (char.IsAsciiLetter(c))
        {
            int start = _i;
            while (_i < _text.Length && char.IsAsciiLetter(_text[_i]))
                _i++;
            string name = _text[start.._i].ToUpperInvariant();
            if (!Functions.Contains(name))
            {
                _i = start;
                throw Error($"Unknown function '{name}'.");
            }
            Skip();
            if (Peek() != '[')
                throw Error($"'[' is expected after {name}.");
            _i++;
            var arg = ParseExpression();
            Expr? second = null;
            Skip();
            if (Peek() == ',')
            {
                _i++;
                second = ParseExpression();
            }
            Expect(']');
            // ATAN[y]/[x]: the classic two-argument form.
            if (name is "ATAN" or "ATN" && second is null)
            {
                Skip();
                if (Peek() == '/' && Next(1) == '[')
                {
                    _i++;
                    _i++;
                    second = ParseExpression();
                    Expect(']');
                }
            }
            return new FunctionExpr(name, arg, second);
        }
        throw Error(c == '\0' ? "The expression ends too soon." : (LocalText)$"Unexpected '{c}' in an expression.");
    }

    private char Next(int offset)
    {
        int j = _i + offset;
        while (j < _text.Length && _text[j] is ' ' or '\t')
            j++;
        return j < _text.Length ? _text[j] : '\0';
    }

    private bool TryNumber(out double value)
    {
        int start = _i;
        bool digits = false, point = false;
        while (_i < _text.Length)
        {
            char c = _text[_i];
            if (char.IsAsciiDigit(c)) digits = true;
            else if (c == '.' && !point) point = true;
            else break;
            _i++;
        }
        if (!digits)
        {
            _i = start;
            value = 0;
            return false;
        }
        value = double.Parse(_text.AsSpan(start, _i - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        return true;
    }

    private SyntaxException Error(LocalText message) => new(message);
}
