using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Parts;

/// <summary>
/// The surface of a part that need not be round, in triangles and in pieces of round faces, in a tree of boxes: how far a place is from it, and
/// where. A round face of a model comes in flat triangles; what they lack of the round is made up for, so that it does not count as a difference.
/// </summary>
internal sealed class PartSurface
{
    /// <summary>Flat faces that meet at less than this are pieces of a round one (the cosine).</summary>
    private static readonly double Smooth = Math.Cos(30.5 * Math.PI / 180);

    private readonly record struct Triangle(Vec3 A, Vec3 B, Vec3 C, Vec3 NormalA, Vec3 NormalB, Vec3 NormalC, bool IsRound);

    /// <summary>A line of the outline, turned round Z by as much on both sides of an angle.</summary>
    private readonly record struct Ring(TurnPoint From, TurnPoint To, double Middle, double Half);

    private readonly record struct Node(Vec3 Low, Vec3 High, int First, int Count, int Right);

    private readonly List<Triangle> _triangles = [];
    private readonly List<Ring> _rings = [];
    private readonly List<(int Triangle, int Ring, int By)> _pieces = [];
    private readonly List<Node> _nodes = [];
    private int[] _order = [];

    private PartSurface()
    {
    }

    /// <summary>The move that cut a piece, −1 for the blank or a model.</summary>
    public int ByOf(int piece) => _pieces[piece].By;

    public bool IsEmpty => _pieces.Count == 0;

    // ---------------------------------------------------------------- what it is made of

    public static PartSurface Of(StlMesh mesh)
    {
        var surface = new PartSurface();
        var normals = new Vec3[mesh.Triangles.Count];
        var weights = new double[mesh.Triangles.Count];
        var around = new Dictionary<(long, long, long), List<(int Triangle, double Angle)>>();
        static (long, long, long) Key(Vec3 p) => ((long)Math.Round(p.X * 1e4), (long)Math.Round(p.Y * 1e4), (long)Math.Round(p.Z * 1e4));
        for (int t = 0; t < normals.Length; t++)
        {
            var (a, b, c) = mesh.Triangles[t];
            var across = Cross(b - a, c - a);
            double size = across.Length;
            if (size < 1e-12)
                continue;
            (normals[t], weights[t]) = (across / size, size);
            foreach (var (p, q, r) in new[] { (a, b, c), (b, c, a), (c, a, b) })
            {
                double angle = Math.Acos(Math.Clamp(Dot(q - p, r - p) / ((q - p).Length * (r - p).Length), -1, 1));
                if (!around.TryGetValue(Key(p), out var there))
                    around[Key(p)] = there = [];
                there.Add((t, angle));
            }
        }
        for (int t = 0; t < normals.Length; t++)
        {
            if (weights[t] == 0)
                continue;
            var (a, b, c) = mesh.Triangles[t];
            bool round = false;
            // Large faces count for more: beside a small round one a flat face stays flat.
            Vec3 Normal(Vec3 p)
            {
                Vec3 sum = default;
                foreach (var (other, angle) in around[Key(p)])
                {
                    double alike = Dot(normals[other], normals[t]);
                    if (alike < Smooth)
                        continue;
                    round |= alike < 1 - 1e-9;
                    sum += normals[other] * (angle * weights[other]);
                }
                return sum / sum.Length;
            }
            surface.Add(new Triangle(a, b, c, Normal(a), Normal(b), Normal(c), round), -1);
        }
        surface.Build();
        return surface;
    }

    /// <param name="patches">The surface that driven tools left, with the pieces of the round faces beside it; null when there is none.</param>
    /// <param name="faces">The round faces.</param>
    /// <param name="whole">Those of them that are there all round.</param>
    public static PartSurface Of(IReadOnlyList<TurnedFace> faces, IReadOnlyList<int> whole, IReadOnlyList<SurfacePatch> patches)
    {
        var surface = new PartSurface();
        foreach (int k in whole)
            surface.Add(new Ring(faces[k].From, faces[k].To, 0, Math.PI), faces[k].By);
        foreach (var patch in patches)
        {
            if (patch.Face >= 0)
            {
                double from = Math.Atan2(patch.A.At.Y, patch.A.At.X), half = Math.IEEERemainder(Math.Atan2(patch.D.At.Y, patch.D.At.X) - from, 2 * Math.PI) / 2;
                // At the axis itself there is no angle: the other end of the patch has it.
                if (RadiusOf(patch.A.At) < 1e-6)
                    (from, half) = (Math.Atan2(patch.B.At.Y, patch.B.At.X), Math.IEEERemainder(Math.Atan2(patch.C.At.Y, patch.C.At.X) - Math.Atan2(patch.B.At.Y, patch.B.At.X), 2 * Math.PI) / 2);
                surface.Add(new Ring(new(patch.A.At.Z, RadiusOf(patch.A.At)), new(patch.B.At.Z, RadiusOf(patch.B.At)), from + half, Math.Abs(half)), patch.By);
                continue;
            }
            surface.Add(new Triangle(patch.A.At, patch.B.At, patch.C.At, default, default, default, false), patch.By);
            surface.Add(new Triangle(patch.A.At, patch.C.At, patch.D.At, default, default, default, false), patch.By);
        }
        surface.Build();
        return surface;
    }

