using CutSight.Core.Geometry;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>
/// The shape of a fixture as it is, not on a grid: how large everything else on the table is changes nothing about a clamp.
/// Its triangles are kept in a tree of boxes, so that only those near a tool are looked at.
/// For an upright tool the fixture is solid from its lowest point up to its top, which suits jaws and clamps.
/// </summary>
internal sealed class FixtureSolid
{
    private readonly record struct Face(Vec3 A, Vec3 B, Vec3 C, int Index, bool Upright)
    {
        public double Top => Math.Max(A.Z, Math.Max(B.Z, C.Z));
        public double Bottom => Math.Min(A.Z, Math.Min(B.Z, C.Z));
    }

    /// <summary>A box round some triangles: two more boxes (the one after it and <paramref name="Second"/>), or the triangles themselves.</summary>
    private readonly record struct Node(Bounds3 Box, int First, int Count, int Second);

    private const int FacesPerNode = 4;

    private readonly Face[] _faces;
    private readonly List<Node> _nodes = [];

    public FixtureSolid(StlMesh mesh)
    {
        Bounds = mesh.Bounds;
        _faces = new Face[mesh.Triangles.Count];
        for (int k = 0; k < _faces.Length; k++)
        {
            var (a, b, c) = mesh.Triangles[k];
            double area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
            _faces[k] = new Face(a, b, c, k, Math.Abs(area) < 1e-12);
        }
        if (_faces.Length > 0)
            Divide(0, _faces.Length);
    }

    public Bounds3 Bounds { get; }

    private int Divide(int first, int count)
    {
        var box = Bounds3.Empty;
        for (int k = first; k < first + count; k++)
            box = box.Include(_faces[k].A).Include(_faces[k].B).Include(_faces[k].C);
        int at = _nodes.Count;
        _nodes.Add(new Node(box, first, count, -1));
        if (count <= FacesPerNode)
            return at;
        var size = box.Max - box.Min;
        var some = _faces.AsSpan(first, count);
        if (size.X >= size.Y && size.X >= size.Z)
            some.Sort(static (p, q) => (p.A.X + p.B.X + p.C.X).CompareTo(q.A.X + q.B.X + q.C.X));
        else if (size.Y >= size.Z)
            some.Sort(static (p, q) => (p.A.Y + p.B.Y + p.C.Y).CompareTo(q.A.Y + q.B.Y + q.C.Y));
        else
            some.Sort(static (p, q) => (p.A.Z + p.B.Z + p.C.Z).CompareTo(q.A.Z + q.B.Z + q.C.Z));
        Divide(first, count / 2);
        int second = Divide(first + count / 2, count - count / 2);
        _nodes[at] = new Node(box, first, 0, second);
        return at;
    }

    /// <summary>How deep the fixture stands in an upright tool with its tip here, along its axis, and which part it meets; null when it is clear.</summary>
    /// <param name="met">Gets the triangles that stand in the tool.</param>
    public (double Depth, ToolPart Part)? Deepest(ToolReach tool, Vec3 tip, HashSet<int>? met)
    {
        (double Depth, ToolPart Part)? best = null;
        Span<int> open = stackalloc int[64];
        int n = 0;
        open[n++] = 0;
        while (n > 0)
        {
            int at = open[--n];
            var node = _nodes[at];
            if (!tool.CouldMeet(Beside(node.Box, tip), node.Box.Max.Z - tip.Z))
                continue;
            if (node.Count == 0)
            {
                open[n++] = node.Second;
                open[n++] = at + 1;
                continue;
            }
            for (int k = node.First; k < node.First + node.Count; k++)
            {
                ref readonly var face = ref _faces[k];
                if (face.Upright || tool.Meets(face.A - tip, face.B - tip, face.C - tip) is not var (depth, part))
                    continue;
                met?.Add(face.Index);
                if (best is null || depth > best.Value.Depth)
                    best = (depth, part);
            }
        }
        return best;
    }

