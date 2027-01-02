using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>What sweeping a tool along a move found, mm.</summary>
/// <param name="Deepest">Deepest material removed.</param>
/// <param name="Shank">How far material stood above the end of the flutes, inside the tool's radius (0 = clear).</param>
/// <param name="Holder">How far material stood above the holder's lower face, inside its radius (0 = clear).</param>
public readonly record struct CutResult(double Deepest, double Shank, double Holder)
{
    /// <summary>A rapid took something away, if only at the very edge of the tool, where it does not count as <see cref="Deepest"/>.</summary>
    internal bool Grazes { get; init; }

    public CutResult Max(CutResult o) => new(Math.Max(Deepest, o.Deepest), Math.Max(Shank, o.Shank), Math.Max(Holder, o.Holder)) { Grazes = Grazes || o.Grazes };
}

/// <summary>A point where a ray meets the stock, with the cell it is in.</summary>
/// <param name="OnSide">True on a wall (the side of a column), false on a top surface.</param>
public readonly record struct StockHit(Vec3 Point, int I, int J, bool OnSide);

/// <summary>
/// The stock as a grid of columns seen from above (Z buffer): each cell keeps the height of
/// the material left. Enough for 3-axis milling, where tools only remove material from above; the
/// columns a tilted tool or a leaning wire cuts keep more than that.
/// Each cell also remembers which operation cut it last (0 = never cut).
/// </summary>
public sealed partial class Heightmap
{
    /// <summary>Default size of the grid: at most this many cells along the longer side.</summary>
    public const int DefaultMaxCellsPerSide = 800;

    private readonly float[] _height;
    private readonly byte[] _cutBy;
    private bool[]? _outside; // cells with no material at all (round stock, pieces taken out); null for a whole block
    private float[]? _floor;  // lowest material of a cell when above the bottom (a tapered wire wall); null: all on the bottom
    private float[]? _gapLow, _gapHigh; // a leaning wire's kerf through a column: no material between them; null: none (a column with several has layers)
    private float[]? _besideLow, _besideHigh; // see LeaveBeside
    private bool[]? _kerf;    // cells a leaning wire went through at the program plane: pieces part there
    private ushort[]? _openedBy; // see OpenedBy
    private byte[]? _wireBy;  // the operation of the leaning wire that cut the column, for the faces inside it

    public Heightmap(StockBox stock, int maxCellsPerSide = DefaultMaxCellsPerSide)
    {
        if (!stock.IsValid)
            throw new ArgumentException("The stock has no volume.", nameof(stock));
        Stock = stock;
        Cell = StockGrid.CellSize(stock, maxCellsPerSide);
        (Nx, Ny) = Columns(stock, Cell);
        _height = new float[Nx * Ny];
        _cutBy = new byte[Nx * Ny];
        Array.Fill(_height, (float)stock.Max.Z);
        if (stock is { Shape: StockShape.Part, Part: { } part })
        {
            // Cutting it again takes as long as those programs do, so the result is kept.
            var content = part.StateFor(stock, maxCellsPerSide, () =>
            {
                MarkAllDirty();
                CutEarlier(part);
                return Save(null);
            }).Content;
            (_height, _cutBy, _outside, _floor, _gapLow, _gapHigh, _besideLow, _besideHigh, _kerf, _wireBy, _openedBy, _layers, PiecesOut) = content;
            MarkAllDirty();
            return;
        }
        if (stock.Shape == StockShape.Bar)
        {
            LayBar(stock);
        }
        else if (stock.Shape != StockShape.Box)
        {
            _outside = new bool[Nx * Ny];
            for (int j = 0; j < Ny; j++)
            {
                for (int i = 0; i < Nx; i++)
                {
                    if (!stock.ContainsXY(CellX(i), CellY(j)))
                    {
                        _outside[j * Nx + i] = true;
                        _height[j * Nx + i] = (float)stock.Min.Z;
                    }
                }
            }
            if (stock is { Shape: StockShape.Mesh, Mesh: { } mesh })
            {
                // The mesh's top over each cell; where there is none, no material at all.
                var top = CutSight.Core.Parts.PartTop.Build(mesh, this);
                for (int k = 0; k < _height.Length; k++)
                {
                    float z = top.Heights[k];
                    if (float.IsNaN(z) || z <= stock.Min.Z + 1e-6)
                    {
                        _outside[k] = true;
                        _height[k] = (float)stock.Min.Z;
                    }
                    else
                    {
                        _height[k] = Math.Min(z, (float)stock.Max.Z);
                    }
                }
            }
        }
        MarkAllDirty();
    }

    private static (int Nx, int Ny) Columns(StockBox stock, double cell) =>
        (Math.Max(1, (int)Math.Ceiling(stock.Size.X / cell)), Math.Max(1, (int)Math.Ceiling(stock.Size.Y / cell)));

    private Heightmap(Heightmap other)
    {
        Stock = other.Stock;
        Cell = other.Cell;
        Nx = other.Nx;
        Ny = other.Ny;
        _height = (float[])other._height.Clone();
        _cutBy = (byte[])other._cutBy.Clone();
        _outside = other._outside is null ? null : (bool[])other._outside.Clone();
        _floor = other._floor is null ? null : (float[])other._floor.Clone();
        _gapLow = other._gapLow is null ? null : (float[])other._gapLow.Clone();
        _gapHigh = other._gapHigh is null ? null : (float[])other._gapHigh.Clone();
        (_besideLow, _besideHigh) = ((float[]?)other._besideLow?.Clone(), (float[]?)other._besideHigh?.Clone());
        _kerf = other._kerf is null ? null : (bool[])other._kerf.Clone();
        _wireBy = (byte[]?)other._wireBy?.Clone();
        _openedBy = (ushort[]?)other._openedBy?.Clone();
        _layers = other._layers?.Clone();
        PiecesOut = other.PiecesOut;
        MarkAllDirty();
    }

    public StockBox Stock { get; }

    /// <summary>Cell size, mm.</summary>
    public double Cell { get; }

    public int Nx { get; }

    public int Ny { get; }

    public double Top => Stock.Max.Z;

    public double Bottom => Stock.Min.Z;

    /// <summary>Material height of a cell.</summary>
    public float this[int i, int j] => _height[j * Nx + i];

    /// <summary>True for cells outside the stock's outline (round stock): no material, never drawn.</summary>
    public bool IsOutside(int i, int j) => _outside is not null && _outside[j * Nx + i];

    /// <summary>Operation number that cut a cell last; 0 if it was never cut.</summary>
    public byte CutBy(int i, int j) => _cutBy[j * Nx + i];

    /// <summary>Centre of a cell in program X / Y.</summary>
    // The last column / row can reach past the stock (the grid is whole cells): its centre is
    // kept on the stock's edge, so a tool passing just outside does not meet material that is not there.
    public double CellX(int i) => Math.Min(Stock.Min.X + (i + 0.5) * Cell, Stock.Max.X);

    private double[]? _cellXs;

    /// <summary>CellX of every column, worked out once (the inner loop of every cut reads it).</summary>
    private double[] CellXs
    {
        get
        {
            if (_cellXs is null)
            {
                var xs = new double[Nx];
                for (int i = 0; i < Nx; i++)
                    xs[i] = CellX(i);
                _cellXs = xs;
            }
            return _cellXs;
        }
    }

    public double CellY(int j) => Math.Min(Stock.Min.Y + (j + 0.5) * Cell, Stock.Max.Y);

