using CutSight.Core.Geometry;

namespace CutSight.Core.Toolpaths;

/// <summary>
/// The area inside a closed outline that a tool can reach, and the parallel strokes that clear it
/// (Haas G150). The outline may go in to an island and come back over its own path, as Haas
/// programs do: what counts as inside is what the outline goes round on the tool's side, so the
/// way in to an island is cut and the island is not.
/// </summary>
internal sealed class PocketClearing
{
    /// <summary>Arcs become chords this close to them (mm).</summary>
    private const double ChordTolerance = 0.002;

    private const double Eps = 1e-7;

    /// <summary>Half the width of the band looked at beside an edge, to tell a wall from a crossing.</summary>
    private const double Beside = 1e-5;

    private const int MaxOutlineEdges = 6000;
    private const int MaxStrokes = 5000;

    private readonly record struct Edge(double Ax, double Ay, double Bx, double By);

    private readonly List<Edge> _outline = [];
    private readonly List<Edge> _walls = [];
    private readonly int _side;
    private readonly double _dirX, _dirY;
    private readonly CancellationToken _cancel;

    /// <param name="outline">The outline's moves, closed; only XY counts.</param>
    /// <param name="side">1: the tool runs left of the outline (G41), -1: right of it, 0: whichever side is inside.</param>
    /// <param name="strokeDirection">Direction of the strokes in XY.</param>
    public PocketClearing(IEnumerable<Move> outline, int side, Vec3 strokeDirection, CancellationToken cancel)
    {
        _cancel = cancel;
        double length = Math.Sqrt(strokeDirection.X * strokeDirection.X + strokeDirection.Y * strokeDirection.Y);
        (_dirX, _dirY) = (strokeDirection.X / length, strokeDirection.Y / length);
        foreach (var move in outline)
        {
            int parts = 1;
            if (move.IsArc)
            {
                double radius = Math.Max(ArcMath.Radii(move).Start, 1e-6);
                double angle = 2 * Math.Acos(Math.Max(0, 1 - ChordTolerance / radius));
                parts = Math.Clamp((int)Math.Ceiling(Math.Abs(ArcMath.Sweep(move)) / Math.Max(angle, 1e-4)), 4, 2000);
            }
            var from = Turn(move.Start);
            for (int i = 1; i <= parts; i++)
            {
                var to = Turn(move.IsArc ? ArcMath.PointAt(move, (double)i / parts) : move.End);
                if (Math.Abs(to.U - from.U) > 1e-9 || Math.Abs(to.V - from.V) > 1e-9)
                    _outline.Add(new Edge(from.U, from.V, to.U, to.V));
                from = to;
            }
        }
        TooComplex = _outline.Count > MaxOutlineEdges;
        _side = side != 0 ? side : _outline.Sum(e => e.Ax * e.By - e.Bx * e.Ay) >= 0 ? 1 : -1;
        if (!TooComplex)
            FindWalls();
    }

    public bool TooComplex { get; }

    /// <summary>True when the point is in the pocket.</summary>
    public bool IsInside(Vec3 point)
    {
        var (u, v) = Turn(point);
        return IsInside(u, v);
    }

    /// <summary>True when the outline goes round the point, but on the side away from the tool.</summary>
    public bool IsOnWrongSide(Vec3 point)
    {
        var (u, v) = Turn(point);
        return Winding(u, v) * _side < 0;
    }

    /// <summary>
    /// Strokes across the pocket, <paramref name="step"/> apart, the tool centre never closer to a wall
    /// than <paramref name="clearance"/>, row after row, from <paramref name="start"/>. The path is
    /// a list of points; a point with Lift set cannot be reached in the pocket from the one before it.
    /// Null when the step gives too many strokes.
    /// </summary>
    public List<(Vec3 Point, bool Lift)>? Strokes(double clearance, double step, Vec3 start)
    {
        var path = new List<(Vec3, bool)>();
        if (_walls.Count == 0)
            return path;
        double low = _walls.Min(e => Math.Min(e.Ay, e.By)) + clearance;
        double high = _walls.Max(e => Math.Max(e.Ay, e.By)) - clearance;
        if ((high - low) / step > MaxStrokes)
            return null;

        // The outline itself is cut in the end, so the first stroke is one step from the lowest wall.
        var strokes = new List<(double V, double From, double To, int Row)>();
        int row = 0;
        for (double v = low + step; v < high - 1e-6; v = low + (row + 1) * step)
        {
            foreach (var (from, to) in FreeSpans(v, clearance))
                strokes.Add((v, from, to, row));
            row++;
        }
        if (strokes.Count > MaxStrokes)
            return null;

        var (u, w) = Turn(start);
        int lastRow = -1;
        while (strokes.Count > 0)
        {
            _cancel.ThrowIfCancellationRequested();
            // The lowest row to begin with; then the next row first, then the nearest stroke that can be reached without lifting.
            int best = -1;
            bool bestReversed = false;
            List<(double U, double V)>? bestLink = null;
            foreach (var (index, reversed) in strokes
                .SelectMany((s, i) => new[] { (Index: i, Reversed: false), (Index: i, Reversed: true) })
                .OrderBy(c => lastRow < 0 ? strokes[c.Index].Row : Math.Abs(strokes[c.Index].Row - lastRow) == 1 ? 0 : 1)
                .ThenBy(c => Distance(strokes[c.Index], c.Reversed, u, w))
                .Take(12))
            {
                var s = strokes[index];
                if (Link(u, w, reversed ? s.To : s.From, s.V, clearance) is { } link)
                {
                    (best, bestReversed, bestLink) = (index, reversed, link);
                    break;
                }
            }
            if (best < 0)
            {
                (best, bestReversed) = strokes
                    .SelectMany((s, i) => new[] { (Index: i, Reversed: false), (Index: i, Reversed: true) })
                    .MinBy(c => Distance(strokes[c.Index], c.Reversed, u, w));
            }
            var stroke = strokes[best];
            strokes.RemoveAt(best);
            double first = bestReversed ? stroke.To : stroke.From, last = bestReversed ? stroke.From : stroke.To;
            if (bestLink is null)
                path.Add((TurnBack(first, stroke.V), true));
            else
                path.AddRange(bestLink.Select(p => (TurnBack(p.U, p.V), false)));
            path.Add((TurnBack(last, stroke.V), false));
            (u, w, lastRow) = (last, stroke.V, stroke.Row);
        }
        return path;

        static double Distance((double V, double From, double To, int Row) s, bool reversed, double u, double v)
        {
            double du = (reversed ? s.To : s.From) - u, dv = s.V - v;
            return du * du + dv * dv;
        }
    }