    /// <summary>
    /// How far an upright tool with its tip here is from the fixture, and which part of it is nearest; 0 when they touch.
    /// On a slope it is right to within <see cref="Fine"/>.
    /// </summary>
    public (double Distance, ToolPart Part) Away(ToolReach tool, Vec3 tip)
    {
        var nearest = (Distance: double.PositiveInfinity, Part: ToolPart.Cutter);
        Span<(int Node, double Least)> open = stackalloc (int, double)[64];
        int n = 0;
        open[n++] = (0, 0);
        while (n > 0 && nearest.Distance > 0)
        {
            var (at, least) = open[--n];
            if (least >= nearest.Distance)
                continue;
            var node = _nodes[at];
            if (node.Count == 0)
            {
                // The nearer of the two is looked at first.
                double a = Least(at + 1), b = Least(node.Second);
                open[n++] = a <= b ? (node.Second, b) : (at + 1, a);
                open[n++] = a <= b ? (at + 1, a) : (node.Second, b);
                continue;
            }
            for (int k = node.First; k < node.First + node.Count; k++)
            {
                ref readonly var face = ref _faces[k];
                if (!face.Upright)
                    Nearer(tool, face.A - tip, face.B - tip, face.C - tip, ref nearest, 0);
            }
        }
        return nearest;

        double Least(int node) => tool.Away(Beside(_nodes[node].Box, tip), _nodes[node].Box.Max.Z - tip.Z).Distance;
    }

    /// <summary>How exactly a distance to a slope is found, mm.</summary>
    public const double Fine = 0.005;

    private static void Nearer(ToolReach tool, Vec3 a, Vec3 b, Vec3 c, ref (double Distance, ToolPart Part) nearest, int depth)
    {
        var (x, y) = NearestTo(a, b, c);
        double beside = Math.Sqrt(x * x + y * y), top = Math.Max(a.Z, Math.Max(b.Z, c.Z)), bottom = Math.Min(a.Z, Math.Min(b.Z, c.Z));
        var (least, part) = tool.Away(beside, top);
        if (least >= nearest.Distance - (top - bottom > 1e-9 ? Fine : 0))
            return;
        if (top - bottom <= 2 * Fine || depth >= 24)
        {
            nearest = (least, part);
            return;
        }
        // A slope: what is nearest may be lower than its top. It is halved where it is longest.
        double ab = (b - a).Length, bc = (c - b).Length, ca = (a - c).Length;
        if (bc >= ab && bc >= ca)
            (a, b, c) = (b, c, a);
        else if (ca >= ab)
            (a, b, c) = (c, a, b);
        var middle = Vec3.Lerp(a, b, 0.5);
        Nearer(tool, a, middle, c, ref nearest, depth + 1);
        Nearer(tool, middle, b, c, ref nearest, depth + 1);
    }

    /// <summary>
    /// How far a straight line, a wire, is from the fixture itself: 0 when it goes through it. It meets the fixture at the height where
    /// that is, and goes on past the faces of the part as straight as between them.
    /// </summary>
    /// <param name="from">The line at the bottom of the fixture.</param>
    /// <param name="to">The line at its top.</param>
    /// <param name="within">Gives all triangles this near.</param>
    public double AwayFromLine(Vec3 from, Vec3 to, double within, HashSet<int>? met)
    {
        double nearest = double.PositiveInfinity;
        var way = to - from;
        double height = way.Z, length = way.Length, upright = height / length;
        var along = way * (1 / length);
        Span<int> open = stackalloc int[64];
        int n = 0;
        open[n++] = 0;
        while (n > 0)
        {
            int at = open[--n];
            var node = _nodes[at];
            // Beside the box at its own heights; square to the line it is a little less.
            Vec3 p = from + way * ((node.Box.Min.Z - from.Z) / height), q = from + way * ((node.Box.Max.Z - from.Z) / height);
            double dx = Math.Max(0, Math.Max(node.Box.Min.X - Math.Max(p.X, q.X), Math.Min(p.X, q.X) - node.Box.Max.X));
            double dy = Math.Max(0, Math.Max(node.Box.Min.Y - Math.Max(p.Y, q.Y), Math.Min(p.Y, q.Y) - node.Box.Max.Y));
            if (Math.Sqrt(dx * dx + dy * dy) * upright > (met is null ? nearest : Math.Max(nearest, within)))
                continue;
            if (node.Count == 0)
            {
                open[n++] = node.Second;
                open[n++] = at + 1;
                continue;
            }
            for (int k = node.First; k < node.First + node.Count; k++)
            {
                ref readonly var face = ref _faces[k];
                double distance = LineToFace(from, along, face.A, face.B, face.C);
                nearest = Math.Min(nearest, distance);
                if (distance < within)
                    met?.Add(face.Index);
            }
        }
        return nearest;
    }

