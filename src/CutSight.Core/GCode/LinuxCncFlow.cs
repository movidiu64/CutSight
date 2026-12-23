namespace CutSight.Core.GCode;

/// <summary>
/// The blocks a LinuxCNC program is made of (O-codes of the LinuxCNC documentation): which lines belong together
/// in if … endif, while … endwhile, do … while, repeat … endrepeat and sub … endsub, and where subroutines start.
/// </summary>
internal sealed class LinuxCncBlocks
{
    private readonly record struct Open(string Keyword, int At, List<int>? Branches);

    private readonly Dictionary<int, int> _ends = [], _starts = [];
    private readonly Dictionary<int, List<int>> _branches = [];

    /// <summary>For the first line of a loop, "sub", "break" or "continue": the last line of it; for if, elseif and else: the endif.</summary>
    public int? End(int at) => _ends.TryGetValue(at, out int end) ? end : null;

    /// <summary>For the last line of a loop, "break" or "continue": the first line of it.</summary>
    public int? Start(int at) => _starts.TryGetValue(at, out int start) ? start : null;

    /// <summary>The elseif, else and endif lines of an "if", in order.</summary>
    public IReadOnlyList<int> Branches(int at) => _branches[at];

    /// <summary>Finds the blocks among lines <paramref name="from"/> to <paramref name="to"/>, one file; its subroutines and their "sub" lines.</summary>
    public Dictionary<string, int> Add(IReadOnlyList<LinuxCncLine> lines, int from, int to, Action<int, LocalText> error)
    {
        var subs = new Dictionary<string, int>();
        var open = new Dictionary<string, Open>();
        var leaving = new List<(int At, int Start)>(); // break and continue, until the end of their loop is known
        for (int k = from; k < to; k++)
        {
            if (lines[k].OWord is not { Label: string label } o)
                continue;
            open.TryGetValue(label, out var block);
            switch (o.Keyword)
            {
                case "sub" or "if" or "while" or "do" or "repeat":
                    if (o.Keyword == "while" && block.Keyword == "do")
                    {
                        Close(label, block.At, k);
                        break;
                    }
                    if (block.Keyword is not null)
                        error(k, $"{Name(label, o.Keyword)}: this number belongs to the {block.Keyword} block that is still open.");
                    if (o.Keyword == "sub" && !subs.TryAdd(label, k))
                        error(k, $"{Name(label, "sub")}: there is another subroutine with this name; the first one is used.");
                    var branches = o.Keyword == "if" ? _branches[k] = [] : null;
                    open[label] = new Open(o.Keyword, k, branches);
                    break;
                case "elseif" or "else":
                    if (block.Branches is null)
                        error(k, $"{Name(label, o.Keyword)} without its {Name(label, "if")}.");
                    else
                        block.Branches.Add(k);
                    break;
                case "endif" when block.Branches is { } chain:
                    foreach (int branch in chain)
                        _ends[branch] = k;
                    chain.Add(k);
                    Close(label, block.At, k);
                    break;
                case "endsub" when block.Keyword == "sub":
                case "endwhile" when block.Keyword == "while":
                case "endrepeat" when block.Keyword == "repeat":
                    Close(label, block.At, k);
                    break;
                case "endif" or "endsub" or "endwhile" or "endrepeat":
                    error(k, $"{Name(label, o.Keyword)} without its {Name(label, o.Keyword[3..])}.");
                    break;
                case "break" or "continue":
                    if (block.Keyword is "while" or "do" or "repeat")
                        leaving.Add((k, block.At));
                    else
                        error(k, $"{Name(label, o.Keyword)} is not in a loop {ShownLabel(label)}.");
                    break;
            }
        }
        foreach (var (label, block) in open)
        {
            string end = block.Keyword == "do" ? "while" : "end" + block.Keyword;
            error(block.At, $"{Name(label, block.Keyword)} is not closed ({end} is missing).");
        }
        foreach (var (at, start) in leaving)
        {
            if (_ends.TryGetValue(start, out int end))
                (_starts[at], _ends[at]) = (start, end);
        }
        return subs;

        void Close(string label, int start, int end)
        {
            _ends[start] = end;
            _starts[end] = start;
            open.Remove(label);
        }
    }

    public static string ShownLabel(string label) => "o" + label;

    public static string Name(string label, string keyword) => $"{ShownLabel(label)} {keyword}";
}
