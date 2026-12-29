using CutSight.Core.Geometry;

namespace CutSight.Core.Machining;

/// <summary>An edge of a face, or a corner between two of them.</summary>
/// <param name="A">Where it starts; a corner is only this.</param>
/// <param name="B">Where it ends; for a whole circle the same as <paramref name="A"/>.</param>
/// <param name="Points">The points it was found from, to draw it.</param>
public sealed record StockEdge(Vec3 A, Vec3 B, IReadOnlyList<Vec3> Points)
{
    public bool IsCorner => Points.Count == 0;

    /// <summary>Of a corner: the two edges go over smoothly into each other there, as a side into a round.</summary>
    public bool IsSmooth { get; init; }

    /// <summary>Of an arc or a circle; 0 for a straight edge.</summary>
    public double Radius { get; init; }

    public Vec3 Centre { get; init; }

    /// <summary>The direction it runs round, or runs along when it is straight.</summary>
    public Vec3 Axis { get; init; }

    /// <summary>How much of the way round, degrees.</summary>
    public double Turn { get; init; }

    public bool IsRound => Radius > 0;

    /// <summary>How far the points are from it at most, mm.</summary>
    public double Deviation => IsCorner ? 0 : Points.Max(p => Vec3.Distance(p, Nearest(p)));

    public bool IsCircle => Turn >= 360;

    public double Length => IsRound ? Radius * Turn * Math.PI / 180 : Vec3.Distance(A, B);

    /// <summary>The nearest point of it.</summary>
    public Vec3 Nearest(Vec3 p)
    {
        if (IsCorner)
            return A;
        if (IsRound)
        {
            var d = p - Centre;
            d -= Axis * Vec3.Dot(d, Axis);
            return d.Length < 1e-9 ? A : Centre + d.Unit() * Radius;
        }
        double t = Vec3.Dot(p - A, Axis);
        return A + Axis * Math.Clamp(t, 0, Length);
    }
}

/// <summary>Reads the lines round a face as straight edges, arcs and corners.</summary>
public static class StockEdges
{
    /// <summary>How far a point may be from its edge, mm: as cut, or as much as the short lines of a CAM leave.</summary>
    private const double Exact = 0.0005, Off = 0.006;

    /// <summary>The edges and corners round a face, where it really ends; not where it goes over smoothly into the next.</summary>
    /// <param name="cell">The width of a column of the stock.</param>
    public static IReadOnlyList<StockEdge> Of(StockFace face, double cell)
    {
        var edges = new List<StockEdge>();
        foreach (var loop in face.Loops)
            Read(loop, cell, edges);
        return edges;
    }

