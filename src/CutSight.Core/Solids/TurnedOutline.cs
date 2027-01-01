using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Solids;

/// <summary>A piece of the outline of a turned part: a straight line, or an arc round <paramref name="Centre"/>. The material is on its left.</summary>
/// <param name="Turn">Of an arc: 1 when it goes counterclockwise with Z to the right and the radius up, −1 the other way; 0 for a line.</param>
internal readonly record struct OutlinePiece(TurnPoint From, TurnPoint To, TurnPoint Centre, double Radius, int Turn);

/// <summary>
/// The outline of a turned part as lines and arcs. The slices of the stock say which way it goes; where it is exactly comes from the shapes that
/// the tools went over.
/// </summary>
internal sealed class TurnedOutline
{
    /// <summary>How near the places on it are to a line or an arc, mm. A nose is cut as chords.</summary>
    private const double OnLine = 0.0006, Close = 0.0002, OnArc = 0.0015, Beside = 0.01;

    private readonly TurnedStock _stock;
    private readonly List<TurnedShape> _shapes;
    private readonly double _step;

    private TurnedOutline(TurnedStock stock) => (_stock, _shapes, _step) = (stock, stock.Shapes!, stock.Step);

    /// <summary>The lines round all the material; one that begins and ends on the axis is closed by it.</summary>
    /// <param name="path">Cut as far as <paramref name="move"/> and a fraction of it.</param>
    public static List<List<OutlinePiece>> Of(Toolpath path, StockBox bar, int move, double fraction, CancellationToken cancel)
    {
        var simulation = new TurnedSimulation(path, bar, 0.0002);
        simulation.Current.Shapes = [];
        for (int k = 0; k < move; k++)
        {
            cancel.ThrowIfCancellationRequested();
            simulation.AdvanceTo(k, 1);
        }
        simulation.AdvanceTo(move, fraction);
        var outline = new TurnedOutline(simulation.Current);
        var found = new List<List<OutlinePiece>>();
        foreach (var loop in outline.Loops())
        {
            cancel.ThrowIfCancellationRequested();
            if (outline.Pieces(outline.Exact(loop)) is { Count: > 1 } pieces)
                found.Add(pieces);
        }
        return found;
    }

    private bool Solid(double z, double r)
    {
        var bar = _stock.Bar;
        return z >= bar.Min.Z && z <= bar.Max.Z && r <= bar.Diameter / 2 && r >= bar.Bore / 2 && !_shapes.Exists(s => s.Takes(z, r));
    }

    // ---------------------------------------------------------------- the lines of the slices, one after the other

    private readonly record struct Side(TurnPoint From, TurnPoint To);

    private List<List<Side>> Loops()
    {
        var sides = new List<Side>();
        foreach (var face in new TurnedSurface(_stock).Faces)
        {
            // The material on the left: its outside is on the right.
            double along = (face.To.Z - face.From.Z) * -face.Out.R + (face.To.R - face.From.R) * face.Out.Z;
            sides.Add(along >= 0 ? new(face.From, face.To) : new(face.To, face.From));
        }
        var starts = sides.GroupBy(s => Key(s.From)).ToDictionary(g => g.Key, g => g.ToList());
        var ends = sides.Select(s => Key(s.To)).ToHashSet();
        var loops = new List<List<Side>>();
        // What begins at the axis first: nothing goes to it.
        foreach (var first in sides.OrderBy(s => Before(s.From) ? 1 : 0))
        {
            if (Next(first.From, first) is null)
                continue;
            var loop = new List<Side> { first };
            while (Next(loop[^1].To, null) is { } next)
                loop.Add(next);
            loops.Add(loop);
        }
        return loops;

        bool Before(TurnPoint p) => Near(p).Any(ends.Contains);

        Side? Next(TurnPoint at, Side? wanted)
        {
            foreach (var key in Near(at))
            {
                if (!starts.TryGetValue(key, out var from) || from.Count == 0)
                    continue;
                int k = wanted is { } side ? from.IndexOf(side) : 0;
                if (k < 0)
                    continue;
                var found = from[k];
                from.RemoveAt(k);
                return found;
            }
            return null;
        }
    }

