using CutSight.Core.Geometry;

namespace CutSight.Core.Machining;

/// <summary>The face a flat cut through the stock shows, as triangles. Its outline follows the same contours as <see cref="StockSurface"/>.</summary>
public static class StockSection
{
    /// <param name="axis">0, 1 or 2: the cut is across X, Y or Z.</param>
    /// <param name="level">Where along that axis.</param>
    /// <returns>Three corners for each triangle; none when the cut misses the stock.</returns>
    public static List<Vec3> Cut(Heightmap map, int axis, double level)
    {
        var (min, max) = axis switch
        {
            0 => (map.Stock.Min.X, map.Stock.Max.X),
            1 => (map.Stock.Min.Y, map.Stock.Max.Y),
            _ => (map.Stock.Min.Z, map.Stock.Max.Z),
        };
        var corners = new List<Vec3>();
        if (level > min && level < max)
        {
            if (axis == 2) Level(map, level, corners);
            else Upright(map, axis == 0, level, corners);
        }
        return corners;
    }

    private static void Quad(List<Vec3> corners, Vec3 a, Vec3 b, Vec3 c, Vec3 d) => corners.AddRange([a, b, c, a, c, d]);

    /// <summary>A level cut: between the middles of the cells, and up to the contour at the walls.</summary>
    private static void Level(Heightmap map, double z, List<Vec3> corners)
    {
        var contour = new StockContour(map, 0, 0, map.Nx - 1, map.Ny - 1);
        var solid = new bool[map.Nx * map.Ny];
        for (int j = 0; j < map.Ny; j++)
        {
            for (int i = 0; i < map.Nx; i++)
                solid[j * map.Nx + i] = map.SolidAt(i, j, z);
        }

        bool IsInside(int i, int j)
        {
            if (i == 0 || j == 0 || i == map.Nx - 1 || j == map.Ny - 1)
                return false;
            for (int v = -1; v <= 1; v++)
            {
                int row = (j + v) * map.Nx + i;
                if (!solid[row - 1] || !solid[row] || !solid[row + 1])
                    return false;
            }
            return true;
        }

        Vec3 Place(int i, int j)
        {
            if (IsInside(i, j))
                return new Vec3(map.CellX(i), map.CellY(j), z);
            var place = contour.At(i, j);
            return new Vec3(place.X, place.Y, z);
        }

        // Where the surface between a column with material at this height and one without goes through it.
        Vec3 Between(int i, int j, int toI, int toJ)
        {
            var from = Place(i, j);
            if (map.LayersOf(toI, toJ, out _, out _) == 0 || map.HasSeveralLayers(i, j) || map.HasSeveralLayers(toI, toJ))
                return from;
            double t = map[toI, toJ] <= z ? (map[i, j] - z) / (map[i, j] - map[toI, toJ])
                : (z - map.Floor(i, j)) / (map.Floor(toI, toJ) - map.Floor(i, j));
            return Vec3.Lerp(from, Place(toI, toJ), Math.Clamp(t, 0, 1));
        }

        Span<(int I, int J)> at = stackalloc (int, int)[4];
        Span<Vec3> outline = stackalloc Vec3[8];
        for (int j = 0; j + 1 < map.Ny; j++)
        {
            int run = -1; // cells away from walls are drawn as one long piece
            for (int i = 0; i + 1 < map.Nx; i++)
            {
                (at[0], at[1], at[2], at[3]) = ((i, j), (i + 1, j), (i + 1, j + 1), (i, j + 1));
                bool inside = IsInside(i, j) && IsInside(i + 1, j) && IsInside(i + 1, j + 1) && IsInside(i, j + 1);
                if (inside)
                {
                    if (run < 0) run = i;
                    continue;
                }
                End(run, i, j);
                run = -1;
                int n = 0;
                for (int k = 0; k < 4; k++)
                {
                    var (a, b) = (at[k], at[(k + 1) & 3]);
                    bool here = solid[a.J * map.Nx + a.I], there = solid[b.J * map.Nx + b.I];
                    if (here) outline[n++] = Place(a.I, a.J);
                    if (here && !there) outline[n++] = Between(a.I, a.J, b.I, b.J);
                    if (there && !here) outline[n++] = Between(b.I, b.J, a.I, a.J);
                }
                for (int k = 1; k + 1 < n; k++)
                    corners.AddRange([outline[0], outline[k], outline[k + 1]]);
            }
            End(run, map.Nx - 1, j);
        }

        void End(int from, int to, int j)
        {
            if (from >= 0)
                Quad(corners, Place(from, j), Place(to, j), Place(to, j + 1), Place(from, j + 1));
        }
    }

    /// <summary>An upright cut across X or Y: the columns it goes through, each as wide as its cell or up to the contour of a wall.</summary>
    private static void Upright(Heightmap map, bool acrossX, double level, List<Vec3> corners)
    {
        var (min, max) = (map.Stock.Min, map.Stock.Max);
        int cell = Math.Clamp((int)((level - (acrossX ? min.X : min.Y)) / map.Cell), 0, (acrossX ? map.Nx : map.Ny) - 1);
        int count = acrossX ? map.Ny : map.Nx;
        double low = acrossX ? min.Y : min.X, high = acrossX ? max.Y : max.X;
        var contour = acrossX ? new StockContour(map, cell, 0, cell, count - 1) : new StockContour(map, 0, cell, count - 1, cell);
        Span<Layer> buffer = new Layer[2];
        double start = low;
        for (int k = 0; k < count; k++)
        {
            double end = Math.Max(start, Border(k));
            foreach (var layer in map.Solid(acrossX ? cell : k, acrossX ? k : cell, buffer))
                Quad(corners, At(start, layer.Low), At(end, layer.Low), At(end, layer.High), At(start, layer.High));
            start = end;
        }

        Vec3 At(double along, double z) => acrossX ? new Vec3(level, along, z) : new Vec3(along, level, z);

        // Between a column and the next one.
        double Border(int k)
        {
            double middle = Math.Min(high, low + (k + 1) * map.Cell);
            if (k + 1 >= count)
                return high;
            double step = StockContour.WallStep * map.Cell;
            float here = Height(k), next = Height(k + 1);
            if (Math.Abs(here - next) <= step)
                return middle;
            int upper = here > next ? k : k + 1;
            var place = acrossX ? contour.At(cell, upper) : contour.At(upper, cell);
            var (along, across, wall, side) = acrossX ? (place.Y, place.X, place.WallY, place.WallX) : (place.X, place.Y, place.WallX, place.WallY);
            if (Math.Abs(wall) < 0.5 || wall > 0 != here > next)
                return middle;
            return Math.Clamp(along - (level - across) * side / wall, middle - map.Cell, middle + map.Cell);
        }

        float Height(int k)
        {
            var (i, j) = acrossX ? (cell, k) : (k, cell);
            return map.IsOutside(i, j) ? (float)map.Bottom : map[i, j];
        }
    }
}