    private void Add(Triangle triangle, int by)
    {
        _pieces.Add((_triangles.Count, -1, by));
        _triangles.Add(triangle);
    }

    private void Add(Ring ring, int by)
    {
        _pieces.Add((-1, _rings.Count, by));
        _rings.Add(ring);
    }

    // ---------------------------------------------------------------- the tree

    private void Build()
    {
        _order = [.. Enumerable.Range(0, _pieces.Count)];
        if (_order.Length == 0)
            return;
        var boxes = new (Vec3 Low, Vec3 High)[_order.Length];
        for (int i = 0; i < boxes.Length; i++)
            boxes[i] = BoxOf(i);
        Split(0, _order.Length);

        int Split(int first, int count)
        {
            var (low, high) = boxes[_order[first]];
            var (least, most) = (low + high, low + high);
            for (int i = first + 1; i < first + count; i++)
            {
                var (l, h) = boxes[_order[i]];
                (low, high, least, most) = (Vec3.Min(low, l), Vec3.Max(high, h), Vec3.Min(least, l + h), Vec3.Max(most, l + h));
            }
            int node = _nodes.Count;
            _nodes.Add(new Node(low, high, first, count, 0));
            var size = most - least;
            if (count <= 4 || Math.Max(size.X, Math.Max(size.Y, size.Z)) < 1e-9)
                return node;
            Func<Vec3, double> along = size.X >= size.Y && size.X >= size.Z ? p => p.X : size.Y >= size.Z ? p => p.Y : p => p.Z;
            double middle = along(least + most) / 2;
            int left = first, right = first + count - 1;
            while (left <= right)
            {
                var (l, h) = boxes[_order[left]];
                if (along(l + h) < middle)
                    left++;
                else
                    (_order[left], _order[right]) = (_order[right--], _order[left]);
            }
            if (left == first || left == first + count)
                left = first + count / 2;
            Split(first, left - first);
            int other = Split(left, first + count - left);
            _nodes[node] = new Node(low, high, first, 0, other);
            return node;
        }
    }

    private (Vec3, Vec3) BoxOf(int piece)
    {
        var (triangle, ring, _) = _pieces[piece];
        if (triangle >= 0)
        {
            var t = _triangles[triangle];
            return (Vec3.Min(t.A, Vec3.Min(t.B, t.C)), Vec3.Max(t.A, Vec3.Max(t.B, t.C)));
        }
        var r = _rings[ring];
        double z0 = Math.Min(r.From.Z, r.To.Z), z1 = Math.Max(r.From.Z, r.To.Z), inner = Math.Min(r.From.R, r.To.R), outer = Math.Max(r.From.R, r.To.R);
        if (r.Half > 0.8)
            return (new(-outer, -outer, z0), new(outer, outer, z1));
        var (low, high) = (new Vec3(double.PositiveInfinity, double.PositiveInfinity, z0), new Vec3(double.NegativeInfinity, double.NegativeInfinity, z1));
        foreach (var (angle, radius) in new[] { (r.Middle - r.Half, inner), (r.Middle + r.Half, inner), (r.Middle - r.Half, outer), (r.Middle + r.Half, outer), (r.Middle, outer / Math.Cos(r.Half)) })
        {
            var p = new Vec3(radius * Math.Cos(angle), radius * Math.Sin(angle), z0);
            (low, high) = (Vec3.Min(low, p), Vec3.Max(high, p with { Z = z1 }));
        }
        return (low, high);
    }

    private static double Away(in Node node, Vec3 p)
    {
        double x = Math.Max(Math.Max(node.Low.X - p.X, p.X - node.High.X), 0), y = Math.Max(Math.Max(node.Low.Y - p.Y, p.Y - node.High.Y), 0),
            z = Math.Max(Math.Max(node.Low.Z - p.Z, p.Z - node.High.Z), 0);
        return x * x + y * y + z * z;
    }

    // ---------------------------------------------------------------- asking it

