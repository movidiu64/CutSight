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
}
