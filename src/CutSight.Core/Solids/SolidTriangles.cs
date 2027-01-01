using CutSight.Core.Geometry;

namespace CutSight.Core.Solids;

/// <summary>A closed surface as triangles that share their corners, each counterclockwise seen from outside.</summary>
public sealed record SolidTriangles(IReadOnlyList<Vec3> Points, IReadOnlyList<(int A, int B, int C)> Triangles)
{
    internal static SolidTriangles Of(IEnumerable<(int A, int B, int C)> triangles, Func<int, Vec3> at)
    {
        var points = new List<Vec3>();
        var numbers = new Dictionary<int, int>();
        int Number(int corner)
        {
            if (!numbers.TryGetValue(corner, out int number))
            {
                numbers[corner] = number = points.Count;
                points.Add(at(corner));
            }
            return number;
        }
        return new(points, [.. triangles.Select(t => (Number(t.A), Number(t.B), Number(t.C)))]);
    }

    public double Volume => Triangles.Sum(t => Vec3.Dot(Points[t.A], Vec3.Cross(Points[t.B], Points[t.C]))) / 6;

    /// <summary>Whether each side of a triangle is that of one other, the other way round.</summary>
    public bool IsClosed
    {
        get
        {
            var open = new HashSet<(int, int)>();
            foreach (var (a, b, c) in Triangles)
            {
                foreach (var side in new[] { (a, b), (b, c), (c, a) })
                {
                    if (!open.Remove((side.Item2, side.Item1)) && !open.Add(side))
                        return false;
                }
            }
            return open.Count == 0;
        }
    }

    /// <summary>Flatter than this, a triangle is only a line once it is written with the digits of an STL, mm.</summary>
    private const double Line = 2e-5;

    /// <summary>So far into the material goes each of two parts that touch along a line, mm.</summary>
    private const double Apart = 0.001;

    /// <summary>
    /// The same surface as programs that read only places want it, and not numbers of corners: no side belongs to more than two triangles, two
    /// triangles back to back are gone, and so are those that are only a line. The places are those that an STL can hold.
    /// </summary>
    internal SolidTriangles Tidy(CancellationToken cancel)
    {
        var points = new List<Vec3>();
        var numbers = new Dictionary<Vec3, int>();
        var own = new int[Points.Count];
        for (int k = 0; k < own.Length; k++)
        {
            var at = Held(Points[k]);
            if (!numbers.TryGetValue(at, out own[k]))
            {
                numbers[at] = own[k] = points.Count;
                points.Add(at);
            }
        }
        var left = new Dictionary<(int, int, int), int>(); // how many more of each one way round than the other way
        foreach (var (a, b, c) in Triangles)
        {
            var (p, q, r) = (own[a], own[b], own[c]);
            if (p == q || q == r || r == p)
                continue;
            var t = p < q && p < r ? (p, q, r) : q < r ? (q, r, p) : (r, p, q);
            var back = (t.Item1, t.Item3, t.Item2);
            if (!left.Remove(back, out int others))
                left[t] = left.GetValueOrDefault(t) + 1;
            else if (others > 1)
                left[back] = others - 1;
        }
        cancel.ThrowIfCancellationRequested();
        var mesh = new SolidMesh(points, [.. left.SelectMany(t => Enumerable.Repeat(t.Key, t.Value)).SelectMany(t => new[] { t.Item1, t.Item2, t.Item3 })]);
        if (!mesh.IsClosed)
            return this;
        for (int round = 0; round < 8 && TurnLines(mesh); round++)
            cancel.ThrowIfCancellationRequested();
        return new(points, MoveApart(mesh));
    }

    private static Vec3 Held(Vec3 p) => new((float)p.X, (float)p.Y, (float)p.Z);

