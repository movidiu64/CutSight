using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Measure;

/// <summary>What is picked on the programmed path: a point (a snap), or a whole straight move or arc.</summary>
public enum PickKind
{
    Point,
    Line,
    Arc,
}

/// <summary>
/// A pick on the programmed path. <see cref="Move"/> is the programmed move it lies on;
/// <see cref="Position"/> is the snapped point, or for a line or arc the point of it that was clicked.
/// </summary>
public sealed record PathPick(PickKind Kind, Vec3 Position, Move Move, SnapKind Snap)
{
    public static PathPick Point(SnapKind snap, Vec3 at, Move move) => new(PickKind.Point, at, move, snap);

    public static PathPick Element(Move move, Vec3 at) =>
        new(move.IsArc ? PickKind.Arc : PickKind.Line, at, move, SnapKind.Nearest);
}

public enum DimensionKind
{
    /// <summary>A to B.</summary>
    Linear,

    /// <summary>From the centre A to B on the arc.</summary>
    Radius,

    /// <summary>Across a full circle, A to B through the centre.</summary>
    Diameter,

    /// <summary>At the vertex A, between the legs towards B and towards C.</summary>
    Angle,
}

/// <summary>A dimension to draw in the view, with its value (mm or degrees).</summary>
public sealed record Dimension(DimensionKind Kind, Vec3 A, Vec3 B, Vec3 C, double Value)
{
    public bool IsAngle => Kind == DimensionKind.Angle;
}

/// <summary>A value of a measurement: a length or coordinate in mm, or an angle in degrees.</summary>
public sealed record MeasureValue(LocalText Label, double Value, bool IsAngle = false);

public sealed record PathMeasureResult(LocalText Title, IReadOnlyList<MeasureValue> Values, IReadOnlyList<Dimension> Dimensions);

/// <summary>
/// Measures between picks on the programmed path, exact to the program's digits. Relations between
/// elements (distances to a line, between circles, intersections) are taken seen from above (XY);
/// arcs in G18 / G19 take part through their centre. On a lathe they are taken in its own plane (<see cref="LatheMeasure"/>).
/// </summary>
public static class PathMeasure
{
    private const double Eps = 1e-9;

    public static PathMeasureResult Of(PathPick pick)
    {
        var m = pick.Move;
        if (DrivenMeasure.Is(m))
            return DrivenMeasure.Of(pick);
        if (LatheMeasure.Is(m))
            return LatheMeasure.Of(pick);
        if (RotaryMeasure.Is(m))
            return RotaryMeasure.Of(pick);
        switch (pick.Kind)
        {
            case PickKind.Line:
            {
                double dx = m.End.X - m.Start.X, dy = m.End.Y - m.Start.Y, dz = m.End.Z - m.Start.Z;
                var values = new List<MeasureValue>
                {
                    new("Length", Vec3.Distance(m.Start, m.End)),
                    new("Length XY", Math.Sqrt(dx * dx + dy * dy)),
                    new("ΔX", dx), new("ΔY", dy), new("ΔZ", dz),
                };
                if (dx * dx + dy * dy > Eps)
                    values.Add(new("Angle to +X", Degrees(Math.Atan2(dy, dx)), true));
                values.Add(new("Start X", m.Start.X));
                values.Add(new("Start Y", m.Start.Y));
                values.Add(new("End X", m.End.X));
                values.Add(new("End Y", m.End.Y));
                return new("Line", values, [new(DimensionKind.Linear, m.Start, m.End, m.End, Vec3.Distance(m.Start, m.End))]);
            }
            case PickKind.Arc when GeometryMeasure.Arc(m) is { } arc:
            {
                var values = new List<MeasureValue>
                {
                    new("R", arc.Radius), new("Ø", arc.Diameter),
                    new("Centre X", arc.Centre.X), new("Centre Y", arc.Centre.Y), new("Centre Z", arc.Centre.Z),
                };
                if (!arc.FullCircle)
                {
                    values.Add(new("Start angle", arc.StartAngle, true));
                    values.Add(new("End angle", arc.EndAngle, true));
                    values.Add(new("Sweep", Math.Abs(arc.Sweep), true));
                }
                values.Add(new("Arc length", m.Length));
                var on = ArcMath.PointAt(m, 0.5);
                var dimension = arc.FullCircle
                    ? new Dimension(DimensionKind.Diameter, arc.Centre * 2 - on, on, arc.Centre, arc.Diameter)
                    : new Dimension(DimensionKind.Radius, arc.Centre, on, on, arc.Radius);
                return new(arc.FullCircle ? "Circle" : "Arc", values, [dimension]);
            }
            default:
            {
                var p = pick.Position;
                return new(SnapName(pick.Snap), [new("X", p.X), new("Y", p.Y), new("Z", p.Z)], []);
            }
        }
    }

