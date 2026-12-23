namespace CutSight.Core.Toolpaths;

/// <summary>
/// An area bounded by lines and arcs, made from pockets and islands that may overlap, and the paths at a distance from
/// its walls. The paths are exact: lines stay lines and arcs stay arcs.
/// </summary>
internal sealed class ContourArea
{
    /// <summary>How far beside a wall the two sides are looked at.</summary>
    private const double Beside = 1e-5;

    /// <summary>A path may be this much nearer to a wall than asked for, mm.</summary>
    private const double Slack = 2e-6;

    /// <summary>Ends of pieces this close belong together, mm.</summary>
    private const double Join = 5e-3;

    /// <summary>A closed contour of the area.</summary>
    /// <param name="IsPocket">The area is inside it; otherwise it is an island.</param>
    public sealed record Contour(IReadOnlyList<PlaneCurve> Curves, bool IsPocket);

    private readonly List<Contour> _pockets = [], _islands = [], _inIslands = [];
    private readonly HashSet<Contour> _overlap = [];
    private readonly List<PlaneCurve> _walls = [];
    private readonly Func<Point2, bool>? _rule;
    private readonly bool _isOpen;
    private readonly CancellationToken _cancel;

    /// <summary>
    /// The area of several contours: pockets are put together, islands taken out. Where an earlier pocket starts
    /// inside a later one only what they have in common counts (Heidenhain's rule for superimposed contours). A pocket
    /// that lies in an island listed before it is a pocket in the island. Without any pocket the area is all around the islands.
    /// </summary>
    public ContourArea(IReadOnlyList<Contour> contours, CancellationToken cancel)
    {
        _cancel = cancel;
        for (int i = 0; i < contours.Count; i++)
        {
            var c = contours[i];
            if (!c.IsPocket)
            {
                _islands.Add(c);
            }
            else if (_islands.Any(island => c.Curves.All(e => IsIn(island.Curves, e.At(0.37)) && IsIn(island.Curves, e.At(0.81)))))
            {
                _inIslands.Add(c);
            }
            else
            {
                if (_pockets.Any(p => IsIn(c.Curves, p.Curves[0].Start)))
                    _overlap.Add(c);
                _pockets.Add(c);
            }
        }
        FindWalls(contours.SelectMany(c => c.Curves).ToList());
        Walls = Chain(_walls);
    }

    /// <summary>The area a rule tells, whose walls are parts of the contours.</summary>
    public ContourArea(IEnumerable<IReadOnlyList<PlaneCurve>> contours, Func<Point2, bool> isInside, CancellationToken cancel)
    {
        _cancel = cancel;
        _rule = isInside;
        FindWalls(contours.SelectMany(c => c).ToList());
        Walls = Chain(_walls);
    }

    private ContourArea(IReadOnlyList<PlaneCurve> open, CancellationToken cancel)
    {
        _cancel = cancel;
        _isOpen = true;
        _walls.AddRange(open);
        Walls = [open.ToList()];
    }

    /// <summary>The walls in order, the area on their left.</summary>
    public List<List<PlaneCurve>> Walls { get; }

    /// <summary>The path left of an open contour, at a distance from all of it; in pieces where the contour is too narrow.</summary>
    public static List<List<PlaneCurve>> PathsBeside(IReadOnlyList<PlaneCurve> contour, double distance, CancellationToken cancel) =>
        distance <= 0 ? [contour.ToList()] : new ContourArea(contour, cancel).Paths(distance);

    private bool IsInside(Point2 p)
    {
        if (_rule is not null)
            return _rule(p);
        bool inside = _pockets.Count == 0;
        for (int i = 0; i < _pockets.Count; i++)
        {
            bool here = IsIn(_pockets[i].Curves, p);
            inside = i > 0 && _overlap.Contains(_pockets[i]) ? inside && here : inside || here;
        }
        return (inside && !_islands.Any(c => IsIn(c.Curves, p))) || _inIslands.Any(c => IsIn(c.Curves, p));
    }

