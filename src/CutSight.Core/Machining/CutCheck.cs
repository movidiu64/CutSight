using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>
/// What only shows once the stock is cut (milling): a tool in the material with the spindle stopped, turning the wrong way or
/// without a speed, and an operation that stays above the material. One message for each operation, at the first such move.
/// </summary>
public static class CutCheck
{
    /// <param name="run">The finished run of the stock.</param>
    /// <param name="estimatedStock">The stock is a guess: a first operation above it may well be facing.</param>
    public static IReadOnlyList<Diagnostic> Find(StockRun run, bool estimatedStock) =>
        run.Toolpath.IsWireEdm ? [] : [.. Spindle(run), .. Heights(run, estimatedStock)];

    /// <summary>Only what is about the spindle.</summary>
    internal static IReadOnlyList<Diagnostic> Spindle(StockRun run)
    {
        var found = new List<Diagnostic>();
        CheckSpindle(run.Toolpath, run.Cuts, found);
        return found;
    }

    /// <summary>Only the operations that stay above the material.</summary>
    internal static IReadOnlyList<Diagnostic> Heights(StockRun run, bool estimatedStock)
    {
        var found = new List<Diagnostic>();
        CheckHeights(run, estimatedStock, found);
        return found;
    }

    private static void CheckSpindle(Toolpath toolpath, bool[] cuts, List<Diagnostic> found)
    {
        if (toolpath.Modes.Count != toolpath.ProgrammedMoves.Count)
            return;
        // A program that never speaks of the spindle: part of another one, or it is started by hand.
        bool never = toolpath.Modes.All(m => m.Spindle == SpindleTurn.Stopped) && toolpath.ProgrammedMoves.All(m => m.SpindleSpeed <= 0);
        foreach (var operation in toolpath.Operations)
        {
            bool stopped = false, wrongWay = false, noSpeed = false;
            for (int i = Math.Max(0, operation.FirstMove); i <= operation.LastMove; i++)
            {
                var move = toolpath.Moves[i];
                if (!cuts[i] || move.IsRapid || move.ProgramIndex >= toolpath.Modes.Count)
                    continue;
                var mode = toolpath.Modes[move.ProgramIndex];
                if (mode.Cycle is 840 or 740)
                    continue; // tapping: the cycle starts and turns the spindle itself
                if (never)
                {
                    Add(DiagnosticSeverity.Info, "The program cuts without ever starting the spindle: there is no M03 / M04 and no S in it.");
                    return;
                }
                if (mode.Spindle == SpindleTurn.Stopped)
                {
                    if (!stopped)
                        Add(DiagnosticSeverity.Warning, $"T{move.Tool} cuts with the spindle stopped: there is no M03 / M04 after the tool change, the start of the program or M05.");
                    stopped = true;
                    continue;
                }
                if (move.SpindleSpeed <= 0 && !noSpeed)
                {
                    Add(DiagnosticSeverity.Warning, $"T{move.Tool} cuts without a spindle speed: there is no S before it.");
                    noSpeed = true;
                }
                if (mode.Spindle == SpindleTurn.CounterClockwise && !wrongWay)
                {
                    Add(DiagnosticSeverity.Warning, $"T{move.Tool} cuts with the spindle turning counter-clockwise (M04): only a left-hand tool cuts that way.");
                    wrongWay = true;
                }

                void Add(DiagnosticSeverity severity, LocalText text) => found.Add(new Diagnostic(move.Line, severity, text, DiagnosticKind.Check));
            }
        }
    }

    /// <summary>Not "nothing was cut": a finishing pass can take less than a cell of the grid. Only what is surely above the material.</summary>
    private static void CheckHeights(StockRun run, bool estimatedStock, List<Diagnostic> found)
    {
        var toolpath = run.Toolpath;
        double top = run.Stock.Max.Z - 1e-6;
        bool cutBefore = false;
        foreach (var operation in toolpath.Operations)
        {
            if (operation.FirstMove < 0)
                continue;
            Move? first = null;
            bool above = true, cut = false;
            for (int i = operation.FirstMove; i <= operation.LastMove; i++)
            {
                var move = toolpath.Moves[i];
                cut |= run.Cuts[i];
                if (move.IsRapid || move.NotCutting)
                    continue;
                above &= move.Frame is null && move.IsLevel && move.Start.Z >= top && move.End.Z >= top;
                if (first is null && (move.IsArc || move.Start.X != move.End.X || move.Start.Y != move.End.Y))
                    first = move;
            }
            if (first is not null && above && !cut && (cutBefore || !estimatedStock))
            {
                found.Add(new Diagnostic(first.Line, DiagnosticSeverity.Warning,
                    estimatedStock ? (LocalText)$"T{first.Tool} cuts nothing: all of this operation is at the top of the stock or above it. Check its depth (the stock is estimated)."
                        : $"T{first.Tool} cuts nothing: all of this operation is at the top of the stock or above it. Check its depth.", DiagnosticKind.Check));
            }
            cutBefore |= cut;
        }
    }
}
