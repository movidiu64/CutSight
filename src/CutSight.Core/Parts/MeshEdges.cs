using CutSight.Core.Geometry;

namespace CutSight.Core.Parts;

/// <summary>The edges of a model, to draw it with lines only: where two of its faces meet at an angle, and where a face ends.</summary>
public static class MeshEdges
{
    /// <summary>A model with more triangles is not looked through: its outline has to do.</summary>
    private const int MostTriangles = 600_000;

    /// <param name="most">So many at most, the longest ones.</param>
    public static IReadOnlyList<(Vec3 A, Vec3 B)> Of(StlMesh model, int most = 2500, CancellationToken cancel = default)
    {
        if (model.Triangles.Count > MostTriangles)
            return [];
        const double sharp = 0.9; // the cosine of 26°: the pieces of a round face stay out
        var open = new Dictionary<(Vec3, Vec3), Vec3>(); // with the way its face looks
        var edges = new List<(Vec3 A, Vec3 B)>();
        int count = 0;
        foreach (var (a, b, c) in model.Triangles)
        {
            if ((++count & 0xFFF) == 0)
                cancel.ThrowIfCancellationRequested();
            var (u, v) = (b - a, c - a);
            var way = new Vec3(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
            if (way.Length < 1e-12)
                continue;
            way /= way.Length;
            Side(a, b, way);
            Side(b, c, way);
            Side(c, a, way);
        }
        edges.AddRange(open.Keys);
        return edges.Count <= most ? edges : [.. edges.OrderByDescending(e => (e.B - e.A).Length).Take(most)];

        void Side(Vec3 p, Vec3 q, Vec3 way)
        {
            if (p == q)
                return;
            var key = (p.X, p.Y, p.Z).CompareTo((q.X, q.Y, q.Z)) < 0 ? (p, q) : (q, p);
            if (!open.Remove(key, out var other))
                open[key] = way;
            else if (way.X * other.X + way.Y * other.Y + way.Z * other.Z < sharp)
                edges.Add(key);
        }
    }
}