    /// <summary>Cells changed since <see cref="ClearDirty"/> (inclusive), or null.</summary>
    public (int I0, int J0, int I1, int J1)? Dirty { get; private set; }

    /// <summary>The same in blocks of cells: a cut round a large circle leaves the middle of it as it was.</summary>
    private bool[]? _dirtyBlocks;

    private const int BlockBits = 4;

    /// <summary>The highest material in each block of cells, for the sweeps of a tool that leans; NaN where it has to be looked for again, null before the first one.</summary>
    private float[]? _blockTops;

    private int BlocksAcross => (Nx >> BlockBits) + 1;

    public void ClearDirty()
    {
        Dirty = null;
        if (_dirtyBlocks is not null)
            Array.Clear(_dirtyBlocks);
    }

    public void MarkAllDirty()
    {
        Dirty = (0, 0, Nx - 1, Ny - 1);
        _dirtyBlocks ??= new bool[BlocksAcross * ((Ny >> BlockBits) + 1)];
        Array.Fill(_dirtyBlocks, true);
        _blockTops = null;
    }

    /// <summary>Whether something changed near or among these cells (inclusive; they may reach past the grid): to within a block.</summary>
    public bool IsDirty(int i0, int j0, int i1, int j1)
    {
        if (Dirty is not { } d || i0 > d.I1 || i1 < d.I0 || j0 > d.J1 || j1 < d.J0)
            return false;
        int from = Math.Max(i0, d.I0) >> BlockBits, to = Math.Min(i1, d.I1) >> BlockBits;
        for (int row = Math.Max(j0, d.J0) >> BlockBits; row <= Math.Min(j1, d.J1) >> BlockBits; row++)
        {
            if (_dirtyBlocks.AsSpan(row * BlocksAcross + from, to - from + 1).Contains(true))
                return true;
        }
        return false;
    }

    /// <summary>Marks cells of one row as changed.</summary>
    private void MarkDirty(int first, int last, int j)
    {
        Dirty = Dirty is { } d ? (Math.Min(d.I0, first), Math.Min(d.J0, j), Math.Max(d.I1, last), Math.Max(d.J1, j)) : (first, j, last, j);
        _blockTops?.AsSpan((j >> BlockBits) * BlocksAcross + (first >> BlockBits), (last >> BlockBits) - (first >> BlockBits) + 1).Fill(float.NaN);
        _dirtyBlocks.AsSpan((j >> BlockBits) * BlocksAcross + (first >> BlockBits), (last >> BlockBits) - (first >> BlockBits) + 1).Fill(true);
    }

    public Heightmap Clone() => new(this);

    /// <summary>
    /// Only the material counts, not what the shank and the holder meet: for a program that plays, where nobody asks, and where these
    /// looks take as long as the cut. What is left of the stock is the same.
    /// </summary>
    internal bool OnlyCuts { get; set; }

    /// <summary>About how much memory the grid takes (heights, marks, the outline of a round or mesh stock, layers).</summary>
    public long Bytes => (long)Nx * Ny * (sizeof(float) + sizeof(byte) + (_outside is null ? 0 : sizeof(bool))
        + (_floor is null ? 0 : sizeof(float)) + (_gapLow is null ? 0 : 2 * sizeof(float)) + (_besideLow is null ? 0 : 2 * sizeof(float)) + (_kerf is null ? 0 : sizeof(bool)) + (_wireBy is null ? 0 : sizeof(byte)) + (_openedBy is null ? 0 : sizeof(ushort)))
        + (_layers?.Bytes ?? 0);

    /// <summary>All that a state of the stock consists of.</summary>
    internal readonly record struct Content(float[] Height, byte[] CutBy, bool[]? Outside, float[]? Floor, float[]? GapLow, float[]? GapHigh, float[]? BesideLow, float[]? BesideHigh,
        bool[]? Kerf, byte[]? WireBy, ushort[]? OpenedBy, LayerGrid? Layers, bool PiecesOut);

    /// <summary>The state it is in, to be kept.</summary>
    /// <param name="before">The one kept before it, with which it shares what is the same.</param>
    internal StockState Save(StockState? before) =>
        new(new Content(_height, _cutBy, _outside, _floor, _gapLow, _gapHigh, _besideLow, _besideHigh, _kerf, _wireBy, _openedBy, _layers, PiecesOut), Nx, before);

    /// <summary>A grid in a state that was kept of one with the same stock and number of cells.</summary>
    internal Heightmap(StockBox stock, int maxCellsPerSide, StockState state)
    {
        (Stock, Cell) = (stock, StockGrid.CellSize(stock, maxCellsPerSide));
        (Nx, Ny) = Columns(stock, Cell);
        var content = state.Content;
        (_height, _cutBy, _outside, _floor, _gapLow, _gapHigh, _besideLow, _besideHigh, _kerf, _wireBy, _openedBy, _layers, PiecesOut) = content;
        MarkAllDirty();
    }

    /// <summary>Takes the content of another heightmap of the same grid.</summary>
    public void CopyFrom(Heightmap other)
    {
        if (other.Nx != Nx || other.Ny != Ny)
            throw new ArgumentException("Different grid.", nameof(other));
        MarkDifferent(other);
        Array.Copy(other._height, _height, _height.Length);
        Array.Copy(other._cutBy, _cutBy, _cutBy.Length);
        _outside = other._outside is null ? null : (bool[])other._outside.Clone(); // pieces taken out come back
        _floor = other._floor is null ? null : (float[])other._floor.Clone();
        _gapLow = other._gapLow is null ? null : (float[])other._gapLow.Clone();
        _gapHigh = other._gapHigh is null ? null : (float[])other._gapHigh.Clone();
        (_besideLow, _besideHigh) = ((float[]?)other._besideLow?.Clone(), (float[]?)other._besideHigh?.Clone());
        _kerf = other._kerf is null ? null : (bool[])other._kerf.Clone();
        _wireBy = (byte[]?)other._wireBy?.Clone();
        _openedBy = (ushort[]?)other._openedBy?.Clone();
        _layers = other._layers?.Clone();
        PiecesOut = other.PiecesOut;
    }

    /// <summary>Marks as changed the cells that are not as in another heightmap.</summary>
    private void MarkDifferent(Heightmap other)
    {
        for (int j = 0; j < Ny; j++)
        {
            int row = j * Nx, first = 0, last = Nx - 1;
            while (first < Nx && IsSame(row + first))
                first++;
            if (first == Nx)
                continue;
            while (IsSame(row + last))
                last--;
            MarkDirty(first, last, j);
        }

        bool IsSame(int c) => _height[c] == other._height[c] && _cutBy[c] == other._cutBy[c]
            && (_outside?[c] ?? false) == (other._outside?[c] ?? false)
            && (_floor?[c] ?? (float)Bottom) == (other._floor?[c] ?? (float)Bottom)
            && (_gapLow?[c] ?? 0) == (other._gapLow?[c] ?? 0) && (_gapHigh?[c] ?? 0) == (other._gapHigh?[c] ?? 0)
            && WireBy(c) == other.WireBy(c) && OpenedBy(c) == other.OpenedBy(c) && (_layers?.IsSame(other._layers, c) ?? other.Listed(c).IsEmpty);
    }

    /// <summary>Whether some column has a leaning wire's kerf through it (see <see cref="Gap"/>).</summary>
    public bool HasGaps => _gapLow is not null;

