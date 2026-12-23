using CutSight.Core.Geometry;

namespace CutSight.Core.Toolpaths;

/// <summary>Geometry of circular and helical moves.</summary>
public static class ArcMath
{
    /// <summary>Start and end closer than this (in the plane) make a full circle.</summary>
    public const double FullCircleTolerance = 1e-6;

    private const int MaxSegments = 20_000;

    /// <summary>A point in the coordinates of the plane the move's arc is in (see <see cref="PlaneMap"/>), also a tilted one.</summary>
    public static (double U, double V, double W) InPlane(Vec3 p, Move move) =>
        PlaneMap.ToUvw(move.Frame is { } frame ? frame.ToPlane(p) : p, move.Plane);

    /// <summary>
    /// Signed sweep angle in radians, positive counter-clockwise in the move's plane. A full
    /// circle (start = end in the plane) gives ±2π.
    /// </summary>
    public static double Sweep(Move move)
    {
        var (a0, a1, full) = Angles(move);
        bool ccw = move.Kind == MoveKind.ArcCounterClockwise;
        if (full)
            return ccw ? 2 * Math.PI : -2 * Math.PI;

        double d = a1 - a0;
        if (ccw)
        {
            while (d <= 0) d += 2 * Math.PI;
        }
        else
        {
            while (d >= 0) d -= 2 * Math.PI;
        }
        return d;
    }

    /// <summary>Radius at the start and at the end (they differ slightly when the program is inexact).</summary>
    public static (double Start, double End) Radii(Move move)
    {
        var (su, sv, _) = InPlane(move.Start, move);
        var (eu, ev, _) = InPlane(move.End, move);
        var (cu, cv, _) = InPlane(move.Center, move);
        return (Math.Sqrt((su - cu) * (su - cu) + (sv - cv) * (sv - cv)),
                Math.Sqrt((eu - cu) * (eu - cu) + (ev - cv) * (ev - cv)));
    }

    /// <summary>Point at parameter t ∈ [0, 1] along the arc (radius and helix axis interpolated linearly).</summary>
    public static Vec3 PointAt(Move move, double t)
    {
        if (t <= 0) return move.Start;
        if (t >= 1) return move.End;
        var (a0, _, _) = Angles(move);
        double sweep = Sweep(move);
        var (r0, r1) = Radii(move);
        var (_, _, sw) = InPlane(move.Start, move);
        var (_, _, ew) = InPlane(move.End, move);
        var (cu, cv, _) = InPlane(move.Center, move);
        double a = a0 + sweep * t;
        double r = r0 + (r1 - r0) * t;
        var p = PlaneMap.FromUvw(cu + r * Math.Cos(a), cv + r * Math.Sin(a), sw + (ew - sw) * t, move.Plane);
        return move.Frame is { } frame ? frame.ToPart(p) : p;
    }

    /// <summary>
    /// Polyline through the arc whose chords deviate from the true arc by at most
    /// <paramref name="chordTolerance"/> mm. The first point is exactly the start and the last exactly the end.
    /// </summary>
    public static IReadOnlyList<Vec3> Tessellate(Move move, double chordTolerance = 0.005)
    {
        if (!move.IsArc)
            return [move.Start, move.End];
        int n = SegmentCount(move, chordTolerance);
        if (n == 0)
            return [move.Start, move.End];

        var points = new Vec3[n + 1];
        points[0] = move.Start;
        for (int i = 1; i < n; i++)
            points[i] = PointAt(move, (double)i / n);
        points[n] = move.End;
        return points;
    }

    /// <summary>
    /// How many chords <see cref="Tessellate"/> uses for an arc (0 for a degenerate one, drawn as one
    /// straight piece), without making the points.
    /// </summary>
    public static int SegmentCount(Move move, double chordTolerance = 0.005)
    {
        if (!move.IsArc)
            return 1;
        var (r0, r1) = Radii(move);
        double r = Math.Max(r0, r1);
        if (r < 1e-9)
            return 0;
        double sweep = Sweep(move);
        double ratio = Math.Clamp(1 - chordTolerance / r, -1, 1);
        double step = 2 * Math.Acos(ratio);
        int n = step <= 1e-12 ? MaxSegments : (int)Math.Ceiling(Math.Abs(sweep) / step);
        return Math.Clamp(n, 1, MaxSegments);
    }

    /// <summary>Exact bounding box: end points plus every axis extreme the arc passes through.</summary>
    public static Bounds3 Bounds(Move move)
    {
        var b = Bounds3.Empty.Include(move.Start).Include(move.End);
        if (!move.IsArc)
            return b;
        if (move.Frame is not null)
            return Tessellate(move).Aggregate(b, (box, p) => box.Include(p));

        var (a0, _, _) = Angles(move);
        double sweep = Sweep(move);
        double total = Math.Abs(sweep);
        for (int k = 0; k < 4; k++)
        {
            double angle = k * Math.PI / 2;
            double delta = sweep > 0 ? Normalize(angle - a0) : Normalize(a0 - angle);
            if (delta <= total)
                b = b.Include(PointAt(move, delta / total));
        }
        return b;
    }

    public static double PathLength(Move move)
    {
        var (r0, r1) = Radii(move);
        double planar = Math.Abs(Sweep(move)) * (r0 + r1) / 2;
        var (_, _, sw) = InPlane(move.Start, move);
        var (_, _, ew) = InPlane(move.End, move);
        double axial = ew - sw;
        return Math.Sqrt(planar * planar + axial * axial);
    }

    /// <summary>Angle in [0, 2π).</summary>
    private static double Normalize(double a)
    {
        a %= 2 * Math.PI;
        return a < 0 ? a + 2 * Math.PI : a;
    }

    private static (double A0, double A1, bool Full) Angles(Move move)
    {
        var (su, sv, _) = InPlane(move.Start, move);
        var (eu, ev, _) = InPlane(move.End, move);
        var (cu, cv, _) = InPlane(move.Center, move);
        bool full = Math.Abs(su - eu) < FullCircleTolerance && Math.Abs(sv - ev) < FullCircleTolerance;
        return (Math.Atan2(sv - cv, su - cu), Math.Atan2(ev - cv, eu - cu), full);
    }
}