    /// <summary>The way in the pocket between two points (without the first), or null when a wall is between them.</summary>
    public List<Vec3>? Link(Vec3 from, Vec3 to, double clearance)
    {
        var (u0, v0) = Turn(from);
        var (u1, v1) = Turn(to);
        return Link(u0, v0, u1, v1, clearance)?.Select(p => TurnBack(p.U, p.V)).ToList();
    }

    private List<(double U, double V)>? Link(double u0, double v0, double u1, double v1, double clearance)
    {
        if (IsClear(u0, v0, u1, v1, clearance))
            return [(u1, v1)];
        // Beside a round wall: along one stroke first, then across to the other.
        if (IsClear(u0, v0, u1, v0, clearance) && IsClear(u1, v0, u1, v1, clearance))
            return [(u1, v0), (u1, v1)];
        if (IsClear(u0, v0, u0, v1, clearance) && IsClear(u0, v1, u1, v1, clearance))
            return [(u0, v1), (u1, v1)];
        return null;
    }

    private bool IsClear(double u0, double v0, double u1, double v1, double clearance)
    {
        var way = new Edge(u0, v0, u1, v1);
        // The walls are chords, so a point on a round wall's offset may be a hair closer.
        double limit = Math.Max(0, clearance - 2 * ChordTolerance);
        double limitSquared = limit * limit;
        foreach (var wall in _walls)
        {
            if (SquaredDistance(way, wall) < limitSquared || (limit == 0 && Crosses(way, wall)))
                return false;
        }
        return IsInside((u0 + u1) / 2, (v0 + v1) / 2);
    }

    /// <summary>Parts of the line at <paramref name="v"/> where the tool centre has room.</summary>
    private List<(double From, double To)> FreeSpans(double v, double clearance)
    {
        double r = Math.Max(clearance - 1e-6, 1e-6);
        var blocked = new List<(double From, double To)>();
        foreach (var e in _walls)
        {
            if (Math.Min(e.Ay, e.By) - r >= v || Math.Max(e.Ay, e.By) + r <= v)
                continue;
            // The points nearer than r to an edge are a rectangle with round ends: one span of the line.
            double from = double.MaxValue, to = double.MinValue;
            void Include(double u) => (from, to) = (Math.Min(from, u), Math.Max(to, u));
            foreach (var (cu, cv) in new[] { (e.Ax, e.Ay), (e.Bx, e.By) })
            {
                double h = r * r - (v - cv) * (v - cv);
                if (h <= 0)
                    continue;
                h = Math.Sqrt(h);
                Include(cu - h);
                Include(cu + h);
            }
            double du = e.Bx - e.Ax, dv = e.By - e.Ay, length = Math.Sqrt(du * du + dv * dv);
            double nu = -dv / length * r, nv = du / length * r;
            foreach (int sign in new[] { 1, -1 })
            {
                // The long sides of the rectangle.
                double a = e.Ay + sign * nv, b = e.By + sign * nv;
                if (Math.Abs(b - a) < 1e-12)
                    continue;
                double t = (v - a) / (b - a);
                if (t is >= 0 and <= 1)
                    Include(e.Ax + sign * nu + du * t);
            }
            if (to > from)
                blocked.Add((from, to));
        }
        blocked.Sort();
        var free = new List<(double From, double To)>();
        double end = double.NaN;
        foreach (var (from, to) in blocked)
        {
            if (!double.IsNaN(end) && from > end && IsInside((end + from) / 2, v))
                free.Add((end, from));
            end = double.IsNaN(end) ? to : Math.Max(end, to);
        }
        return free;
    }