    /// <summary>The kerf of a leaning wire through a cell's material, or null.</summary>
    public (float Low, float High)? Gap(int i, int j)
    {
        if (_gapLow is null) return null;
        int k = j * Nx + i;
        return _gapHigh![k] > _gapLow[k] ? (_gapLow[k], _gapHigh[k]) : null;
    }

    /// <summary>Whether a leaning wire went through the cell at the program plane.</summary>
    public bool IsKerf(int i, int j) => _kerf is not null && _kerf[j * Nx + i];

    /// <summary>Material of a cell at a height (its floor, top and any kerf through it).</summary>
    public bool SolidAt(int i, int j, double z)
    {
        int k = j * Nx + i;
        if (_outside is not null && _outside[k]) return false;
        if (Listed(k) is { IsEmpty: false } layers)
        {
            foreach (var layer in layers)
            {
                if (z > layer.Low && z < layer.High) return true;
            }
            return false;
        }
        if (z <= Floor(i, j) || z >= _height[k]) return false;
        return _gapLow is null || _gapHigh![k] <= _gapLow[k] || z <= _gapLow[k] || z >= _gapHigh[k];
    }

    // Material that holds a piece together: a kerf cell parts pieces even with material above or below the cut.
    private bool Joins(int k) => HasMaterial(k) && (_kerf is null || !_kerf[k]);

    private void ClearGap(int k)
    {
        if (_gapLow is not null) _gapLow[k] = _gapHigh![k] = 0;
        if (_kerf is not null) _kerf[k] = false;
        _layers?.Set(k, default);
    }

    private bool HasMaterial(int k) =>
        (_outside is null || !_outside[k]) && _height[k] > Math.Max(Bottom, _floor is null ? Bottom : _floor[k]) + 1e-4;

    /// <summary>Whether pieces were taken out (the stock may then be open at the bottom).</summary>
    public bool PiecesOut { get; private set; }

    /// <summary>Whether some cell's material starts above the bottom (see <see cref="Floor"/>).</summary>
    public bool HasFloor => _floor is not null;

    /// <summary>Lowest material of a cell: the bottom, or higher under a tapered wire wall or where a tilted tool cut.</summary>
    public float Floor(int i, int j) => Listed(j * Nx + i) is { IsEmpty: false } layers ? layers[0].Low : _floor is null ? (float)Bottom : _floor[j * Nx + i];

    /// <summary>Sets a cell's material to <paramref name="floor"/>–<paramref name="top"/>, or none.</summary>
    private void SetColumn(int i, int j, float floor, float top, bool empty)
    {
        int k = j * Nx + i;
        ClearGap(k);
        if (empty)
        {
            _outside ??= new bool[_height.Length];
            _outside[k] = true;
            _height[k] = (float)Bottom;
            if (_floor is not null) _floor[k] = (float)Bottom;
            PiecesOut = true;
            return;
        }
        if (_outside is not null) _outside[k] = false;
        _height[k] = top;
        if (floor > Bottom + 1e-6)
        {
            if (_floor is null)
            {
                _floor = new float[_height.Length];
                Array.Fill(_floor, (float)Bottom);
            }
            _floor[k] = floor;
        }
        else if (_floor is not null)
        {
            _floor[k] = (float)Bottom;
        }
    }

    /// <summary>
    /// Sets a cell's material to these stretches, from the bottom up, or none.
    /// </summary>
    /// <param name="operation">The one whose wire left it so.</param>
    internal void SetColumn(int i, int j, IReadOnlyList<(float Low, float High)> material, byte operation)
    {
        int c = j * Nx + i;
        (_wireBy ??= new byte[_height.Length])[c] = operation;
        if (material.Count == 0)
        {
            SetColumn(i, j, (float)Bottom, (float)Bottom, empty: true);
            return;
        }
        SetColumn(i, j, material[0].Low, material[^1].High, empty: material[^1].High <= material[0].Low + 1e-4f);
        if (_height[c] < Top - 1e-4)
            _cutBy[c] = operation;
        if (material.Count == 2)
        {
            SetGap(c, material[0].High, material[1].Low);
        }
        else if (material.Count > 2)
        {
            Span<float> ends = stackalloc float[2 * material.Count];
            for (int k = 0; k < material.Count; k++)
                (ends[2 * k], ends[2 * k + 1]) = material[k];
            SetLayers(c, ends, operation);
        }
    }

    /// <summary>The cells within a distance of a rectangle, cut off at the edges of the grid (none when the first is past the last).</summary>
    internal (int I0, int J0, int I1, int J1) CellsIn((double X0, double Y0, double X1, double Y1) area, double distance) =>
        (Math.Max(0, (int)Math.Floor((area.X0 - distance - Stock.Min.X) / Cell)), Math.Max(0, (int)Math.Floor((area.Y0 - distance - Stock.Min.Y) / Cell)),
            Math.Min(Nx - 1, (int)Math.Floor((area.X1 + distance - Stock.Min.X) / Cell)), Math.Min(Ny - 1, (int)Math.Floor((area.Y1 + distance - Stock.Min.Y) / Cell)));

    /// <summary>How far from the wire a cell parts the pieces: a closed line of cells even when the kerf is thinner than a cell.</summary>
    internal double KerfWidth(double radius) => Math.Max(radius, 0.71 * Cell);

    /// <summary>
    /// A leaning wire: takes the heights where the wire passes within its radius out of each column. The cells it
    /// goes through at the program plane part the pieces.
    /// </summary>
    internal CutResult CutRuled(IEnumerable<RuledPiece> pieces, double radius, double programPlane, double otherPlane, byte operation)
    {
        double span = otherPlane - programPlane;
        double tBottom = (Bottom - programPlane) / span, tTop = (Top - programPlane) / span;
        double low = Math.Min(tBottom, tTop), high = Math.Max(tBottom, tTop), plane = Math.Clamp(0, low, high);
        double kerf = KerfWidth(radius);
        double deepest = 0;
        Span<KerfSpan> spans = stackalloc KerfSpan[3];
        foreach (var piece in pieces)
        {
            var (i0, j0, i1, j1) = CellsIn(piece.Bounds(low, high), kerf);
            for (int j = j0; j <= j1; j++)
            {
                double y = CellY(j);
                int first = int.MaxValue, last = -1; // of the row, that were cut
                for (int i = i0; i <= i1; i++)
                {
                    int c = j * Nx + i;
                    if (_outside is not null && _outside[c])
                        continue;
                    double x = CellX(i);
                    if (piece.Distance(x, y, plane) <= kerf)
                    {
                        _kerf ??= new bool[_height.Length];
                        _kerf[c] = true;
                    }
                    double removed = 0;
                    bool touched = false;
                    int n = piece.Reach(x, y, radius, low, high, spans);
                    for (int k = 0; k < n; k++)
                    {
                        double za = programPlane + spans[k].From * span, zb = programPlane + spans[k].To * span;
                        float from = (float)Math.Max(Math.Min(za, zb), Bottom), to = (float)Math.Min(Math.Max(za, zb), Top);
                        double taken = RemoveInterval(c, from, to, operation);
                        removed += taken;
                        touched |= taken <= 0 && Touch(c, from, to, operation);
                    }
                    if (removed <= 0 && !touched)
                        continue;
                    deepest = Math.Max(deepest, removed);
                    if (i < first) first = i;
                    last = i;
                }
                if (last >= 0)
                    MarkDirty(first, last, j);
            }
        }
        return new CutResult(deepest, 0, 0);
    }

