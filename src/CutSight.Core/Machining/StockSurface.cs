using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using CutSight.Core.Geometry;

namespace CutSight.Core.Machining;

/// <summary>A corner of the stock's surface, with the operation that cut it (0 = never cut).</summary>
/// <param name="I">The column it stands on.</param>
/// <param name="IsTop">On the highest face of its column.</param>
public readonly record struct SurfacePoint(float X, float Y, float Z, float NormalX, float NormalY, float NormalZ, byte Operation, int I, int J, bool IsTop);

/// <summary>
/// The surface of a stock whose columns have several layers of material (cut by tilted tools), as triangles for the
/// 3D view. Neighbouring columns are joined face to face where their layers go on, and closed with a wall where a
/// layer or the gap between two ends, so the surface has no holes. It is made in tiles, each on its own, so that
/// only what a cut changed is made again.
/// </summary>
public sealed partial class StockSurface
{
    /// <summary>Joins to a face of the column itself (a wall) are kept as negative numbers.</summary>
    private static int Wall(int face) => -1 - face;

    private readonly Heightmap _map;
    private readonly int _i0, _j0, _i1, _j1, _width;
    private readonly Work _work;
    private readonly int _columns;
    private readonly int[] _first;              // where the faces of each column start
    private readonly List<float> _z;       // the faces of a column from the bottom up: down, up, down, up …
    private readonly List<byte> _cutBy;
    private readonly float _step;               // higher between two columns: a wall
    private readonly StockContour _contour;     // where each column is drawn
    private bool _joined;
    private readonly int[] _right, _left, _back, _front; // the face each one joins, towards +X, −X, +Y and −Y

    /// <summary>
    /// The lists and arrays of one tile, for the next one to use again. While a program plays, thousands are made in a second on all
    /// processors; with new memory for each they would spend most of their time waiting for it.
    /// </summary>
    private sealed class Work
    {
        private static readonly ConcurrentBag<Work> Free = [];

        public readonly List<float> Z = [];
        public readonly List<byte> CutBy = [];
        public readonly List<SurfacePoint> Points = [];
        public readonly List<int> Triangles = [];
        public readonly List<(int I, int J, int Size)> Planes = [];
        public int[] First = [], Right = [], Left = [], Back = [], Front = [], PointOf = [];
        public float[] EdgeX = [], EdgeY = [];
        public readonly List<Node> Nodes = [];
        public readonly List<SurfacePoint> Ring = [];
        public bool[] Level = [], InPlane = [];

        public static void Forget() => Free.Clear();

        public static Work Take() => Free.TryTake(out var work) ? work : new Work();

        public void GiveBack()
        {
            Z.Clear();
            CutBy.Clear();
            Points.Clear();
            Triangles.Clear();
            Planes.Clear();
            Free.Add(this);
        }

        /// <summary>An array with at least so many elements, all zero.</summary>
        public static T[] Empty<T>(ref T[] array, int count)
        {
            if (array.Length < count) array = new T[count + count / 4];
            else Array.Clear(array, 0, count);
            return array;
        }
    }

    private StockSurface(Heightmap map, int i0, int j0, int i1, int j1)
    {
        (_map, _i0, _j0, _i1, _j1) = (map, i0 - CreaseReach, j0 - CreaseReach, i1 + CreaseReach, j1 + CreaseReach); // for the slopes and edges at the rim
        _width = _i1 - _i0 + 1;
        int columns = _width * (_j1 - _j0 + 1);
        (_work, _columns) = (Work.Take(), columns);
        _first = Work.Empty(ref _work.First, columns + 1);
        _contour = new StockContour(map, _i0, _j0, _i1, _j1);
        _step = (float)(StockContour.WallStep * map.Cell);
        (_z, _cutBy, _planes) = (_work.Z, _work.CutBy, _work.Planes);
        (Points, Triangles) = (_work.Points, _work.Triangles);
        Span<Layer> buffer = new Layer[2];
        for (int c = 0; c < columns; c++)
        {
            int i = _i0 + c % _width, j = _j0 + c / _width;
            _first[c] = _z.Count;
            if (i < 0 || j < 0 || i >= map.Nx || j >= map.Ny)
                continue;
            foreach (var layer in map.Solid(i, j, buffer))
            {
                _z.Add(layer.Low);
                _z.Add(layer.High);
                _cutBy.Add(layer.LowBy);
                _cutBy.Add(layer.HighBy);
            }
        }
        _first[columns] = _z.Count;
        int faces = _z.Count;
        (_right, _left) = (Work.Empty(ref _work.Right, faces), Work.Empty(ref _work.Left, faces));
        (_back, _front) = (Work.Empty(ref _work.Back, faces), Work.Empty(ref _work.Front, faces));
        (_edgeX, _edgeY) = (Work.Empty(ref _work.EdgeX, faces), Work.Empty(ref _work.EdgeY, faces));
        for (int c = 0; c < columns; c++)
        {
            if (c % _width < _width - 1) Join(c, c + 1, _right, _left);
            if (c + _width < columns) Join(c, c + _width, _back, _front);
        }
    }

