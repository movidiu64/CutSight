using CutSight.Core.Geometry;

namespace CutSight.Core.Machining;

/// <summary>
/// The surface of the stock (<see cref="StockSurface"/>) with the way from each triangle to those beside it. Its tiles are made when they
/// are first come to: to find one face, only the part of the surface that it lies on.
/// </summary>
internal sealed class SurfaceTiles(Heightmap map)
{
    private const int Cells = 64;

    /// <summary>A corner, as it is in the surface: the same place has the same numbers in all triangles and tiles.</summary>
    public readonly record struct Corner(float X, float Y, float Z)
    {
        public Vec3 At => new(X, Y, Z);
    }

    private sealed class Tile
    {
        public required Corner[] Corners { get; init; }
        public required int[] Triangles { get; init; } // three corners each
        public required int[] Beside { get; init; }    // over each side the triangle there, −1 where the tile ends
        public required Vec3[] Normals { get; init; }  // of each triangle, 1 long
        public required double[] Areas { get; init; }
        public required Dictionary<(Corner, Corner), int> Rim { get; init; }
    }

    private readonly int _across = (map.Nx + 1 + Cells - 1) / Cells, _down = (map.Ny + 1 + Cells - 1) / Cells;
    private readonly Tile?[] _tiles = new Tile?[((map.Nx + Cells) / Cells) * ((map.Ny + Cells) / Cells)];

    private Tile At(int number) => _tiles[number] ??= Make(number);

    /// <summary>Makes a tile that is come to together with those round it, all at once.</summary>
    public void Prepare(int number, int around = 1)
    {
        if (_tiles[number] is not null)
            return;
        int i = number % _across, j = number / _across;
        var wanted = new List<int>();
        for (int v = Math.Max(j - around, 0); v <= Math.Min(j + around, _down - 1); v++)
        {
            for (int u = Math.Max(i - around, 0); u <= Math.Min(i + around, _across - 1); u++)
            {
                if (_tiles[v * _across + u] is null)
                    wanted.Add(v * _across + u);
            }
        }
        Parallel.ForEach(wanted, n => _tiles[n] = Make(n));
    }

    private Tile Make(int number)
    {
        int i = number % _across * Cells - 1, j = number / _across * Cells - 1;
        var surface = StockSurface.Tile(map, i, j, Math.Min(i + Cells, map.Nx), Math.Min(j + Cells, map.Ny), joined: true);
        var numbers = new Dictionary<Corner, int>(surface.Points.Count);
        var corners = new List<Corner>(surface.Points.Count);
        var own = new int[surface.Points.Count];
        for (int k = 0; k < own.Length; k++)
        {
            var p = surface.Points[k];
            var corner = new Corner(p.X, p.Y, p.Z);
            if (!numbers.TryGetValue(corner, out own[k]))
            {
                own[k] = numbers[corner] = corners.Count;
                corners.Add(corner);
            }
        }
        var triangles = new List<int>(surface.Triangles.Count);
        for (int k = 0; k < surface.Triangles.Count; k += 3)
        {
            var (a, b, c) = (own[surface.Triangles[k]], own[surface.Triangles[k + 1]], own[surface.Triangles[k + 2]]);
            if (a != b && b != c && c != a)
                triangles.AddRange([a, b, c]);
        }
        surface.Release();
        var sides = new Dictionary<(int, int), int>(triangles.Count);
        for (int k = 0; k < triangles.Count; k++)
            sides[(triangles[k], triangles[Next(k)])] = k / 3;
        var beside = new int[triangles.Count];
        var rim = new Dictionary<(Corner, Corner), int>();
        for (int k = 0; k < beside.Length; k++)
        {
            var (a, b) = (triangles[k], triangles[Next(k)]);
            beside[k] = sides.GetValueOrDefault((b, a), -1);
            if (beside[k] < 0)
                rim[(corners[a], corners[b])] = k / 3;
        }
        var normals = new Vec3[triangles.Count / 3];
        var areas = new double[normals.Length];
        for (int k = 0; k < normals.Length; k++)
        {
            var a = corners[triangles[3 * k]].At;
            var cross = Vec3.Cross(corners[triangles[3 * k + 1]].At - a, corners[triangles[3 * k + 2]].At - a);
            (normals[k], areas[k]) = (cross.Unit(), cross.Length / 2);
        }
        return new Tile { Corners = [.. corners], Triangles = [.. triangles], Beside = beside, Rim = rim, Normals = normals, Areas = areas };
    }

    private static int Next(int side) => side % 3 == 2 ? side - 2 : side + 1;

    /// <summary>A triangle by the number of its tile and its own.</summary>
    public readonly record struct Triangle(int Tile, int Number);

    public (Corner A, Corner B, Corner C) CornersOf(Triangle t)
    {
        var tile = At(t.Tile);
        return (tile.Corners[tile.Triangles[3 * t.Number]], tile.Corners[tile.Triangles[3 * t.Number + 1]], tile.Corners[tile.Triangles[3 * t.Number + 2]]);
    }

    /// <summary>All of the surface: its corners, each once, three for each triangle, and which triangle that is here.</summary>
    public (List<Vec3> Points, List<int> Corners, List<Triangle> Triangles) Whole(CancellationToken cancel)
    {
        Parallel.For(0, _tiles.Length, new ParallelOptions { CancellationToken = cancel }, n => At(n));
        var numbers = new Dictionary<Corner, int>();
        var points = new List<Vec3>();
        var corners = new List<int>();
        var triangles = new List<Triangle>();
        for (int n = 0; n < _tiles.Length; n++)
        {
            cancel.ThrowIfCancellationRequested();
            var tile = At(n);
            var own = new int[tile.Corners.Length];
            for (int k = 0; k < own.Length; k++)
            {
                if (!numbers.TryGetValue(tile.Corners[k], out own[k]))
                {
                    own[k] = numbers[tile.Corners[k]] = points.Count;
                    points.Add(tile.Corners[k].At);
                }
            }
            for (int k = 0; k < tile.Triangles.Length; k++)
            {
                corners.Add(own[tile.Triangles[k]]);
                if (k % 3 == 0)
                    triangles.Add(new(n, k / 3));
            }
        }
        return (points, corners, triangles);
    }