    public static PathMeasureResult Between(PathPick a, PathPick b)
    {
        // Points first, then lines, then arcs: each pair is handled once.
        if (Rank(a) > Rank(b))
            (a, b) = (b, a);
        if (DrivenMeasure.Is(a.Move) || DrivenMeasure.Is(b.Move))
            return DrivenMeasure.Between(a, b);
        if (RotaryMeasure.Is(a.Move) || RotaryMeasure.Is(b.Move))
            return RotaryMeasure.Between(a, b);
        if (LatheMeasure.Is(a.Move) && LatheMeasure.Is(b.Move))
            return LatheMeasure.Between(a, b);
        return (a.Kind, b.Kind) switch
        {
            (PickKind.Point, PickKind.Point) => PointToPoint(a, b),
            (PickKind.Point, PickKind.Line) => PointToLine(a.Position, b.Move),
            (PickKind.Point, PickKind.Arc) => PointToCircle(a.Position, b.Move),
            (PickKind.Line, PickKind.Line) => LineToLine(a.Move, b.Move),
            (PickKind.Line, PickKind.Arc) => LineToCircle(a.Move, b.Move),
            _ => CircleToCircle(a.Move, b.Move),
        };
    }

    private static int Rank(PathPick p) => p.Kind switch { PickKind.Point => 0, PickKind.Line => 1, _ => 2 };

    public static LocalText SnapName(SnapKind snap) => snap switch
    {
        SnapKind.End => "Endpoint",
        SnapKind.Middle => "Midpoint",
        SnapKind.Centre => "Centre",
        SnapKind.Hole => "Hole",
        SnapKind.Intersection => "Intersection",
        SnapKind.Perpendicular => "Perpendicular",
        _ => "Point on the path",
    };

    private static PathMeasureResult PointToPoint(PathPick a, PathPick b)
    {
        var p = a.Position;
        var q = b.Position;
        var (space, plan) = GeometryMeasure.Distance(p, q);
        bool holes = a.Snap == SnapKind.Hole && b.Snap == SnapKind.Hole;
        var values = new List<MeasureValue>();
        if (holes)
            values.Add(new("Axis spacing XY", plan));
        values.Add(new("Distance", space));
        if (!holes)
            values.Add(new("Distance XY", plan));
        values.Add(new("ΔX", q.X - p.X));
        values.Add(new("ΔY", q.Y - p.Y));
        values.Add(new("ΔZ", q.Z - p.Z));
        // Hole axes are measured across, at the height of the higher one.
        var from = holes ? p with { Z = Math.Max(p.Z, q.Z) } : p;
        var to = holes ? q with { Z = Math.Max(p.Z, q.Z) } : q;
        return new(holes ? "Between hole axes" : "Between points", values,
            [new(DimensionKind.Linear, from, to, to, holes ? plan : space)]);
    }

    private static PathMeasureResult PointToLine(Vec3 p, Move line)
    {
        var foot = FootOnLine(line, p) with { Z = p.Z };
        double perpendicular = PlanDistance(p, foot);
        var nearest = ClosestOnElement(line, p);
        var values = new List<MeasureValue> { new("Perpendicular XY", perpendicular) };
        double toSegment = PlanDistance(p, nearest);
        if (Math.Abs(toSegment - perpendicular) > 1e-6)
            values.Add(new("To the end of the line XY", toSegment));
        values.Add(new("Distance in space", Vec3.Distance(p, nearest)));
        return new("Point to line", values, [new(DimensionKind.Linear, p, foot, foot, perpendicular)]);
    }

    private static PathMeasureResult PointToCircle(Vec3 p, Move arc)
    {
        var c = arc.Center;
        double r = Radius(arc);
        double d = PlanDistance(p, c);
        var on = d < Eps
            ? new Vec3(c.X + r, c.Y, p.Z)
            : new Vec3(c.X + (p.X - c.X) * r / d, c.Y + (p.Y - c.Y) * r / d, p.Z);
        var values = new List<MeasureValue>
        {
            new("To the circle XY", Math.Abs(d - r)),
            new("To the centre XY", d),
            new("R", r),
        };
        return new("Point to arc", values,
        [
            new(DimensionKind.Linear, p, on, on, Math.Abs(d - r)),
            new(DimensionKind.Linear, p, c with { Z = p.Z }, c, d),
        ]);
    }

