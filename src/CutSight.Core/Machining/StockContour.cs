
namespace CutSight.Core.Machining;

/// <summary>Where a column of the stock is drawn, and which way the walls it stands at face.</summary>
/// <param name="X">Program X: the middle of its cell, or on the contour of the wall it stands at.</param>
/// <param name="WallX">Level direction out of the material of its wall (0, 0 away from walls).</param>
/// <param name="OtherX">The same of a second wall, where it stands in a corner.</param>
/// <param name="IsFixed">On the outside of the stock, where the place is known exactly.</param>
public readonly record struct ContourPoint(float X, float Y, float WallX = 0, float WallY = 0, float OtherX = 0, float OtherY = 0, bool IsFixed = false)
{
    public bool IsCorner => OtherX != 0 || OtherY != 0;

    public bool IsWall => WallX != 0 || WallY != 0;

    /// <summary>The direction of the wall that a face of the surface is a part of.</summary>
    /// <param name="faceX">Level direction the face itself is turned to.</param>
    public (float X, float Y) Facing(double faceX, double faceY)
    {
        double wall = WallX * faceX + WallY * faceY, other = OtherX * faceX + OtherY * faceY;
        return other > wall ? (OtherX, OtherY) : (WallX, WallY);
    }
}

/// <summary>
/// Smooth walls from a grid of columns. The grid knows a wall only as steps between cells; the contour the steps
/// stand for is found again from the cells around, as a straight piece through them, and the columns on both sides
/// of the wall are moved onto it. Where no straight piece fits (a corner, a very thin rib) the edges of the cells
/// are kept, so corners stay sharp. What is left of the steps is evened out along the wall. Only for drawing: measuring and checking use the cells.
/// </summary>
public sealed class StockContour
{
    /// <summary>A step between neighbouring cells higher than this many cells is a wall, not a slope.</summary>
    public const double WallStep = 1.5;

    /// <summary>Beside a slope, a step this many times higher than the one before it is a wall.</summary>
    internal const float WallOverSlope = 2.5f;

    /// <summary>How many cells round a column its place depends on.</summary>
    public const int Reach = 1 + Along + Around;

    /// <summary>The columns of the two sides of a wall are kept this far from its contour, in cells.</summary>
    private const double Apart = 0.01;

    /// <summary>How far along a wall its places are evened out, in cells.</summary>
    private const int Along = 3;

    private const int Around = 4, Side = 2 * Around + 1, Middle = Around * Side + Around;

    private static readonly Disc[] Discs = [new(4.3, 1.0, -0.3), new(2.9, 0.75, -0.1), new(1.5, 0.5, 0.1)];

    private readonly Heightmap _map;
    private readonly int _i0, _j0, _width;
    private ContourPoint?[] _found, _even;

    /// <summary>The places of the columns i0…i1, j0…j1, each worked out when it is asked for.</summary>
    public StockContour(Heightmap map, int i0, int j0, int i1, int j1)
    {
        (_map, _i0, _j0, _width) = (map, i0 - Along, j0 - Along, i1 - i0 + 1 + 2 * Along);
        int columns = _width * (j1 - j0 + 1 + 2 * Along);
        (_found, _even) = (SpareArrays<ContourPoint?>.Rent(columns), SpareArrays<ContourPoint?>.Rent(columns));
        Array.Clear(_found, 0, columns);
        Array.Clear(_even, 0, columns);
    }

    /// <summary>Gives its memory to the next one, when nothing is asked of it any more: while a program plays, many are made for each picture.</summary>
    internal void Release()
    {
        SpareArrays<ContourPoint?>.Return(_found);
        SpareArrays<ContourPoint?>.Return(_even);
        (_found, _even) = ([], []);
    }

    /// <summary>Where to draw a column.</summary>
    public ContourPoint At(int i, int j) => _even[(j - _j0) * _width + i - _i0] ??= Even(i, j);

    private ContourPoint Found(int i, int j) => _found[(j - _j0) * _width + i - _i0] ??= Find(_map, i, j);