    /// <summary>A triangle that is only a line shares its corner in the middle with the one over its long side.</summary>
    private static bool TurnLines(SolidMesh mesh)
    {
        bool any = false;
        var (corners, over) = (mesh.Corners, mesh.Over);
        for (int t = 0; t < mesh.Count; t++)
        {
            int k = 3 * t;
            for (int n = 3 * t + 1; n < 3 * t + 3; n++)
            {
                if (LengthOf(n) > LengthOf(k))
                    k = n;
            }
            if (2 * mesh.AreaOf(t) > Line * LengthOf(k))
                continue;
            int o = over[k], other = o / 3;
            var (c, d) = (corners[SolidMesh.Last(k)], corners[SolidMesh.Last(o)]);
            // Not when there is a line between the two already.
            bool there = c == d;
            int at = SolidMesh.Last(k);
            do
            {
                there |= corners[SolidMesh.Next(at)] == d;
                at = mesh.Round(at);
            }
            while (at != SolidMesh.Last(k));
            if (there || Math.Min(Flat(corners[k], d, c), Flat(d, corners[SolidMesh.Next(k)], c)) <= Math.Min(Line, Flat(corners[k], corners[SolidMesh.Next(k)], c)))
                continue;
            // k: a to b with c, o: b to a with d; they become a d c and d b c.
            var (ca, bc, ad, db) = (over[SolidMesh.Last(k)], over[SolidMesh.Next(k)], over[SolidMesh.Next(o)], over[SolidMesh.Last(o)]);
            var (a, b) = (corners[k], corners[SolidMesh.Next(k)]);
            (corners[3 * t], corners[3 * t + 1], corners[3 * t + 2]) = (a, d, c);
            (corners[3 * other], corners[3 * other + 1], corners[3 * other + 2]) = (d, b, c);
            Join(3 * t, ad);
            Join(3 * t + 1, 3 * other + 2);
            Join(3 * t + 2, ca);
            Join(3 * other, db);
            Join(3 * other + 1, bc);
            any = true;
        }
        return any;

        double LengthOf(int side) => Vec3.Distance(mesh.Points[corners[side]], mesh.Points[corners[SolidMesh.Next(side)]]);

        void Join(int one, int two) => (over[one], over[two]) = (two, one);

        double Flat(int a, int b, int c)
        {
            var (p, q, r) = (mesh.Points[a], mesh.Points[b], mesh.Points[c]);
            return Vec3.Cross(q - p, r - p).Length / Math.Max(Vec3.Distance(p, q), Math.Max(Vec3.Distance(q, r), Vec3.Distance(r, p)));
        }
    }

    /// <summary>Two parts that touch along a line have the same side twice: each gets its own, a little inside of it.</summary>
    private static List<(int A, int B, int C)> MoveApart(SolidMesh mesh)
    {
        var (points, corners, over) = (mesh.Points, mesh.Corners, mesh.Over);
        var used = new Dictionary<(Vec3, Vec3), List<int>>();
        for (int k = 0; k < corners.Length; k++)
        {
            if (over[k] < k)
                continue;
            var (a, b) = (points[corners[k]], points[corners[SolidMesh.Next(k)]]);
            var key = (a.X, a.Y, a.Z).CompareTo((b.X, b.Y, b.Z)) < 0 ? (a, b) : (b, a);
            if (!used.TryGetValue(key, out var list))
                used[key] = list = [];
            list.Add(k);
        }
        var sides = used.Values.Where(l => l.Count > 1).SelectMany(l => l).ToList();
        if (sides.Count == 0)
            return [.. Enumerable.Range(0, mesh.Count).Select(t => (corners[3 * t], corners[3 * t + 1], corners[3 * t + 2]))];
        // A corner in the middle of each such side, moved into its own material.
        var middle = new Dictionary<int, int>();
        int before = points.Count;
        foreach (int k in sides)
        {
            var (a, b) = (points[corners[k]], points[corners[SolidMesh.Next(k)]]);
            var inwards = (mesh.NormalOf(k / 3) + mesh.NormalOf(over[k] / 3)).Unit();
            middle[k] = middle[over[k]] = points.Count;
            points.Add(Held((a + b) * 0.5 - inwards * Apart));
        }
        var found = new List<(int A, int B, int C)>(mesh.Count + 2 * sides.Count);
        for (int t = 0; t < mesh.Count; t++)
        {
            var round = new List<int>(6);
            for (int k = 3 * t; k < 3 * t + 3; k++)
            {
                round.Add(corners[k]);
                if (middle.TryGetValue(k, out int m))
                    round.Add(m);
            }
            // From a corner in the middle of a side, so that no triangle is only a line.
            int from = Math.Max(round.FindIndex(c => c >= before), 0);
            for (int k = 1; k < round.Count - 1; k++)
                found.Add((round[from], round[(from + k) % round.Count], round[(from + k + 1) % round.Count]));
        }
        return found;
    }
}