    private static (long, long) Key(TurnPoint p) => ((long)Math.Round(p.Z * 1e4), (long)Math.Round(p.R * 1e4));

    /// <summary>The corners of the slices are the same but for a hair.</summary>
    private static IEnumerable<(long, long)> Near(TurnPoint p)
    {
        var (z, r) = Key(p);
        return [(z, r), (z, r + 1), (z, r - 1)];
    }

    // ---------------------------------------------------------------- places that are exactly on it

    private List<TurnPoint> Exact(List<Side> loop)
    {
        var points = new List<TurnPoint>();
        foreach (var (from, to) in loop)
        {
            double dz = to.Z - from.Z, dr = to.R - from.R;
            if (Math.Abs(dz) < 1.01 * _step && Math.Abs(dr) > 0.5 * _step)
            {
                // Across the axis, somewhere between two slices: found along the axis.
                Add(points, from);
                int count = Math.Clamp((int)(Math.Abs(dr) / _step), 3, 24);
                for (int k = 0; k < count; k++)
                {
                    double t = (k + 0.5) / count, r = from.R + dr * t, z = from.Z + dz * t;
                    // The material is on the left: below in Z where the line goes up.
                    double inside = dr > 0 ? -1 : 1;
                    if (Border(d => Solid(z + inside * d, r), 1.05 * _step) is { } off)
                        Add(points, new(z + inside * off, r));
                }
                Add(points, to);
                continue;
            }
            int parts = Math.Clamp((int)(Math.Abs(dz) / _step), 1, 12);
            for (int k = 0; k <= parts; k++)
            {
                double z = from.Z + dz * k / parts, r = from.R + dr * k / parts, inside = dz > 0 ? 1 : -1;
                if (k is 0 || k == parts)
                    Add(points, new(z, r));
                else if (Border(d => Solid(z, r + inside * d), 0.002) is { } off)
                    Add(points, new(z, r + inside * off));
            }
        }
        return points;

        static void Add(List<TurnPoint> points, TurnPoint p)
        {
            if (points.Count == 0 || Distance(points[^1], p) > 1e-5)
                points.Add(p);
        }
    }

    /// <summary>Where the material ends, between a distance outwards and the same one inwards.</summary>
    private static double? Border(Func<double, bool> isSolid, double far)
    {
        double free = -far, solid = far;
        if (isSolid(free) || !isSolid(solid))
            return null;
        while (solid - free > 1e-8)
        {
            double middle = (free + solid) / 2;
            if (isSolid(middle)) solid = middle;
            else free = middle;
        }
        return (free + solid) / 2;
    }

    // ---------------------------------------------------------------- lines and arcs

    private sealed record Curve(int First, int Last, TurnPoint At, TurnPoint Way, TurnPoint Centre, double Radius, int Turn)
    {
        public double Off(TurnPoint p) => Turn == 0 ? (p.Z - At.Z) * -Way.R + (p.R - At.R) * Way.Z : Distance(p, Centre) - Radius;

        /// <summary>The nearest place on it.</summary>
        public TurnPoint Foot(TurnPoint p)
        {
            double off = Off(p);
            if (Turn == 0)
                return new(p.Z + Way.R * off, p.R - Way.Z * off);
            double d = Distance(p, Centre);
            return new(Centre.Z + (p.Z - Centre.Z) * Radius / d, Centre.R + (p.R - Centre.R) * Radius / d);
        }

        public TurnPoint WayAt(TurnPoint p) => Turn == 0 ? Way : Distance(p, Centre) is var d && d > 0 ? new(-Turn * (p.R - Centre.R) / d, Turn * (p.Z - Centre.Z) / d) : Way;
    }

    private static double Distance(TurnPoint a, TurnPoint b) => Math.Sqrt((a.Z - b.Z) * (a.Z - b.Z) + (a.R - b.R) * (a.R - b.R));