    /// <summary>The nearest place of the surface, and the piece it is on.</summary>
    public (Vec3 At, int Piece)? Nearest(Vec3 p)
    {
        if (_nodes.Count == 0)
            return null;
        double best = double.PositiveInfinity;
        (Vec3 At, int Piece) found = default;
        Span<(int Node, double Away)> open = stackalloc (int, double)[128];
        int count = 0;
        open[count++] = (0, Away(_nodes[0], p));
        while (count > 0)
        {
            var (index, away) = open[--count];
            if (away >= best)
                continue;
            var node = _nodes[index];
            if (node.Count == 0)
            {
                var (left, right) = ((index + 1, Away(_nodes[index + 1], p)), (node.Right, Away(_nodes[node.Right], p)));
                if (count + 2 > open.Length)
                    continue; // never as deep as this: the halves would have to be a hair wide
                (open[count++], open[count++]) = left.Item2 < right.Item2 ? (right, left) : (left, right);
                continue;
            }
            for (int i = node.First; i < node.First + node.Count; i++)
            {
                int piece = _order[i];
                var at = On(piece, p);
                double off = Square(at - p);
                if (off < best)
                    (best, found) = (off, (at, piece));
            }
        }
        if (_pieces[found.Piece].Triangle is >= 0 and int t && _triangles[t].IsRound)
            found.At = Rounded(_triangles[t], found.At);
        return found;
    }

    private Vec3 On(int piece, Vec3 p)
    {
        var (triangle, ring, _) = _pieces[piece];
        return triangle >= 0 ? OnTriangle(_triangles[triangle], p) : OnRing(_rings[ring], p);
    }

    private static Vec3 OnRing(in Ring ring, Vec3 p)
    {
        double angle = Math.Atan2(p.Y, p.X), off = Math.Clamp(Math.IEEERemainder(angle - ring.Middle, 2 * Math.PI), -ring.Half, ring.Half);
        double turned = ring.Middle + off, radius = RadiusOf(p) * Math.Cos(angle - turned);
        double dz = ring.To.Z - ring.From.Z, dr = ring.To.R - ring.From.R, size = dz * dz + dr * dr;
        double t = size < 1e-18 ? 0 : Math.Clamp(((p.Z - ring.From.Z) * dz + (radius - ring.From.R) * dr) / size, 0, 1), r = ring.From.R + dr * t;
        return new Vec3(r * Math.Cos(turned), r * Math.Sin(turned), ring.From.Z + dz * t);
    }

