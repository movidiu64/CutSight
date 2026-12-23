using CutSight.Core.Machining;

namespace CutSight.Core.Parts;

/// <summary>
/// The part, as seen from above on the stock's grid: for each cell the highest point of the part
/// (NaN where there is no part, so all the stock there should go). Comparing the simulated
/// heights with it gives material left (above) and gouges (below), as in a Z-map. Undercuts and
/// walls the grid cannot hold are left out.
/// </summary>
public sealed class PartTop : StockReference
{
    private PartTop(float[] heights, int nx, int ny) : base(nx, ny) => Heights = heights;

    public float[] Heights { get; }

    /// <summary>The part's top over each cell of <paramref name="grid"/> (part in program coordinates).</summary>
    public static PartTop Build(StlMesh part, Heightmap grid)
    {
        int nx = grid.Nx, ny = grid.Ny;
        var heights = new float[nx * ny];
        Array.Fill(heights, float.NaN);
        double x0 = grid.CellX(0), y0 = grid.CellY(0), cell = grid.Cell;

        foreach (var (a, b, c) in part.Triangles)
        {
            double area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
            if (Math.Abs(area) < 1e-12)
                continue; // vertical (or degenerate) facets add nothing from above
            int i0 = Math.Max(0, (int)Math.Ceiling((Math.Min(a.X, Math.Min(b.X, c.X)) - x0) / cell));
            int i1 = Math.Min(nx - 1, (int)Math.Floor((Math.Max(a.X, Math.Max(b.X, c.X)) - x0) / cell));
            int j0 = Math.Max(0, (int)Math.Ceiling((Math.Min(a.Y, Math.Min(b.Y, c.Y)) - y0) / cell));
            int j1 = Math.Min(ny - 1, (int)Math.Floor((Math.Max(a.Y, Math.Max(b.Y, c.Y)) - y0) / cell));
            for (int j = j0; j <= j1; j++)
            {
                double y = y0 + j * cell;
                for (int i = i0; i <= i1; i++)
                {
                    double x = x0 + i * cell;
                    // Barycentric weights of the cell centre; inside when all are ≥ 0 (with a hair for shared edges).
                    double wa = ((b.X - x) * (c.Y - y) - (c.X - x) * (b.Y - y)) / area;
                    double wb = ((c.X - x) * (a.Y - y) - (a.X - x) * (c.Y - y)) / area;
                    double wc = 1 - wa - wb;
                    if (wa < -1e-9 || wb < -1e-9 || wc < -1e-9)
                        continue;
                    float z = (float)(wa * a.Z + wb * b.Z + wc * c.Z);
                    int k = j * nx + i;
                    if (float.IsNaN(heights[k]) || z > heights[k])
                        heights[k] = z;
                }
            }
        }
        return new PartTop(heights, nx, ny);
    }

    /// <summary>Simulated height minus the part's (or the stock bottom where there is no part).</summary>
    public override double Deviation(Heightmap sim, int i, int j)
    {
        float ideal = Heights[j * Nx + i];
        return sim[i, j] - (float.IsNaN(ideal) ? sim.Bottom : Math.Max(ideal, sim.Bottom));
    }
}