    private static PathMeasureResult LineToLine(Move a, Move b)
    {
        var ua = Direction(a);
        var ub = Direction(b);
        if (ua is null || ub is null)
            return PointToPoint(PathPick.Point(SnapKind.Middle, Middle(a), a), PathPick.Point(SnapKind.Middle, Middle(b), b));
        double cross = ua.Value.X * ub.Value.Y - ua.Value.Y * ub.Value.X;
        double dot = ua.Value.X * ub.Value.X + ua.Value.Y * ub.Value.Y;
        if (Math.Abs(cross) < 1e-9)
        {
            var mid = Middle(a);
            var foot = FootOnLine(b, mid) with { Z = mid.Z };
            double gap = PlanDistance(mid, foot);
            return new("Parallel lines", [new("Distance XY", gap), new("Angle", dot > 0 ? 0 : 180, true), .. Lean(a, b, gap)],
                [new(DimensionKind.Linear, mid, foot, foot, gap)]);
        }

        // Where the two lines (extended) meet, and the angle between the legs that run out of it.
        var vertex = LineIntersection(a, b);
        var legA = FarEnd(a, vertex);
        var legB = FarEnd(b, vertex);
        double angle = AngleXY(legA - vertex, legB - vertex);
        return new("Angle between lines",
        [
            new("Angle", angle, true),
            new("Supplement", 180 - angle, true),
            new("Meet at X", vertex.X),
            new("Meet at Y", vertex.Y),
        ],
        [new(DimensionKind.Angle, vertex, legA, legB, angle)]);
    }

    /// <summary>
    /// Between two level elements at different heights: the height and the angle of the wall between them, from
    /// the vertical (the taper of a wire cut, from the upper to the lower profile).
    /// </summary>
    private static IEnumerable<MeasureValue> Lean(Move a, Move b, double gap)
    {
        double height = Math.Abs(b.Start.Z - a.Start.Z);
        if (height < 1e-6 || Math.Abs(a.End.Z - a.Start.Z) > 1e-6 || Math.Abs(b.End.Z - b.Start.Z) > 1e-6)
            yield break;
        yield return new("Height", height);
        yield return new("Wall from vertical", Math.Atan2(gap, height) * 180 / Math.PI, true);
    }

    private static PathMeasureResult LineToCircle(Move line, Move arc)
    {
        var c = arc.Center;
        double r = Radius(arc);
        var foot = FootOnLine(line, c) with { Z = c.Z };
        double d = PlanDistance(c, foot);
        var values = new List<MeasureValue>
        {
            new("Centre to line XY", d),
            new(d >= r ? "Line to circle XY" : "Line cuts the circle, inside by", Math.Abs(d - r)),
            new("R", r),
        };
        return new("Line and arc", values, [new(DimensionKind.Linear, c, foot, foot, d)]);
    }

    private static PathMeasureResult CircleToCircle(Move a, Move b)
    {
        var ca = a.Center;
        var cb = b.Center;
        double ra = Radius(a), rb = Radius(b);
        double d = PlanDistance(ca, cb);
        var values = new List<MeasureValue> { new("Centre to centre XY", d) };
        if (d < 1e-6)
        {
            values.Add(new("Concentric, wall ΔR", Math.Abs(ra - rb)));
            values.AddRange(Lean(a, b, Math.Abs(ra - rb)));
        }
        else
        {
            double gap = d >= ra + rb ? d - ra - rb : d <= Math.Abs(ra - rb) ? Math.Abs(ra - rb) - d : 0;
            values.Add(new(gap == 0 ? "The circles cross" : "Gap between the circles", gap));
            values.Add(new("Across, outer edges", d + ra + rb));
        }
        values.Add(new("R1", ra));
        values.Add(new("R2", rb));
        return new("Two arcs", values, [new(DimensionKind.Linear, ca, cb with { Z = ca.Z }, cb, d)]);
    }

    // ------------------------------------------------------------------ geometry seen from above