    public List<SurfacePoint> Points { get; }

    /// <summary>Three for each triangle, counterclockwise seen from outside.</summary>
    public List<int> Triangles { get; }

    /// <summary>Gives the memory to the next tile: <see cref="Points"/> and <see cref="Triangles"/> have been taken over and are not asked for again.</summary>
    public void Release() => _work.GiveBack();

    /// <summary>Lets the memory go that waits for the next tiles.</summary>
    public static void ForgetSpares()
    {
        Work.Forget();
        SpareArrays<ContourPoint?>.Forget();
    }

    /// <summary>
    /// The surface between the columns i0…i1 and j0…j1 (the middles of the cells). −1 and Nx (Ny) stand for the empty
    /// space beside the stock, so tiles from −1 to Nx together close it all round.
    /// </summary>
    /// <param name="everyCell">Four corners for each cell also where it is flat, for a colour of its own on each.</param>
    /// <param name="joined">The underside meets what is beside it corner to corner too, so that one triangle leads to the next. For drawing it need not.</param>
    public static StockSurface Tile(Heightmap map, int i0, int j0, int i1, int j1, bool everyCell = false, bool joined = false)
    {
        var surface = new StockSurface(map, i0, j0, i1, j1) { _joined = joined };
        if (!everyCell)
            surface.FindPlanes(i0, j0, i1, j1);
        surface.Build(i0, j0, i1, j1);
        surface._contour.Release();
        return surface;
    }

    /// <summary>
    /// Joins the faces of two neighbouring columns: each to one of the same kind on the other side, or two of its own
    /// column to each other, where a layer or a gap ends. Of all ways that do not cross, the one with the shortest lines.
    /// </summary>
    private void Join(int a, int b, int[] ahead, int[] behind)
    {
        int fa = _first[a], fb = _first[b], n = _first[a + 1] - fa, m = _first[b + 1] - fb;
        if (n == 2 && m == 2 && _z[fa] < _z[fb + 1] && _z[fb] < _z[fa + 1]) // one beside the other; else one ends above the other
        {
            (ahead[fa], ahead[fa + 1], behind[fb], behind[fb + 1]) = (0, 1, 0, 1);
            return;
        }
        if (n == 0 || m == 0)
        {
            for (int k = 0; k < n; k++) ahead[fa + k] = Wall(k ^ 1);
            for (int k = 0; k < m; k++) behind[fb + k] = Wall(k ^ 1);
            return;
        }
        var cost = new float[(n + 1) * (m + 1)]; // the shortest way to join what is above the first i and k faces
        for (int i = n; i >= 0; i--)
        {
            for (int k = m; k >= 0; k--)
            {
                if (((i ^ k) & 1) != 0 || (i == n && k == m))
                    continue;
                cost[i * (m + 1) + k] = Math.Min(Across(i, k), Math.Min(OwnA(i, k), OwnB(i, k)));
            }
        }
        float Across(int i, int k) => i < n && k < m ? Math.Abs(_z[fa + i] - _z[fb + k]) + cost[(i + 1) * (m + 1) + k + 1] : float.PositiveInfinity;
        float OwnA(int i, int k) => i + 1 < n ? _z[fa + i + 1] - _z[fa + i] + cost[(i + 2) * (m + 1) + k] : float.PositiveInfinity;
        float OwnB(int i, int k) => k + 1 < m ? _z[fb + k + 1] - _z[fb + k] + cost[i * (m + 1) + k + 2] : float.PositiveInfinity;
        for (int i = 0, k = 0; i < n || k < m;)
        {
            float best = cost[i * (m + 1) + k];
            if (best >= Across(i, k))
            {
                (ahead[fa + i], behind[fb + k]) = (k, i);
                i++;
                k++;
            }
            else if (best >= OwnA(i, k))
            {
                (ahead[fa + i], ahead[fa + i + 1]) = (Wall(i + 1), Wall(i));
                i += 2;
            }
            else
            {
                (behind[fb + k], behind[fb + k + 1]) = (Wall(k + 1), Wall(k));
                k += 2;
            }
        }
    }