    /// <summary>True when a closed contour goes round the point, either way.</summary>
    public static bool IsIn(IReadOnlyList<PlaneCurve> closed, Point2 p)
    {
        double turn = 0;
        foreach (var e in closed)
            turn += e.TurnSeenFrom(p);
        return Math.Abs(turn) > Math.PI;
    }

    /// <summary>The area inside a closed path, counter-clockwise positive.</summary>
    public static double SignedArea(IReadOnlyList<PlaneCurve> closed)
    {
        double twice = 0;
        foreach (var e in closed)
        {
            twice += Point2.Cross(e.Start, e.End);
            if (e.IsArc)
                twice += e.Radius * e.Radius * (e.Sweep - Math.Sin(e.Sweep));
        }
        return twice / 2;
    }

    /// <summary>Distance to the nearest wall; only whether it is below the limit counts when it is given.</summary>
    public double Clearance(Point2 p, double enough = double.PositiveInfinity)
    {
        double nearest = enough;
        foreach (var wall in _walls)
        {
            if (wall.AtLeast(p) < nearest)
                nearest = Math.Min(nearest, wall.Distance(p));
        }
        return nearest;
    }

    /// <summary>True when the straight way between two points keeps the distance from the walls.</summary>
    public bool IsClear(Point2 from, Point2 to, double distance)
    {
        double length = Point2.Distance(from, to), limit = distance - 1e-4;
        for (double at = 0; ; )
        {
            double room = Clearance(length > 0 ? from + (to - from) * (at / length) : from) - limit;
            if (room < 0)
                return false;
            if (at >= length)
                return true;
            // Nothing nearer than this can come up before the tool has gone that far.
            at = Math.Min(length, at + Math.Max(room, 1e-3));
        }
    }

    private void FindWalls(List<PlaneCurve> curves)
    {
        var pieces = new List<PlaneCurve>();
        foreach (var piece in Cut(curves))
        {
            var middle = piece.At(0.5);
            var left = piece.Direction(0.5).Left() * Beside;
            bool onLeft = IsInside(middle + left), onRight = IsInside(middle - left);
            if (onLeft != onRight)
                pieces.Add(onLeft ? piece : piece.Reversed());
        }
        _walls.AddRange(Distinct(pieces));
    }

    /// <summary>The curves cut where they meet.</summary>
    private IEnumerable<PlaneCurve> Cut(List<PlaneCurve> curves)
    {
        var cuts = curves.Select(_ => new List<double>()).ToList();
        var order = Enumerable.Range(0, curves.Count).OrderBy(i => curves[i].MinX).ToList();
        for (int i = 0; i < order.Count; i++)
        {
            _cancel.ThrowIfCancellationRequested();
            var a = curves[order[i]];
            for (int k = i + 1; k < order.Count && curves[order[k]].MinX <= a.MaxX + 1e-6; k++)
                PlaneCurve.Meet(a, curves[order[k]], cuts[order[i]], cuts[order[k]]);
        }
        for (int i = 0; i < curves.Count; i++)
        {
            double length = curves[i].Length, from = 0;
            if (length < 1e-9)
                continue;
            cuts[i].Add(1);
            cuts[i].Sort();
            foreach (double to in cuts[i])
            {
                if ((to - from) * length < 1e-6 && to < 1)
                    continue;
                if ((to - from) * length >= 1e-6)
                    yield return curves[i].Part(from, to);
                from = to;
            }
        }
    }

    /// <summary>Without the pieces that lie on another one and go the same way (two contours with a common wall).</summary>
    private static List<PlaneCurve> Distinct(List<PlaneCurve> pieces)
    {
        var seen = new Dictionary<(long, long), List<PlaneCurve>>();
        var result = new List<PlaneCurve>();
        foreach (var piece in pieces)
        {
            var middle = piece.At(0.5);
            var key = ((long)Math.Floor(middle.X), (long)Math.Floor(middle.Y));
            bool twice = false;
            for (int dx = -1; dx <= 1 && !twice; dx++)
            {
                for (int dy = -1; dy <= 1 && !twice; dy++)
                {
                    twice = seen.TryGetValue((key.Item1 + dx, key.Item2 + dy), out var near) && near.Any(o =>
                        Point2.Distance(o.At(0.5), middle) < 1e-5 && Point2.Distance(o.Start, piece.Start) < 1e-5 && Point2.Distance(o.End, piece.End) < 1e-5);
                }
            }
            if (twice)
                continue;
            if (!seen.TryGetValue(key, out var list))
                seen[key] = list = [];
            list.Add(piece);
            result.Add(piece);
        }
        return result;
    }