    /// <summary>
    /// Takes out the piece of material the cell belongs to (the cells joined to it side by side),
    /// as a slug falls out of a wire cut or a part off a profile cut through. Nothing happens when
    /// that piece is all the material left (not cut free yet). Returns the cells taken out.
    /// </summary>
    public int RemovePiece(int i, int j)
    {
        if (i < 0 || j < 0 || i >= Nx || j >= Ny || !Joins(j * Nx + i))
            return 0;
        var seen = new bool[_height.Length];
        var piece = new List<int>();
        var queue = new Queue<int>();
        int start = j * Nx + i;
        seen[start] = true;
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            int k = queue.Dequeue();
            piece.Add(k);
            int ci = k % Nx, cj = k / Nx;
            void Visit(int n)
            {
                if (!seen[n] && Joins(n))
                {
                    seen[n] = true;
                    queue.Enqueue(n);
                }
            }
            if (ci > 0) Visit(k - 1);
            if (ci < Nx - 1) Visit(k + 1);
            if (cj > 0) Visit(k - Nx);
            if (cj < Ny - 1) Visit(k + Nx);
        }

        int material = 0;
        for (int k = 0; k < _height.Length; k++)
        {
            if (Joins(k))
                material++;
        }
        if (piece.Count >= material)
            return 0;