    /// <summary>The nearest place of a triangle: at a corner, on a side or inside.</summary>
    private static Vec3 OnTriangle(in Triangle t, Vec3 p)
    {
        Vec3 ab = t.B - t.A, ac = t.C - t.A, ap = p - t.A;
        double d1 = Dot(ab, ap), d2 = Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0)
            return t.A;
        var bp = p - t.B;
        double d3 = Dot(ab, bp), d4 = Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3)
            return t.B;
        double vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0)
            return t.A + ab * (d1 - d3 > 0 ? d1 / (d1 - d3) : 0);
        var cp = p - t.C;
        double d5 = Dot(ab, cp), d6 = Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6)
            return t.C;
        double vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0)
            return t.A + ac * (d2 - d6 > 0 ? d2 / (d2 - d6) : 0);
        double va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
            return t.B + (t.C - t.B) * ((d4 - d3) + (d5 - d6) > 0 ? (d4 - d3) / ((d4 - d3) + (d5 - d6)) : 0);
        double all = va + vb + vc;
        return all > 0 ? t.A + ab * (vb / all) + ac * (vc / all) : t.A;
    }

    /// <summary>A place of a flat piece moved out to the round face it stands for: half of the way to the planes across the normals at its corners.</summary>
    private static Vec3 Rounded(in Triangle t, Vec3 at)
    {
        Vec3 ab = t.B - t.A, ac = t.C - t.A, ap = at - t.A;
        double bb = Dot(ab, ab), bc = Dot(ab, ac), cc = Dot(ac, ac), pb = Dot(ap, ab), pc = Dot(ap, ac), det = bb * cc - bc * bc;
        if (det <= 1e-18 * bb * cc)
            return at;
        double v = (pb * cc - pc * bc) / det, w = (pc * bb - pb * bc) / det, u = 1 - v - w;
        var lift = t.NormalA * (u * Dot(at - t.A, t.NormalA)) + t.NormalB * (v * Dot(at - t.B, t.NormalB)) + t.NormalC * (w * Dot(at - t.C, t.NormalC));
        return at - lift * 0.5;
    }

    /// <summary>Whether a place is inside a model. Three ways out are tried: a gap between two triangles must not decide it.</summary>
    public bool Holds(Vec3 p)
    {
        int inside = 0;
        foreach (var way in Ways)
            inside += Crossings(p, way) & 1;
        return inside >= 2;
    }

    private static readonly Vec3[] Ways = [new(0.8017, 0.5511, 0.2313), new(-0.4133, 0.7719, 0.4831), new(-0.1771, -0.6237, 0.7613)];

    private int Crossings(Vec3 p, Vec3 way)
    {
        if (_nodes.Count == 0)
            return 0;
        int crossings = 0, count = 0;
        Span<int> open = stackalloc int[128];
        open[count++] = 0;
        while (count > 0)
        {
            int index = open[--count];
            var node = _nodes[index];
            if (!Meets(node, p, way))
                continue;
            if (node.Count == 0)
            {
                if (count + 2 <= open.Length)
                    (open[count++], open[count++]) = (index + 1, node.Right);
                continue;
            }
            for (int i = node.First; i < node.First + node.Count; i++)
            {
                if (_pieces[_order[i]].Triangle is >= 0 and int t && Meets(_triangles[t], p, way))
                    crossings++;
            }
        }
        return crossings;
    }

    private static bool Meets(in Node node, Vec3 p, Vec3 way)
    {
        double from = 0, to = double.PositiveInfinity;
        foreach (var (at, along, low, high) in (ReadOnlySpan<(double, double, double, double)>)[(p.X, way.X, node.Low.X, node.High.X), (p.Y, way.Y, node.Low.Y, node.High.Y), (p.Z, way.Z, node.Low.Z, node.High.Z)])
        {
            double a = (low - at) / along, b = (high - at) / along;
            from = Math.Max(from, Math.Min(a, b));
            to = Math.Min(to, Math.Max(a, b));
        }
        return from <= to + 1e-9;
    }

    private static bool Meets(in Triangle t, Vec3 p, Vec3 way)
    {
        Vec3 ab = t.B - t.A, ac = t.C - t.A, h = Cross(way, ac), s = p - t.A;
        double det = Dot(ab, h);
        if (Math.Abs(det) < 1e-15)
            return false;
        double u = Dot(s, h) / det;
        if (u is < 0 or > 1)
            return false;
        var q = Cross(s, ab);
        double v = Dot(way, q) / det;
        return v >= 0 && u + v <= 1 && Dot(ac, q) / det > 0;
    }

    /// <summary>Places all over the surface, about so far from each other, with the piece that each is on.</summary>
    public IEnumerable<(Vec3 At, int Piece)> Places(double spacing)
    {
        for (int i = 0; i < _pieces.Count; i++)
        {
            var (triangle, ring, _) = _pieces[i];
            if (triangle >= 0)
            {
                var t = _triangles[triangle];
                double a = (t.B - t.A).Length, b = (t.C - t.A).Length, c = (t.C - t.B).Length;
                int parts = (int)Math.Clamp(Math.Ceiling(Math.Max(a, Math.Max(b, c)) / spacing), 1, 400);
                if (Cross(t.B - t.A, t.C - t.A).Length < 0.2 * spacing * spacing)
                {
                    // Small ones, by the thousand, are looked at now and then; long and thin ones along their length.
                    if (parts == 1 && i % 4 != 0)
                        continue;
                    for (int k = 0; k < parts; k++)
                    {
                        var (u, v) = a >= b && a >= c ? ((k + 0.5) / parts * 0.9 + 0.05, 0.05) : b >= c ? (0.05, (k + 0.5) / parts * 0.9 + 0.05) : ((k + 0.5) / parts * 0.95, 0.95 - (k + 0.5) / parts * 0.95);
                        yield return (Lifted(t, t.A + (t.B - t.A) * u + (t.C - t.A) * v), i);
                    }
                    continue;
                }
                for (int j = 0; j < parts; j++)
                {
                    for (int k = 0; j + k < parts; k++)
                        yield return (Lifted(t, t.A + (t.B - t.A) * ((j + 1.0 / 3) / parts) + (t.C - t.A) * ((k + 1.0 / 3) / parts)), i);
                }
                continue;
            }
            var r = _rings[ring];
            double length = Math.Sqrt((r.To.Z - r.From.Z) * (r.To.Z - r.From.Z) + (r.To.R - r.From.R) * (r.To.R - r.From.R));
            int along = (int)Math.Clamp(Math.Ceiling(length / spacing), 1, 1000);
            for (int k = 0; k < along; k++)
            {
                double at = (k + 0.5) / along, radius = r.From.R + (r.To.R - r.From.R) * at, z = r.From.Z + (r.To.Z - r.From.Z) * at;
                int round = (int)Math.Clamp(Math.Ceiling(2 * r.Half * radius / spacing), 1, 1000);
                for (int s = 0; s < round; s++)
                {
                    double angle = r.Middle - r.Half + 2 * r.Half * (s + 0.5) / round;
                    yield return (new Vec3(radius * Math.Cos(angle), radius * Math.Sin(angle), z), i);
                }
            }
        }

        static Vec3 Lifted(in Triangle t, Vec3 at) => t.IsRound ? Rounded(t, at) : at;
    }

    internal static double RadiusOf(Vec3 p) => Math.Sqrt(p.X * p.X + p.Y * p.Y);

    internal static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    internal static Vec3 Cross(Vec3 a, Vec3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    private static double Square(Vec3 v) => Dot(v, v);
}
