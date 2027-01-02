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
        var path = new List<Move>(CutterCompensator.Apply(moves, diagnostics, straightCorners, CompensatingControl.Fanuc));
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

    /// <summary>On which side of the cuts the part is: how far towards the axis and towards the chuck, mm, and how far the tool went towards the chuck.</summary>
    internal readonly record struct PartSide(double ToAxis, double ToChuck, double Way)
    {
        public static PartSide operator +(PartSide a, PartSide b) => new(a.ToAxis + b.ToAxis, a.ToChuck + b.ToChuck, a.Way + b.Way);

        /// <summary>
        /// The tip direction when nobody says it: outside (3) or inside (2) towards the chuck, 4 and 1 the other way. A tool that goes to the chuck
        /// along a part that gets thinner there is still an ordinary one.
        /// </summary>
        public int Tip => (ToAxis >= 0, ToChuck >= 0 || (Way > 0 && -ToChuck <= Math.Abs(ToAxis))) switch
        {
            (true, true) => 3,
            (true, false) => 4,
            (false, true) => 2,
            (false, false) => 1,
        };
    }

    /// <summary>The side of the part along the moves with G41 / G42. The one that switches it on is only the way in, and tells nothing.</summary>
    /// <param name="before">The move before the first one.</param>
    internal static PartSide SideOf(IEnumerable<Move> moves, Move? before = null)
    {
        var found = default(PartSide);
        foreach (var m in moves)
        {
            bool on = before is not null && before.Compensation == m.Compensation;
            before = m;
            if (m.Compensation == CutterCompensation.Off || m.IsRapid || !on)
                continue;
            // With G42 the part is on the left of the travel, with G41 on the right (seen with Z to the right and X up).
            double side = m.Compensation == CutterCompensation.Right ? 1 : -1, z = m.End.Z - m.Start.Z;
            found += new PartSide(-side * z, side * (m.End.X - m.Start.X), -z);
        }
        return found;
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
            tool = tool with
            {
                NoseRadius = nose > 0 ? nose : tool.NoseRadius,
                Tip = tool.Tip ?? run.Select(m => m.Turning?.Tip).FirstOrDefault(t => t is not null) ?? (tips.TryGetValue(run.Key, out int tip) ? tip : null),
                ThreadLead = tool.Kind == TurningToolKind.Thread ? run.Max(m => m.Turning?.Lead ?? 0) : 0,
            };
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
