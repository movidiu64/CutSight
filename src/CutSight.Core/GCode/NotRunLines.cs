using System.Text.RegularExpressions;

namespace CutSight.Core.GCode;

/// <summary>
/// Some things are read from the whole file before the program runs: its units, and on a wire machine the heights, the offsets and
/// whether it threads the wire. A file can have more in it than the program: another one after M02, or a subprogram that nothing
/// calls. Which lines those are is known when the program has run, so then it is read once more without them.
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>The lines with code that the program never comes to; null in the first run.</summary>
    private HashSet<int>? _notRun;

    private static readonly Regex SetsForAll = new(@"^\s*H\s*\d+\s*=|(?<![A-Z])T[PN]\s*[-+.\d]|FLAG\s*\d|(?<![A-Z])G\s*0*(?:92|2[01]|7[01])(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The lines, empty where the program never comes.</summary>
    private string[] OnlyRun(string[] lines) => _notRun is { } not ? [.. lines.Select((text, i) => not.Contains(i) ? "" : text)] : lines;

    /// <summary>
    /// The lines with code that did not run and do not belong to the program: those after its end, and those of the programs before it.
    /// A line that an IF passed over is its own all the same.
    /// </summary>
    private static HashSet<int> LinesOfOthers(string[] lines, List<Block> blocks, bool[] ran, int start)
    {
        static bool Ends(Block block) => !block.Unsupported && !block.HasSkip
            && (block.Words.Exists(w => w.Letter == 'M' && Math.Round(w.Value) is 2 or 30)
                || (block.Words.Exists(w => w.Letter == 'M' && Math.Round(w.Value) == 99) && !block.Words.Exists(w => w.Letter == 'P')));
        int end = start;
        while (end < ran.Length && !Ends(blocks[end]))
            end++;
        return [.. Enumerable.Range(0, ran.Length).Where(i => (i < start || i > end) && !ran[i] && !string.IsNullOrWhiteSpace(CodeOf(lines[i])))];
    }

    private void SayNotRun(string[] lines, State s)
    {
        if (_dialect.LinuxCnc)
        {
            if (_notRun?.Where(i => i < lines.Length && UnitsCode.IsMatch(CodeOf(lines[i]))).DefaultIfEmpty(-1).Min() is int units and >= 0)
                s.InfoOnce("not-run", units, "The program does not come to this line: the units set here do not count.");
            return;
        }
        if (_notRun is { Count: > 0 } not && not.Where(i => i < lines.Length && SetsForAll.IsMatch(CodeOf(lines[i]))).DefaultIfEmpty(-1).Min() is var first and >= 0)
            s.InfoOnce("not-run", first, "The program does not come to this line (it stands after its end or in another program, and nothing calls it): what is set here for the whole program, such as units, heights and offsets, does not count.");
    }

    /// <summary>The unit of each line in millimetres: that of the last G20 / G21 (G70 / G71) before it or in it, and of the first one at the start.</summary>
    private double[] UnitByLine(string[] lines, bool inch)
    {
        var code = _dialect.UnitsG70G71 ? UnitsCodeG7 : UnitsCode;
        var units = new double[lines.Length];
        for (int i = 0; i < lines.Length; i++)
        {
            if (code.Matches(CodeOf(lines[i])).LastOrDefault() is { } m)
                inch = m.Groups[1].Value == "0";
            units[i] = inch ? 25.4 : 1;
        }
        return units;
    }
}