    /// <summary>The largest and the smallest square drawn as one, in cells.</summary>
    private const int LargestPlane = 64, SmallestPlane = 4;

    private bool[]? _inPlane;                                  // of each cell, by the column at its corner
    private readonly List<(int I, int J, int Size)> _planes;

    /// <summary>
    /// Squares of cells that are level, on the bottom of the block and away from walls: most of a stock. Each is drawn from its middle to the
    /// corners of the cells at its rim, so that it still meets what is beside it without a gap.
    /// </summary>
    private void FindPlanes(int i0, int j0, int i1, int j1)
    {
        // The corners that are like the eight around them: no slope, no wall and no contour that moves them.
        var level = Work.Empty(ref _work.Level, _columns);
        for (int j = Math.Max(j0, 1); j <= Math.Min(j1, _map.Ny - 2); j++)
        {
            for (int i = Math.Max(i0, 1), c = (j - _j0) * _width + i - _i0; i <= Math.Min(i1, _map.Nx - 2); i++, c++)
                level[c] = IsLevel(c);
        }
        _inPlane = Work.Empty(ref _work.InPlane, _columns);
        for (int j = j0; j < j1; j += LargestPlane)
        {
            for (int i = i0; i < i1; i += LargestPlane)
                Divide(i, j, LargestPlane);
        }

        void Divide(int i, int j, int size)
        {
            if (i >= i1 || j >= j1)
                return;
            int corner = (j - _j0) * _width + i - _i0;
            if (i + size <= i1 && j + size <= j1 && IsPlane(corner, size))
            {
                _planes.Add((i, j, size));
                for (int row = 0; row < size; row++)
                    Array.Fill(_inPlane, true, corner + row * _width, size);
                return;
            }
            if (size == SmallestPlane)
                return;
            int half = size / 2;
            Divide(i, j, half);
            Divide(i + half, j, half);
            Divide(i, j + half, half);
            Divide(i + half, j + half, half);
        }

        // Of one operation too: the colour changes from corner to corner.
        bool IsPlane(int corner, int size)
        {
            if (!level[corner])
                return false;
            float z = _z[_first[corner] + 1];
            byte cutBy = _cutBy[_first[corner] + 1];
            for (int row = 0; row <= size; row++)
            {
                for (int c = corner + row * _width; c <= corner + row * _width + size; c++)
                {
                    if (!level[c] || _z[_first[c] + 1] != z || _cutBy[_first[c] + 1] != cutBy)
                        return false;
                }
            }
            return true;
        }
    }

    private bool IsLevel(int column)
    {
        if (Count(column) != 2)
            return false;
        float low = (float)_map.Bottom, high = _z[_first[column] + 1];
        for (int row = -_width; row <= _width; row += _width)
        {
            for (int c = column + row - 1; c <= column + row + 1; c++)
            {
                if (Count(c) != 2 || _z[_first[c]] != low || _z[_first[c] + 1] != high)
                    return false;
            }
        }
        return true;
    }

    private void Plane(int i, int j, int size)
    {
        int corner = (j - _j0) * _width + i - _i0, middle = Point(corner + size / 2 * _width + size / 2, 1);
        int c = corner, from = Point(c, 1);
        foreach (int step in (ReadOnlySpan<int>)[1, _width, -1, -_width]) // counterclockwise from above
        {
            for (int n = 0; n < size; n++)
            {
                c += step;
                int to = Point(c, 1);
                Triangle(middle, from, to);
                from = to;
            }
        }
    }

