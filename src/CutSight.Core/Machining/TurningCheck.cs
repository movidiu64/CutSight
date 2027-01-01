using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>What the finished run of a lathe's stock tells besides the collisions: the back edge of an insert, the spindle, tools beside the axis.</summary>
public static class TurningCheck
{
    public static IReadOnlyList<Diagnostic> Find(TurnedRun run) => [.. BackEdge(run), .. Holders(run.Toolpath), .. Spindle(run), .. Beside(run), .. CutOff(run), .. ToolChanges(run)];

    /// <summary>The path goes down steeper than the insert can: one message for each line.</summary>
    internal static IEnumerable<Diagnostic> BackEdge(TurnedRun run) =>
        run.Rubs.GroupBy(r => r.Line).Select(g => g.MaxBy(r => r.Way)).Select(r =>
        {
            var tool = run.Toolpath.ToolFor(run.Toolpath.Moves[r.MoveIndex]).Turning;
            double angle = tool?.Angle ?? 0;
            LocalText holder = tool is { Approach: null, Holder: null } ? "a common holder" : (LocalText)$"its holder ({(tool is null ? null : TurningOutline.ApproachAngle(tool)) ?? 0:0.#}°)";
            return new Diagnostic(r.Line, DiagnosticSeverity.Warning, r.Allowed <= 0
                ? $"T{r.Tool}: in {holder} the {angle:0.#}° insert cuts with its other edge when it turns along the axis: it is set for facing."
                : (LocalText)$"T{r.Tool}: the path goes down at {r.Way:0.#}°, but the back edge of the {angle:0.#}° insert leaves only {r.Allowed:0.#}° in {holder}: it cuts into the contour there.", DiagnosticKind.Check);
        });

    /// <summary>An insert that does not go into the holder that the comment of its tool names.</summary>
    internal static IEnumerable<Diagnostic> Holders(Toolpath path) =>
        path.Operations.Where(o => path.Tools.GetValueOrDefault(o.Tool)?.Turning is { HolderDoesNotFit: true }).DistinctBy(o => o.Tool).Select(o =>
        {
            var tool = path.Tools[o.Tool].Turning!;
            return new Diagnostic(path.Moves[o.FirstMove].Line, DiagnosticSeverity.Warning, $"T{o.Tool}: a {tool.Code} insert does not go into the holder {tool.Holder}.", DiagnosticKind.Check);
        });

    internal static IReadOnlyList<Diagnostic> Spindle(TurnedRun run)
    {
        var found = new List<Diagnostic>();
        CutCheck.CheckSpindle(run.Toolpath, run.Cuts, found);
        return found;
    }

    /// <summary>Nearer to the bar than this (mm) a turret should not turn: its other tools often stand out further than the one that worked.</summary>
    internal const double ChangeRoom = 10;

    /// <summary>The turret turns to the next tool right beside the bar. Not looked at once the part is in the second spindle.</summary>
    internal static IEnumerable<Diagnostic> ToolChanges(TurnedRun run)
    {
        var path = run.Toolpath;
        var bar = run.Bar;
        int before = 0;
        foreach (var operation in path.Operations.Where(o => o.FirstMove >= 0))
        {
            var move = path.Moves[operation.FirstMove];
            if (before != 0 && operation.Tool != before && move.Second is null && path.StageAt(operation.FirstMove) is not { Taken: true })
            {
                double x = move.Start.X, y = move.Start.Y, z = move.Start.Z;
                double out_ = Math.Max(0, Math.Sqrt(x * x + y * y) - bar.Diameter / 2), along = Math.Max(0, Math.Max(z - bar.Max.Z, bar.Min.Z - z));
                double room = Math.Sqrt(out_ * out_ + along * along);
                if (room < ChangeRoom - 1e-6)
                    yield return new Diagnostic(operation.StartLine, DiagnosticSeverity.Warning,
                        $"The turret turns from T{before} to T{operation.Tool} with the tip only {room:0.#} mm from the bar: its tools can hit the part or the chuck. Go away first.", DiagnosticKind.Check);
            }
            before = operation.Tool;
        }
    }

    /// <summary>A part that is cut off falls down: without a second spindle nothing holds it for the next tool.</summary>
    internal static IEnumerable<Diagnostic> CutOff(TurnedRun run) =>
        run.Simulation.Gone.OrderBy(g => g.Key).Take(1).Select(g => new Diagnostic(run.Toolpath.Moves[g.Key].Line, DiagnosticSeverity.Info,
            $"The part is cut off at Z{g.Value:0.##} before T{run.Toolpath.Moves[g.Key].Tool}: it is taken away here, for nothing holds it any more.", DiagnosticKind.Assumption));

    internal static IEnumerable<Diagnostic> Beside(TurnedRun run) =>
        run.BesideAxis.Take(1).Select(line => new Diagnostic(line, DiagnosticSeverity.Info,
            "A drill that works beside the axis needs a driven tool: what it cuts is not round, and is not shown in the stock.", DiagnosticKind.NotSimulated));
}