    private static double LineToFace(Vec3 from, Vec3 along, Vec3 a, Vec3 b, Vec3 c)
    {
        // Seen along the line: whether it goes through the triangle is on which side of it the three edges pass.
        double ab = Side(a, b), bc = Side(b, c), ca = Side(c, a);
        if ((ab > 0 && bc > 0 && ca > 0) || (ab < 0 && bc < 0 && ca < 0))
            return 0;
        return Math.Min(Edge(a, b), Math.Min(Edge(b, c), Edge(c, a)));

        double Side(Vec3 p, Vec3 q)
        {
            var (u, v) = (p - from, q - from);
            return along.X * (u.Y * v.Z - u.Z * v.Y) + along.Y * (u.Z * v.X - u.X * v.Z) + along.Z * (u.X * v.Y - u.Y * v.X);
        }

        double Edge(Vec3 p, Vec3 q)
        {
            // Both without their part along the line: then it is a point against a stretch.
            var u = Across(p - from);
            var v = Across(q - from) - u;
            double square = Dot(v, v), t = square < 1e-24 ? 0 : Math.Clamp(-Dot(u, v) / square, 0, 1);
            return (u + v * t).Length;
        }

        Vec3 Across(Vec3 p) => p - along * Dot(p, along);
    }

    private static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    /// <summary>
    /// The corners of the fixture's top in a square seen from above, a hair inside its outline: with them a tool that leans is held against
    /// the edges of the fixture where they are, not only against the middle of a cell.
    /// </summary>
    public List<(double X, double Y, double Z, int Index)> CornersIn(double x0, double y0, double x1, double y1)
    {
        const double inside = 0.03;
        var corners = new List<(double, double, double, int)>();
        var shape = new List<Vec3>(8);
        var cut = new List<Vec3>(8);
        var open = new Stack<int>([0]);
        while (open.TryPop(out int at))
        {
            var node = _nodes[at];
            if (node.Box.Max.X < x0 || node.Box.Min.X > x1 || node.Box.Max.Y < y0 || node.Box.Min.Y > y1)
                continue;
            if (node.Count == 0)
            {
                open.Push(node.Second);
                open.Push(at + 1);
                continue;
            }
            for (int k = node.First; k < node.First + node.Count; k++)
            {
                var face = _faces[k];
                if (face.Upright)
                    continue;
                shape.Clear();
                shape.AddRange([face.A, face.B, face.C]);
                Clip(p => p.X - x0);
                Clip(p => x1 - p.X);
                Clip(p => p.Y - y0);
                Clip(p => y1 - p.Y);
                if (shape.Count < 3)
                    continue;
                var middle = shape.Aggregate((a, b) => a + b) * (1.0 / shape.Count);
                foreach (var p in shape)
                {
                    var to = middle - p;
                    double length = Math.Sqrt(to.X * to.X + to.Y * to.Y);
                    var corner = length < 1e-9 ? p : p + to * Math.Min(1, inside / length);
                    corners.Add((corner.X, corner.Y, corner.Z, face.Index));
                }
            }
        }
        return corners;

        void Clip(Func<Vec3, double> within)
        {
            cut.Clear();
            for (int k = 0; k < shape.Count; k++)
            {
                var (p, q) = (shape[k], shape[(k + 1) % shape.Count]);
                double a = within(p), b = within(q);
                if (a >= 0)
                    cut.Add(p);
                if (a >= 0 != b >= 0)
                    cut.Add(Vec3.Lerp(p, q, a / (a - b)));
            }
            (shape, cut) = (cut, shape);
        }
    }

    /// <summary>The triangle that is the top at a place, or -1.</summary>
    public int TopAt(double x, double y)
    {
        double top = double.NegativeInfinity;
        int index = -1;
        var open = new Stack<int>([0]);
        while (open.TryPop(out int at))
        {
            var node = _nodes[at];
            if (x < node.Box.Min.X || x > node.Box.Max.X || y < node.Box.Min.Y || y > node.Box.Max.Y || node.Box.Max.Z <= top)
                continue;
            if (node.Count == 0)
            {
                open.Push(node.Second);
                open.Push(at + 1);
                continue;
            }
            for (int k = node.First; k < node.First + node.Count; k++)
            {
                var (a, b, c, own, upright) = _faces[k];
                if (upright)
                    continue;
                double area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
                double wa = ((b.X - x) * (c.Y - y) - (c.X - x) * (b.Y - y)) / area, wb = ((c.X - x) * (a.Y - y) - (a.X - x) * (c.Y - y)) / area, wc = 1 - wa - wb;
                double z = wa * a.Z + wb * b.Z + wc * c.Z;
                if (wa >= -1e-9 && wb >= -1e-9 && wc >= -1e-9 && z > top)
                    (top, index) = (z, own);
            }
        }
        return index;
    }

