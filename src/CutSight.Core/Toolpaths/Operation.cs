namespace CutSight.Core.Toolpaths;

/// <summary>A tool change in the program: the line, the tool and the first programmed move after it.</summary>
public readonly record struct ToolChange(int Line, int Tool, int MoveIndex);

/// <summary>
/// One run of a tool, from a tool change (or the start of the program) to the next: what a CAM
/// system would call an operation. Move ranges are inclusive.
/// </summary>
/// <param name="Number">1-based, in program order.</param>
/// <param name="Tool">Tool number (0 = moves before the first tool change).</param>
/// <param name="StartLine">The tool change line, or the first move's line if there is none.</param>
/// <param name="FirstProgramMove">First move in <see cref="Toolpath.ProgrammedMoves"/>.</param>
/// <param name="LastProgramMove">Last move in <see cref="Toolpath.ProgrammedMoves"/>.</param>
/// <param name="FirstMove">First move in <see cref="Toolpath.Moves"/> (tool centre).</param>
/// <param name="LastMove">Last move in <see cref="Toolpath.Moves"/>.</param>
/// <param name="FeedLength">Length cut at feed, mm.</param>
/// <param name="RapidLength">Length moved at rapid, mm.</param>
public sealed record Operation(
    int Number,
    int Tool,
    int StartLine,
    int FirstProgramMove,
    int LastProgramMove,
    int FirstMove,
    int LastMove,
    double FeedLength,
    double RapidLength)
{
    /// <summary>
    /// The program lines of an operation, both included: from its first line to the one before the next tool
    /// change below it, or to its last move when there is none.
    /// </summary>
    public static (int First, int Last) LinesOf(IReadOnlyList<Operation> operations, int index, IReadOnlyList<Move> programmed)
    {
        var operation = operations[index];
        int next = int.MaxValue;
        foreach (var other in operations)
        {
            if (other.StartLine > operation.StartLine)
                next = Math.Min(next, other.StartLine);
        }
        int last = next < int.MaxValue ? next - 1 : programmed[operation.LastProgramMove].Line;
        return (operation.StartLine, Math.Max(operation.StartLine, last));
    }

    /// <summary>Index of the operation a program line belongs to; -1 for a line outside all of them.</summary>
    public static int AtLine(IReadOnlyList<Operation> operations, int line, IReadOnlyList<Move> programmed)
    {
        for (int i = 0; i < operations.Count; i++)
        {
            var (first, last) = LinesOf(operations, i, programmed);
            if (line >= first && line <= last)
                return i;
        }
        return -1;
    }

    /// <summary>
    /// Splits the programmed moves at every tool change (even to the same tool again) and
    /// wherever the tool number changes.
    /// </summary>
    public static IReadOnlyList<Operation> Find(IReadOnlyList<Move> programmed, IReadOnlyList<Move> centre, IReadOnlyList<ToolChange> changes)
    {
        if (programmed.Count == 0)
            return [];

        var changeAt = new Dictionary<int, ToolChange>();
        foreach (var change in changes)
            changeAt[change.MoveIndex] = change; // the last change before a move wins

        var starts = new List<int>();
        for (int i = 0; i < programmed.Count; i++)
        {
            if (i == 0 || changeAt.ContainsKey(i) || programmed[i].Tool != programmed[i - 1].Tool)
                starts.Add(i);
        }

        var opOfProgram = new int[programmed.Count];
        for (int k = 0; k < starts.Count; k++)
        {
            int end = k + 1 < starts.Count ? starts[k + 1] : programmed.Count;
            for (int i = starts[k]; i < end; i++)
                opOfProgram[i] = k;
        }

        var firstCentre = new int[starts.Count];
        var lastCentre = new int[starts.Count];
        var feed = new double[starts.Count];
        var rapid = new double[starts.Count];
        Array.Fill(firstCentre, -1);
        Array.Fill(lastCentre, -1);
        int op = 0;
        foreach (var move in centre)
        {
            if (move.ProgramIndex >= 0 && move.ProgramIndex < programmed.Count)
                op = opOfProgram[move.ProgramIndex];
            if (firstCentre[op] < 0)
                firstCentre[op] = move.Index;
            lastCentre[op] = move.Index;
            if (move.IsRapid)
                rapid[op] += move.Length;
            else
                feed[op] += move.Length;
        }

        var operations = new List<Operation>(starts.Count);
        for (int k = 0; k < starts.Count; k++)
        {
            int first = starts[k];
            int last = (k + 1 < starts.Count ? starts[k + 1] : programmed.Count) - 1;
            int line = changeAt.TryGetValue(first, out var change) ? change.Line : programmed[first].Line;
            operations.Add(new Operation(k + 1, programmed[first].Tool, line, first, last,
                firstCentre[k], lastCentre[k], feed[k], rapid[k]));
        }
        return operations;
    }
}