    private List<OutlinePiece> Pieces(List<TurnPoint> points)
    {
        bool closed = Distance(points[0], points[^1]) < 1e-3 && points[0].R > 1e-3;
        if (!closed)
        {
            // Where it ends on the axis a slice only says so to one step.
            points = [.. points.SkipWhile(p => p.R < 1e-4)];
            while (points.Count > 0 && points[^1].R < 1e-4)
                points.RemoveAt(points.Count - 1);
        }
        if (points.Count < 3)
            return [];
        if (closed)
        {
            // From a place in the middle of the longest line, so that no piece goes over the end of the list.
            points.RemoveAt(points.Count - 1);
            var first = Split(points)[0];
            points = [.. points.Skip(first.Last), .. points.Take(first.Last + 1)];
        }
        var curves = Split(points);
        if (closed && curves.Count > 2 && Join(curves[^1], curves[0], points) is { } joined)
        {
            curves[0] = joined;
            curves.RemoveAt(curves.Count - 1);
        }
        DropSmall(curves, points, closed);
        int count = curves.Count;
        var corners = new List<TurnPoint> { closed ? Corner(curves[^1], curves[0], points) ?? points[curves[0].First] : OnAxis(curves[0], points[0]) };
        var done = new List<OutlinePiece>();
        for (int k = 0; k < count; k++)
        {
            var (curve, next) = (curves[k], curves[(k + 1) % count]);
            bool isEnd = k == count - 1;
            TurnPoint? corner = isEnd ? closed ? corners[0] : OnAxis(curve, points[^1]) : Corner(curve, next, points);
            Put(curve, corners[^1], corner ?? curve.Foot(points[curve.Last]));
            if (corner is null)
            {
                // They do not meet: a short line from the one to the other.
                var over = next.Foot(points[next.First]);
                done.Add(new(done[^1].To, over, default, 0, 0));
                corners.Add(over);
            }
            else
            {
                corners.Add(corner.Value);
            }
        }
        return done;

        void Put(Curve c, TurnPoint from, TurnPoint to)
        {
            if (Distance(from, to) > 1e-6)
                done.Add(new(from, to, c.Centre, c.Radius, c.Turn));
        }
    }

    /// <summary>
    /// Where a tool has turned a corner, some hundredths beside it are not quite on either of the two pieces. They are taken as going on to the
    /// corner when that is as near as anyone could measure.
    /// </summary>
    private void DropSmall(List<Curve> curves, List<TurnPoint> points, bool closed)
    {
        for (int k = closed ? 0 : 1; curves.Count > 3 && k < curves.Count - (closed ? 0 : 1); k++)
        {
            var (last, small, next) = (curves[(k + curves.Count - 1) % curves.Count], curves[k], curves[(k + 1) % curves.Count]);
            if (small is { Turn: 0, Way: { Z: 0 } or { R: 0 } } || Distance(points[small.First], points[small.Last]) > 0.25 || Corner(last, next, points) is not { } corner)
                continue;
            bool isNear = Enumerable.Range(small.First, small.Last - small.First + 1).All(n => Math.Min(Math.Abs(last.Off(points[n])), Math.Abs(next.Off(points[n]))) < Beside
                && Distance(points[n], corner) < 0.25);
            if (isNear)
                curves.RemoveAt(k--);
        }
    }

    /// <summary>Where a piece comes to the axis, beside a place on it.</summary>
    private static TurnPoint OnAxis(Curve c, TurnPoint near)
    {
        if (c.Turn == 0)
            return Math.Abs(c.Way.R) > 1e-6 ? new(c.At.Z - c.Way.Z * c.At.R / c.Way.R, 0) : near with { R = 0 };
        double half = Math.Sqrt(Math.Max(c.Radius * c.Radius - c.Centre.R * c.Centre.R, 0));
        return new(near.Z > c.Centre.Z ? c.Centre.Z + half : c.Centre.Z - half, 0);
    }