        _outside ??= new bool[_height.Length];
        foreach (int k in piece)
        {
            _outside[k] = true;
            _height[k] = (float)Bottom;
            ClearGap(k);
        }
        PiecesOut = true;
        RemoveCrumbs();
        MarkAllDirty();
        return piece.Count;
    }

    /// <summary>What a leaning wire left standing in its kerf goes with the pieces, once there is none left on either side.</summary>
    private void RemoveCrumbs()
    {
        if (_kerf is null)
            return;
        var seen = new bool[_height.Length];
        var crumb = new List<int>();
        for (int start = 0; start < _height.Length; start++)
        {
            if (seen[start] || !_kerf[start] || !HasMaterial(start))
                continue;
            bool joined = false;
            crumb.Clear();
            crumb.Add(start);
            seen[start] = true;
            for (int at = 0; at < crumb.Count; at++)
            {
                int k = crumb[at], ci = k % Nx, cj = k / Nx;
                void Visit(int n)
                {
                    if (seen[n] || !HasMaterial(n))
                        return;
                    if (!_kerf[n])
                    {
                        joined = true;
                        return;
                    }
                    seen[n] = true;
                    crumb.Add(n);
                }
                if (ci > 0) Visit(k - 1);
                if (ci < Nx - 1) Visit(k + 1);
                if (cj > 0) Visit(k - Nx);
                if (cj < Ny - 1) Visit(k + Nx);
            }
            if (joined)
                continue;
            foreach (int k in crumb)
            {
                _outside![k] = true;
                _height[k] = (float)Bottom;
                ClearGap(k);
            }
        }
    }

    /// <summary>The cell under a program X / Y, or null outside the grid.</summary>
    public (int I, int J)? CellAt(double x, double y)
    {
        int i = (int)Math.Floor((x - Stock.Min.X) / Cell);
        int j = (int)Math.Floor((y - Stock.Min.Y) / Cell);
        return i < 0 || j < 0 || i >= Nx || j >= Ny ? null : (i, j);
    }

    /// <summary>Material height at a program X / Y (the nearest cell); null outside the stock.</summary>
    public double? HeightAt(double x, double y)
    {
        int i = (int)Math.Floor((x - Stock.Min.X) / Cell);
        int j = (int)Math.Floor((y - Stock.Min.Y) / Cell);
        return i < 0 || j < 0 || i >= Nx || j >= Ny || IsOutside(i, j) ? null : _height[j * Nx + i];
    }

    /// <summary>The highest place that is left of the stock.</summary>
    internal double Highest()
    {
        float highest = (float)Bottom;
        for (int c = 0; c < _height.Length; c++)
        {
            if (_height[c] > highest && _outside?[c] != true)
                highest = _height[c];
        }
        return highest;
    }

    /// <summary>
    /// Where a ray (program coordinates; the direction need not be unit length) first meets the
    /// material: on a column's top or on its side. Walls are found to within one cell. Null when
    /// the ray misses.
    /// </summary>
    public StockHit? Raycast(Vec3 origin, Vec3 direction)
    {
        // Entry and exit of the stock's box.
        double tEnter = 0, tExit = double.MaxValue;
        if (!Slab(origin.X, direction.X, Stock.Min.X, Stock.Max.X, ref tEnter, ref tExit)
            || !Slab(origin.Y, direction.Y, Stock.Min.Y, Stock.Max.Y, ref tEnter, ref tExit)
            || !Slab(origin.Z, direction.Z, Bottom, Top, ref tEnter, ref tExit))
            return null;

        var start = origin + direction * tEnter;
        int i = Math.Clamp((int)Math.Floor((start.X - Stock.Min.X) / Cell), 0, Nx - 1);
        int j = Math.Clamp((int)Math.Floor((start.Y - Stock.Min.Y) / Cell), 0, Ny - 1);
        int stepI = Math.Sign(direction.X), stepJ = Math.Sign(direction.Y);
        double NextT(double o, double d, int k, int step, double min) =>
            step == 0 ? double.MaxValue : (min + (k + (step > 0 ? 1 : 0)) * Cell - o) / d;
        double tNextX = NextT(origin.X, direction.X, i, stepI, Stock.Min.X);
        double tNextY = NextT(origin.Y, direction.Y, j, stepJ, Stock.Min.Y);
        double dtX = stepI == 0 ? double.MaxValue : Cell / Math.Abs(direction.X);
        double dtY = stepJ == 0 ? double.MaxValue : Cell / Math.Abs(direction.Y);

        double t0 = tEnter;
        for (int guard = 0; guard < Nx + Ny + 4; guard++)
        {
            double t1 = Math.Min(Math.Min(tNextX, tNextY), tExit);
            if (!IsOutside(i, j))
            {
                double h = _height[j * Nx + i];
                double z0 = origin.Z + direction.Z * t0, z1 = origin.Z + direction.Z * t1;
                if (Listed(j * Nx + i) is { IsEmpty: false } layers)
                {
                    if (MeetLayer(layers, z0, z1) is not double part)
                        goto next;
                    return new StockHit(origin + direction * (t0 + part * (t1 - t0)), i, j, OnSide: part <= 0 && (t0 > tEnter || z0 < h - 1e-6));
                }
                if (z0 <= h + 1e-9)
                    return new StockHit(origin + direction * t0, i, j, OnSide: t0 > tEnter || z0 < h - 1e-6);
                if (z1 <= h)
                {
                    double t = t0 + (z0 - h) / (z0 - z1) * (t1 - t0);
                    var p = origin + direction * t;
                    return new StockHit(new Vec3(p.X, p.Y, h), i, j, OnSide: false);
                }
            }
        next:
            if (t1 >= tExit)
                return null;
            t0 = t1;
            if (tNextX < tNextY)
            {
                i += stepI;
                tNextX += dtX;
            }
            else
            {
                j += stepJ;
                tNextY += dtY;
            }
            if (i < 0 || j < 0 || i >= Nx || j >= Ny)
                return null;
        }
        return null;
    }

    /// <summary>
    /// Where a ray that goes through a column from one height to another first meets one of its layers, as a part of
    /// that way (0: at once, on the column's side); null when it passes between them.
    /// </summary>
    private static double? MeetLayer(ReadOnlySpan<Layer> layers, double z0, double z1)
    {
        double? first = null;
        foreach (var layer in layers)
        {
            if (z0 >= layer.Low - 1e-9 && z0 <= layer.High + 1e-9)
                return 0;
            double face = z0 > layer.High ? layer.High : layer.Low;
            if (z0 > layer.High ? z1 > face : z1 < face)
                continue;
            double part = (face - z0) / (z1 - z0);
            if (first is null || part < first)
                first = part;
        }
        return first;
    }

    private static bool Slab(double o, double d, double min, double max, ref double tEnter, ref double tExit)
    {
        if (Math.Abs(d) < 1e-15)
            return o >= min && o <= max;
        double a = (min - o) / d, b = (max - o) / d;
        if (a > b)
            (a, b) = (b, a);
        tEnter = Math.Max(tEnter, a);
        tExit = Math.Min(tExit, b);
        return tEnter <= tExit;
    }

    /// <summary>
    /// Sweeps a tool along a move (or its first <paramref name="fraction"/>) and removes what
    /// it reaches. Reports the deepest cut and whether material stood in the way of the shank
    /// (above the flutes) or of the holder.
    /// </summary>
    /// <param name="from">The part of the move before this one is cut already.</param>
    public CutResult Cut(Move move, ToolDefinition tool, byte operation, double fraction = 1, double from = 0)
    {
        if (fraction <= from)
            return default;
        tool = tool.AtLeast(0.71 * Cell);
        if (move.IsRapid && tool.Shape != ToolShape.Wire && tool.Diameter > 4 * RapidSideTolerance)
        {
            // How deep a rapid goes into material is measured with the tool a hair thinner, so a
            // rapid that only grazes a finished wall (rounding in the program) is not a collision.
            var probe = CutPath(move, tool.Thinner(RapidSideTolerance), operation, from, fraction);
            var full = CutPath(move, tool, operation, from, fraction);
            return new CutResult(probe.Deepest, Math.Max(probe.Shank, full.Shank), Math.Max(probe.Holder, full.Holder)) { Grazes = full.Deepest >= MaterialSimulation.CollisionTolerance };
        }
        return CutPath(move, tool, operation, from, fraction);
    }

    /// <summary>What <see cref="Cut"/> would find along these moves of a tool, without taking anything away.</summary>
    internal CutResult Probe(IReadOnlyList<Move> moves, ToolDefinition tool)
    {
        bool upright = moves.All(m => m.Frame is null);
        if (upright && moves.All(m => Math.Min(m.Start.Z, m.End.Z) >= Top))
            return default;
        // The cells that the cutter can reach are kept and put back: with a tool that leans, all of them.
        var bounds = moves.Aggregate(Bounds3.Empty, (b, m) => b.Union(ArcMath.Bounds(m)));
        var (i0, j0, i1, j1) = !upright ? (0, 0, Nx - 1, Ny - 1)
            : CellsIn((bounds.Min.X, bounds.Min.Y, bounds.Max.X, bounds.Max.Y), new ToolProfile(tool.AtLeast(0.71 * Cell)).Radius + Cell);
        int width = Math.Max(0, i1 - i0 + 1), rows = width == 0 ? 0 : Math.Max(0, j1 - j0 + 1);
        var kept = (Heights: Keep(_height), CutBy: Keep(_cutBy), OpenedBy: Keep(_openedBy), GapLow: Keep(_gapLow), GapHigh: Keep(_gapHigh), BesideLow: Keep(_besideLow), BesideHigh: Keep(_besideHigh), Layers: rows == 0 ? null : _layers?.Keep(j0, rows), Dirty);

        var result = default(CutResult);
        foreach (var move in moves)
            result = result.Max(Cut(move, tool, 0));

        PutBack(kept.Heights, _height);
        PutBack(kept.CutBy, _cutBy);
        if (kept.OpenedBy is null) _openedBy = null;
        else PutBack(kept.OpenedBy, _openedBy);
        PutBack(kept.GapLow, _gapLow);
        PutBack(kept.GapHigh, _gapHigh);
        if (kept.BesideLow is null) _besideLow = _besideHigh = null;
        PutBack(kept.BesideLow, _besideLow);
        PutBack(kept.BesideHigh, _besideHigh);
        if (kept.Layers is not null)
            _layers!.PutBack(kept.Layers, j0);
        else if (rows > 0)
            _layers = null; // a custom shape has made it
        Dirty = kept.Dirty;
        _blockTops = null;
        return result;

        T[]? Keep<T>(T[]? cells)
        {
            if (cells is null)
                return null;
            var copy = new T[width * rows];
            for (int j = 0; j < rows; j++)
                Array.Copy(cells, (j0 + j) * Nx + i0, copy, j * width, width);
            return copy;
        }

        void PutBack<T>(T[]? copy, T[]? cells)
        {
            for (int j = 0; copy is not null && j < rows; j++)
                Array.Copy(copy, j * width, cells!, (j0 + j) * Nx + i0, width);
        }
    }

    /// <summary>Sideways allowance for rapids, mm.</summary>
    public const double RapidSideTolerance = 0.02;

    /// <summary>
    /// A leaning wire that goes once more along a face cut before and takes nothing: the face is now of this pass.
    /// Returns whether that changed anything.
    /// </summary>
    private bool Touch(int c, float low, float high, byte operation)
    {
        const float near = 1e-3f;
        bool Reaches(float z) => z >= low - near && z <= high + near;
        if (Listed(c) is { IsEmpty: false } listed)
        {
            Span<Layer> now = listed.Length <= 16 ? stackalloc Layer[listed.Length] : new Layer[listed.Length];
            bool any = false;
            for (int k = 0; k < now.Length; k++)
            {
                var layer = listed[k];
                now[k] = layer with
                {
                    LowBy = layer.Low > (float)Bottom + near && Reaches(layer.Low) ? operation : layer.LowBy,
                    HighBy = layer.High < Top - near && Reaches(layer.High) ? operation : layer.HighBy,
                };
                any |= now[k] != layer;
            }
            if (any)
            {
                _layers!.Set(c, now);
                _cutBy[c] = now[^1].HighBy;
            }
            return any;
        }
        float floor = _floor is null ? (float)Bottom : _floor[c];
        bool empty = _height[c] <= floor + 1e-5f;
        bool top = empty || (_height[c] < Top - near && Reaches(_height[c]));
        bool inside = empty || (floor > Bottom + near && Reaches(floor))
            || (_gapLow is not null && _gapHigh![c] > _gapLow[c] && (Reaches(_gapLow[c]) || Reaches(_gapHigh[c])));
        bool changed = (top && _cutBy[c] != operation) || (inside && WireBy(c) != operation);
        if (top) _cutBy[c] = operation;
        if (inside) (_wireBy ??= new byte[_height.Length])[c] = operation;
        return changed;
    }

    /// <summary>
    /// Takes the heights <paramref name="low"/>–<paramref name="high"/> out of a column, for a leaning wire. One gap in a column
    /// is kept beside its height; where a second one opens, the column gets a list of its layers.
    /// Returns how much material was taken.
    /// </summary>
    private double RemoveInterval(int c, float low, float high, byte operation)
    {
        if (!Listed(c).IsEmpty)
        {
            double all = Thickness(c);
            if (!RemoveLayers(c, low, high, operation, out _, out _))
                return 0;
            (_wireBy ??= new byte[_height.Length])[c] = operation;
            return all - (Listed(c).IsEmpty ? _height[c] - (float)Bottom : Thickness(c));
        }
        float floor = _floor is null ? (float)Bottom : _floor[c];
        float top = _height[c];
        if (top <= floor + 1e-5f || high <= floor || low >= top || high <= low)
            return 0;
        Span<float> before = stackalloc float[4];
        int n = 0;
        if (_gapLow is not null && _gapHigh![c] > _gapLow[c] && _gapLow[c] > floor && _gapHigh[c] < top)
        {
            before[0] = floor; before[1] = _gapLow[c]; before[2] = _gapHigh[c]; before[3] = top;
            n = 2;
        }
        else
        {
            before[0] = floor; before[1] = top;
            n = 1;
        }
        Span<float> after = stackalloc float[6];
        int m = 0;
        double kept = 0, had = 0;
        for (int p = 0; p < n; p++)
        {
            float a = before[2 * p], b = before[2 * p + 1];
            had += b - a;
            void Keep(float x, float y, Span<float> into, ref int count, ref double total)
            {
                if (y > x + 1e-4f && count < 3)
                {
                    into[2 * count] = x;
                    into[2 * count + 1] = y;
                    count++;
                    total += y - x;
                }
            }
            Keep(a, Math.Min(b, low), after, ref m, ref kept);
            Keep(Math.Max(a, high), b, after, ref m, ref kept);
        }
        double removed = had - kept;
        if (removed <= 1e-6)
            return 0;
        (_wireBy ??= new byte[_height.Length])[c] = operation;
        // The top takes the operation's colour only where the top itself was cut (a kerf deep in
        // the column leaves the top face as it was).
        if (m == 0 || after[2 * m - 1] < top - 1e-4f)
            _cutBy[c] = operation;
        if (m == 0)
        {
            _height[c] = (float)Bottom;
            SetFloor(c, (float)Bottom);
            SetGap(c, 0, 0);
            return removed;
        }
        SetFloor(c, after[0]);
        _height[c] = after[2 * m - 1];
        if (m == 1)
            SetGap(c, 0, 0);
        else if (m == 2)
            SetGap(c, after[1], after[2]);
        else
            SetLayers(c, after, operation);
        return removed;
    }

    /// <summary>Gives a column a list of its layers, for more than one gap.</summary>
    /// <param name="ends">The lower and the upper end of each, from the bottom up.</param>
    private void SetLayers(int c, ReadOnlySpan<float> ends, byte operation)
    {
        int n = ends.Length / 2;
        Span<Layer> layers = stackalloc Layer[n];
        for (int k = 0; k < n; k++)
        {
            layers[k] = new Layer(ends[2 * k], ends[2 * k + 1], k == 0 && ends[0] <= (float)Bottom ? (byte)0 : operation,
                k == n - 1 ? _cutBy[c] : operation);
        }
        SetFloor(c, (float)Bottom);
        SetGap(c, 0, 0);
        (_layers ??= new LayerGrid(Nx, Ny)).Set(c, layers);
    }

    private double Thickness(int c)
    {
        double all = 0;
        foreach (var layer in Listed(c))
            all += layer.High - layer.Low;
        return all;
    }

    private void SetFloor(int c, float floor)
    {
        if (floor > Bottom + 1e-6)
        {
            if (_floor is null)
            {
                _floor = new float[_height.Length];
                Array.Fill(_floor, (float)Bottom);
            }
            _floor[c] = floor;
        }
        else if (_floor is not null)
        {
            _floor[c] = (float)Bottom;
        }
    }

    private void SetGap(int c, float low, float high)
    {
        if (high > low)
        {
            _gapLow ??= new float[_height.Length];
            _gapHigh ??= new float[_height.Length];
        }
        if (_gapLow is null)
            return;
        _gapLow[c] = high > low ? low : 0;
        _gapHigh![c] = high > low ? high : 0;
    }

    /// <summary>
    /// A move, or a part of it, in the pieces that the whole move is cut in: chords of an arc, steps of a slope. A piece that is not
    /// finished yet is cut as far as the tool has come, by a hair less than it takes; once the tool is through, the whole piece is cut. So
    /// the stock after a move is the same to the last bit, in however many parts it was cut.
    /// </summary>
    private CutResult CutPath(Move move, ToolDefinition tool, byte operation, double from, double to)
    {
        var profile = new ToolProfile(tool);
        var result = default(CutResult);
        var a = move.Start;
        int chords = move.IsArc ? Math.Max(1, ArcMath.SegmentCount(move, 0.002)) : 1;
        for (int k = 1; k <= chords; k++)
        {
            double start = (double)(k - 1) / chords, end = (double)k / chords;
            if (start >= to)
                break;
            var b = move.IsArc ? ArcMath.PointAt(move, end) : move.End;
            if (end > from)
                result = result.Max(CutStraight(a, b, move.Frame, tool, profile, operation, (from - start) * chords, end <= to ? 1 : (to - start) * chords));
            a = b;
        }
        return result;
    }

    /// <summary>How much thinner and higher a tool is where it is still on its way: more than the rounding of a cut, less than anybody sees, mm.</summary>
    private const double Hair = 1e-5;

    /// <summary>A straight piece of a move between two parts of it; <paramref name="from"/> and before is cut already.</summary>
    private CutResult CutStraight(Vec3 a, Vec3 b, PlaneFrame? frame, ToolDefinition tool, in ToolProfile profile, byte operation, double from, double to)
    {
        if (frame is null && Math.Min(a.Z, b.Z) >= Top && !profile.IsWire)
            return default; // above the stock: nothing to touch
        int steps = StepsOf(a, b, frame, profile);
        var result = default(CutResult);
        for (int k = Math.Max(1, (int)(from * steps)); k <= steps; k++)
        {
            double start = (double)(k - 1) / steps, end = (double)k / steps;
            if (start >= to)
                break;
            if (end <= from)
                continue;
            var (p, q) = (k == 1 ? a : Vec3.Lerp(a, b, start), k == steps ? b : Vec3.Lerp(a, b, end));
            result = result.Max(end <= to ? CutStep(p, q, frame, profile, operation)
                : CutPartOfStep(p, q, frame, new ToolProfile(tool.Thinner(Hair)), operation, Math.Max(0, from * steps - k + 1), to * steps - k + 1));
        }
        return result;
    }

    /// <summary>A part of a step: where the tool is. A custom shape cuts it at the height that all of the step is cut at, except straight down.</summary>
    private CutResult CutPartOfStep(Vec3 a, Vec3 b, PlaneFrame? frame, in ToolProfile thinner, byte operation, double from, double to)
    {
        var axis = frame?.Z ?? new Vec3(0, 0, 1);
        double Height(Vec3 p) => axis.X * (p.X - a.X) + axis.Y * (p.Y - a.Y) + axis.Z * (p.Z - a.Z);
        double way = Height(b), rise = Math.Abs(way);
        var (p, q) = (Vec3.Lerp(a, b, from), Vec3.Lerp(a, b, to));
        if (thinner.Form is null)
            return CutStep(p + axis * Hair, q + axis * Hair, frame, thinner, operation);
        if ((b - a - axis * way).Length < 1e-9 && (frame is null || !thinner.Form.CutsUnder))
            rise *= to - from;
        else
            (p, q) = (p + axis * (Math.Min(way, 0) - Height(p)), q + axis * (Math.Min(way, 0) - Height(q)));
        // What a tool leaves over it has an upper end too: that one is not moved.
        var up = thinner.Form.CutsUnder ? default : axis * Hair;
        return CutStep(p + up, q + up, frame, thinner, operation, rise, Math.Max(a.Z, b.Z));
    }

    /// <summary>
    /// The steps to cut a straight sweep in. One that is level or upright is one step; a slope is cut in steps no more than half a cell high, so
    /// that the shank and the holder meet what the cutter has left up to there. The usual tools cut each step as it slopes, a custom shape
    /// cuts it level, at its lower end.
    /// </summary>
    private int StepsOf(Vec3 a, Vec3 b, PlaneFrame? frame, in ToolProfile tool)
    {
        if (frame is { } tilted)
            return TiltedSweep.Steps(a, b, tilted, Cell * 0.5, plunges: tool.Form is { CutsUnder: true });
        double dz = Math.Abs(b.Z - a.Z), dxy = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
        return dxy < 1e-9 || dz < 1e-9 ? 1 : (int)Math.Clamp(Math.Ceiling(dz / (Cell * 0.5)), 1, 20_000);
    }

    /// <summary>About how many steps a whole move is cut in.</summary>
    internal double StepsOf(Move move)
    {
        var axis = move.Frame?.Z ?? new Vec3(0, 0, 1);
        var way = move.End - move.Start;
        double along = axis.X * way.X + axis.Y * way.Y + axis.Z * way.Z;
        return !move.IsArc && (way - axis * along).Length < 1e-9 ? 1 : Math.Abs(along) / (Cell * 0.5); // straight down is one
    }

    /// <param name="rise">How much higher than the lower end the tool also was, when the two ends do not tell.</param>
    /// <param name="highest">The height of the tip at the higher end of the whole step, when this is a part of it.</param>
    private CutResult CutStep(Vec3 a, Vec3 b, PlaneFrame? frame, in ToolProfile tool, byte operation, double? rise = null, double? highest = null) =>
        frame is { } tilted ? CutTilted(a, b, tilted, tool, operation, rise)
        : tool.Form is { CutsUnder: true } ? CutLevelUnder(a.X, a.Y, b.X, b.Y, Math.Min(a.Z, b.Z), rise ?? Math.Abs(b.Z - a.Z), highest ?? Math.Max(a.Z, b.Z), tool, operation)
        : CutUpright(a, b, tool, operation);

    internal static IEnumerable<Vec3> Polyline(Move move, double fraction, double from = 0, double chord = 0.002)
    {
        if (!move.IsArc)
        {
            yield return fraction >= 1 ? move.End : Vec3.Lerp(move.Start, move.End, fraction);
            yield break;
        }
        int pieces = Math.Max(1, ArcMath.SegmentCount(move, chord));
        int n = Math.Max(1, (int)Math.Ceiling(pieces * (fraction - from)));
        for (int k = 1; k <= n; k++)
            yield return ArcMath.PointAt(move, from + (fraction - from) * k / n);
    }

    /// <summary>How far material stands above the lower face of a cylinder about the axis of a tool, along a move; nothing is taken away.</summary>
    internal double Stands(Move move, double radius, double bottom)
    {
        double most = 0;
        var from = move.Start;
        if (move.Frame is null && Math.Min(move.Start.Z, ArcMath.Bounds(move).Min.Z) + bottom >= Top)
            return 0;
        foreach (var point in Polyline(move, 1))
        {
            int steps = move.Frame is { } tilted ? TiltedSweep.Steps(from, point, tilted, 4 * Cell) : (int)Math.Clamp(Math.Ceiling(Math.Abs(point.Z - from.Z) / (4 * Cell)), 1, 1000);
            var a = from;
            for (int k = 1; k <= steps; k++)
            {
                var b = Vec3.Lerp(from, point, (double)k / steps);
                most = Math.Max(most, move.Frame is { } frame ? Meets(TiltedSweep.Cylinder(a, b, frame, radius, bottom)) : Above(a.X, a.Y, b.X, b.Y, OutlinePiece.From(radius, bottom), Math.Min(a.Z, b.Z)));
                a = b;
            }
            from = point;
        }
        return most;
    }

    /// <summary>
    /// How far material stands over the lower side of a piece of an upright tool on a level way (0 if none), before the tool cuts.
    /// </summary>
    /// <param name="tip">The height of the tip, and <paramref name="rise"/> how much higher it also was.</param>
    private double Above(double ax, double ay, double bx, double by, in OutlinePiece piece, double tip, double rise = 0)
    {
        double level = tip + piece.Bottom, radius = piece.Radius;
        if (level >= Top)
            return 0;
        bool widens = piece.RadiusTop > piece.RadiusBottom;
        int i0 = Math.Max(0, (int)Math.Floor((Math.Min(ax, bx) - radius - Stock.Min.X) / Cell));
        int i1 = Math.Min(Nx - 1, (int)Math.Floor((Math.Max(ax, bx) + radius - Stock.Min.X) / Cell));
        int j0 = Math.Max(0, (int)Math.Floor((Math.Min(ay, by) - radius - Stock.Min.Y) / Cell));
        int j1 = Math.Min(Ny - 1, (int)Math.Floor((Math.Max(ay, by) + radius - Stock.Min.Y) / Cell));
        double ux = bx - ax, uy = by - ay, len2 = ux * ux + uy * uy, r2 = radius * radius;
        double highest = 0;
        for (int j = j0; j <= j1; j++)
        {
            double py = CellY(j) - ay;
            for (int i = i0; i <= i1; i++)
            {
                int c = j * Nx + i;
                if (_height[c] <= level || (_outside is not null && _outside[c]))
                    continue;
                double px = CellX(i) - ax;
                double t = len2 > 0 ? Math.Clamp((px * ux + py * uy) / len2, 0, 1) : 0;
                double ex = px - t * ux, ey = py - t * uy;
                double d2 = ex * ex + ey * ey;
                if (d2 > r2)
                    continue;
                double from = widens ? level + piece.RiseAt(Math.Sqrt(d2)) : level;
                if (Listed(c) is { IsEmpty: false } layers && !double.IsInfinity(piece.End))
                {
                    // Under and over what stands there, too.
                    double to = tip + rise + piece.EndAt(Math.Sqrt(d2));
                    foreach (var layer in layers)
                    {
                        if (layer.Low < to && layer.High > from)
                            highest = Math.Max(highest, Math.Min(layer.High, to) - from);
                    }
                    continue;
                }
                highest = Math.Max(highest, _height[c] - from);
            }
        }
        return highest;
    }

    /// <summary>
    /// Keeps what a tool with a neck leaves standing over its flutes, beside the neck. The stock has it no more, as if the flutes went on up, but
    /// the neck runs into it when the tool goes on to that side, in however short pieces.
    /// </summary>
    private void LeaveBeside(int c, float low, float high)
    {
        _besideLow ??= new float[_height.Length];
        _besideHigh ??= new float[_height.Length];
        bool more = _besideHigh[c] > _besideLow[c];
        (_besideLow[c], _besideHigh[c]) = (more ? Math.Min(low, _besideLow[c]) : low, more ? Math.Max(high, _besideHigh[c]) : high);
    }

    /// <summary>
    /// What was left beside a neck (<see cref="LeaveBeside"/>), on a step of an upright tool: its flutes take what they reach, and its shank runs into the
    /// rest. Returns how far that stands over the flutes.
    /// </summary>
    private double MeetBeside(Vec3 a, Vec3 b, in ToolProfile tool)
    {
        double r = tool.Radius, z = Math.Min(a.Z, b.Z), reached = Math.Max(a.Z, b.Z) + tool.FluteLength, most = 0;
        double shank = Math.Min(r, tool.ShankRadius) - RapidSideTolerance, shank2 = shank > 0 ? shank * shank : -1;
        double ux = b.X - a.X, uy = b.Y - a.Y, len2 = ux * ux + uy * uy, inverse = len2 > 0 ? 1 / len2 : 0;
        var (i0, j0, i1, j1) = CellsIn((Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)), r);
        var xs = CellXs;
        for (int j = j0; j <= j1; j++)
        {
            double py = CellY(j) - a.Y;
            for (int c = j * Nx + i0; c <= j * Nx + i1; c++)
            {
                ref float low = ref _besideLow![c];
                ref float high = ref _besideHigh![c];
                if (high <= low || high <= z)
                    continue;
                double px = xs[c - j * Nx] - a.X, t = Math.Clamp((px * ux + py * uy) * inverse, 0, 1), ex = px - t * ux, ey = py - t * uy, d2 = ex * ex + ey * ey;
                if (d2 > r * r)
                    continue;
                if (d2 <= shank2 && high > reached)
                {
                    most = Math.Max(most, high - z - tool.FluteLength);
                    low = high;
                }
                else if (z + tool.HeightAt(Math.Sqrt(d2)) is var under && under <= low)
                {
                    low = Math.Max(low, (float)reached);
                }
                else if (reached >= high)
                {
                    high = Math.Min(high, (float)under);
                }
            }
        }
        return most;
    }

    /// <summary>A step of an upright tool that cuts from above. The shank and the holder are taken level, at its lower end.</summary>
    private CutResult CutUpright(Vec3 a, Vec3 b, in ToolProfile tool, byte operation)
    {
        double ax = a.X, ay = a.Y, bx = b.X, by = b.Y, z = Math.Min(a.Z, b.Z);
        if (z >= Top && !tool.IsWire)
            return default;
        // The holder first, against the material as it is before this cut.
        double holder = 0;
        double way = Math.Abs(b.Z - a.Z);
        foreach (var piece in OnlyCuts ? [] : tool.Holder)
            holder = Math.Max(holder, Above(ax, ay, bx, by, piece, z, way));
        double shankLevel = z + tool.FluteLength;
        double r = tool.Radius;
        // Beside a neck there is room: what the flutes reach on their way down is no longer there when it comes.
        bool necked = !OnlyCuts && tool.Form is null && !tool.IsWire && tool.ShankRadius < r - RapidSideTolerance;
        double reached = necked ? Math.Max(a.Z, b.Z) + tool.FluteLength : shankLevel;
        double shank = !OnlyCuts && tool.ShankRadius > r + 1e-6 ? Above(ax, ay, bx, by, OutlinePiece.From(tool.ShankRadius, tool.FluteLength), z) : 0;
        foreach (var piece in OnlyCuts ? [] : tool.Shank)
            shank = Math.Max(shank, Above(ax, ay, bx, by, piece, z, way));
        if (_besideLow is not null && !OnlyCuts && !tool.IsWire)
            shank = Math.Max(shank, MeetBeside(a, b, tool));
        double shank2 = (tool.ShankRadius + 1e-6) * (tool.ShankRadius + 1e-6);
        int i0 = Math.Max(0, (int)Math.Floor((Math.Min(ax, bx) - r - Stock.Min.X) / Cell));
        int i1 = Math.Min(Nx - 1, (int)Math.Floor((Math.Max(ax, bx) + r - Stock.Min.X) / Cell));
        int j0 = Math.Max(0, (int)Math.Floor((Math.Min(ay, by) - r - Stock.Min.Y) / Cell));
        int j1 = Math.Min(Ny - 1, (int)Math.Floor((Math.Max(ay, by) + r - Stock.Min.Y) / Cell));
        if (i0 > i1 || j0 > j1)
            return new CutResult(0, shank, holder);

        double ux = bx - ax, uy = by - ay;
        double len2 = ux * ux + uy * uy;
        double inverse = len2 > 0 ? 1 / len2 : 0;
        double r2 = r * r, touch2 = (r + 1e-6) * (r + 1e-6);
        double deepest = 0;
        // The tool never leaves material below its tip (the wire: below the bottom), so a cell already at or
        // below that is skipped before any arithmetic: most cells of a finishing or second pass.
        float floor = tool.IsWire ? (float)Bottom : Math.Max((float)z, (float)Bottom);
        bool flat = tool.IsFlat;
        double length = Math.Sqrt(len2), slope = length < 1e-9 || tool.IsWire || tool.Form is not null ? 0 : (b.Z - a.Z) / length;
        var xs = CellXs;
        for (int j = j0; j <= j1; j++)
        {
            double py = CellY(j) - ay;
            int row = j * Nx;
            int first = int.MaxValue, last = -1; // of the row, that were cut
            for (int i = i0; i <= i1; i++)
            {
                int c = row + i;
                // Where a wire passed before there is nothing left to cut, but the wall beside it is of the last pass.
                bool passed = _height[c] <= floor;
                if (passed && (!tool.IsWire || _cutBy[c] == operation))
                    continue;
                double px = xs[i] - ax;
                double t = Math.Clamp((px * ux + py * uy) * inverse, 0, 1);
                double ex = px - t * ux, ey = py - t * uy;
                double d2 = ex * ex + ey * ey;
                if (d2 > (passed ? touch2 : r2))
                    continue;
                if (_outside is not null && _outside[c])
                    continue;
                if (passed)
                {
                    _cutBy[c] = operation;
                    if (i < first) first = i;
                    last = i;
                    continue;
                }
                float h;
                if (slope != 0)
                {
                    double beside = px * uy - py * ux;
                    h = Math.Max((float)(a.Z + tool.LowestAt((px * ux + py * uy) / length, beside * beside * inverse, length, slope)), (float)Bottom);
                }
                else
                {
                    h = flat ? floor : Math.Max((float)(z + tool.HeightAt(Math.Sqrt(d2))), (float)Bottom);
                }
                if (h >= _height[c])
                    continue;
                if (_height[c] > reached)
                {
                    if (d2 <= shank2)
                        shank = Math.Max(shank, _height[c] - shankLevel);
                    else if (necked)
                        LeaveBeside(c, Math.Max((float)reached, h), _height[c]);
                }
                if (!Listed(c).IsEmpty)
                {
                    // Under a tilted cut: the layers above the tool's end go, and the top may drop to the one below.
                    deepest = Math.Max(deepest, _height[c] - h);
                    RemoveLayers(c, h, float.PositiveInfinity, operation, out _, out _);
                    if (i < first) first = i;
                    last = i;
                    continue;
                }
                deepest = Math.Max(deepest, _height[c] - h);
                _height[c] = h;
                _cutBy[c] = operation;
                if (_gapLow is not null && _gapHigh![c] > _gapLow[c] && h <= _gapHigh[c])
                {
                    // Down into a leaning wire's kerf: the material now ends below it.
                    if (h > _gapLow[c]) _height[c] = _gapLow[c];
                    _gapLow[c] = _gapHigh[c] = 0;
                }
                if (i < first) first = i;
                last = i;
            }
            if (last >= 0)
                MarkDirty(first, last, j);
        }
        return new CutResult(deepest, shank, holder);
    }
}