    public Vec3 NormalOf(Triangle t) => At(t.Tile).Normals[t.Number];

    public double AreaOf(Triangle t) => At(t.Tile).Areas[t.Number];

    /// <summary>Triangles, each once, in the order they were put in.</summary>
    public sealed class Set(SurfaceTiles of)
    {
        private readonly bool[]?[] _has = new bool[]?[of._tiles.Length];
        private readonly List<Triangle> _all = [];

        public IReadOnlyList<Triangle> All => _all;

        public bool Contains(Triangle t) => _has[t.Tile] is { } there && there[t.Number];

        public bool Add(Triangle t)
        {
            var there = _has[t.Tile] ??= new bool[of.At(t.Tile).Areas.Length];
            if (there[t.Number])
                return false;
            _all.Add(t);
            return there[t.Number] = true;
        }
    }

    /// <summary>Lets go of all tiles when they have become many; the numbers of their triangles stay as they are.</summary>
    public void Trim(int most = 2_000_000)
    {
        if (_tiles.Sum(t => t?.Areas.Length ?? 0) > most)
            Array.Clear(_tiles);
    }

    /// <summary>The triangle over a side: 0 between the first corner and the second, and so on; null where the surface ends.</summary>
    public Triangle? Over(Triangle t, int side)
    {
        var tile = At(t.Tile);
        int k = 3 * t.Number + side, beside = tile.Beside[k];
        if (beside >= 0)
            return new(t.Tile, beside);
        var way = (tile.Corners[tile.Triangles[Next(k)]], tile.Corners[tile.Triangles[k]]);
        int i = t.Tile % _across, j = t.Tile / _across;
        for (int v = Math.Max(j - 1, 0); v <= Math.Min(j + 1, _down - 1); v++)
        {
            for (int u = Math.Max(i - 1, 0); u <= Math.Min(i + 1, _across - 1); u++)
            {
                // Only over the side of the tile that it is near.
                if ((u != i || v != j) && NearTile(way.Item1, u, v) && At(v * _across + u).Rim.TryGetValue(way, out int number))
                    return new(v * _across + u, number);
            }
        }
        return null;
    }

    private bool NearTile(Corner p, int u, int v)
    {
        double i = (p.X - map.Stock.Min.X) / map.Cell - 0.5, j = (p.Y - map.Stock.Min.Y) / map.Cell - 0.5; // in columns
        const double around = 3;
        return i >= u * Cells - 1 - around && i <= (u + 1) * Cells - 1 + around && j >= v * Cells - 1 - around && j <= (v + 1) * Cells - 1 + around;
    }

    /// <summary>The triangle that a ray meets first within some cells of a place, from outside.</summary>
    public (Triangle Triangle, Vec3 At)? Hit(Vec3 origin, Vec3 direction, Vec3 near, double cells)
    {
        direction = direction.Unit();
        double middle = Vec3.Dot(near - origin, direction), reach = cells * map.Cell, first = double.PositiveInfinity;
        Triangle? found = null;
        foreach (int number in TilesNear(near, cells))
        {
            var tile = At(number);
            for (int k = 0; k < tile.Triangles.Length; k += 3)
            {
                Vec3 a = tile.Corners[tile.Triangles[k]].At, ab = tile.Corners[tile.Triangles[k + 1]].At - a, ac = tile.Corners[tile.Triangles[k + 2]].At - a;
                var across = Vec3.Cross(direction, ac);
                double det = Vec3.Dot(ab, across);
                if (det <= 1e-15)
                    continue; // from behind, or edge on
                var from = origin - a;
                double u = Vec3.Dot(from, across) / det;
                if (u is < -1e-7 or > 1 + 1e-7)
                    continue;
                var q = Vec3.Cross(from, ab);
                double v = Vec3.Dot(direction, q) / det, t = Vec3.Dot(ac, q) / det;
                if (v < -1e-7 || u + v > 1 + 1e-7 || t >= first || Math.Abs(t - middle) > Math.Max(reach, reach / Math.Max(0.05, Steepness(direction))))
                    continue;
                (first, found) = (t, new(number, k / 3));
            }
        }
        return found is { } hit ? (hit, origin + direction * first) : null;

        // Along a ray that goes nearly level or upright, a cell is a long way.
        static double Steepness(Vec3 way) => Math.Max(Math.Abs(way.Z), Math.Sqrt(way.X * way.X + way.Y * way.Y));
    }

    private IEnumerable<int> TilesNear(Vec3 p, double cells)
    {
        double i = (p.X - map.Stock.Min.X) / map.Cell + 0.5, j = (p.Y - map.Stock.Min.Y) / map.Cell + 0.5;
        int i0 = Math.Clamp((int)Math.Floor((i - cells) / Cells), 0, _across - 1), i1 = Math.Clamp((int)Math.Floor((i + cells) / Cells), 0, _across - 1);
        int j0 = Math.Clamp((int)Math.Floor((j - cells) / Cells), 0, _down - 1), j1 = Math.Clamp((int)Math.Floor((j + cells) / Cells), 0, _down - 1);
        for (int v = j0; v <= j1; v++)
        {
            for (int u = i0; u <= i1; u++)
                yield return v * _across + u;
        }
    }
}