    /// <summary>A place on a wall, moved to the mean of the places along the same wall.</summary>
    private ContourPoint Even(int i, int j)
    {
        var place = Found(i, j);
        if (!place.IsWall || place.IsCorner || place.IsFixed)
            return place;
        double cell = _map.Cell, sum = 0, away = 0, nx = 0, ny = 0;
        for (int v = -Along; v <= Along; v++)
        {
            for (int u = -Along; u <= Along; u++)
            {
                if (i + u < 0 || j + v < 0 || i + u >= _map.Nx || j + v >= _map.Ny)
                    continue;
                var other = Found(i + u, j + v);
                if (!other.IsWall || other.IsCorner || other.WallX * place.WallX + other.WallY * place.WallY < 0.85)
                    continue;
                double dx = other.X - place.X, dy = other.Y - place.Y;
                double across = dx * place.WallX + dy * place.WallY, k = (dx * dx + dy * dy) / (cell * cell * (Along + 1) * (Along + 1));
                if (k >= 1 || Math.Abs(across) > 0.6 * cell)
                    continue;
                double weight = (1 - k) * (1 - k);
                (sum, away, nx, ny) = (sum + weight, away + weight * across, nx + weight * other.WallX, ny + weight * other.WallY);
            }
        }
        double length = Math.Sqrt(nx * nx + ny * ny);
        away /= sum;
        return new ContourPoint((float)(place.X + away * place.WallX), (float)(place.Y + away * place.WallY), (float)(nx / length), (float)(ny / length));
    }

    private static ContourPoint Find(Heightmap map, int i, int j)
    {
        double cell = map.Cell, x = map.CellX(i), y = map.CellY(j);
        var stock = map.Stock;
        Span<Line> lines = stackalloc Line[6];
        int count = 0;

        // The outside of the stock: its real size, where the grid ends half a cell earlier.
        if (stock.Shape == StockShape.Cylinder)
        {
            double rx = x - stock.CentreX, ry = y - stock.CentreY, r = Math.Sqrt(rx * rx + ry * ry);
            if (r > stock.Diameter / 2 - 2 * cell && r > 0 && IsRim(map, i, j))
                lines[count++] = new Line(rx / r, ry / r, (stock.Diameter / 2 - r) / cell, true);
        }
        else
        {
            if (i == 0) lines[count++] = new Line(-1, 0, (x - stock.Min.X) / cell, true);
            else if (i == map.Nx - 1) lines[count++] = new Line(1, 0, (stock.Max.X - x) / cell, true);
            if (j == 0) lines[count++] = new Line(0, -1, (y - stock.Min.Y) / cell, true);
            else if (j == map.Ny - 1) lines[count++] = new Line(0, 1, (stock.Max.Y - y) / cell, true);
        }
        int outside = count;

        // The nearest height below and the nearest one above among the neighbours, a wall apart.
        float z = Field(map, i, j), step = (float)(WallStep * cell);
        float below = float.NegativeInfinity, above = float.PositiveInfinity;
        for (int v = -1; v <= 1; v++)
        {
            for (int u = -1; u <= 1; u++)
            {
                float h = Field(map, i + u, j + v);
                if (Math.Abs(h - z) <= step || (u == 0 || v == 0 ? !IsWall(map, i, j, u, v)
                    : !(IsWall(map, i, j, u, 0) || IsWall(map, i + u, j, 0, v)) || !(IsWall(map, i, j, 0, v) || IsWall(map, i, j + v, u, 0))))
                    continue; // aslant, a wall stands in both ways round
                if (h < z) below = Math.Max(below, h);
                else above = Math.Min(above, h);
            }
        }
        // A slope that only gets steeper here is not a wall: a wall is much higher than what the surface does behind it.
        bool IsSlope(in Line line, float height)
        {
            float behind = Field(map, i - (int)Math.Round(line.X), j - (int)Math.Round(line.Y)) - z;
            return behind * (z - height) > 0 && Math.Abs(behind) * WallOverSlope > Math.Abs(z - height);
        }
        if (map.HasSeveralLayers(i, j))
            (below, above) = (float.NegativeInfinity, float.PositiveInfinity); // its walls are not those of its top
        if (!float.IsInfinity(below)) Fit(map, i, j, Math.Max((z + below) / 2, z - step), true, lines, ref count);
        if (count == outside + 1 && IsSlope(lines[outside], below)) count--;
        int walls = count;
        if (!float.IsInfinity(above)) Fit(map, i, j, Math.Min((z + above) / 2, z + step), false, lines, ref count);
        if (count == walls + 1 && IsSlope(lines[walls], above)) count--;
        for (int a = outside; a < walls; a++)
        {
            for (int b = walls; b < count; b++)
            {
                if (lines[a].X * lines[b].X + lines[a].Y * lines[b].Y < -0.5)
                    count = walls = outside; // down on one side and up on the other: a steep slope, right as it is
            }
        }
        if (count == 0)
            return new ContourPoint((float)x, (float)y);

        // On the first line, and on the first other one that crosses it.
        var first = lines[0];
        var (dx, dy) = (first.X * first.Distance, first.Y * first.Distance);
        for (int k = 1; k < count; k++)
        {
            var second = lines[k];
            double cross = first.X * second.Y - first.Y * second.X;
            if (Math.Abs(cross) < 0.4)
                continue;
            (dx, dy) = ((first.Distance * second.Y - second.Distance * first.Y) / cross, (second.Distance * first.X - first.Distance * second.X) / cross);
            var (wall, other) = (first.Wall, second.Wall);
            return new ContourPoint((float)(x + dx * cell), (float)(y + dy * cell), wall.X, wall.Y, other.X, other.Y, outside > 0);
        }
        return new ContourPoint((float)(x + dx * cell), (float)(y + dy * cell), first.Wall.X, first.Wall.Y, IsFixed: outside > 0);
    }