    private void Build(int i0, int j0, int i1, int j1)
    {
        var points = Work.Empty(ref _work.PointOf, _z.Count); // one for each face, made when first used
        Array.Fill(points, -1, 0, _z.Count);
        var visited = new bool[4][];
        Span<int> corner = stackalloc int[4];
        var loop = new List<(int Corner, int Face)>();
        foreach (var (i, j, size) in _planes)
            Plane(i, j, size);
        var underside = _joined ? new bool[(i1 - i0) * (j1 - j0)] : null;
        for (int j = j0; j < j1; j++)
        {
            int flatFrom = -1; // a run of cells whose underside is the bottom of the block
            for (int i = i0; i < i1; i++)
            {
                int c = (j - _j0) * _width + i - _i0;
                if (_inPlane is not null && _inPlane[c])
                {
                    if (_joined) underside![(j - j0) * (i1 - i0) + i - i0] = true;
                    else if (flatFrom < 0) flatFrom = i;
                    continue;
                }
                (corner[0], corner[1], corner[2], corner[3]) = (c, c + 1, c + 1 + _width, c + _width); // counterclockwise from above
                bool flat = IsBottom(corner);
                bool alone = flat && (IsMoved(corner[0]) || IsMoved(corner[1]) || IsMoved(corner[2]) || IsMoved(corner[3]));
                if (_joined && flat && !alone)
                    underside![(j - j0) * (i1 - i0) + i - i0] = true;
                if (flat && !alone && !_joined && flatFrom < 0) flatFrom = i;
                if ((!flat || alone) && flatFrom >= 0)
                {
                    Bottom(flatFrom, i, j);
                    flatFrom = -1;
                }
                if (alone) Bottom(i, i + 1, j); // beside a wall: up to its contour
                if (flat && Count(corner[0]) == 2 && Count(corner[1]) == 2 && Count(corner[2]) == 2 && Count(corner[3]) == 2)
                {
                    loop.Clear();
                    for (int k = 0; k < 4; k++)
                        loop.Add((k, 1));
                    Close(corner, loop);
                    continue;
                }
                for (int k = 0; k < 4; k++)
                {
                    int n = Count(corner[k]);
                    if (visited[k] is null || visited[k].Length < n) visited[k] = new bool[Math.Max(n, 8)];
                    else Array.Clear(visited[k]);
                }
                for (int k = 0; k < 4; k++)
                {
                    for (int face = 0; face < Count(corner[k]); face++)
                    {
                        if (visited[k][face])
                            continue;
                        bool walls = Trace(corner, k, face, visited, loop);
                        if (flat && !walls && loop.All(l => l.Face == 0))
                            continue; // the bottom, drawn as a run
                        Close(corner, loop);
                    }
                }
            }
            if (flatFrom >= 0)
                Bottom(flatFrom, i1, j);
        }
        if (underside is not null)
            Underside(underside, i0, j0, i1, j1);
    }

    /// <summary>The underside in squares as large as they come, each with the corners of all the cells at its rim.</summary>
    private void Underside(bool[] cells, int i0, int j0, int i1, int j1)
    {
        for (int j = j0; j < j1; j += LargestPlane)
        {
            for (int i = i0; i < i1; i += LargestPlane)
                Divide(i, j, LargestPlane);
        }

        void Divide(int i, int j, int size)
        {
            if (i >= i1 || j >= j1)
                return;
            if (size == 1)
            {
                if (cells[(j - j0) * (i1 - i0) + i - i0])
                    Bottom(i, i + 1, j);
                return;
            }
            int half = size / 2;
            if (i + size <= i1 && j + size <= j1 && IsWhole(i, j, size))
            {
                int middle = Add(At(i + half, j + half));
                for (int n = 0; n < 4 * size; n++) // clockwise from above
                    Triangle(middle, Add(Rim(n)), Add(Rim(n + 1)));
                return;
            }
            Divide(i, j, half);
            Divide(i + half, j, half);
            Divide(i, j + half, half);
            Divide(i + half, j + half, half);

            SurfacePoint Rim(int n) => (n / size % 4, n % size) switch
            {
                (0, var k) => At(i, j + k),
                (1, var k) => At(i + k, j + size),
                (2, var k) => At(i + size, j + size - k),
                (_, var k) => At(i + size - k, j),
            };
        }

        bool IsWhole(int i, int j, int size)
        {
            for (int row = j; row < j + size; row++)
            {
                if (cells.AsSpan((row - j0) * (i1 - i0) + i - i0, size).Contains(false))
                    return false;
            }
            return true;
        }

        SurfacePoint At(int i, int j)
        {
            var place = Place((j - _j0) * _width + i - _i0);
            return new SurfacePoint(place.X, place.Y, (float)_map.Bottom, 0, 0, -1, 0, i, j, false);
        }
    }

