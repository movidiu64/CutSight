using CutSight.Core.GCode;
using CutSight.Core.Geometry;

namespace CutSight.Core.Toolpaths;

/// <summary>Nose radius compensation of a lathe: the path of the imaginary tip, which is what the programmed point stands for.</summary>
internal static class TurningPath
{
    /// <summary>
    /// The centre of the nose runs beside the programmed path like the centre of a cutter; the tip is a fixed way from it, given by its direction
    /// (Fanuc B-64604EN-1 §5.2). Without compensation the tip itself is on the programmed path.
    /// </summary>
    /// <param name="tip">The tip direction of a move, 0–9.</param>
    public static IReadOnlyList<Move> Compensate(IReadOnlyList<Move> moves, List<Diagnostic> diagnostics, bool straightCorners, Func<Move, int> tip)
    {
        if (!moves.Any(m => m.Compensation != CutterCompensation.Off && m.CompensationRadius > 0))
            return moves;
        var path = new List<Move>(CutterCompensator.Apply(moves, diagnostics, straightCorners, directionCheck: true));
        var before = Vec3.Zero;
        for (int i = 0; i < path.Count; i++)
        {
            var m = path[i];
            var after = m.Source != MoveSource.Program && m.Compensation != CutterCompensation.Off
                ? Lathe.TipVector(tip(m)) * m.CompensationRadius : Vec3.Zero;
            path[i] = m with { Start = m.Start + before, End = m.End + after, Center = m.IsArc ? m.Center + after : m.Center };
            before = after;
        }
        return path;
    }

    /// <summary>
    /// The tip direction when nobody says it, from the side of the path the part is on: outside (3) or inside (2) towards the chuck, 4 and 1 the other way.
    /// </summary>
    public static int TipOf(IEnumerable<Move> moves)
    {
        double toAxis = 0, toChuck = 0;
        foreach (var m in moves)
        {
            if (m.Compensation == CutterCompensation.Off || m.IsRapid)
                continue;
            // With G42 the part is on the left of the travel, with G41 on the right (seen with Z to the right and X up).
            double side = m.Compensation == CutterCompensation.Right ? 1 : -1;
            toAxis -= side * (m.End.Z - m.Start.Z);
            toChuck += side * (m.End.X - m.Start.X);
        }
        return (toAxis >= 0, toChuck >= 0) switch
        {
            (true, true) => 3,
            (true, false) => 4,
            (false, true) => 2,
            (false, false) => 1,
        };
    }

    /// <summary>
    /// The tools of a lathe with what the program itself tells of them: the nose radius of an offset, the direction found for G41 / G42, and for
    /// a tool without a description whether it can only be a drill (it cuts on the axis) or a threading tool.
    /// </summary>
    public static void Complete(Dictionary<int, ToolDefinition> tools, IReadOnlyList<Move> moves, IReadOnlyDictionary<int, int> tips, List<Diagnostic> diagnostics)
    {
        foreach (var run in moves.Where(m => !m.IsRapid).GroupBy(m => m.Tool))
        {
            var known = tools.GetValueOrDefault(run.Key);
            if (known is { Turning: null })
                continue; // a drill or a tap
            string name = FormattableString.Invariant($"T{run.Key:00}");
            int line = run.First().Line;
            if (known is null && run.All(m => Math.Abs(m.Start.X) < 1e-6 && Math.Abs(m.End.X) < 1e-6))
            {
                tools[run.Key] = new ToolDefinition(run.Key, ToolShape.Drill, 10, Description: "assumed");
                diagnostics.Add(new Diagnostic(line, DiagnosticSeverity.Warning, $"{name} works on the axis and nothing says what it is: a drill Ø10 is assumed. Write it in a comment, such as (CUTSIGHT T{run.Key} D8.5 DRILL).", DiagnosticKind.Assumption));
                continue;
            }
            var tool = known?.Turning ?? new TurningTool(run.Any(m => m.Turning is { IsThread: true }) ? TurningToolKind.Thread : TurningToolKind.Insert);
            double nose = run.Max(m => m.CompensationRadius);
            tool = tool with { NoseRadius = nose > 0 ? nose : tool.NoseRadius, Tip = tool.Tip ?? (tips.TryGetValue(run.Key, out int tip) ? tip : null) };
            tools[run.Key] = (known ?? new ToolDefinition(run.Key, ToolShape.Turning, 0, Description: "assumed")) with { Diameter = 2 * (tool.NoseRadius ?? 0), Turning = tool };
            if (tool.ShapeUnknown)
            {
                diagnostics.Add(new Diagnostic(line, DiagnosticSeverity.Info, tool.Kind == TurningToolKind.Groove
                    ? (LocalText)$"The width of the grooving tool {name} is not known: {TurningOutline.AssumedWidth:0.#} mm is assumed. Write it in a comment, such as (CUTSIGHT T{run.Key} GROOVE W4 R0.2)."
                    : $"The insert of {name} is not known: a slim one of {TurningOutline.AssumedAngle:0}° is assumed, and whether its back edge rubs is not checked. Write it in a comment, such as (CUTSIGHT T{run.Key} CNMG120408).", DiagnosticKind.Assumption));
            }
        }
    }
}
