namespace CutSight.Core.GCode;

/// <summary>An address letter and its number, for example X-12.5.</summary>
/// <param name="HasDecimalPoint">Whether the number was written with a point; matters for <see cref="Dialect.NumbersWithoutPointAreIncrements"/>.</param>
/// <param name="Column">Zero-based column of the letter.</param>
/// <param name="Expression">For a macro value (X#1, X[#1+2]): worked out when the block runs; Value is then 0.</param>
public readonly record struct Word(char Letter, double Value, bool HasDecimalPoint, int Column, Expr? Expression = null);

/// <summary>One source line after lexing.</summary>
public sealed class Block
{
    public Block(int line) => Line = line;

    /// <summary>Zero-based source line.</summary>
    public int Line { get; }

    public List<Word> Words { get; } = new();

    /// <summary>Comment text, without the parentheses or semicolon; null if there is none.</summary>
    public string? Comment { get; set; }

    /// <summary>The line starts with "/" or "/1" to "/9" (optional block skip).</summary>
    public bool BlockDelete { get; set; }

    /// <summary>A "/" further on: how many words stand before it. With the switch on, the control leaves out only what follows it.</summary>
    public int? SkipFrom { get; set; }

    /// <summary>The block or a part of it is left out with the block skip switch on.</summary>
    public bool HasSkip => BlockDelete || SkipFrom is not null;

    /// <summary>Fanuc: the name of a program in &lt; &gt;, of the one that begins here or of the one that is called.</summary>
    public string? ProgramName { get; set; }

    /// <summary>A "%" tape start/end line.</summary>
    public bool IsProgramDelimiter { get; set; }

    /// <summary>The line could not be read (e.g. a broken macro expression); it is not executed.</summary>
    public bool Unsupported { get; set; }

    /// <summary>A macro statement on the line (#1 = …, GOTO, IF, WHILE, END); null for plain address words.</summary>
    public MacroStatement? Statement { get; set; }

    /// <summary>Philips 432: E parameters given a value on the line, in the order written; null when there are none.</summary>
    internal List<(int Number, Expr Value)>? Parameters { get; set; }

    /// <summary>Philips 432: 'P' on a "%PM" line (part programs follow), 'M' on a "%MM" line (macros).</summary>
    internal char? ProgramMemory { get; set; }

    /// <summary>Sodick "XY : UV": the part of the block after ':', for the other face of the part; null when there is none.</summary>
    public Block? Second { get; set; }

    /// <summary>Some address takes its value from a macro expression.</summary>
    public bool HasExpressions => Words.Any(w => w.Expression is not null);

    /// <summary>What is left of it with the block skip switch on.</summary>
    internal Block WithSkip()
    {
        var left = new Block(Line) { Comment = Comment };
        left.Words.AddRange(Words.Take(BlockDelete ? 0 : SkipFrom ?? Words.Count));
        return left;
    }
}