    /// <summary>The point of a move nearest to a point, seen from above (Z along the move).</summary>
    public static Vec3 ClosestOnElement(Move move, Vec3 p)
    {
        if (LatheMeasure.Is(move))
            return LatheMeasure.Back(ClosestOnElement(LatheMeasure.Flat(move), LatheMeasure.Flat(p)));
        if (DrivenMeasure.Is(move) && move.Frame is { } frame)
            return frame.ToPart(ClosestOnElement(DrivenMeasure.Flat(move, frame), frame.ToPlane(p)));
        if (RotaryMeasure.Is(move))
            return RotaryMeasure.OnPart(ClosestOnElement(RotaryMeasure.Flat(move), RotaryMeasure.Back(p, move)), move);
        if (!move.IsArc)
        {
            double dx = move.End.X - move.Start.X, dy = move.End.Y - move.Start.Y;
            double len2 = dx * dx + dy * dy;
            double t = len2 < Eps ? 0 : Math.Clamp(((p.X - move.Start.X) * dx + (p.Y - move.Start.Y) * dy) / len2, 0, 1);
            return Vec3.Lerp(move.Start, move.End, t);
        }
        if (move.IsLevel)
        {
            var c = move.Center;
            double angle = Math.Atan2(p.Y - c.Y, p.X - c.X);
            if (ArcParameter(move, angle) is double t)
                return ArcMath.PointAt(move, t);
        }
        var points = ArcMath.Tessellate(move, 0.001);
        var best = points[0];
        for (int i = 1; i < points.Count; i++)
        {
            var q = ClosestOnSegment(points[i - 1], points[i], p);
            if (PlanDistance(q, p) < PlanDistance(best, p))
                best = q;
        }
        return best;
    }

    /// <summary>Where two moves cross, seen from above (Z from the first). Arcs in G18, G19 or a tilted plane are left out.</summary>
    public static IReadOnlyList<Vec3> Intersections(Move a, Move b)
    {
        if (LatheMeasure.Is(a) && LatheMeasure.Is(b))
            return [.. Intersections(LatheMeasure.Flat(a), LatheMeasure.Flat(b)).Select(LatheMeasure.Back)];
        if (LatheMeasure.Is(a) || LatheMeasure.Is(b))
            return [];
        if (DrivenMeasure.Is(a) && DrivenMeasure.Is(b) && (a.Frame ?? b.Frame) is { } frame)
            return a.Frame == b.Frame ? [.. Intersections(DrivenMeasure.Flat(a, frame), DrivenMeasure.Flat(b, frame)).Select(frame.ToPart)] : [];
        if (RotaryMeasure.Is(a) || RotaryMeasure.Is(b))
            return RotaryMeasure.SameSide(a, b) ? [.. Intersections(RotaryMeasure.Flat(a), RotaryMeasure.Flat(b)).Select(p => RotaryMeasure.OnPart(p, a))] : [];
        var found = new List<Vec3>();
        bool arcA = a.IsArc, arcB = b.IsArc;
        if ((arcA && !a.IsLevel) || (arcB && !b.IsLevel))
            return found;
        if (!arcA && !arcB)
        {
            double rx = a.End.X - a.Start.X, ry = a.End.Y - a.Start.Y;
            double sx = b.End.X - b.Start.X, sy = b.End.Y - b.Start.Y;
            double den = rx * sy - ry * sx;
            if (Math.Abs(den) < Eps)
                return found;
            double qx = b.Start.X - a.Start.X, qy = b.Start.Y - a.Start.Y;
            double t = (qx * sy - qy * sx) / den;
            double u = (qx * ry - qy * rx) / den;
            if (t is >= -1e-9 and <= 1 + 1e-9 && u is >= -1e-9 and <= 1 + 1e-9)
                found.Add(Vec3.Lerp(a.Start, a.End, Math.Clamp(t, 0, 1)));
            return found;
        }
        if (arcA && arcB)
        {
            var c1 = a.Center;
            var c2 = b.Center;
            double r1 = Radius(a), r2 = Radius(b);
            double d = PlanDistance(c1, c2);
            if (d < Eps || d > r1 + r2 + 1e-9 || d < Math.Abs(r1 - r2) - 1e-9)
                return found;
            double along = (d * d + r1 * r1 - r2 * r2) / (2 * d);
            double h = Math.Sqrt(Math.Max(0, r1 * r1 - along * along));
            double ex = (c2.X - c1.X) / d, ey = (c2.Y - c1.Y) / d;
            double mx = c1.X + along * ex, my = c1.Y + along * ey;
            foreach (int sign in h < 1e-9 ? new[] { 1 } : new[] { 1, -1 })
            {
                double x = mx - sign * h * ey, y = my + sign * h * ex;
                if (ArcParameter(a, Math.Atan2(y - c1.Y, x - c1.X)) is double ta
                    && ArcParameter(b, Math.Atan2(y - c2.Y, x - c2.X)) is not null)
                    found.Add(new Vec3(x, y, a.Start.Z + (a.End.Z - a.Start.Z) * ta));
            }
            return found;
        }

        var line = arcA ? b : a;
        var arc = arcA ? a : b;
        var c = arc.Center;
        double r = Radius(arc);
        double dx = line.End.X - line.Start.X, dy = line.End.Y - line.Start.Y;
        double fx = line.Start.X - c.X, fy = line.Start.Y - c.Y;
        double qa = dx * dx + dy * dy, qb = 2 * (fx * dx + fy * dy), qc = fx * fx + fy * fy - r * r;
        if (qa < Eps)
            return found;
        double disc = qb * qb - 4 * qa * qc;
        if (disc < -1e-12)
            return found;
        double root = Math.Sqrt(Math.Max(0, disc));
        foreach (double t in root < 1e-12 ? new[] { -qb / (2 * qa) } : new[] { (-qb - root) / (2 * qa), (-qb + root) / (2 * qa) })
        {
            if (t is < -1e-9 or > 1 + 1e-9)
                continue;
            var p = Vec3.Lerp(line.Start, line.End, Math.Clamp(t, 0, 1));
            if (ArcParameter(arc, Math.Atan2(p.Y - c.Y, p.X - c.X)) is not double ta)
                continue;
            found.Add(arcA ? p with { Z = arc.Start.Z + (arc.End.Z - arc.Start.Z) * ta } : p);
        }
        return found;
    }

