using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>What the finished run of a lathe's stock tells besides the collisions: the back edge of an insert, the spindle, tools beside the axis.</summary>
public static class TurningCheck
{
    public static IReadOnlyList<Diagnostic> Find(TurnedRun run) => [.. BackEdge(run), .. Spindle(run), .. Beside(run)];

    /// <summary>The path goes down steeper than the insert can: one message for each line.</summary>
    internal static IEnumerable<Diagnostic> BackEdge(TurnedRun run) =>
        run.Rubs.GroupBy(r => r.Line).Select(g => g.MaxBy(r => r.Way)).Select(r =>
        {
            double angle = run.Toolpath.ToolFor(run.Toolpath.Moves[r.MoveIndex]).Turning?.Angle ?? 0;
            return new Diagnostic(r.Line, DiagnosticSeverity.Warning,
                $"T{r.Tool}: the path goes down at {r.Way:0.#}°, but the back edge of the {angle:0.#}° insert leaves only {r.Allowed:0.#}° in a common holder: it cuts into the contour there.", DiagnosticKind.Check);
        });

    internal static IReadOnlyList<Diagnostic> Spindle(TurnedRun run)
    {
        var found = new List<Diagnostic>();
        CutCheck.CheckSpindle(run.Toolpath, run.Cuts, found);
        return found;
    }

    internal static IEnumerable<Diagnostic> Beside(TurnedRun run) =>
        run.BesideAxis.Take(1).Select(line => new Diagnostic(line, DiagnosticSeverity.Info,
            "A drill that works beside the axis needs a driven tool: what it cuts is not round, and is not shown in the stock.", DiagnosticKind.NotSimulated));
}