    /// <summary>The place where one piece ends and the next begins.</summary>
    private TurnPoint? Corner(Curve a, Curve b, List<TurnPoint> points)
    {
        var (last, first) = (points[a.Last], points[b.First]);
        double far = Math.Max(1.5 * Distance(last, first), 3 * _step);
        var start = new TurnPoint((last.Z + first.Z) / 2, (last.R + first.R) / 2);
        var (wayA, wayB) = (a.WayAt(start), b.WayAt(start));
        if (Math.Abs(wayA.Z * wayB.R - wayA.R * wayB.Z) > 0.03)
        {
            var p = start;
            for (int round = 0; round < 30; round++)
            {
                double offA = a.Off(p), offB = b.Off(p);
                if (Math.Abs(offA) < 1e-10 && Math.Abs(offB) < 1e-10)
                    break;
                // The directions in which the distances grow.
                var (na, nb) = (Out(a, p), Out(b, p));
                double det = na.Z * nb.R - na.R * nb.Z;
                if (Math.Abs(det) < 1e-4)
                    break;
                p = new(p.Z - (offA * nb.R - offB * na.R) / det, p.R - (na.Z * offB - nb.Z * offA) / det);
                if (Distance(p, start) > 2 * far)
                    break;
            }
            if (Math.Abs(a.Off(p)) < 1e-7 && Math.Abs(b.Off(p)) < 1e-7 && Distance(p, start) <= far)
                return p with { R = Math.Max(p.R, 0) };
        }
        // They only touch, or nearly so.
        var middle = start;
        for (int round = 0; round < 20; round++)
        {
            var (footA, footB) = (a.Foot(middle), b.Foot(middle));
            middle = new((footA.Z + footB.Z) / 2, (footA.R + footB.R) / 2);
        }
        return Math.Abs(a.Off(middle)) < 2 * OnArc && Math.Abs(b.Off(middle)) < 2 * OnArc ? middle : null;

        static TurnPoint Out(Curve c, TurnPoint p) => c.Turn == 0 ? new(-c.Way.R, c.Way.Z) : Distance(p, c.Centre) is var d && d > 0 ? new((p.Z - c.Centre.Z) / d, (p.R - c.Centre.R) / d) : new(1, 0);
    }

    /// <summary>The last piece of a closed outline goes on in the first one.</summary>
    private static Curve? Join(Curve last, Curve first, List<TurnPoint> points)
    {
        if (last.Turn != first.Turn)
            return null;
        double on = first.Turn == 0 ? OnLine : OnArc;
        bool same = Enumerable.Range(last.First, last.Last - last.First + 1).All(k => Math.Abs(first.Off(points[k])) < on);
        return same ? first with { First = last.First } : null;
    }

    /// <summary>As few lines and arcs as possible: each goes as far as it can.</summary>
    private static List<Curve> Split(List<TurnPoint> points)
    {
        var found = new List<Curve>();
        for (int at = 0; at < points.Count - 1;)
        {
            var best = Best(points, at)!;
            found.Add(best);
            // Where a corner is one of the places, both have it; mostly it is between two of them.
            at = best.Last + 1 >= points.Count - 1 || Best(points, best.Last + 1) is not { } after
                || (Longest(points, best.Last, 3, Line) is { } from && from.Last >= after.Last) ? best.Last : best.Last + 1;
        }
        return found;

        static Curve? Best(List<TurnPoint> points, int at)
        {
            var line = Longest(points, at, 2, Line);
            // One that goes over into an arc comes along with it for a while: where it fits closely, it is itself.
            foreach (bool level in new[] { true, false })
            {
                if (Longest(points, at, 2, (p, first, last) => Line(p, first, last, level ? 2 * Close : Close, level)) is not { } close || Distance(points[at], points[close.Last]) < 0.5 * Distance(points[at], points[line!.Last]))
                    continue;
                line = close;
                break;
            }
            // A few places of a large arc are as good as straight.
            var arc = new[] { 5, 8, 12, 18, 27, 40, 60 }.Select(least => Longest(points, at, least, Arc)).FirstOrDefault(a => a is not null);
            return arc is not null && arc.Last > line!.Last + 1 ? arc : line;
        }
    }

    private static Curve? Longest(List<TurnPoint> points, int first, int least, Func<List<TurnPoint>, int, int, Curve?> fit)
    {
        int last = first + least - 1;
        if (last >= points.Count || fit(points, first, last) is not { } best)
            return null;
        int step = 1;
        while (step > 0)
        {
            if (best.Last + step < points.Count && fit(points, first, best.Last + step) is { } more)
            {
                best = more;
                step *= 2;
            }
            else
            {
                step /= 2;
            }
        }
        return best;
    }