    private static void Read(FaceLoop loop, double cell, List<StockEdge> all)
    {
        int n = loop.Points.Count;
        if (n < 8)
            return;
        // Begun where the edge is interrupted or turns, so that no edge is cut in two there.
        int first = Enumerable.Range(0, n).FirstOrDefault(k => !loop.Sharp[k], -1);
        if (first < 0 && Circle([.. loop.Points]) is { } whole && loop.Points.All(p => Distance(whole, p) <= Off))
        {
            all.Add(whole with { A = loop.Points[0], B = loop.Points[0], Points = [.. loop.Points, loop.Points[0]], Turn = 360 });
            return;
        }
        if (first < 0)
        {
            var (from, longest) = (0, 0);
            for (int k = 0; k < n; k += Math.Max(n / 24, 1))
            {
                if (Run(loop, k, n) is { } run && run.Count > longest)
                    (from, longest) = ((k + run.Count) % n, run.Count);
            }
            first = from;
        }

        var runs = new List<(StockEdge Edge, int From, int Count, bool Exact)>();
        for (int k = 0; k < n;)
        {
            int at = (first + k) % n;
            if (loop.Sharp[at] && Run(loop, at, n - k) is { } run)
            {
                runs.Add((run.Edge, k, run.Count, run.Exact));
                k += run.Count;
            }
            else
            {
                k++;
            }
        }

        // A point that is off in the middle has cut one in two.
        for (int k = runs.Count - 1; k >= 0 && runs.Count > 1; k--)
        {
            int next = (k + 1) % runs.Count;
            var (one, other) = (runs[k], runs[next]);
            if (((other.From - one.From - one.Count) % n + n) % n > 8 || one.Edge.IsRound != other.Edge.IsRound || Vec3.Distance(one.Edge.B, other.Edge.A) > 8 * cell)
                continue;
            Vec3[] points = [.. one.Edge.Points, .. other.Edge.Points];
            if ((one.Edge.IsRound ? Circle(points) : Line(points)) is not { } both || !points.All(p => Distance(both, p) <= (one.Exact && other.Exact ? 2 * Exact : Off)))
                continue;
            if (next == 0 && runs.Count == 2 && one.Edge.IsRound && Vec3.Distance(one.Edge.A, other.Edge.B) < 8 * cell)
            {
                all.Add(both with { B = both.A, Points = [.. points, points[0]], Turn = 360 });
                return;
            }
            runs[k] = (both with { A = Foot(both, points[0]), B = Foot(both, points[^1]) }, one.From, ((other.From + other.Count - one.From) % n + n) % n, one.Exact && other.Exact);
            runs.RemoveAt(next);
        }

        // Where the face goes over into the next one the edge does too: as far as that.
        for (int k = 0; k < runs.Count; k++)
        {
            var (edge, from, count, _) = runs[k];
            double far = 8 * cell + 2 * Math.Sqrt(2 * edge.Radius * cell); // where it stands upright one column is a long way
            Vec3 before = loop.Points[(first + from + n - 1) % n], after = loop.Points[(first + from + count) % n];
            if (!loop.Sharp[(first + from + n - 1) % n] && Distance(edge, before) < Off && Vec3.Distance(before, edge.A) < far)
                edge = edge with { A = Foot(edge, before) };
            if (!loop.Sharp[(first + from + count) % n] && Distance(edge, after) < Off && Vec3.Distance(after, edge.B) < far)
                edge = edge with { B = Foot(edge, after) };
            runs[k] = runs[k] with { Edge = edge };
        }

        // The corner columns are drawn roughly: a corner is where its two edges meet.
        for (int k = 0; k < runs.Count; k++)
        {
            int next = (k + 1) % runs.Count;
            var (one, other) = (runs[k], runs[next]);
            int between = ((other.From - one.From - one.Count) % n + n) % n;
            if (runs.Count < 2 || between > 8 || Vec3.Distance(one.Edge.B, other.Edge.A) > 6 * cell || Meet(one.Edge, other.Edge, cell) is not { } corner)
                continue;
            runs[k] = one with { Edge = one.Edge with { B = corner } };
            runs[next] = other with { Edge = other.Edge with { A = corner } };
            all.Add(new(corner, corner, []) { IsSmooth = AreInLine(one.Edge, other.Edge, corner) });
        }
        foreach (var (edge, _, _, _) in runs)
        {
            var axis = edge.IsRound ? edge.Axis : (edge.B - edge.A).Unit();
            all.Add(edge with { Axis = axis, Points = [edge.A, .. edge.Points.Skip(1).SkipLast(1), edge.B], Turn = edge.IsRound ? Sweep(edge) : 0 });
        }
    }

    /// <summary>The longest straight edge or arc that starts at a point.</summary>
    private static (StockEdge Edge, int Count, bool Exact)? Run(FaceLoop loop, int from, int most)
    {
        const int least = 5;
        int n = loop.Points.Count, sharp = 0;
        while (sharp < most && loop.Sharp[(from + sharp) % n])
            sharp++;
        if (sharp < least)
            return null;
        var points = Enumerable.Range(0, sharp).Select(k => loop.Points[(from + k) % n]).ToArray();
        var (exact, rough) = (Best(Exact), Best(Off));
        bool isExact = exact is not null && rough!.Value.Count < 1.5 * exact.Value.Count;
        return (isExact ? exact : rough) is { } b
            ? (b.Edge with { A = Foot(b.Edge, points[0]), B = Foot(b.Edge, points[b.Count - 1]), Points = points[..b.Count] }, b.Count, isExact) : null;

        // An arc goes through the points of a straight edge as well.
        (StockEdge Edge, int Count)? Best(double off) => Longest(Line, off) is var line && Longest(Circle, off) is var arc
            && line is { } l && (arc is not { } a || a.Count < 1.3 * l.Count) ? line : arc;

        (StockEdge Edge, int Count)? Longest(Func<Vec3[], StockEdge?> fit, double off)
        {
            (StockEdge, int)? found = null;
            int good = 0, bad = points.Length + 1;
            for (int count = least; count > good && count < bad;)
            {
                if (fit(points[..count]) is { } edge && points.Take(count).All(p => Distance(edge, p) <= off))
                    (found, good) = ((edge, count), count);
                else
                    bad = count;
                count = bad > points.Length ? Math.Min(2 * good, points.Length) : (good + bad) / 2;
            }
            return found;
        }
    }

    private static StockEdge? Line(Vec3[] points)
    {
        var way = points[^1] - points[0];
        if (way.Length < 1e-6)
            return null;
        // Its ends may be off more than the rest: by the points between them.
        var (a, b) = points.Length > 12 ? (points[2], points[^3]) : (points[0], points[^1]);
        var axis = (b - a).Unit();
        return new(a, b, points) { Axis = axis };
    }