    /// <summary>
    /// Whether an upright wall stands between two neighbours. None does where a steep surface goes on, where two of them meet, or
    /// where a layer ends in a tip: the columns are right as they are, and <see cref="StockSurface"/> finds the edges.
    /// </summary>
    private static bool IsWall(Heightmap map, int i, int j, int u, int v)
    {
        if (Math.Abs(Field(map, i + u, j + v) - Field(map, i, j)) <= WallStep * map.Cell)
            return false;
        float here = High(0), next = High(1);
        if (!float.IsNaN(here) && !float.IsNaN(next)
            && (StockCrease.GoesOn(High(-2), High(-1), here, next, High(2), High(3), (float)map.Cell)
                || StockCrease.Between(High(-2), High(-1), here, next, High(2), High(3), (float)map.Cell, out _, out _)))
            return false;
        return !(here > next || float.IsNaN(next) ? EndsInTip(map, i, j, u, v) : EndsInTip(map, i + u, j + v, -u, -v));

        float High(int k) => IsThere(map, i + k * u, j + k * v) ? map[i + k * u, j + k * v] : float.NaN;
    }

    /// <summary>Whether the highest material of a column gets thinner to nothing in a direction, as the rim over the wall of a leaning tool does.</summary>
    private static bool EndsInTip(Heightmap map, int i, int j, int u, int v)
    {
        float here = Thick(0);
        return here < map.Top - map.Bottom && StockCrease.Tip(here, Thick(-1), Thick(-2)) is not null;

        float Thick(int k)
        {
            if (!IsThere(map, i + k * u, j + k * v))
                return float.NaN;
            var solid = map.Solid(i + k * u, j + k * v, new Layer[2]);
            return solid.IsEmpty ? float.NaN : solid[^1].High - solid[^1].Low;
        }
    }

    private static bool IsThere(Heightmap map, int i, int j) => i >= 0 && j >= 0 && i < map.Nx && j < map.Ny && !map.IsOutside(i, j);

    /// <summary>A straight piece of a contour beside a cell: its direction from the cell and its distance, in cells.</summary>
    /// <param name="IsInside">The cell is on the material's side.</param>
    private readonly record struct Line(double X, double Y, double Distance, bool IsInside)
    {
        /// <summary>Out of the material.</summary>
        public (float X, float Y) Wall => IsInside ? ((float)X, (float)Y) : ((float)-X, (float)-Y);
    }

    /// <summary>The height of a cell; beside the grid or a round stock that of the nearest cell, so that a wall runs on straight.</summary>
    private static float Field(Heightmap map, int i, int j)
    {
        i = Math.Clamp(i, 0, map.Nx - 1);
        j = Math.Clamp(j, 0, map.Ny - 1);
        if (!map.IsOutside(i, j))
            return map[i, j];
        var stock = map.Stock;
        if (stock.Shape == StockShape.Cylinder && !stock.ContainsXY(map.CellX(i), map.CellY(j)))
        {
            double rx = map.CellX(i) - stock.CentreX, ry = map.CellY(j) - stock.CentreY;
            double k = Math.Max(0, stock.Diameter / 2 - map.Cell) / Math.Sqrt(rx * rx + ry * ry);
            if (map.CellAt(stock.CentreX + rx * k, stock.CentreY + ry * k) is { } inside)
                return map[inside.I, inside.J];
        }
        return (float)map.Bottom;
    }