    /// <summary>
    /// The paths at a distance from the walls, the area on their left: counter-clockwise inside a pocket, clockwise
    /// round an island. Empty when there is no room.
    /// </summary>
    public List<List<PlaneCurve>> Paths(double distance)
    {
        if (distance <= 0)
            return Walls;
        var raw = new List<PlaneCurve>();
        foreach (var wall in Walls)
        {
            bool closed = Point2.Distance(wall[0].Start, wall[^1].End) < Join;
            for (int i = 0; i < wall.Count; i++)
            {
                if (wall[i].Offset(distance) is { } beside)
                    raw.Add(beside);
                if (i == wall.Count - 1 && !closed)
                    continue;
                // Round an outside corner on an arc about it.
                Point2 before = wall[i].Direction(1), after = wall[(i + 1) % wall.Count].Direction(0);
                double turn = Point2.Cross(before, after);
                bool isBack = Math.Abs(turn) < 1e-7 && Point2.Dot(before, after) < 0; // the point of a wall, or of the area?
                if (isBack ? _isOpen || IsAhead(wall[i].End, before) : turn < -1e-7)
                    raw.Add(PlaneCurve.Fan(wall[i].End, distance, before.Left(), after.Left()));
            }
        }
        var kept = new List<PlaneCurve>();
        foreach (var piece in Cut(raw))
            Keep(piece, distance, kept);
        // A crumb of a path, where the room is as wide as the tool to a hair, is none.
        return Chain(Distinct(kept)).Where(p => p.Sum(e => e.Length) > 2 * Join).ToList();
    }

    /// <summary>True when the area goes on beyond a point; both sides are looked at, as another contour may run straight on.</summary>
    private bool IsAhead(Point2 end, Point2 direction)
    {
        Point2 ahead = end + direction * Beside, side = direction.Left() * (Beside / 4);
        return IsInside(ahead + side) && IsInside(ahead - side);
    }

    /// <summary>The parts of a piece that keep the distance from every wall.</summary>
    private void Keep(PlaneCurve piece, double distance, List<PlaneCurve> kept)
    {
        const int Looks = 4;
        bool Clear(double t) => Clearance(piece.At(t), distance) >= distance - Slack;
        // All of it or nothing, as it was cut where it meets the others; a touch missed there is found here.
        Span<bool> clear = stackalloc bool[Looks];
        int count = 0;
        for (int i = 0; i < Looks; i++)
        {
            if (clear[i] = Clear((i + 0.5) / Looks))
                count++;
        }
        if (count == Looks)
        {
            kept.Add(piece);
            return;
        }
        if (count == 0 || piece.Length < 1e-3)
            return;
        double from = clear[0] ? 0 : double.NaN;
        for (int i = 1; i < Looks; i++)
        {
            if (clear[i] == clear[i - 1])
                continue;
            double a = (i - 0.5) / Looks, b = (i + 0.5) / Looks;
            for (int k = 0; k < 50; k++)
            {
                double m = (a + b) / 2;
                if (Clear(m) == clear[i - 1]) a = m;
                else b = m;
            }
            if (clear[i])
                from = b;
            else if (a > from)
                kept.Add(piece.Part(from, a));
        }
        if (clear[^1])
            kept.Add(piece.Part(from, 1));
    }