    private static double Beside(in Bounds3 box, Vec3 tip)
    {
        double dx = Math.Max(0, Math.Max(box.Min.X - tip.X, tip.X - box.Max.X)), dy = Math.Max(0, Math.Max(box.Min.Y - tip.Y, tip.Y - box.Max.Y));
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>The point of a triangle seen from above that is nearest to the axis at 0, 0.</summary>
    internal static (double X, double Y) NearestTo(Vec3 a, Vec3 b, Vec3 c)
    {
        double ab = a.X * b.Y - a.Y * b.X, bc = b.X * c.Y - b.Y * c.X, ca = c.X * a.Y - c.Y * a.X;
        if ((ab >= 0 && bc >= 0 && ca >= 0) || (ab <= 0 && bc <= 0 && ca <= 0))
            return (0, 0);
        var best = On(a, b);
        foreach (var other in (ReadOnlySpan<(double X, double Y)>)[On(b, c), On(c, a)])
        {
            if (other.X * other.X + other.Y * other.Y < best.X * best.X + best.Y * best.Y)
                best = other;
        }
        return best;

        static (double X, double Y) On(Vec3 p, Vec3 q)
        {
            double dx = q.X - p.X, dy = q.Y - p.Y, square = dx * dx + dy * dy;
            double t = square < 1e-24 ? 0 : Math.Clamp(-(p.X * dx + p.Y * dy) / square, 0, 1);
            return (p.X + t * dx, p.Y + t * dy);
        }
    }
}

/// <summary>An upright tool with its holder as seen from below: for a distance from its axis, the lowest height above the tip where it reaches out that far.</summary>
internal sealed class ToolReach
{
    /// <summary>Less than this into the tool from the side (mm) is touching it: a tool goes along a jaw, and an arc is not quite round.</summary>
    public const double Side = MaterialSimulation.CollisionTolerance;

    /// <summary>The same along its axis.</summary>
    public const double Along = 0.01;

    /// <summary>A ring of the tool from one radius to a larger one, and how high its lower side is there.</summary>
    private readonly record struct Ring(double From, double To, double Low, double High, ToolPart Part)
    {
        public double Slope => To - From > 1e-12 ? (High - Low) / (To - From) : 0;
    }

    private readonly List<ProfilePoint> _profile;
    private readonly List<Ring> _rings = []; // a little less wide than the tool: what only touches it is outside

    public ToolReach(ToolDefinition tool, bool nose)
    {
        _profile = [.. tool.Profile(24).OrderBy(p => p.Z)];
        if (nose && tool.Nose is var (radius, bottom))
            _profile.AddRange([new(0, bottom, ToolPart.Spindle), new(radius, bottom, ToolPart.Spindle), new(radius, bottom + 100, ToolPart.Spindle)]);
        MaxRadius = _profile.Count == 0 ? tool.Diameter / 2 : _profile.Max(p => p.Radius);
        double reached = 0, side = Math.Min(Side, tool.Diameter / 8);
        for (int k = 0; k < _profile.Count; k++)
        {
            var b = _profile[k];
            if (b.Radius <= reached && k > 0)
                continue;
            var a = k == 0 ? b with { Radius = 0 } : _profile[k - 1];
            double low = b.Radius - a.Radius > 1e-12 ? a.Z + Math.Clamp((reached - a.Radius) / (b.Radius - a.Radius), 0, 1) * (b.Z - a.Z) : a.Z;
            _rings.Add(new Ring(Math.Max(0, reached - side), Math.Max(0, b.Radius - side), low, b.Z, b.Part));
            reached = b.Radius;
        }
    }

    public double MaxRadius { get; }

    /// <summary>Whether something that comes this near to the axis and this high above the tip can stand in the tool.</summary>
    public bool CouldMeet(double beside, double high) => LowestAt(beside) is var (z, _) && high - z > Along;

    private (double Z, ToolPart Part)? LowestAt(double distance)
    {
        foreach (var ring in _rings)
        {
            if (ring.To >= distance - 1e-9)
                return (ring.Low + ring.Slope * Math.Max(0, distance - ring.From), ring.Part);
        }
        return null;
    }