    /// <summary>The foot of the perpendicular from a point to a move's line (extended), Z along the line.</summary>
    public static Vec3 FootOnLine(Move line, Vec3 p)
    {
        double dx = line.End.X - line.Start.X, dy = line.End.Y - line.Start.Y;
        double len2 = dx * dx + dy * dy;
        if (len2 < Eps)
            return line.Start;
        double t = ((p.X - line.Start.X) * dx + (p.Y - line.Start.Y) * dy) / len2;
        return Vec3.Lerp(line.Start, line.End, t);
    }

    /// <summary>The parameter (0–1) of an XY arc at an angle, or null if the arc does not pass there.</summary>
    private static double? ArcParameter(Move arc, double angle)
    {
        double sweep = ArcMath.Sweep(arc);
        double start = Math.Atan2(arc.Start.Y - arc.Center.Y, arc.Start.X - arc.Center.X);
        double delta = sweep >= 0 ? angle - start : start - angle;
        delta %= 2 * Math.PI;
        if (delta < 0)
            delta += 2 * Math.PI;
        double span = Math.Abs(sweep);
        if (span >= 2 * Math.PI - 1e-9)
            return delta / span;
        if (delta <= span + 1e-9)
            return Math.Min(delta / span, 1);
        if (delta >= 2 * Math.PI - 1e-9)
            return 0; // just before the start, by rounding
        return null;
    }

    private static Vec3 ClosestOnSegment(Vec3 a, Vec3 b, Vec3 p)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double len2 = dx * dx + dy * dy;
        double t = len2 < Eps ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2, 0, 1);
        return Vec3.Lerp(a, b, t);
    }

    private static Vec3 LineIntersection(Move a, Move b)
    {
        double rx = a.End.X - a.Start.X, ry = a.End.Y - a.Start.Y;
        double sx = b.End.X - b.Start.X, sy = b.End.Y - b.Start.Y;
        double den = rx * sy - ry * sx;
        double qx = b.Start.X - a.Start.X, qy = b.Start.Y - a.Start.Y;
        double t = (qx * sy - qy * sx) / den;
        return Vec3.Lerp(a.Start, a.End, t);
    }

    /// <summary>The end of a line farther from a point (the leg of an angle drawn at that point).</summary>
    private static Vec3 FarEnd(Move line, Vec3 from) =>
        PlanDistance(line.Start, from) > PlanDistance(line.End, from) ? line.Start : line.End;

    private static (double X, double Y)? Direction(Move line)
    {
        double dx = line.End.X - line.Start.X, dy = line.End.Y - line.Start.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        return len < 1e-9 ? null : (dx / len, dy / len);
    }

    private static double AngleXY(Vec3 u, Vec3 v)
    {
        double lu = Math.Sqrt(u.X * u.X + u.Y * u.Y), lv = Math.Sqrt(v.X * v.X + v.Y * v.Y);
        if (lu < Eps || lv < Eps)
            return 0;
        return Math.Acos(Math.Clamp((u.X * v.X + u.Y * v.Y) / (lu * lv), -1, 1)) * 180 / Math.PI;
    }

    private static Vec3 Middle(Move m) => m.IsArc ? ArcMath.PointAt(m, 0.5) : (m.Start + m.End) * 0.5;

    private static double Radius(Move arc)
    {
        var (r0, r1) = ArcMath.Radii(arc);
        return (r0 + r1) / 2;
    }

    private static double PlanDistance(Vec3 a, Vec3 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static double Degrees(double radians)
    {
        double d = radians * 180 / Math.PI;
        return d < 0 ? d + 360 : d;
    }
}