    /// <summary>Pieces put one after the other, end to start; at a point where several start, the one furthest to the left.</summary>
    private static List<List<PlaneCurve>> Chain(List<PlaneCurve> pieces)
    {
        var starts = new Dictionary<(long, long), List<int>>();
        static (long, long) Cell(Point2 p) => ((long)Math.Floor(p.X / Join), (long)Math.Floor(p.Y / Join));
        for (int i = 0; i < pieces.Count; i++)
        {
            var key = Cell(pieces[i].Start);
            if (!starts.TryGetValue(key, out var list))
                starts[key] = list = [];
            list.Add(i);
        }
        var used = new bool[pieces.Count];
        var ends = new HashSet<(long, long)>(pieces.Select(p => Cell(p.End)));
        // Open paths from their first piece; closed ones from anywhere.
        bool IsFirst(int i)
        {
            var (x, y) = Cell(pieces[i].Start);
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (ends.Contains((x + dx, y + dy)))
                        return false;
                }
            }
            return true;
        }
        var result = new List<List<PlaneCurve>>();
        foreach (int first in Enumerable.Range(0, pieces.Count).OrderBy(i => IsFirst(i) ? 0 : 1))
        {
            if (used[first])
                continue;
            var path = new List<PlaneCurve> { pieces[first] };
            used[first] = true;
            while (true)
            {
                var end = path[^1].End;
                var direction = path[^1].Direction(1);
                bool isClosed = Point2.Distance(end, path[0].Start) < Join;
                int next = -1;
                double best = double.NegativeInfinity;
                var (x, y) = Cell(end);
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        if (!starts.TryGetValue((x + dx, y + dy), out var list))
                            continue;
                        foreach (int i in list)
                        {
                            if (used[i] && i != first || Point2.Distance(pieces[i].Start, end) >= Join)
                                continue;
                            var to = pieces[i].Direction(0);
                            double turn = Math.Atan2(Point2.Cross(direction, to), Point2.Dot(direction, to));
                            if (turn > Math.PI - 1e-6)
                                turn = -Math.PI; // straight back only when there is nothing else
                            // A nearer end counts more than the direction.
                            double score = turn - 1e4 * Point2.Distance(pieces[i].Start, end);
                            if (score > best)
                                (best, next) = (score, i);
                        }
                    }
                }
                if (next < 0 || next == first || (used[next] && isClosed))
                    break;
                used[next] = true;
                path.Add(pieces[next]);
            }
            result.Add(path);
        }
        return result;
    }

    /// <summary>
    /// Inside corners of a closed path rounded (the tool's centre does not stop in them), where there is room for the radius.
    /// </summary>
    public static List<PlaneCurve> Rounded(List<PlaneCurve> path, double radius)
    {
        if (radius < 1e-6 || path.Count < 2)
            return path;
        var curves = path.ToList();
        var corners = new PlaneCurve?[curves.Count]; // after each curve
        for (int i = 0; i < curves.Count; i++)
        {
            int k = (i + 1) % curves.Count;
            PlaneCurve a = curves[i], b = curves[k];
            Point2 before = a.Direction(1), after = b.Direction(0);
            if (Point2.Cross(before, after) < 0.01 || a.Offset(radius) is not { } besideA || b.Offset(radius) is not { } besideB)
                continue;
            var onA = new List<double>();
            var onB = new List<double>();
            PlaneCurve.Meet(besideA, besideB, onA, onB);
            var centre = onA.Select(besideA.At).OrderBy(p => Point2.Distance(p, a.End))
                .Select(p => (Point2?)p).FirstOrDefault(p => besideB.Distance(p!.Value) < 1e-6);
            if (centre is not { } c)
                continue;
            double ta = a.Nearest(c), tb = b.Nearest(c);
            if (ta < 1e-6 || tb > 1 - 1e-6)
                continue;
            corners[i] = PlaneCurve.Arc(a.At(ta), b.At(tb), c, true);
            curves[i] = a.Part(0, ta);
            curves[k] = b.Part(tb, 1);
        }
        var result = new List<PlaneCurve>();
        for (int i = 0; i < curves.Count; i++)
        {
            result.Add(curves[i]);
            if (corners[i] is { } corner)
                result.Add(corner);
        }
        return result;
    }
}