    private static StockEdge? Circle(Vec3[] points)
    {
        // The plane and the centre by all points: |p − c|² is the same, and (p − c) lies in the plane.
        var middle = points.Aggregate(Vec3.Zero, (sum, p) => sum + p) / points.Length;
        var normal = Vec3.Zero;
        for (int k = 0; k < points.Length; k++)
        {
            var cross = Vec3.Cross(points[k] - middle, points[(k + Math.Max(points.Length / 4, 1)) % points.Length] - middle);
            normal += Vec3.Dot(cross, normal) < 0 ? cross * -1 : cross;
        }
        double size = points.Max(p => (p - middle).Length);
        if (normal.Length < 1e-9 * size * size)
            return null;
        normal = normal.Unit();
        var (u, v) = FaceFit.Across(normal);
        double xx = 0, xy = 0, yy = 0, xr = 0, yr = 0, r = 0;
        foreach (var p in points)
        {
            double x = Vec3.Dot(p - middle, u), y = Vec3.Dot(p - middle, v), q = x * x + y * y;
            (xx, xy, yy, xr, yr, r) = (xx + x * x, xy + x * y, yy + y * y, xr + x * q, yr + y * q, r + q);
        }
        double det = xx * yy - xy * xy;
        if (det < 1e-12 * (xx + yy) * (xx + yy))
            return null;
        double cx = (xr * yy - yr * xy) / (2 * det), cy = (yr * xx - xr * xy) / (2 * det), radius = Math.Sqrt(cx * cx + cy * cy + r / points.Length);
        if (radius > 200 * size)
            return null;
        // Counterclockwise about its axis, from the first point to the last.
        var centre = middle + u * cx + v * cy;
        double turned = 0;
        for (int k = 1; k < points.Length; k++)
            turned += Vec3.Dot(Vec3.Cross(points[k - 1] - centre, points[k] - centre), normal);
        return new(points[0], points[^1], points) { Centre = centre, Radius = radius, Axis = turned < 0 ? normal * -1 : normal };
    }

    private static double Distance(StockEdge edge, Vec3 p) => Vec3.Distance(p, Foot(edge, p));

    private static Vec3 Foot(StockEdge edge, Vec3 p) => edge.IsRound ? edge.Nearest(p) : edge.A + edge.Axis * Vec3.Dot(p - edge.A, edge.Axis);

    private static double Sweep(StockEdge edge)
    {
        Vec3 a = edge.A - edge.Centre, b = edge.B - edge.Centre;
        double angle = Math.Atan2(Vec3.Dot(Vec3.Cross(a, b), edge.Axis), Vec3.Dot(a, b)) * 180 / Math.PI;
        return angle <= 0 ? angle + 360 : angle;
    }

    private static bool AreInLine(StockEdge one, StockEdge other, Vec3 p)
    {
        return Math.Abs(Vec3.Dot(Way(one), Way(other))) > 0.98;

        Vec3 Way(StockEdge edge) => edge.IsRound ? Vec3.Cross(edge.Axis, p - edge.Centre).Unit() : edge.Axis;
    }

    /// <summary>Where the end of one edge meets the start of the next; null when they do not.</summary>
    private static Vec3? Meet(StockEdge one, StockEdge other, double cell)
    {
        var p = (one.B + other.A) * 0.5;
        if (AreInLine(one, other, p))
        {
            // They go over into each other: where one is beside the centre of the other.
            if (!one.IsRound && !other.IsRound)
                return null;
            p = !one.IsRound ? Foot(one, other.Centre) : !other.IsRound ? Foot(other, one.Centre)
                : Vec3.Distance(one.Centre, other.Centre) < 1e-3 ? p : Foot(one, p, one.Centre - other.Centre);
        }
        else if (!one.IsRound && !other.IsRound)
        {
            double cos = Vec3.Dot(one.Axis, other.Axis), sin2 = 1 - cos * cos;
            if (sin2 < 1e-4)
                return null;
            var between = other.A - one.A;
            p = one.A + one.Axis * ((Vec3.Dot(between, one.Axis) - Vec3.Dot(between, other.Axis) * cos) / sin2);
        }
        else
        {
            // Each is followed to the nearest point of the other, in turns.
            for (int k = 0; k < 400; k++)
            {
                var next = Foot(other, Foot(one, p));
                if (Vec3.Distance(next, p) < 1e-8)
                    break;
                p = next;
            }
        }
        var (a, b) = (Foot(one, p), Foot(other, p));
        return Vec3.Distance(a, b) < 4 * Off && Vec3.Distance(p, one.B) < 6 * cell && Vec3.Distance(p, other.A) < 6 * cell ? (a + b) * 0.5 : null;

        // On a circle in the direction of a line through its centre, on the side of a point.
        static Vec3 Foot(StockEdge edge, Vec3 p, Vec3? along = null) => along is { } way
            ? edge.Centre + way.Unit() * (edge.Radius * (Vec3.Dot(way, p - edge.Centre) < 0 ? -1 : 1)) : StockEdges.Foot(edge, p);
    }
}
