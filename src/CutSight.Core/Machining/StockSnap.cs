using CutSight.Core.Geometry;

namespace CutSight.Core.Machining;

/// <summary>What a snap on the stock is.</summary>
public enum StockSnapKind
{
    /// <summary>The upper edge of a wall (where it meets the level above).</summary>
    TopEdge,

    /// <summary>The lower edge of a wall (where it meets the floor).</summary>
    BottomEdge,

    /// <summary>A corner at the top of two walls.</summary>
    TopCorner,

    /// <summary>A corner at the floor between two walls.</summary>
    BottomCorner,
}

/// <summary>
/// An edge or a corner of the machined stock near a point, as found on the grid (to half a cell):
/// the point, the levels on either side of the wall (High, Low), the wall's normal out of the
/// material, and for an edge the straight run of it (to draw it). <see cref="StockSnaps.Refine"/>
/// makes the point exact from the tool paths.
/// </summary>
public sealed record StockSnap(StockSnapKind Kind, Vec3 Point, double High, double Low, double NormalX, double NormalY,
    Vec3 RunA, Vec3 RunB)
{
    public bool IsCorner => Kind is StockSnapKind.TopCorner or StockSnapKind.BottomCorner;

    public bool IsTop => Kind is StockSnapKind.TopEdge or StockSnapKind.TopCorner;

    /// <summary>For a corner: the normal of its second wall (the first is NormalX / NormalY along X).</summary>
    public double SecondNormalY { get; init; }

    /// <summary>For a corner: the way the two walls run from it (±1 along X for the wall along X, ±1 along Y for the other).</summary>
    public int RunsX { get; init; }

    public int RunsY { get; init; }

    /// <summary>For an edge: the cell on its high-or-low first side and whether the wall runs along Y.</summary>
    internal (int Column, int Row, bool AlongY) Cell { get; init; }
}

/// <summary>Edges and corners of the stock on the heightmap, for snapping a measurement to them.</summary>
public static class StockSnaps
{
    /// <summary>The fewest cells a wall must run straight for a corner to count (a curved wall is a staircase on the grid).</summary>
    private const int CornerRun = 4;

    /// <summary>Edges and corners in the cells within <paramref name="radius"/> of cell (i, j).</summary>
    /// <param name="step">The smallest height step that is a wall, mm.</param>
    public static List<StockSnap> Near(Heightmap map, int i, int j, int radius, double step)
    {
        var found = new List<StockSnap>();
        double H(int ci, int cj) =>
            ci < 0 || cj < 0 || ci >= map.Nx || cj >= map.Ny || map.IsOutside(ci, cj) ? map.Bottom : map[ci, cj];
        double X(int boundary) => Math.Clamp(map.Stock.Min.X + boundary * map.Cell, map.Stock.Min.X, map.Stock.Max.X);
        double Y(int boundary) => Math.Clamp(map.Stock.Min.Y + boundary * map.Cell, map.Stock.Min.Y, map.Stock.Max.Y);

        int i0 = Math.Max(-1, i - radius), i1 = Math.Min(map.Nx - 1, i + radius);
        int j0 = Math.Max(-1, j - radius), j1 = Math.Min(map.Ny - 1, j + radius);
        for (int cj = j0; cj <= j1; cj++)
        {
            for (int ci = i0; ci <= i1; ci++)
            {
                double h = H(ci, cj);
                // A wall between this cell and the next along X (on the line x = boundary ci + 1).
                double hx = H(ci + 1, cj);
                if (cj >= 0 && Math.Abs(h - hx) > step)
                {
                    double nx = h > hx ? 1 : -1; // from the high side to the low side
                    double x = X(ci + 1);
                    AddEdge(found, x, map.CellY(cj), Math.Max(h, hx), Math.Min(h, hx), nx, 0,
                        new Vec3(x, Y(cj), 0), new Vec3(x, Y(cj + 1), 0), (ci, cj, true));
                }
                // And along Y (on the line y = boundary cj + 1).
                double hy = H(ci, cj + 1);
                if (ci >= 0 && Math.Abs(h - hy) > step)
                {
                    double ny = h > hy ? 1 : -1;
                    double y = Y(cj + 1);
                    AddEdge(found, map.CellX(ci), y, Math.Max(h, hy), Math.Min(h, hy), 0, ny,
                        new Vec3(X(ci), y, 0), new Vec3(X(ci + 1), y, 0), (ci, cj, false));
                }
                AddCorner(found, map, H, ci + 1, cj + 1, step, X(ci + 1), Y(cj + 1));
            }
        }
        return found;
    }

    /// <summary>
    /// The whole straight run of an edge (as far as the wall goes on along the grid line), for drawing
    /// it and picking along it. Edges from <see cref="Near"/> span their own cell only, which keeps that fast.
    /// </summary>
    public static StockSnap Extend(Heightmap map, StockSnap edge, double step)
    {
        if (edge.IsCorner)
            return edge;
        double H(int ci, int cj) =>
            ci < 0 || cj < 0 || ci >= map.Nx || cj >= map.Ny || map.IsOutside(ci, cj) ? map.Bottom : map[ci, cj];
        double X(int boundary) => Math.Clamp(map.Stock.Min.X + boundary * map.Cell, map.Stock.Min.X, map.Stock.Max.X);
        double Y(int boundary) => Math.Clamp(map.Stock.Min.Y + boundary * map.Cell, map.Stock.Min.Y, map.Stock.Max.Y);
        var (ci, cj, alongY) = edge.Cell;
        if (alongY)
        {
            bool firstHigh = H(ci, cj) > H(ci + 1, cj);
            var (a, b) = Run(cj, k => Math.Abs(H(ci, k) - H(ci + 1, k)) > step && (H(ci, k) > H(ci + 1, k)) == firstHigh, map.Ny);
            return edge with { RunA = edge.RunA with { Y = Y(a) }, RunB = edge.RunB with { Y = Y(b + 1) } };
        }
        else
        {
            bool firstHigh = H(ci, cj) > H(ci, cj + 1);
            var (a, b) = Run(ci, k => Math.Abs(H(k, cj) - H(k, cj + 1)) > step && (H(k, cj) > H(k, cj + 1)) == firstHigh, map.Nx);
            return edge with { RunA = edge.RunA with { X = X(a) }, RunB = edge.RunB with { X = X(b + 1) } };
        }
    }

