using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Measure;

/// <summary>
/// An arc as programmed: centre, radius and the angles it runs between, in degrees in the arc's plane
/// (G17: 0 along +X; G18: 0 along +Z; G19: 0 along +Y), counter-clockwise seen from the plane's third axis.
/// </summary>
public sealed record ArcMeasure(Vec3 Centre, double Radius, double StartAngle, double EndAngle, double Sweep, bool FullCircle)
{
    public double Diameter => 2 * Radius;
}

/// <summary>What a snap point is on the programmed path.</summary>
public enum SnapKind
{
    End,
    Middle,
    Centre,
    Hole,

    /// <summary>Where two moves cross (seen from above).</summary>
    Intersection,

    /// <summary>The foot of the perpendicular from the first point to a move.</summary>
    Perpendicular,

    /// <summary>A point on a move, not a special one (a line or arc picked as a whole).</summary>
    Nearest,
}

/// <summary>A point to measure from, on the programmed path; MoveIndex is in Toolpath.ProgrammedMoves.</summary>
public sealed record SnapPoint(SnapKind Kind, Vec3 Position, int MoveIndex, int Line);

/// <summary>
/// Measures taken from the program's geometry, exact to its digits (not from the stock grid):
/// arcs (centre, radius, angles), holes (where the tool plunges straight down), distances, the angle
/// between two straight moves, and snap points (ends, middles, centres, holes) near a point.
/// </summary>
public static class GeometryMeasure
{
    public static ArcMeasure? Arc(Move move)
    {
        if (!move.IsArc)
            return null;
        var (su, sv, _) = ArcMath.InPlane(move.Start, move);
        var (cu, cv, _) = ArcMath.InPlane(move.Center, move);
        var (eu, ev, _) = ArcMath.InPlane(move.End, move);
        double radius = Math.Sqrt((su - cu) * (su - cu) + (sv - cv) * (sv - cv));
        double sweep = ArcMath.Sweep(move) * 180 / Math.PI;
        return new ArcMeasure(move.Center, radius, Angle(su - cu, sv - cv), Angle(eu - cu, ev - cv), sweep, Math.Abs(sweep) >= 360 - 1e-6);
    }

    /// <summary>
    /// The holes of a program: points where the tool feeds straight down (drilling cycles, plunges) or
    /// straight up after a rapid (back boring), once each, at the deepest point.
    /// </summary>
    public static IReadOnlyList<SnapPoint> Holes(Toolpath toolpath)
    {
        var holes = new List<SnapPoint>();
        Move? previous = null;
        foreach (var m in toolpath.ProgrammedMoves)
        {
            var before = previous;
            previous = m;
            if (m.IsRapid || m.IsArc || Math.Abs(m.End.Z - m.Start.Z) < 1e-9 || m.Driven is { Radial: true })
                continue;
            // Up at feed only straight after a rapid down to it (back boring), not a feed retract after a cut.
            bool turned = m.Second is not null; // at the second spindle of a lathe the tool goes in from the other end, towards Z+
            if (m.End.Z > m.Start.Z != turned && before is not { IsRapid: true })
                continue;
            if (Math.Abs(m.End.X - m.Start.X) > 1e-9 || Math.Abs(m.End.Y - m.Start.Y) > 1e-9)
                continue;
            var at = m.End.Z < m.Start.Z != turned ? m.End : m.Start;
            int same = holes.FindIndex(h => toolpath.ProgrammedMoves[h.MoveIndex].Second is not null == turned && Math.Abs(h.Position.X - at.X) < 1e-6 && Math.Abs(h.Position.Y - at.Y) < 1e-6);
            if (m.Turning is not null && m.Driven is null && Math.Abs(at.X) > 1e-6)
                continue; // without a driven tool a lathe drills on the axis only; beside it, it turns
            if (same < 0)
                holes.Add(new SnapPoint(SnapKind.Hole, at, m.Index, m.Line));
            else if (at.Z < holes[same].Position.Z != turned && at.Z != holes[same].Position.Z)
                holes[same] = holes[same] with { Position = at }; // the deepest point (pecks)
        }
        return holes;
    }

    /// <summary>Distance between two points: in space, and seen from above (between hole axes).</summary>
    public static (double Space, double Plan) Distance(Vec3 a, Vec3 b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, dz = b.Z - a.Z;
        return (Math.Sqrt(dx * dx + dy * dy + dz * dz), Math.Sqrt(dx * dx + dy * dy));
    }

    /// <summary>The angle between two straight moves seen from above, 0–180°; null if either has no XY direction.</summary>
    public static double? AngleBetween(Move a, Move b)
    {
        if (a.IsArc || b.IsArc)
            return null;
        double ax = a.End.X - a.Start.X, ay = a.End.Y - a.Start.Y, bx = b.End.X - b.Start.X, by = b.End.Y - b.Start.Y;
        double la = Math.Sqrt(ax * ax + ay * ay), lb = Math.Sqrt(bx * bx + by * by);
        if (la < 1e-9 || lb < 1e-9)
            return null;
        double cos = Math.Clamp((ax * bx + ay * by) / (la * lb), -1, 1);
        return Math.Acos(cos) * 180 / Math.PI;
    }

    /// <summary>
    /// Snap points of the programmed path within <paramref name="radius"/> of a point seen from above,
    /// nearest first; holes and centres come before ends and middles at the same distance.
    /// </summary>
    public static IReadOnlyList<SnapPoint> SnapNear(Toolpath toolpath, Vec3 point, double radius)
    {
        var found = new List<(SnapPoint Snap, double Distance)>();
        void Consider(SnapKind kind, Vec3 p, Move m)
        {
            double d = Distance(point, p).Plan;
            if (d <= radius)
                found.Add((new SnapPoint(kind, p, m.Index, m.Line), d));
        }
        Move? previous = null;
        foreach (var m in toolpath.ProgrammedMoves)
        {
            bool startsHere = previous is null || previous.IsRapid; // a cut that starts after a rapid (a start hole…)
            previous = m;
            if (m.IsRapid)
                continue;
            if (startsHere)
                Consider(SnapKind.End, m.Start, m);
            Consider(SnapKind.End, m.End, m);
            if (m.IsArc)
                Consider(SnapKind.Centre, m.Center, m);
            else
                Consider(SnapKind.Middle, (m.Start + m.End) * 0.5, m);
        }
        foreach (var hole in Holes(toolpath))
        {
            double d = Distance(point, hole.Position).Plan;
            if (d <= radius)
                found.Add((hole, d));
        }
        return found
            .OrderBy(f => Math.Round(f.Distance, 9))
            .ThenBy(f => f.Snap.Kind switch { SnapKind.Hole => 0, SnapKind.Centre => 1, SnapKind.End => 2, _ => 3 })
            .Select(f => f.Snap)
            .DistinctBy(s => (Math.Round(s.Position.X, 6), Math.Round(s.Position.Y, 6), Math.Round(s.Position.Z, 6))) // one per point, the first kind wins
            .ToList();
    }

    private static double Angle(double u, double v)
    {
        double a = Math.Atan2(v, u) * 180 / Math.PI;
        return a < 0 ? a + 360 : a;
    }
}