    private int Count(int column) => _first[column + 1] - _first[column];

    /// <summary>The four lowest faces lie on the bottom of the block and join each other.</summary>
    private bool IsBottom(Span<int> corner)
    {
        float bottom = (float)_map.Bottom;
        foreach (int c in corner)
        {
            if (Count(c) == 0 || _z[_first[c]] != bottom)
                return false;
        }
        return _right[_first[corner[0]]] == 0 && _back[_first[corner[1]]] == 0 && _right[_first[corner[3]]] == 0 && _back[_first[corner[0]]] == 0;
    }

    /// <summary>
    /// Follows the joins round a cell's four corners from a face until it comes back. An upper face goes on
    /// counterclockwise and a lower one clockwise, so the loop turns counterclockwise seen from outside.
    /// </summary>
    /// <returns>Whether it has walls: joins of two faces of one column.</returns>
    private bool Trace(Span<int> corner, int k, int face, bool[][] visited, List<(int Corner, int Face)> loop)
    {
        loop.Clear();
        bool walls = false;
        do
        {
            visited[k][face] = true;
            loop.Add((k, face));
            bool forward = (face & 1) == 1;
            int at = _first[corner[k]] + face;
            // Corner 0 → 1 along +X, 1 → 2 along +Y, 2 → 3 along −X, 3 → 0 along −Y.
            int joined = (k, forward) switch
            {
                (0, true) or (3, false) => _right[at],
                (1, true) or (0, false) => _back[at],
                (2, true) or (1, false) => _left[at],
                _ => _front[at],
            };
            if (joined < 0)
            {
                face = Wall(joined);
                walls = true;
            }
            else
            {
                face = joined;
                k = (k + (forward ? 1 : 3)) & 3;
            }
        }
        while (!visited[k][face]);
        return walls;
    }

    /// <summary>The side of a corner that the joins of a face lead to when a loop goes on from it.</summary>
    private static int Onward(int corner, int face) => (face & 1) == 1 ? corner : (corner + 1) & 3;

    private void Close(Span<int> corner, List<(int Corner, int Face)> loop)
    {
        // The corners in turn, with those on edges between them.
        var nodes = _work.Nodes;
        nodes.Clear();
        int start = -1; // after a wall
        for (int n = 0; n < loop.Count; n++)
        {
            var (k, face) = loop[n];
            var (next, nextFace) = loop[(n + 1) % loop.Count];
            Node? between = k == next ? TipNode(corner[k], face, nextFace, Onward(k, face)) : EdgeNode(corner[k], face, corner[next], nextFace);
            bool wall = k == next && between is null;
            int point = Point(corner[k], face);
            nodes.Add(new Node(point, Points[point], Points[point], WallAfter: wall));
            if (between is { } edge) nodes.Add(edge);
            if (wall) start = nodes.Count;
        }
        var all = CollectionsMarshal.AsSpan(nodes);
        if (all.Length < 3)
            return;
        if (start < 0)
        {
            Piece(all);
            return;
        }

        // The loop runs along a surface, up or down a wall, along the next surface … Three corners or more of one
        // surface close a piece of it on their own; only the ends of such a run belong to the walls.
        if (start < all.Length)
        {
            Span<Node> turned = new Node[all.Length];
            all[start..].CopyTo(turned);
            all[..start].CopyTo(turned[(all.Length - start)..]);
            all = turned;
        }
        var ring = _work.Ring;
        ring.Clear();
        for (int n = 0; n < all.Length;)
        {
            int last = n;
            while (!all[last].WallAfter)
                last++;
            var run = all[n..(last + 1)];
            ring.Add(run[0].After);
            if (run.Length == 3 && run[1].IsEdge) ring.Add(run[1].After);
            else if (run.Length > 2) Piece(run);
            if (run.Length > 1) ring.Add(run[^1].Before);
            n = last + 1;
        }
        if (ring.Count < 3)
            return;
        byte operation = CutWall(corner, loop);
        if (ring.Count <= 4)
        {
            for (int n = 1; n + 1 < ring.Count; n++)
                WallFace(ring[0], ring[n], ring[n + 1], operation, onTop: false);
            return;
        }
        double x = 0, y = 0, z = 0;
        foreach (var p in ring)
            (x, y, z) = (x + p.X, y + p.Y, z + p.Z);
        int count = ring.Count;
        var middle = ring[0] with { X = (float)(x / count), Y = (float)(y / count), Z = (float)(z / count), NormalX = 0, NormalY = 0, NormalZ = 0 };
        for (int n = 0; n < count; n++)
            WallFace(middle, ring[n], ring[(n + 1) % count], operation, onTop: false);
    }