    /// <summary>
    /// The parts of the outline with the pocket on one side only. The way in to an island, and what the
    /// outline goes over twice, has the pocket on both sides and is no wall.
    /// </summary>
    private void FindWalls()
    {
        for (int i = 0; i < _outline.Count; i++)
        {
            _cancel.ThrowIfCancellationRequested();
            var e = _outline[i];
            double du = e.Bx - e.Ax, dv = e.By - e.Ay, length = Math.Sqrt(du * du + dv * dv);
            var cuts = new List<double> { 0, 1 };
            for (int k = 0; k < _outline.Count; k++)
            {
                if (k != i)
                    AddCuts(e, _outline[k], length, cuts);
            }
            cuts.Sort();
            double nu = -dv / length * Beside, nv = du / length * Beside;
            double from = 0;
            foreach (double to in cuts)
            {
                if ((to - from) * length < Eps)
                    continue;
                double middle = (from + to) / 2, u = e.Ax + du * middle, v = e.Ay + dv * middle;
                if (IsInside(u + nu, v + nv) != IsInside(u - nu, v - nv))
                    _walls.Add(new Edge(e.Ax + du * from, e.Ay + dv * from, e.Ax + du * to, e.Ay + dv * to));
                from = to;
            }
        }
    }

    /// <summary>Where <paramref name="other"/> crosses, touches or runs along <paramref name="e"/> (0 to 1 along it).</summary>
    private static void AddCuts(Edge e, Edge other, double length, List<double> cuts)
    {
        if (Math.Max(other.Ax, other.Bx) < Math.Min(e.Ax, e.Bx) - Eps || Math.Min(other.Ax, other.Bx) > Math.Max(e.Ax, e.Bx) + Eps
            || Math.Max(other.Ay, other.By) < Math.Min(e.Ay, e.By) - Eps || Math.Min(other.Ay, other.By) > Math.Max(e.Ay, e.By) + Eps)
            return;
        double du = (e.Bx - e.Ax) / length, dv = (e.By - e.Ay) / length;
        double a = du * (other.Ay - e.Ay) - dv * (other.Ax - e.Ax); // distance of the other's ends from this edge's line
        double b = du * (other.By - e.Ay) - dv * (other.Bx - e.Ax);
        void Cut(double x, double y)
        {
            double t = ((x - e.Ax) * du + (y - e.Ay) * dv) / length;
            if (t is > 0 and < 1)
                cuts.Add(t);
        }
        if (Math.Abs(a) < Eps)
            Cut(other.Ax, other.Ay);
        if (Math.Abs(b) < Eps)
            Cut(other.Bx, other.By);
        if ((a > Eps && b < -Eps) || (a < -Eps && b > Eps))
        {
            double t = a / (a - b);
            Cut(other.Ax + (other.Bx - other.Ax) * t, other.Ay + (other.By - other.Ay) * t);
        }
    }

    private bool IsInside(double u, double v) => Winding(u, v) * _side > 0;

    /// <summary>How many times the outline goes round the point, counter-clockwise positive.</summary>
    private int Winding(double u, double v)
    {
        int turns = 0;
        foreach (var e in _outline)
        {
            if (e.Ay <= v == e.By <= v)
                continue;
            double at = e.Ax + (v - e.Ay) / (e.By - e.Ay) * (e.Bx - e.Ax);
            if (at > u)
                turns += e.By > e.Ay ? 1 : -1;
        }
        return turns;
    }

    private static bool Crosses(Edge a, Edge b)
    {
        static double Turn(double ax, double ay, double bx, double by, double cx, double cy) =>
            (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
        return Turn(a.Ax, a.Ay, a.Bx, a.By, b.Ax, b.Ay) * Turn(a.Ax, a.Ay, a.Bx, a.By, b.Bx, b.By) < 0
            && Turn(b.Ax, b.Ay, b.Bx, b.By, a.Ax, a.Ay) * Turn(b.Ax, b.Ay, b.Bx, b.By, a.Bx, a.By) < 0;
    }

    private static double SquaredDistance(Edge a, Edge b) => Crosses(a, b) ? 0
        : Math.Min(Math.Min(ToPoint(a, b.Ax, b.Ay), ToPoint(a, b.Bx, b.By)), Math.Min(ToPoint(b, a.Ax, a.Ay), ToPoint(b, a.Bx, a.By)));

    private static double ToPoint(Edge e, double u, double v)
    {
        double du = e.Bx - e.Ax, dv = e.By - e.Ay, squared = du * du + dv * dv;
        double t = squared < 1e-18 ? 0 : Math.Clamp(((u - e.Ax) * du + (v - e.Ay) * dv) / squared, 0, 1);
        double x = e.Ax + du * t - u, y = e.Ay + dv * t - v;
        return x * x + y * y;
    }

    // The strokes run along U: XY turned by the stroke direction, without mirroring.
    private (double U, double V) Turn(Vec3 p) => (p.X * _dirX + p.Y * _dirY, p.Y * _dirX - p.X * _dirY);

    private Vec3 TurnBack(double u, double v) => new(u * _dirX - v * _dirY, u * _dirY + v * _dirX, 0);
}