    /// <summary>How far a wall runs straight from cell k, both ways (inclusive cell range).</summary>
    private static (int A, int B) Run(int k, Func<int, bool> wall, int count)
    {
        int a = k, b = k;
        while (a > 0 && wall(a - 1)) a--;
        while (b < count - 1 && wall(b + 1)) b++;
        return (a, b);
    }

    private static void AddEdge(List<StockSnap> found, double x, double y, double high, double low, double nx, double ny, Vec3 runA, Vec3 runB,
        (int, int, bool) cell)
    {
        found.Add(new StockSnap(StockSnapKind.TopEdge, new Vec3(x, y, high), high, low, nx, ny,
            runA with { Z = high }, runB with { Z = high }) { Cell = cell });
        found.Add(new StockSnap(StockSnapKind.BottomEdge, new Vec3(x, y, low), high, low, nx, ny,
            runA with { Z = low }, runB with { Z = low }) { Cell = cell });
    }

    /// <summary>
    /// A corner at grid vertex (vi, vj): one of the four cells around it differs from the other three
    /// (one high: the outside corner of a boss; one low: the inside corner of a pocket), and both walls
    /// run straight for a few cells.
    /// </summary>
    private static void AddCorner(List<StockSnap> found, Heightmap map, Func<int, int, double> h, int vi, int vj,
        double step, double x, double y)
    {
        double a = h(vi - 1, vj - 1), b = h(vi, vj - 1), c = h(vi - 1, vj), d = h(vi, vj);
        double[] levels = [a, b, c, d];
        for (int odd = 0; odd < 4; odd++)
        {
            double value = levels[odd];
            var others = levels.Where((_, k) => k != odd).ToArray();
            if (others.Max() - others.Min() > step || Math.Abs(value - others[0]) <= step)
                continue;
            int qx = odd % 2 == 0 ? -1 : 1, qy = odd < 2 ? -1 : 1; // the odd cell's quarter around the vertex
            double s = value > others[0] ? 1 : -1;                  // 1: it stands up (outside corner)
            int ci = qx > 0 ? vi : vi - 1, cj = qy > 0 ? vj : vj - 1;
            int ce = qx > 0 ? vi - 1 : vi, cje = qy > 0 ? vj - 1 : vj; // the neighbouring cells across each wall
            bool straight = true;
            for (int k = 0; k < CornerRun && straight; k++)
            {
                int row = cj + qy * k, col = ci + qx * k;
                straight = Math.Abs(h(ci, row) - h(ce, row)) > step && Math.Abs(h(col, cj) - h(col, cje)) > step;
            }
            if (!straight)
                return;
            double high = Math.Max(value, others[0]), low = Math.Min(value, others[0]);
            double nx = -qx * s, ny = -qy * s;
            found.Add(new StockSnap(StockSnapKind.TopCorner, new Vec3(x, y, high), high, low, nx, 0, new Vec3(x, y, high), new Vec3(x, y, high))
                { SecondNormalY = ny, RunsX = qx, RunsY = qy });
            found.Add(new StockSnap(StockSnapKind.BottomCorner, new Vec3(x, y, low), high, low, nx, 0, new Vec3(x, y, low), new Vec3(x, y, low))
                { SecondNormalY = ny, RunsX = qx, RunsY = qy });
            return;
        }
    }

    /// <summary>
    /// The exact point of a snap, from the tool paths: the wall's place along its normal (both walls
    /// for a corner) and the exact level of the edge. Falls back to the grid point where no wall is found.
    /// </summary>
    public static Vec3 Refine(StockProbe probe, Heightmap map, StockSnap snap)
    {
        double mid = (snap.High + snap.Low) / 2;
        var p = snap.Point;
        double x = p.X, y = p.Y;
        if (snap.IsCorner)
        {
            // Each wall a little way along it from the corner, clear of the corner's own radius.
            double along = 2.5 * map.Cell;
            // The wall across X runs along Y from the corner, the other along X.
            if (probe.ExactWall(new Vec3(p.X, p.Y + snap.RunsY * along, mid), snap.NormalX, 0) is Vec3 wx)
                x = wx.X;
            if (probe.ExactWall(new Vec3(p.X + snap.RunsX * along, p.Y, mid), 0, snap.SecondNormalY) is Vec3 wy)
                y = wy.Y;
        }
        else
        {
            var at = new Vec3(p.X, p.Y, mid);
            var (nx, ny) = probe.WallNormal(at);
            if (nx * snap.NormalX + ny * snap.NormalY < 0)
                (nx, ny) = (snap.NormalX, snap.NormalY);
            if (probe.ExactWall(at, nx, ny) is Vec3 wall)
                (x, y) = (wall.X, wall.Y);
        }
        // The level: just to the high or the low side of the wall.
        double sx = snap.NormalX, sy = snap.IsCorner ? snap.SecondNormalY : snap.NormalY;
        double reach = 0.5 * map.Cell;
        double z = snap.IsTop
            ? probe.SurfaceAt(x - sx * reach, y - sy * reach) ?? snap.High
            : probe.SurfaceAt(x + sx * reach, y + sy * reach) ?? snap.Low;
        return new Vec3(x, y, z);
    }
}
