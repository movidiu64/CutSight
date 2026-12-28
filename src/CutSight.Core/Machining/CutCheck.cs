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
        run.Toolpath.IsWireEdm ? [] : [.. Spindle(run), .. Lengths(run), .. Heights(run, estimatedStock), .. Under(run, estimatedStock), .. Shanks(run.Toolpath), .. Tight(run)];

    /// <summary>A shank that the holder named for its tool cannot take.</summary>
    internal static IEnumerable<Diagnostic> Shanks(Toolpath path) =>
        path.Operations.Where(o => path.Tools.GetValueOrDefault(o.Tool) is { ShankDoesNotFit: true }).DistinctBy(o => o.Tool).Select(o =>
        {
            var tool = path.Tools[o.Tool];
            return new Diagnostic(path.Moves[o.FirstMove].Line, DiagnosticSeverity.Warning,
                $"T{o.Tool}: a shank of Ø{tool.EffectiveShankDiameter:0.###} mm does not go into the holder {tool.Holder}. SH gives the shank of a tool when it is not as thick as the tool cuts.", DiagnosticKind.Check);
        });

    /// <summary>Only the shanks that go along a wall with next to no room: a warning, since nothing says how true the tool runs.</summary>
    internal static IReadOnlyList<Diagnostic> Tight(StockRun run) => [.. run.TightShanks.Select(t => new Diagnostic(t.Line, DiagnosticSeverity.Warning, t.Distance < ShankClearance.Touching
        ? (LocalText)$"T{t.Tool}: the shank, Ø{t.Diameter:0.##} mm here, touches the wall beside it: there is no room between them, so it rubs."
        : $"T{t.Tool}: the shank, Ø{t.Diameter:0.##} mm here, passes only {t.Distance:0.00} mm from the wall beside it.", DiagnosticKind.Check))];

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

    /// <summary>A tool goes through to come out clean, but no deeper under the part than this, mm: more is the table, or a depth with a figure too much.</summary>
    internal const double Through = 10;

    /// <summary>Tools that go far below the part, one message for each: what is there, a vise or the table, is not known.</summary>
    internal static IReadOnlyList<Diagnostic> Under(StockRun run, bool estimatedStock)
    {
        var toolpath = run.Toolpath;
        var found = new List<Diagnostic>();
        if (estimatedStock || toolpath.TurnedTable is not null)
            return found;
        double bottom = run.Stock.Min.Z;
        foreach (var tool in toolpath.Moves.Where(m => !m.NotCutting && m.Frame is null).GroupBy(m => m.Tool))
        {
            // The point of a drill has to come out too.
            double limit = bottom - Through - toolpath.ToolFor(tool.First()).PointLength - 1e-6;
            if (tool.FirstOrDefault(m => Lowest(m) < limit) is not { } first)
                continue;
            double most = bottom - tool.Min(Lowest);
            found.Add(new Diagnostic(first.Line, DiagnosticSeverity.Warning,
                $"T{first.Tool} goes {most:0.##} mm below the bottom of the stock: check the depth. What is under the part, a vise or the table, is not known.", DiagnosticKind.Check));
        }
        return found;

        static double Lowest(Move move) => move.IsArc ? ArcMath.Bounds(move).Min.Z : Math.Min(move.Start.Z, move.End.Z);
    }

    /// <summary>The program works with tool lengths (G43 H): one that never does leaves them to the control, or is only a part of one.</summary>
    internal static bool UsesLengths(Toolpath toolpath) => toolpath.Modes.Any(m => m.Length is not null);

    /// <summary>
    /// Only what is about the tool length: a tool that comes down to the part without G43, or with the H of another tool.
    /// Without its length the spindle nose goes where the tip should, so that the tool is as much too deep as it stands out.
    /// </summary>
    internal static IReadOnlyList<Diagnostic> Lengths(StockRun run)
    {
        var toolpath = run.Toolpath;
        var found = new List<Diagnostic>();
        if (toolpath.Modes.Count != toolpath.ProgrammedMoves.Count || !UsesLengths(toolpath))
            return found;
        var tools = toolpath.Operations.Select(o => o.Tool).ToHashSet();
        int before = 0; // the tool before this one
        foreach (var operation in toolpath.Operations)
        {
            bool without = false, other = false;
            for (int i = Math.Max(0, operation.FirstMove); i <= operation.LastMove && !(without && other); i++)
            {
                var move = toolpath.Moves[i];
                if (move.ProgramIndex >= toolpath.Modes.Count || !(run.Cuts[i] || ComesDown(move)))
                    continue;
                if (toolpath.Modes[move.ProgramIndex].Length is not { } length)
                {
                    if (!without)
                        Add(DiagnosticSeverity.Warning, $"T{move.Tool} goes down to Z{move.End.Z:0.###} mm without its length: there is no G43 with H in force here, though the program uses it elsewhere. On the machine the tool can go too deep.");
                    without = true;
                }
                else if (length != move.Tool && move.Tool != 0 && !other)
                {
                    other = true;
                    if (length == before && toolpath.Dialect.HaasRules == true)
                        Add(DiagnosticSeverity.Warning, $"T{move.Tool} works with H{length}, the length of T{length}: there is no G43 H{move.Tool} after the tool change. A Haas with NGC 100.21 or newer takes the new length by itself, an older one does not.");
                    else if (tools.Contains(length))
                        Add(DiagnosticSeverity.Warning, $"T{move.Tool} works with H{length}, the length of T{length}: there is no G43 H{move.Tool} after the tool change, or its H is wrong.");
                    else if (toolpath.Dialect.HaasRules == true)
                        Add(DiagnosticSeverity.Warning, $"T{move.Tool} works with H{length}: with Setting 15 (H and T agreement) on, a Haas stops with alarm 332.");
                    else
                        Add(DiagnosticSeverity.Info, $"T{move.Tool} works with H{length}: check that its length is in that register.");
                }

                void Add(DiagnosticSeverity severity, LocalText text) => found.Add(new Diagnostic(move.Line, severity, text, DiagnosticKind.Check));
            }
            before = operation.Tool;
        }
        return found;

        bool ComesDown(Move move) => move.Frame is null && move.End.Z < move.Start.Z - 1e-6
            && move.End.Z < run.Stock.Max.Z + toolpath.ToolFor(move).EffectiveStickOut;
    }

    internal static void CheckSpindle(Toolpath toolpath, bool[] cuts, List<Diagnostic> found)
    {
        if (toolpath.Modes.Count != toolpath.ProgrammedMoves.Count)
            return;
        // A program that never speaks of the spindle: part of another one, or it is started by hand.
        bool never = toolpath.Modes.All(m => m.Spindle == SpindleTurn.Stopped) && toolpath.ProgrammedMoves.All(m => m.SpindleSpeed <= 0);
        bool unknown = false;
        foreach (var operation in toolpath.Operations)
        {
            bool stopped = false, wrongWay = false, noSpeed = false;
            for (int i = Math.Max(0, operation.FirstMove); i <= operation.LastMove; i++)
            {
                var move = toolpath.Moves[i];
                if (!cuts[i] || move.IsRapid || move.ProgramIndex >= toolpath.Modes.Count)
                    continue;
                var mode = toolpath.Modes[move.ProgramIndex];
                if (mode.Cycle is 840 or 740 || move.Driven is not null)
                    continue; // tapping: the cycle starts and turns the spindle itself; what starts a driven tool is up to the maker of the lathe
                if (never)
                {
                    Add(DiagnosticSeverity.Info, "The program cuts without ever starting the spindle: there is no M03 / M04 and no S in it.");
                    return;
                }
                if (mode.SpindleCode is null)
                {
                    if (!unknown)
                        Add(DiagnosticSeverity.Info, "Whether the second spindle turns is not checked: the codes that start it are those of the builder of the machine, and are not known here.");
                    unknown = true;
                    continue;
                }
                if (mode.Spindle == SpindleTurn.Stopped)
                {
                    if (!stopped)
                    {
                        Add(DiagnosticSeverity.Warning, mode.SpindleCode is int first and not 3
                            ? $"T{move.Tool} cuts with the second spindle stopped: there is no M{first} / M{first + 1} before it, or M{first + 2} came after that."
                            : (LocalText)$"T{move.Tool} cuts with the spindle stopped: there is no M03 / M04 after the tool change, the start of the program or M05.");
                    }
                    stopped = true;
                    continue;
                }
                if (move.SpindleSpeed <= 0 && move.Turning is not { SurfaceSpeed: > 0 } && !noSpeed)
                {
                    Add(DiagnosticSeverity.Warning, $"T{move.Tool} cuts without a spindle speed: there is no S before it.");
                    noSpeed = true;
                }
                if (mode.Spindle == SpindleTurn.CounterClockwise && !wrongWay && !toolpath.IsTurning) // a lathe tool is mounted for either way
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