    /// <summary>The operation that made a wall: none on the outside of the stock, otherwise the one that cut the gap or took the column beside it.</summary>
    private byte CutWall(Span<int> corner, List<(int Corner, int Face)> loop)
    {
        byte taken = 0;
        foreach (int c in corner)
        {
            if (Count(c) > 0)
                continue;
            int i = _i0 + c % _width, j = _j0 + c / _width;
            if (i < 0 || j < 0 || i >= _map.Nx || j >= _map.Ny || !_map.Stock.ContainsXY(_map.CellX(i), _map.CellY(j)))
                return 0;
            taken = _map.CutBy(i, j);
        }
        if (taken != 0)
            return taken;
        // Beside a layer that hangs over something: what is open there is not under it, so its own faces do not tell who opened it.
        float low = float.PositiveInfinity;
        int inLoop = 0; // a bit for each corner
        foreach (var (k, face) in loop)
            (low, inLoop) = (Math.Min(low, _z[_first[corner[k]] + face]), inLoop | 1 << k);
        for (int k = 0; k < corner.Length; k++)
        {
            int c = corner[k];
            // Only a column that ends under the wall: open from there up.
            if (Count(c) > 0 && (inLoop & 1 << k) == 0 && _z[_first[c + 1] - 1] <= low + 1e-4f)
                taken = _map.OpenedBy(_i0 + c % _width, _j0 + c / _width);
            if (taken != 0)
                return taken;
        }
        foreach (var (k, face) in loop)
        {
            if (taken == 0) taken = _cutBy[_first[corner[k]] + face];
        }
        return taken;
    }

    /// <summary>
    /// The normal to light a wall with. The grid makes steps of it; the side of a hole or of a round bar is lit as the
    /// round it stands for, from the material around it.
    /// </summary>
    private Vec3 Normal(double x, double y, double z, Vec3 flat)
    {
        var stock = _map.Stock;
        if (stock.Shape == StockShape.Cylinder)
        {
            double rx = x - stock.CentreX, ry = y - stock.CentreY, r = Math.Sqrt(rx * rx + ry * ry);
            if (r > stock.Diameter / 2 - 2 * _map.Cell)
                return new Vec3(rx / r, ry / r, 0);
        }
        int ci = (int)Math.Floor((x - stock.Min.X) / _map.Cell), cj = (int)Math.Floor((y - stock.Min.Y) / _map.Cell);
        const int around = 3;
        if (Math.Abs(flat.Z) > 0.7 || ci < around || cj < around || ci >= _map.Nx - around || cj >= _map.Ny - around)
            return flat;
        double sx = 0, sy = 0;
        for (int j = cj - around; j <= cj + around; j++)
        {
            for (int i = ci - around; i <= ci + around; i++)
            {
                if (_map.SolidAt(i, j, z))
                {
                    sx -= i - ci;
                    sy -= j - cj;
                }
            }
        }
        double length = Math.Sqrt(sx * sx + sy * sy);
        return length > 1 && sx * flat.X + sy * flat.Y > 0 ? new Vec3(sx / length, sy / length, 0) : flat;
    }

    private int Point(int column, int face)
    {
        ref int at = ref _work.PointOf[_first[column] + face];
        if (at < 0)
            at = Add(Make(column, face));
        return at;
    }