    /// <summary>How deep a triangle, with all that is under it, stands in the tool; its corners are given from the tip. Null when it is clear.</summary>
    public (double Depth, ToolPart Part)? Meets(Vec3 a, Vec3 b, Vec3 c)
    {
        double top = Math.Max(a.Z, Math.Max(b.Z, c.Z)), bottom = Math.Min(a.Z, Math.Min(b.Z, c.Z));
        var (x, y) = FixtureSolid.NearestTo(a, b, c);
        if (!CouldMeet(Math.Sqrt(x * x + y * y), top))
            return null;
        (double Depth, ToolPart Part)? best = null;
        double area = 0, gx = 0, gy = 0;
        if (top - bottom < 1e-9)
        {
            Look(x, y);
            return best;
        }

        // A slope: deepest at a corner, along an edge, or uphill from the axis, where a ring of the tool begins or ends.
        area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
        gx = ((b.Z - a.Z) * (c.Y - a.Y) - (c.Z - a.Z) * (b.Y - a.Y)) / area;
        gy = ((c.Z - a.Z) * (b.X - a.X) - (b.Z - a.Z) * (c.X - a.X)) / area;
        double steep = Math.Sqrt(gx * gx + gy * gy);
        Look(x, y);
        Look(a.X, a.Y);
        Look(b.X, b.Y);
        Look(c.X, c.Y);
        LookInside(0, 0);
        foreach (var ring in _rings)
        {
            LookInside(gx / steep * ring.From, gy / steep * ring.From);
            LookInside(gx / steep * ring.To, gy / steep * ring.To);
        }
        LookAlong(a, b);
        LookAlong(b, c);
        LookAlong(c, a);
        return best;

        void LookAlong(Vec3 p, Vec3 q)
        {
            double dx = q.X - p.X, dy = q.Y - p.Y, length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1e-12)
                return;
            (dx, dy) = (dx / length, dy / length);
            double foot = -(p.X * dx + p.Y * dy), away = Math.Abs(p.X * dy - p.Y * dx), rise = (q.Z - p.Z) / length;
            foreach (var ring in _rings)
            {
                At(ring.From);
                At(ring.To);
                // On a cone or a ball it can be deepest in between: where the edge rises as steeply as the tool.
                double slope = ring.Slope;
                if (slope > Math.Abs(rise))
                    At(Math.Sqrt(away * away + Math.Pow(rise * away, 2) / (slope * slope - rise * rise)));
            }

            void At(double radius)
            {
                if (radius < away)
                    return;
                double w = Math.Sqrt(radius * radius - away * away);
                foreach (double t in (ReadOnlySpan<double>)[foot - w, foot + w])
                {
                    if (t >= 0 && t <= length)
                        Look(p.X + dx * t, p.Y + dy * t);
                }
            }
        }

        void LookInside(double u, double v)
        {
            double wa = ((b.X - u) * (c.Y - v) - (c.X - u) * (b.Y - v)) / area, wb = ((c.X - u) * (a.Y - v) - (a.X - u) * (c.Y - v)) / area;
            if (wa >= 0 && wb >= 0 && wa + wb <= 1)
                Look(u, v);
        }

        void Look(double u, double v)
        {
            if (LowestAt(Math.Sqrt(u * u + v * v)) is not var (z, part))
                return;
            double depth = Math.Clamp(a.Z + gx * (u - a.X) + gy * (v - a.Y), bottom, top) - z;
            if (depth > Along && (best is null || depth > best.Value.Depth))
                best = (depth, part);
        }
    }

    /// <summary>How far the tool is from a column that comes this near to its axis and this high above its tip; 0 when it stands in the tool.</summary>
    public (double Distance, ToolPart Part) Away(double beside, double high)
    {
        double nearest = double.PositiveInfinity;
        var part = ToolPart.Cutter;
        for (int k = 0; k < _profile.Count; k++)
        {
            Take(_profile[k].Radius, _profile[k].Z, _profile[k].Part);
            if (k == 0)
                continue;
            // Between two points of the profile: where it passes the height of the column, and nearest to its edge.
            var (a, b) = (_profile[k - 1], _profile[k]);
            double r = b.Radius - a.Radius, z = b.Z - a.Z, squared = r * r + z * z;
            if (squared < 1e-18)
                continue;
            At(z != 0 ? (high - a.Z) / z : 0);
            At(((beside - a.Radius) * r + (high - a.Z) * z) / squared);

            void At(double t)
            {
                if (t > 0 && t < 1)
                    Take(a.Radius + t * r, a.Z + t * z, b.Part);
            }
        }
        return (nearest, part);

        void Take(double radius, double z, ToolPart of)
        {
            double side = Math.Max(0, beside - radius), over = Math.Max(0, z - high), d = Math.Sqrt(side * side + over * over);
            if (d < nearest)
                (nearest, part) = (d, of);
        }
    }
}
