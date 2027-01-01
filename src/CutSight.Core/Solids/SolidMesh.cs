using System.Runtime.InteropServices;
using CutSight.Core.Geometry;

namespace CutSight.Core.Solids;

/// <summary>
/// Closed triangles with the way from each side to the one over it. Side k is that from corner k to the next one of its triangle, k / 3.
/// Where two bodies, or two parts of one, touch only along a line or in a point, each has corners of its own there. A wall thinner than a cell
/// can be drawn without any thickness, as two triangles back to back: it stays joined to what is round it.
/// </summary>
internal sealed class SolidMesh
{
    public SolidMesh(List<Vec3> points, int[] corners)
    {
        (Points, Corners, Over) = (points, corners, new int[corners.Length]);
        var sides = new Dictionary<(int, int), int>(corners.Length); // the first side from one corner to another
        var more = new int[corners.Length];                          // the next one between the same two, −1 for none
        for (int k = 0; k < corners.Length; k++)
        {
            ref int first = ref CollectionsMarshal.GetValueRefOrAddDefault(sides, (corners[k], corners[Next(k)]), out bool there);
            more[k] = there ? first : -1;
            first = k;
        }
        Array.Fill(Over, -1);
        for (int k = 0; k < corners.Length; k++)
        {
            if (Over[k] >= 0 || !sides.TryGetValue((corners[Next(k)], corners[k]), out int over))
                continue;
            if (more[over] >= 0 || more[k] >= 0 || sides[(corners[k], corners[Next(k)])] != k)
                over = Through(k, over);
            if (over >= 0)
                (Over[k], Over[over]) = (over, k);
        }
        SplitCorners();

        // Of several, the one that is come to first through the material; beside a wall without thickness, through the air.
        int Through(int side, int over)
        {
            var (a, n) = (Points[corners[side]], NormalOf(side / 3));
            var along = (Points[corners[Next(side)]] - a).Unit();
            var (from, best, least) = (Away(side), -1, double.PositiveInfinity);
            bool isThin = false;
            for (int p = over; p >= 0; p = more[p])
            {
                for (int q = sides[(corners[side], corners[Next(side)])]; q >= 0; q = more[q])
                    isThin |= Vec3.Dot(Away(p), Away(q)) > 1 - 1e-9;
            }
            for (; over >= 0; over = more[over])
            {
                if (Over[over] >= 0)
                    continue;
                var way = Away(over);
                double angle = Math.Atan2(isThin ? Vec3.Dot(way, n) : -Vec3.Dot(way, n), Vec3.Dot(way, from));
                if (angle < 1e-9)
                    angle += 2 * Math.PI;
                if (angle < least)
                    (best, least) = (over, angle);
            }
            return best;

            Vec3 Away(int k)
            {
                var d = Points[corners[Next(Next(k))]] - a;
                return (d - along * Vec3.Dot(d, along)).Unit();
            }
        }
    }

    public List<Vec3> Points { get; }

    public int[] Corners { get; }

    /// <summary>For each side the one of the triangle beside it, −1 where the surface is open.</summary>
    public int[] Over { get; }

    public int Count => Corners.Length / 3;

    public static int Next(int side) => side % 3 == 2 ? side - 2 : side + 1;

    public static int Last(int side) => side % 3 == 0 ? side + 2 : side - 1;

    public bool IsClosed => Array.TrueForAll(Over, k => k >= 0);

    public Vec3 A(int t) => Points[Corners[3 * t]];
    public Vec3 B(int t) => Points[Corners[3 * t + 1]];
    public Vec3 C(int t) => Points[Corners[3 * t + 2]];

    public Vec3 Middle(int t) => (A(t) + B(t) + C(t)) / 3;

    private Vec3 Square(int t) => Vec3.Cross(B(t) - A(t), C(t) - A(t));

    public Vec3 NormalOf(int t) => Square(t).Unit();

    public double AreaOf(int t) => Square(t).Length / 2;

    public double Volume()
    {
        double sum = 0;
        for (int t = 0; t < Count; t++)
            sum += Vec3.Dot(A(t), Vec3.Cross(B(t), C(t)));
        return sum / 6;
    }

    /// <summary>The next side that starts at the same corner, going round it clockwise seen from outside.</summary>
    public int Round(int side) => Over[side] < 0 ? -1 : Next(Over[side]);

    /// <summary>A corner of its own for each fan of triangles round a point.</summary>
    private void SplitCorners()
    {
        var done = new bool[Corners.Length];
        var used = new bool[Points.Count];
        for (int k = 0; k < Corners.Length; k++)
        {
            if (done[k])
                continue;
            int own = Corners[k];
            if (used[own])
            {
                Points.Add(Points[own]);
                own = Points.Count - 1;
            }
            else
            {
                used[own] = true;
            }
            for (int at = k; at >= 0 && !done[at]; at = Round(at))
            {
                done[at] = true;
                Corners[at] = own;
            }
        }
    }
}
