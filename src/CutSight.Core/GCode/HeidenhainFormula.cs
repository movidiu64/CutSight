using System.Globalization;

namespace CutSight.Core.GCode;

/// <summary>
/// The right side of a Heidenhain Q = formula, rewritten as a macro expression. A function takes what
/// follows it, with or without parentheses (SQRT Q1, SIN (Q1 + 5)); ^ comes before * / %, those before
/// + and - (TNC 640 ISO manual, "Entering formulas directly").
/// </summary>
internal sealed class HeidenhainFormula
{
    private readonly string _text;
    private int _i;

    private HeidenhainFormula(string text) => _text = text;

    /// <summary>The macro expression, or null when the text is not a formula this reader knows.</summary>
    public static string? ToMacro(string text)
    {
        var reader = new HeidenhainFormula(text);
        string? result = reader.Sum(0);
        reader.Skip();
        return result is not null && reader._i == text.Length ? result : null;
    }

    private const int MaxDepth = 60;

    private string? Sum(int depth) => Chain(depth, "+-", Product);

    private string? Product(int depth) => Chain(depth, "*/%", Signed);

    private string? Chain(int depth, string operators, Func<int, string?> next)
    {
        if (depth > MaxDepth)
            return null;
        string? left = next(depth);
        while (left is not null)
        {
            Skip();
            if (_i >= _text.Length || !operators.Contains(_text[_i]))
                return left;
            char op = _text[_i++];
            string? right = next(depth);
            left = right is null ? null : $"[{left}{(op == '%' ? " MOD " : op.ToString())}{right}]";
        }
        return null;
    }

    private string? Signed(int depth)
    {
        Skip();
        if (_i < _text.Length && _text[_i] is '+' or '-' && depth < MaxDepth)
        {
            char sign = _text[_i++];
            string? value = Signed(depth + 1);
            return value is null || sign == '+' ? value : $"[-{value}]";
        }
        string? power = Value(depth);
        Skip();
        if (power is null || _i >= _text.Length || _text[_i] != '^')
            return power;
        _i++;
        string? exponent = Signed(depth + 1);
        return exponent is null ? null : $"POW[{power},{exponent}]";
    }

    private string? Value(int depth)
    {
        Skip();
        if (_i >= _text.Length || depth > MaxDepth)
            return null;
        char c = _text[_i];
        if (c == '(')
        {
            _i++;
            string? inner = Sum(depth + 1);
            Skip();
            if (inner is null || _i >= _text.Length || _text[_i] != ')')
                return null;
            _i++;
            return $"[{inner}]";
        }
        if (char.IsAsciiDigit(c) || c == '.')
            return Number();
        int start = _i;
        while (_i < _text.Length && char.IsAsciiLetter(_text[_i]))
            _i++;
        string name = _text[start.._i].ToUpperInvariant();
        if (name == "Q")
        {
            Skip();
            return Number() is { } n && int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out int q)
                ? "#" + (HeidenhainIsoReader.QBase + q).ToString(CultureInfo.InvariantCulture) : null;
        }
        if (name == "PI")
            return "3.14159265358979";
        if (name is not ("SQ" or "SQRT" or "SIN" or "COS" or "TAN" or "ASIN" or "ACOS" or "ATAN" or "LN" or "LOG" or "EXP" or "NEG" or "INT" or "ABS" or "FRAC" or "SGN"))
            return null;
        // The argument: a value, perhaps with a sign (SIN -30).
        Skip();
        bool negative = _i < _text.Length && _text[_i] == '-';
        if (negative)
            _i++;
        if (Value(depth + 1) is not { Length: < 2000 } x)
            return null; // also a guard: FRAC and SGN write their argument twice
        if (negative)
            x = $"[-{x}]";
        return name switch
        {
            "SQ" => $"POW[{x},2]",
            "LOG" => $"[LN[{x}]/2.302585092994046]",
            "NEG" => $"[-{x}]",
            "INT" => $"FIX[{x}]",
            "FRAC" => $"[{x}-FIX[{x}]]",
            "SGN" => $"[[{x} GE 0]-[{x} LT 0]]", // 1 for 0 too
            _ => $"[{name}[{x}]]", // in brackets: ATAN[..]/[..] would be another function
        };
    }

    private string? Number()
    {
        int start = _i;
        while (_i < _text.Length && (char.IsAsciiDigit(_text[_i]) || _text[_i] == '.'))
            _i++;
        string number = _text[start.._i];
        return double.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _) ? number : null;
    }

    private void Skip()
    {
        while (_i < _text.Length && char.IsWhiteSpace(_text[_i]))
            _i++;
    }
}