    private static bool IsRim(Heightmap map, int i, int j)
    {
        for (int v = -1; v <= 1; v++)
        {
            for (int u = -1; u <= 1; u++)
            {
                if (i + u < 0 || j + v < 0 || i + u >= map.Nx || j + v >= map.Ny || !map.Stock.ContainsXY(map.CellX(i + u), map.CellY(j + v)))
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Finds the contour between the material above <paramref name="level"/> and the rest, beside a cell. The level is close to the height
    /// of the cell and slopes with its surface: a wall that leans a little has its upper edge elsewhere than its foot.
    /// </summary>
    /// <param name="isSolid">Whether the cell itself is on the material's side.</param>
    private static void Fit(Heightmap map, int i, int j, float level, bool isSolid, Span<Line> lines, ref int count)
    {
        float slopeX = Slope(1, 0), slopeY = Slope(0, 1);
        // The cells on the same side as this one.
        Span<bool> same = stackalloc bool[Side * Side], mine = stackalloc bool[Side * Side], other = stackalloc bool[Side * Side];
        for (int v = -Around; v <= Around; v++)
        {
            for (int u = -Around; u <= Around; u++)
                same[Middle + v * Side + u] = Field(map, i + u, j + v) - u * slopeX - v * slopeY > level == isSolid;
        }
        // Only this wall counts: material across a narrow slot, or a slot across a thin rib, is another one.
        mine.Clear();
        other.Clear();
        Flood(same, mine, Middle, true);
        bool beside = false;
        foreach (int n in (ReadOnlySpan<int>)[1, -1, Side, -Side])
        {
            if (!same[Middle + n])
            {
                Flood(same, other, Middle + n, false);
                beside = true;
            }
        }
        if (!beside)
        {
            foreach (int n in (ReadOnlySpan<int>)[Side + 1, Side - 1, 1 - Side, -1 - Side])
            {
                if (!same[Middle + n])
                    Flood(same, other, Middle + n, false);
            }
        }
        for (int c = 0; c < same.Length; c++)
            mine[c] |= !same[c] && !other[c];

        foreach (var disc in Discs)
        {
            if (disc.Fit(mine) is not { } line)
                continue;
            lines[count++] = new Line(line.X, line.Y, line.Distance - Apart, isSolid);
            return;
        }

        // A corner: the edges of the cell itself.
        int sx = Edge(mine, 1), sy = Edge(mine, Side);
        if (sx == 0 && sy == 0 && !beside)
        {
            for (int v = -1; v <= 1; v += 2)
            {
                for (int u = -1; u <= 1; u += 2)
                {
                    if (!mine[Middle + v * Side + u])
                        (sx, sy) = (sx + u, sy + v);
                }
            }
        }
        if (sx != 0) lines[count++] = new Line(Math.Sign(sx), 0, 0.5 - Apart, isSolid);
        if (sy != 0) lines[count++] = new Line(0, Math.Sign(sy), 0.5 - Apart, isSolid);

        // On the side away from the wall, where the surface goes on.
        float Slope(int u, int v)
        {
            float here = Field(map, i, j);
            float ahead = IsThere(map, i + u, j + v) ? Field(map, i + u, j + v) - here : float.NaN;
            float behind = IsThere(map, i - u, j - v) ? here - Field(map, i - u, j - v) : float.NaN;
            float slope = float.IsNaN(ahead) || Math.Abs(behind) < Math.Abs(ahead) ? behind : ahead;
            return Math.Abs(slope) <= WallStep * map.Cell ? slope : 0;
        }

        static int Edge(ReadOnlySpan<bool> mine, int step) => (mine[Middle + step] ? 0 : 1) - (mine[Middle - step] ? 0 : 1);
    }

    /// <summary>Marks the cells joined side by side to one, among those on its side.</summary>
    private static void Flood(ReadOnlySpan<bool> same, Span<bool> marked, int from, bool side)
    {
        if (marked[from])
            return;
        Span<int> stack = stackalloc int[Side * Side];
        int n = 0;
        marked[from] = true;
        stack[n++] = from;
        while (n > 0)
        {
            int c = stack[--n], u = c % Side, v = c / Side;
            if (u > 0) Visit(c - 1, same, marked, stack);
            if (u < Side - 1) Visit(c + 1, same, marked, stack);
            if (v > 0) Visit(c - Side, same, marked, stack);
            if (v < Side - 1) Visit(c + Side, same, marked, stack);
        }

        void Visit(int c, ReadOnlySpan<bool> same, Span<bool> marked, Span<int> stack)
        {
            if (same[c] != side || marked[c])
                return;
            marked[c] = true;
            stack[n++] = c;
        }
    }

    /// <summary>
    /// The cells round the middle one that are looked at together. How much of their weight is on one side of a
    /// straight line tells how far the line is; where their weight leans tells its direction.
    /// </summary>
    private sealed class Disc
    {
        private const double From = -1.5, To = 2.5;
        private const int Steps = 128;

        private readonly (int Cell, float U, float V, float Weight)[] _cells;
        private readonly double[] _share = new double[Steps + 1]; // weight on the near side of a line at each distance
        private readonly double _tolerance, _nearest;

        /// <param name="tolerance">How far on the wrong side of the line a cell may be, in cells.</param>
        /// <param name="nearest">A line nearer than this to the middle cell is not one: the cell stands at a corner.</param>
        public Disc(double radius, double tolerance, double nearest)
        {
            (_tolerance, _nearest) = (tolerance, nearest);
            var cells = new List<(int, float, float, float)>();
            double sum = 0;
            for (int v = -Around; v <= Around; v++)
            {
                for (int u = -Around; u <= Around; u++)
                {
                    double k = (u * u + v * v) / ((radius + 0.7) * (radius + 0.7));
                    if (u * u + v * v > radius * radius)
                        continue;
                    double weight = (1 - k) * (1 - k);
                    cells.Add((Middle + v * Side + u, u, v, (float)weight));
                    sum += weight;
                }
            }
            _cells = [.. cells.Select(c => (c.Item1, c.Item2, c.Item3, (float)(c.Item4 / sum)))];
            // The mean over all directions of the line.
            const int turns = 90;
            for (int s = 0; s <= Steps; s++)
            {
                double at = From + (To - From) * s / Steps;
                for (int t = 0; t < turns; t++)
                {
                    double a = Math.PI / 2 * (t + 0.5) / turns, x = Math.Cos(a), y = Math.Sin(a);
                    foreach (var (_, u, v, weight) in _cells)
                    {
                        if (u * x + v * y < at) _share[s] += weight / turns;
                    }
                }
            }
        }

        /// <summary>The line that parts the cells of the near side from the others: its direction away from them and its distance.</summary>
        public (double X, double Y, double Distance)? Fit(ReadOnlySpan<bool> near)
        {
            double share = 0, x = 0, y = 0;
            foreach (var (cell, u, v, weight) in _cells)
            {
                if (near[cell])
                {
                    share += weight;
                    (x, y) = (x - u * weight, y - v * weight);
                }
                else
                {
                    (x, y) = (x + u * weight, y + v * weight);
                }
            }
            double length = Math.Sqrt(x * x + y * y);
            if (length < 1e-3 || share <= _share[0] || share >= _share[Steps])
                return null;
            (x, y) = (x / length, y / length);
            int low = 0, high = Steps;
            while (high - low > 1)
            {
                int mid = (low + high) / 2;
                if (_share[mid] < share) low = mid;
                else high = mid;
            }
            double rise = _share[high] - _share[low];
            double distance = From + (To - From) / Steps * (low + (rise > 0 ? (share - _share[low]) / rise : 0.5));
            if (distance < _nearest || distance > 1.5)
                return null;
            foreach (var (cell, u, v, _) in _cells)
            {
                double beyond = u * x + v * y - distance;
                if (near[cell] ? beyond > _tolerance : beyond < -_tolerance)
                    return null;
            }
            return (x, y, Math.Max(distance, 0));
        }
    }
}
