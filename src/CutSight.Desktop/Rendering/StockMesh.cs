using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using OpenTK.Graphics.OpenGL4;

namespace CutSight.Desktop.Rendering;

/// <summary>
/// The stock in the 3D view: its whole surface (<see cref="StockSurface"/>), with smooth walls, holes and undercuts.
/// It is kept in tiles; only those a cut changed are made and sent to the GPU again.
/// Its corners are <see cref="StockVertex"/>.
/// </summary>
/// <param name="origin">Program coordinates of the renderer's local zero.</param>
/// <param name="operationColours">Colour of the surface cut by each operation number.</param>
internal sealed class StockMesh(Heightmap map, Vec3 origin, Rgb stock, Rgb[] operationColours, StockReference? part = null, double tolerance = 0.05)
    : IDisposable
{
    private const int TileCells = 64;

    /// <summary>Made at the same time and sent before the next ones: the whole surface at once would take as much memory again.</summary>
    private static readonly int AtOnce = Math.Clamp(Environment.ProcessorCount, 2, 8);

    /// <summary>How far round a changed cell the surface may look different: the places of its walls and its slopes.</summary>
    private const int Around = StockContour.Reach + 1;

    // Compared with the part: in tolerance, gouged (deeper = darker), material left (more = darker).
    private static readonly Rgb InTolerance = new(0.36f, 0.76f, 0.45f);
    private static readonly Rgb Gouge = new(0.92f, 0.30f, 0.28f);
    private static readonly Rgb Left = new(0.35f, 0.58f, 0.95f);

    /// <summary>A face far inside a part that was cut in an earlier clamping.</summary>
    private static readonly Rgb Deep = new(0.36f, 0.44f, 0.56f);

    private readonly StockReference? _part = part is not null && part.Nx == map.Nx && part.Ny == map.Ny ? part : null;

    private sealed class Tile
    {
        public int I0, J0, I1, J1;
        public int Vao, Vbo, Ebo, VertexCount, IndexCount;
        public StockVertex[] Vertices = [];
        public ushort[] Indices = [];     // while there are few enough corners, which is nearly always
        public int[] LongIndices = [];
        public bool IsLong;
    }

    private readonly List<Tile> _tiles = Tiles(map);
    private bool _made;

    /// <summary>It has been drawn, so the graphics card has some of it.</summary>
    public bool IsOnCard => _made;

    private static List<Tile> Tiles(Heightmap map)
    {
        var tiles = new List<Tile>();
        for (int j = -1; j < map.Ny; j += TileCells)
        {
            for (int i = -1; i < map.Nx; i += TileCells)
                tiles.Add(new Tile { I0 = i, J0 = j, I1 = Math.Min(i + TileCells, map.Nx), J1 = Math.Min(j + TileCells, map.Ny) });
        }
        return tiles;
    }

    public int Triangles => _tiles.Sum(t => t.IndexCount) / 3;

    public void Draw()
    {
        var changed = !_made ? _tiles
            : _tiles.Where(t => map.IsDirty(t.I0 - Around, t.J0 - Around, t.I1 + Around, t.J1 + Around)).ToList();
        _made = true;
        map.ClearDirty();
        foreach (var some in changed.Chunk(AtOnce))
        {
            Parallel.ForEach(some, Make);
            foreach (var tile in some)
                Upload(tile);
        }
        foreach (var tile in _tiles)
        {
            if (tile.IndexCount == 0)
                continue;
            GL.BindVertexArray(tile.Vao);
            GL.DrawElements(PrimitiveType.Triangles, tile.IndexCount, tile.IsLong ? DrawElementsType.UnsignedInt : DrawElementsType.UnsignedShort, 0);
        }
    }

    private void Make(Tile tile)
    {
        var surface = StockSurface.Tile(map, tile.I0, tile.J0, tile.I1, tile.J1, everyCell: _part is not null);
        // Borrowed until they are on the graphics card: new arrays for each picture would make the program stop to clean up.
        var data = SpareArrays<StockVertex>.Rent(surface.Points.Count);
        int k = 0;
        foreach (var p in surface.Points)
            data[k++] = new StockVertex((float)(p.X - origin.X), (float)(p.Y - origin.Y), (float)(p.Z - origin.Z), p.NormalX, p.NormalY, p.NormalZ, Colour(p));
        (tile.Vertices, tile.VertexCount) = (data, k);
        (tile.IndexCount, tile.IsLong) = (surface.Triangles.Count, k > ushort.MaxValue);
        if (tile.IsLong)
        {
            tile.LongIndices = SpareArrays<int>.Rent(tile.IndexCount);
            surface.Triangles.CopyTo(tile.LongIndices);
        }
        else
        {
            tile.Indices = SpareArrays<ushort>.Rent(tile.IndexCount);
            k = 0;
            foreach (int index in surface.Triangles)
                tile.Indices[k++] = (ushort)index;
        }
        surface.Release();
    }

    /// <summary>The colour of a face: of the operation that cut it, or on top how it compares with the part.</summary>
    private Rgb Colour(SurfacePoint p) =>
        _part is not null ? p.IsTop ? CompareColour(_part.Deviation(map, p.I, p.J)) : CompareWall(_part, p.I, p.J)
        : p.Operation == 0 ? map.Stock.Part is null ? stock : Earlier(p) : operationColours[p.Operation];

    /// <summary>
    /// What earlier programs have cut has no operation of this one, and in one grey the floor of a pocket could not be told from the face round it:
    /// so it is the darker, the farther a face lies in from the side of the part that it looks to.
    /// </summary>
    private Rgb Earlier(SurfacePoint p)
    {
        var (min, max) = (map.Stock.Min, map.Stock.Max);
        double In(double at, double low, double high, double normal) => normal * normal * (normal < 0 ? at - low : high - at);
        double deep = In(p.X, min.X, max.X, p.NormalX) + In(p.Y, min.Y, max.Y, p.NormalY) + In(p.Z, min.Z, max.Z, p.NormalZ);
        float t = (float)(1 - Math.Exp(-Math.Max(0, deep) / (0.12 * Math.Max(map.Stock.Size.X, Math.Max(map.Stock.Size.Y, map.Stock.Size.Z)))));
        return new(stock.R + (Deep.R - stock.R) * t, stock.G + (Deep.G - stock.G) * t, stock.B + (Deep.B - stock.B) * t);
    }

    /// <summary>The wall of a hole cut through where the part has material: how much is missing there, or the stock's colour.</summary>
    private Rgb CompareWall(StockReference reference, int i, int j)
    {
        double deepest = 0;
        for (int v = Math.Max(j - 1, 0); v <= Math.Min(j + 1, map.Ny - 1); v++)
        {
            for (int u = Math.Max(i - 1, 0); u <= Math.Min(i + 1, map.Nx - 1); u++)
            {
                if (!map.IsOutside(u, v) && map.LayersOf(u, v, out _, out _) == 0)
                    deepest = Math.Min(deepest, reference.Deviation(map, u, v));
            }
        }
        return deepest < -tolerance ? CompareColour(deepest) : stock;
    }

    private Rgb CompareColour(double deviation) => CompareColour(deviation, tolerance);

    /// <summary>The colour of a place that has too much material (more than zero) or too little.</summary>
    internal static Rgb CompareColour(double deviation, double tolerance)
    {
        if (Math.Abs(deviation) <= tolerance)
            return InTolerance;
        var c = deviation < 0 ? Gouge : Left;
        // Darker with depth: full colour at the tolerance, about half at 2 mm beyond it.
        float k = (float)(1 / (1 + 0.5 * (Math.Abs(deviation) - tolerance)));
        return new Rgb(c.R * (0.45f + 0.55f * k), c.G * (0.45f + 0.55f * k), c.B * (0.45f + 0.55f * k));
    }

    private static void Upload(Tile tile)
    {
        if (tile.IndexCount > 0)
        {
            bool isNew = tile.Vao == 0;
            if (isNew)
            {
                tile.Vao = GL.GenVertexArray();
                tile.Vbo = GL.GenBuffer();
                tile.Ebo = GL.GenBuffer();
            }
            GL.BindVertexArray(tile.Vao);
            GL.BindBuffer(BufferTarget.ArrayBuffer, tile.Vbo);
            GL.BufferData(BufferTarget.ArrayBuffer, tile.VertexCount * StockVertex.Size, tile.Vertices, BufferUsageHint.StaticDraw);
            GL.BindBuffer(BufferTarget.ElementArrayBuffer, tile.Ebo);
            if (tile.IsLong)
                GL.BufferData(BufferTarget.ElementArrayBuffer, tile.IndexCount * sizeof(int), tile.LongIndices, BufferUsageHint.StaticDraw);
            else
                GL.BufferData(BufferTarget.ElementArrayBuffer, tile.IndexCount * sizeof(ushort), tile.Indices, BufferUsageHint.StaticDraw);
            if (isNew)
                StockVertex.Describe();
            GL.BindVertexArray(0);
        }
        SpareArrays<StockVertex>.Return(tile.Vertices); // the GPU has them now
        SpareArrays<ushort>.Return(tile.Indices);
        SpareArrays<int>.Return(tile.LongIndices);
        (tile.Vertices, tile.Indices, tile.LongIndices) = ([], [], []);
    }

    /// <summary>Lets the memory go that waits for the next changes.</summary>
    public static void ForgetSpares()
    {
        StockSurface.ForgetSpares();
        SpareArrays<StockVertex>.Forget();
        SpareArrays<ushort>.Forget();
        SpareArrays<int>.Forget();
    }

    public void Dispose()
    {
        foreach (var tile in _tiles.Where(t => t.Vao != 0))
        {
            Graphics.DeleteBuffer(tile.Vbo);
            Graphics.DeleteBuffer(tile.Ebo);
            Graphics.DeleteVertexArray(tile.Vao);
            tile.Vao = 0;
        }
        _made = false;
    }
}
