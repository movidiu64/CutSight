using CutSight.Core.Machining;

namespace CutSight.Core.Parts;

/// <summary>
/// The stock as another program leaves it, on the same grid: do both programs make the same part?
/// Columns are compared with all their material, so holes from the side, undercuts and a wire's kerf count too.
/// </summary>
/// <remarks>
/// A wall that stands a hair to the other side of a cell's centre gives a cell of full height. So at a wall, a cell
/// is measured against the cells round it: walls are compared to within one cell, flat and sloped faces exactly along Z.
/// </remarks>
public sealed class ProgramPart(Heightmap other) : StockReference(other.Nx, other.Ny)
{
    public Heightmap Other { get; } = other;

    protected override bool Counts(Heightmap sim, int i, int j) => !sim.IsOutside(i, j) || !Other.IsOutside(i, j);

    public override double Deviation(Heightmap sim, int i, int j)
    {
        double d = Difference(sim, i, j, Other, i, j);
        double size = Math.Abs(d);
        if (size < 1e-3 || !(AtWall(sim, i, j) || AtWall(Other, i, j)))
            return d;
        // Moved by a cell at most when each side finds its column next to it in the other stock.
        return Math.CopySign(Math.Min(size, Math.Max(Nearest(sim, i, j, Other, size), Nearest(Other, i, j, sim, size))), d);
    }

    /// <summary>How little a column differs from one at or next to its place in the other stock.</summary>
    private static double Nearest(Heightmap map, int i, int j, Heightmap other, double least)
    {
        for (int nj = Math.Max(0, j - 1); nj <= Math.Min(map.Ny - 1, j + 1); nj++)
        {
            for (int ni = Math.Max(0, i - 1); ni <= Math.Min(map.Nx - 1, i + 1); ni++)
                least = Math.Min(least, Math.Abs(Difference(map, i, j, other, ni, nj)));
        }
        return least;
    }

    /// <summary>Whether the material jumps beside a cell: much more to one side than to the other, or steeper than any slope worth following.</summary>
    private static bool AtWall(Heightmap map, int i, int j)
    {
        return Across(1, 0) || Across(0, 1) || Across(1, 1) || Across(1, -1);

        bool Across(int di, int dj)
        {
            double a = Step(i - di, j - dj), b = Step(i + di, j + dj);
            double more = Math.Max(a, b), less = Math.Min(a, b);
            return more > 3 * map.Cell || more > 4 * less + 0.02;
        }

        double Step(int ni, int nj) =>
            ni < 0 || nj < 0 || ni >= map.Nx || nj >= map.Ny ? 0 : Math.Abs(Difference(map, i, j, map, ni, nj));
    }

    /// <summary>The longest stretch of material that only the first column has (positive) or only the second (negative).</summary>
    private static double Difference(Heightmap a, int ai, int aj, Heightmap b, int bi, int bj)
    {
        if (a.IsPlain && b.IsPlain)
            return a[ai, aj] - b[bi, bj];
        Span<Layer> ofA = stackalloc Layer[2], ofB = stackalloc Layer[2];
        var first = a.Solid(ai, aj, ofA);
        var second = b.Solid(bi, bj, ofB);
        double more = Only(first, second), less = Only(second, first);
        return more >= less ? more : -less;
    }

    /// <summary>The longest stretch inside the first layers and outside the second; both go from the bottom up.</summary>
    private static double Only(ReadOnlySpan<Layer> here, ReadOnlySpan<Layer> there)
    {
        double longest = 0;
        foreach (var layer in here)
        {
            double from = layer.Low;
            foreach (var other in there)
            {
                if (other.High <= from)
                    continue;
                if (other.Low >= layer.High)
                    break;
                longest = Math.Max(longest, other.Low - from);
                from = other.High;
            }
            longest = Math.Max(longest, layer.High - from);
        }
        return longest;
    }
}