    private static Curve? Line(List<TurnPoint> points, int first, int last) => Line(points, first, last, OnLine);

    private static Curve? Line(List<TurnPoint> points, int first, int last, double within, bool level = false)
    {
        int count = last - first + 1;
        double z = 0, r = 0, zz = 0, zr = 0, rr = 0;
        for (int k = first; k <= last; k++)
            (z, r) = (z + points[k].Z / count, r + points[k].R / count);
        for (int k = first; k <= last; k++)
        {
            double dz = points[k].Z - z, dr = points[k].R - r;
            (zz, zr, rr) = (zz + dz * dz, zr + dz * dr, rr + dr * dr);
        }
        double angle = 0.5 * Math.Atan2(2 * zr, zz - rr);
        var way = new TurnPoint(Math.Cos(angle), Math.Sin(angle));
        if ((points[last].Z - points[first].Z) * way.Z + (points[last].R - points[first].R) * way.R < 0)
            way = new(-way.Z, -way.R);
        // Along or across the axis, and at a place as a drawing has it, where that is as near: the chords of a nose move it by less than a micron.
        var straight = Math.Abs(way.Z) > Math.Abs(way.R) ? new TurnPoint(Math.Sign(way.Z), 0) : new(0, Math.Sign(way.R));
        if (Within(new(first, last, new(z, r), straight, default, 0, 0), within) is { } found)
            return Within(found with { At = new(Math.Round(z, 3), Math.Round(r, 3)) }, OnLine) ?? found;
        return level ? null : Within(new(first, last, new(z, r), way, default, 0, 0), within);

        Curve? Within(Curve line, double most) => Enumerable.Range(first, count).All(k => Math.Abs(line.Off(points[k])) <= most) ? line : null;
    }

    private static Curve? Arc(List<TurnPoint> points, int first, int last)
    {
        // The circle nearest to all of them, by its equation z² + r² + a z + b r + c = 0 about their middle.
        int count = last - first + 1;
        double z = 0, r = 0, zz = 0, zr = 0, rr = 0, zq = 0, rq = 0, q = 0;
        for (int k = first; k <= last; k++)
            (z, r) = (z + points[k].Z / count, r + points[k].R / count);
        for (int k = first; k <= last; k++)
        {
            double dz = points[k].Z - z, dr = points[k].R - r, d = dz * dz + dr * dr;
            (zz, zr, rr, zq, rq, q) = (zz + dz * dz, zr + dz * dr, rr + dr * dr, zq + dz * d, rq + dr * d, q + d / count);
        }
        double det = zz * rr - zr * zr;
        if (det < 1e-18)
            return null;
        double cz = (zq * rr - rq * zr) / det / 2, cr = (rq * zz - zq * zr) / det / 2, radius = Math.Sqrt(cz * cz + cr * cr + q);
        if (radius is < 0.01 or > 2000)
            return null;
        var centre = new TurnPoint(z + cz, r + cr);
        double turned = 0;
        for (int k = first; k <= last; k++)
        {
            if (Math.Abs(Distance(points[k], centre) - radius) > OnArc)
                return null;
            if (k == first)
                continue;
            var (a, b) = (points[k - 1], points[k]);
            double by = Math.Atan2((a.Z - centre.Z) * (b.R - centre.R) - (a.R - centre.R) * (b.Z - centre.Z), (a.Z - centre.Z) * (b.Z - centre.Z) + (a.R - centre.R) * (b.R - centre.R));
            if (Math.Sign(turned) * by * radius < -0.002)
                return null;
            turned += by;
        }
        // Less than this is as good as straight, or not seen well enough to be called an arc.
        if (Math.Abs(turned) < 0.02 || Math.Abs(turned) > 1.5 * Math.PI)
            return null;
        var arc = new Curve(first, last, default, default, centre, radius, Math.Sign(turned));
        var round = arc with { Centre = new(Math.Round(centre.Z, 3), Math.Round(centre.R, 3)), Radius = Math.Round(radius, 3) };
        return Enumerable.Range(first, count).All(k => Math.Abs(round.Off(points[k])) <= OnArc) ? round : arc;
    }
}
