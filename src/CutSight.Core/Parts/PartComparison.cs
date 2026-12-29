using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Core.Parts;

/// <summary>
/// The part, as seen from above on the stock's grid: for each cell the highest point of the part
/// (NaN where there is no part, so all the stock there should go). Comparing the simulated
/// heights with it gives material left (above) and gouges (below), as in a Z-map. Undercuts are
/// left out. At a wall a hair to the side is the whole depth of the wall in height, so there the
/// tolerance counts to the side too: see <see cref="Allow"/>.
/// </summary>
public sealed class PartTop : StockReference
{
    private readonly StlMesh _part;
    private readonly double _x0, _y0, _cell;

    // The lowest and highest top of the part around each cell, as far as the tolerance reaches; null before it is known.
    private float[]? _low, _high;
    private double _reach;

    private PartTop(StlMesh part, Heightmap grid) : base(grid.Nx, grid.Ny)
    {
        _part = part;
        (_x0, _y0, _cell) = (grid.CellX(0), grid.CellY(0), grid.Cell);
        Heights = new float[Nx * Ny];
        Sample(Heights, 0, Ny, 0, 0);
    }

    public float[] Heights { get; }

    /// <summary>The part's top over each cell of <paramref name="grid"/> (part in program coordinates).</summary>
    public static PartTop Build(StlMesh part, Heightmap grid) => new(part, grid);

    /// <summary>
    /// The part's top (NaN where there is none) in the rows from <paramref name="from"/> up to <paramref name="to"/>, taken beside the
    /// centre of each cell by the given distance.
    /// </summary>
    private void Sample(Span<float> heights, int from, int to, double dx, double dy) => Tops(_part, null, heights, _x0 + dx, _y0 + dy, _cell, _cell, Nx, from, to);

    /// <summary>The top of a model (NaN where there is none) over the points of any grid, for its rows from <paramref name="from"/> up to <paramref name="to"/>.</summary>
    /// <param name="move">Where the model is moved to first; null for where it is.</param>
    /// <param name="x0">The first point of the grid.</param>
    internal static void Tops(StlMesh part, Affine3? move, Span<float> heights, double x0, double y0, double cellX, double cellY, int nx, int from, int to)
    {
        heights.Fill(float.NaN);
        foreach (var triangle in part.Triangles)
        {
            var (a, b, c) = triangle;
            if (move is { } by)
                (a, b, c) = (by.Apply(a), by.Apply(b), by.Apply(c));
            double area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
            if (Math.Abs(area) < 1e-12)
                continue; // vertical (or degenerate) facets add nothing from above
            int i0 = Math.Max(0, (int)Math.Ceiling((Math.Min(a.X, Math.Min(b.X, c.X)) - x0) / cellX));
            int i1 = Math.Min(nx - 1, (int)Math.Floor((Math.Max(a.X, Math.Max(b.X, c.X)) - x0) / cellX));
            int j0 = Math.Max(from, (int)Math.Ceiling((Math.Min(a.Y, Math.Min(b.Y, c.Y)) - y0) / cellY));
            int j1 = Math.Min(to - 1, (int)Math.Floor((Math.Max(a.Y, Math.Max(b.Y, c.Y)) - y0) / cellY));
            for (int j = j0; j <= j1; j++)
            {
                double y = y0 + j * cellY;
                for (int i = i0; i <= i1; i++)
                {
                    double x = x0 + i * cellX;
                    // Barycentric weights of the point; inside when all are ≥ 0 (with a hair for shared edges).
                    double wa = ((b.X - x) * (c.Y - y) - (c.X - x) * (b.Y - y)) / area;
                    double wb = ((c.X - x) * (a.Y - y) - (a.X - x) * (c.Y - y)) / area;
                    double wc = 1 - wa - wb;
                    if (wa < -1e-9 || wb < -1e-9 || wc < -1e-9)
                        continue;
                    float z = (float)(wa * a.Z + wb * b.Z + wc * c.Z);
                    int k = (j - from) * nx + i;
                    if (float.IsNaN(heights[k]) || z > heights[k])
                        heights[k] = z;
                }
            }
        }
    }

    /// <summary>
    /// A wall of the part no farther from a cell than the tolerance counts as reached: the corner of a pocket is made of short
    /// straight lines in a model, and a cell between them and the true arc is not cut too deep by the whole wall.
    /// </summary>
    public override void Allow(double tolerance)
    {
        double reach = Math.Max(tolerance, 0.001);
        if (_low is not null && reach == _reach)
            return;
        float[] low = new float[Heights.Length], high = new float[Heights.Length];
        int bands = Math.Clamp(Environment.ProcessorCount, 1, Ny);
        Parallel.For(0, bands, band =>
        {
            int from = (int)((long)Ny * band / bands), to = (int)((long)Ny * (band + 1) / bands);
            int first = from * Nx, count = (to - from) * Nx;
            for (int k = first; k < first + count; k++)
                low[k] = high[k] = Known(Heights[k]);
            var beside = new float[count];
            for (int side = 0; side < 8; side++)
            {
                var (sin, cos) = Math.SinCos(side * Math.PI / 4);
                Sample(beside, from, to, reach * cos, reach * sin);
                for (int k = 0; k < count; k++)
                {
                    float z = Known(beside[k]);
                    low[first + k] = Math.Min(low[first + k], z);
                    high[first + k] = Math.Max(high[first + k], z);
                }
            }
        });
        (_low, _high, _reach) = (low, high, reach);

        static float Known(float top) => float.IsNaN(top) ? float.NegativeInfinity : top;
    }

    /// <summary>Simulated height minus the part's (or the stock bottom where there is no part).</summary>
    public override double Deviation(Heightmap sim, int i, int j)
    {
        int k = j * Nx + i;
        float height = sim[i, j], ideal = Heights[k];
        if (_low is not null && _high is not null)
        {
            double low = Math.Max(_low[k], sim.Bottom), high = Math.Max(_high[k], sim.Bottom);
            if (high - low > 4 * _reach) // a wall: on a slope the height says enough
                return height > high ? height - high : height < low ? height - low : 0;
        }
        return height - (float.IsNaN(ideal) ? sim.Bottom : Math.Max(ideal, sim.Bottom));
    }
}