    /// <summary>Where a column is drawn: over the middle of its cell, or on the contour of a wall.</summary>
    private ContourPoint Place(int column) => _contour.At(_i0 + column % _width, _j0 + column / _width);

    private bool IsMoved(int column)
    {
        var place = Place(column);
        return place.X != (float)_map.CellX(_i0 + column % _width) || place.Y != (float)_map.CellY(_j0 + column / _width);
    }

    /// <summary>A corner of a face, with the slope towards the faces it joins.</summary>
    private SurfacePoint Make(int column, int face)
    {
        int at = _first[column] + face, i = _i0 + column % _width, j = _j0 + column / _width;
        var (gx, gy) = Slopes(column, face);
        float up = (face & 1) == 1 ? 1 : -1, length = MathF.Sqrt(gx * gx + gy * gy + 1);
        var place = Place(column);
        // Moved to a wall, it stays on the slope it was on. The bottom of the block is level up to where a cut from below begins: it is drawn on its own.
        float moved = IsOnBottom(column, face) ? 0 : gx * (place.X - (float)_map.CellX(i)) + gy * (place.Y - (float)_map.CellY(j));
        float z = Math.Clamp(_z[at] + Math.Clamp(moved, -2 * _step, 2 * _step), (float)_map.Bottom, (float)_map.Top);
        return new SurfacePoint(place.X, place.Y, z, -gx * up / length, -gy * up / length, up / length,
            _cutBy[at], i, j, face == Count(column) - 1);
    }

    /// <summary>How much a face rises along X and along Y, for each mm.</summary>
    private (float X, float Y) Slopes(int column, int face)
    {
        int at = _first[column] + face;
        return (Slope(0), Slope(1));

        // The mean of both sides. A side that ends, is beyond an edge, or steps up or down where the other does not, is not this surface.
        float Slope(int axis)
        {
            float a = -Step(axis + 2), b = Step(axis), cell = (float)_map.Cell;
            if (float.IsNaN(a) && float.IsNaN(b)) // between two edges
                (a, b) = (_z[at] - Height(Beside(column, face, axis + 2)), Height(Beside(column, face, axis)) - _z[at]);
            if (float.IsNaN(a) || float.IsNaN(b))
                return float.IsNaN(a) ? (float.IsNaN(b) ? 0 : Alone(b, axis) / cell) : Alone(a, axis + 2) / cell;
            float less = Math.Min(Math.Abs(a), Math.Abs(b)), more = Math.Max(Math.Abs(a), Math.Abs(b));
            if (more > 0.3f * cell && less < 0.4f * more)
                return (Math.Abs(a) < Math.Abs(b) ? a : b) / cell; // one side is the beginning of something else
            // A steep slope is one as long as both sides rise much the same.
            if (more <= _step || (a * b > 0 && more <= StockContour.WallOverSlope * less))
                return (a + b) / (2 * cell);
            return less > _step ? 0 : (Math.Abs(a) < Math.Abs(b) ? a : b) / cell;
        }

        // With one side only, the slope at the column is found from how it changes on that side.
        float Alone(float only, int side)
        {
            var next = Beside(column, face, side);
            if (EdgeTo(next.Column, next.Face, side) is not null)
                return only;
            float after = (Height(Beside(next.Column, next.Face, side)) - Height(next)) * (side < 2 ? 1 : -1);
            bool goesOn = Math.Abs(after - only) < 0.6f * Math.Abs(only);
            if (Math.Abs(only) > _step && !goesOn)
                return 0; // a wall
            return goesOn ? only - (after - only) / 2 : only;
        }

        float Step(int side) => EdgeTo(column, face, side) is null ? Height(Beside(column, face, side)) - _z[at] : float.NaN;
    }

    private void Quad(int a, int b, int c, int d)
    {
        // The flatter of the two diagonals, so that an edge that runs aslant over the grid stays an edge.
        if (Math.Abs(Points[a].Z - Points[c].Z) <= Math.Abs(Points[b].Z - Points[d].Z))
        {
            Face(a, b, c);
            Face(a, c, d);
        }
        else
        {
            Face(a, b, d);
            Face(b, c, d);
        }
    }

