namespace CutSight.Core.Toolpaths;

/// <summary>What M03, M04, M05 and a tool change leave the spindle doing.</summary>
public enum SpindleTurn
{
    Stopped,
    Clockwise,
    CounterClockwise,
}

/// <summary>
/// The zero-based line that set each state in force: the last one that names its code, or where it changed without one
/// (a tool change stops the spindle). -1 where no line did, so it is what the control starts with.
/// </summary>
/// <param name="Motion">G00–G03, and the canned cycles.</param>
/// <param name="Offset">D (milling) or H (wire).</param>
/// <param name="Length">Milling: G43 / G44 with H.</param>
/// <param name="Distance">G90 / G91.</param>
/// <param name="Condition">Wire: the cutting condition.</param>
public sealed record StateLines(int Motion, int Feed, int Speed, int Spindle, int Tool, int Offset, int Length,
    int Compensation, int Plane, int Distance, int Work, int Condition)
{
    public static StateLines None { get; } = new(-1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1);
}

/// <summary>
/// The modal state a programmed move runs in, besides what the move itself carries (plane, feed,
/// spindle, tool, compensation): G90 / G91, the work offset, the canned cycle and the D / H register.
/// </summary>
/// <param name="WorkCode">54–59, 1000 + n for G54.1 Pn, 591–593 for LinuxCNC's G59.1–G59.3.</param>
/// <param name="Cycle">The canned cycle in force, in tenths as the interpreter keeps G-codes (810 = G81), 0 for none.</param>
/// <param name="Offset">The D (milling) or H (wire) register in force, if any.</param>
/// <param name="Condition">Wire: the cutting condition in force (C002, S2), if the program names one.</param>
/// <param name="Spindle">Milling: stopped until M03 / M04, and again after M05 or the change to another tool.</param>
/// <param name="Length">Milling: the H register of the tool length in force (G43 / G44), null without one (G49, H0).</param>
public sealed record ModalState(bool Incremental, int WorkCode, int Cycle, int? Offset, string? Condition = null,
    SpindleTurn Spindle = SpindleTurn.Stopped, int? Length = null)
{
    /// <summary>Turning: the program has sent the tailstock back (M22 on a Haas).</summary>
    public bool TailstockBack { get; init; }

    /// <summary>
    /// The first of the three M codes that turn the spindle that holds the part: forward, backward and stop. On a lathe the second spindle can have its
    /// own; null when they are not known, and with them whether it turns.
    /// </summary>
    public int? SpindleCode { get; init; } = 3;

    /// <summary>M03, M04 or M05; empty when it is not known.</summary>
    public string SpindleName => SpindleCode is int first ? $"M{first + (Spindle == SpindleTurn.Stopped ? 2 : (int)Spindle - 1):00}" : "";

    /// <summary>The lines that set this state.</summary>
    public StateLines SetAt { get; init; } = StateLines.None;

    public string WorkName => WorkCode >= 1000 ? $"G54.1 P{WorkCode - 1000}" : WorkCode > 99 ? $"G{WorkCode / 10}.{WorkCode % 10}" : $"G{WorkCode}";

    /// <summary>G81, G73.1…; empty without a cycle.</summary>
    public string CycleName => Cycle <= 0 ? "" : Cycle % 10 == 0 ? $"G{Cycle / 10}" : $"G{Cycle / 10}.{Cycle % 10}";
}
