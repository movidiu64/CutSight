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
}