    /// <summary>A triangle of a surface; where it steps from one height to another it is a wall, made by the tool that went deepest beside it.</summary>
    private void Face(int a, int b, int c)
    {
        var (pa, pb, pc) = (Points[a], Points[b], Points[c]);
        var (low, high) = (pa, pa);
        foreach (var p in (ReadOnlySpan<SurfacePoint>)[pb, pc])
        {
            if (p.Z < low.Z) low = p;
            if (p.Z > high.Z) high = p;
        }
        if (high.Z - low.Z <= _step || IsSlope(Flat(pa, pb, pc)))
        {
            Triangle(a, b, c);
            return;
        }
        WallFace(pa, pb, pc, pa.NormalZ > 0 ? low.Operation : high.Operation, onTop: true); // from below, deepest is highest

        // Also a steep one, where its corners are lit as such.
        bool IsSlope(Vec3 flat) => Math.Abs(flat.Z) > 0.5 || (Along(pa, flat) && Along(pb, flat) && Along(pc, flat));

        static bool Along(in SurfacePoint p, in Vec3 flat) => p.NormalX * flat.X + p.NormalY * flat.Y + p.NormalZ * flat.Z > 0.9;
    }

    /// <summary>A triangle with corners of its own, lit as the wall it is a part of.</summary>
    /// <param name="onTop">Between the tops of columns: the corners that are on top stay so.</param>
    private void WallFace(in SurfacePoint a, in SurfacePoint b, in SurfacePoint c, byte operation, bool onTop)
    {
        var flat = Flat(a, b, c);
        bool isLine = flat.Length < 0.5; // no area, but without it the edges beside it would not meet
        int start = Points.Count;
        Vec3? around = null;
        foreach (var p in (ReadOnlySpan<SurfacePoint>)[a, b, c])
        {
            Vec3 normal;
            if (isLine)
            {
                Points.Add(p with { NormalX = 1, NormalY = 0, NormalZ = 0, Operation = operation, IsTop = onTop && p.IsTop });
                continue;
            }
            var place = Place((p.J - _j0) * _width + p.I - _i0);
            var (wallX, wallY) = place.Facing(flat.X, flat.Y);
            if (place.IsWall && wallX * flat.X + wallY * flat.Y > 0.3)
                normal = new Vec3(wallX, wallY, 0);
            else if (p.NormalX * flat.X + p.NormalY * flat.Y + p.NormalZ * flat.Z > 0.85)
                normal = new Vec3(p.NormalX, p.NormalY, p.NormalZ);
            else
                normal = around ??= Normal((a.X + b.X + c.X) / 3, (a.Y + b.Y + c.Y) / 3, (a.Z + b.Z + c.Z) / 3, flat);
            Points.Add(p with
            {
                NormalX = (float)normal.X, NormalY = (float)normal.Y, NormalZ = (float)normal.Z,
                Operation = operation, IsTop = onTop && p.IsTop,
            });
        }
        Triangle(start, start + 1, start + 2);
    }

    /// <summary>The direction a triangle faces, or nothing when it has no area.</summary>
    private static Vec3 Flat(in SurfacePoint a, in SurfacePoint b, in SurfacePoint c)
    {
        double ux = b.X - a.X, uy = b.Y - a.Y, uz = b.Z - a.Z, vx = c.X - a.X, vy = c.Y - a.Y, vz = c.Z - a.Z;
        var normal = new Vec3(uy * vz - uz * vy, uz * vx - ux * vz, ux * vy - uy * vx);
        return normal.Length > 1e-12 ? normal * (1 / normal.Length) : Vec3.Zero;
    }

    private void Triangle(int a, int b, int c)
    {
        Triangles.Add(a);
        Triangles.Add(b);
        Triangles.Add(c);
    }

    /// <summary>The underside of a run of cells, on the bottom of the block.</summary>
    private void Bottom(int from, int to, int j)
    {
        int start = Points.Count;
        foreach (var (i, row) in new[] { (from, j), (from, j + 1), (to, j + 1), (to, j) })
        {
            int column = (row - _j0) * _width + i - _i0;
            var place = Place(column);
            Points.Add(new SurfacePoint(place.X, place.Y, (float)_map.Bottom, 0, 0, -1, 0, i, row, false));
        }
        Triangle(start, start + 1, start + 2);
        Triangle(start, start + 2, start + 3);
    }
}
