using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>Material of a column between two heights, with the operations that cut its lower and its upper face (0 = never cut).</summary>
public readonly record struct Layer(float Low, float High, byte LowBy, byte HighBy);

/// <summary>
/// Tilted tools (3+2 machining) also cut under material. A column they cut like that keeps all its layers of
/// material, from the bottom up; the others stay a single height.
/// </summary>
public sealed partial class Heightmap
{
    /// <summary>Layers of the columns that are not simply solid from the bottom to their height.</summary>
    private LayerGrid? _layers;

    /// <summary>Whether a tilted tool has cut the stock: then <see cref="LayersOf"/> tells what is in each column.</summary>
    public bool HasLayers => _layers is not null;

    /// <summary>The material of a column, from the bottom up; returns how many layers there are (none: nothing left).</summary>
    public int LayersOf(int i, int j, out Layer first, out ReadOnlySpan<Layer> all)
    {
        int c = j * Nx + i;
        all = Listed(c);
        if (!all.IsEmpty)
        {
            first = all[0];
            return all.Length;
        }
        float low = _floor is null ? (float)Bottom : _floor[c];
        first = new Layer(low, _height[c], low > (float)Bottom ? WireBy(c) : (byte)0, _cutBy[c]);
        return (_outside is null || !_outside[c]) && _height[c] > low + Thinnest ? 1 : 0;
    }

    /// <summary>The list of a column that has one, else nothing.</summary>
    private ReadOnlySpan<Layer> Listed(int c) => _layers is null ? default : _layers[c];

    private byte WireBy(int c) => _wireBy is null ? (byte)0 : _wireBy[c];

    /// <summary>
    /// The operation that opened a column from the top. Mostly the one that cut it last; but a T-slot cutter that goes deeper in a slot takes only
    /// what is at the height of its head, and the walls over it stay those of the slot. Then this is kept beside it: the operation that
    /// went deeper and the one before, valid for as long as the first is still the last one in the column.
    /// </summary>
    internal byte OpenedBy(int i, int j) => OpenedBy(j * Nx + i);

    private byte OpenedBy(int c) => _openedBy is not null && _openedBy[c] >> 8 is var under && under != 0 && under == _cutBy[c] ? (byte)_openedBy[c] : _cutBy[c];

    /// <summary>Whether every column is solid from the bottom to its height: no holes from the side, pieces taken out or leaning kerfs.</summary>
    internal bool IsPlain => _layers is null && _floor is null && _gapLow is null && _outside is null;

    /// <summary>Whether a column has holes or gaps between its material.</summary>
    internal bool HasSeveralLayers(int i, int j) => Listed(j * Nx + i).Length > 1 || Gap(i, j) is not null;

    /// <summary>The material of a column from the bottom up, with a leaning wire's kerf left out.</summary>
    /// <param name="buffer">Room for two layers, used when the column has no list of its own.</param>
    internal ReadOnlySpan<Layer> Solid(int i, int j, Span<Layer> buffer)
    {
        int n = LayersOf(i, j, out var layer, out var all);
        if (!all.IsEmpty)
            return all;
        if (n == 0)
            return [];
        if (Gap(i, j) is not { } gap || gap.High <= layer.Low || gap.Low >= layer.High)
        {
            buffer[0] = layer;
            return buffer[..1];
        }
        n = 0;
        if (gap.Low > layer.Low + Thinnest) buffer[n++] = layer with { High = gap.Low, HighBy = WireBy(j * Nx + i) };
        if (gap.High < layer.High - Thinnest) buffer[n++] = layer with { Low = gap.High, LowBy = WireBy(j * Nx + i) };
        return buffer[..n];
    }

    /// <summary>A round bar along X, with its hole: each column has material between the lower and the upper side of the circle.</summary>
    private void LayBar(StockBox bar)
    {
        _layers = new LayerGrid(Nx, Ny);
        double outside = bar.Diameter / 2, inside = bar.Bore / 2;
        for (int j = 0; j < Ny; j++)
        {
            double y = CellY(j) - bar.CentreY;
            float High(double radius) => (float)Math.Sqrt(Math.Max(0, radius * radius - y * y));
            float half = Math.Max(High(outside), 2 * Thinnest), hole = High(inside), middle = (float)bar.CentreZ;
            ReadOnlySpan<Layer> column = hole > 0
                ? [new Layer(middle - half, middle - hole, 0, 0), new Layer(middle + hole, middle + half, 0, 0)]
                : [new Layer(middle - half, middle + half, 0, 0)];
            for (int i = 0; i < Nx; i++)
                _layers.Set(j * Nx + i, column);
            Array.Fill(_height, middle + half, j * Nx, Nx);
        }
    }

    /// <summary>Thinner material than this is rounding, mm.</summary>
    private const float Thinnest = 1e-4f;

    /// <summary>
    /// Takes the heights <paramref name="low"/>–<paramref name="high"/> out of a column. Gives the lowest and the
    /// highest material taken, or false when there was none.
    /// </summary>
    private bool RemoveLayers(int c, float low, float high, byte operation, out float from, out float to)
    {
        from = float.PositiveInfinity;
        to = float.NegativeInfinity;
        if (high <= low || (_outside is not null && _outside[c]))
            return false;
        Span<Layer> solid = [new Layer((float)Bottom, _height[c], 0, _cutBy[c])];
        scoped var layers = _layers![c];
        if (layers.IsEmpty)
            layers = solid;
        // Each layer is left as it is, cut shorter at one end, or in two.
        Span<Layer> left = layers.Length < 16 ? stackalloc Layer[2 * layers.Length] : new Layer[2 * layers.Length];
        int kept = 0;
        foreach (var layer in layers)
        {
            float a = Math.Max(layer.Low, low), b = Math.Min(layer.High, high);
            if (b <= a)
            {
                left[kept++] = layer;
                continue;
            }
            from = Math.Min(from, a);
            to = Math.Max(to, b);
            if (a > layer.Low + Thinnest) left[kept++] = layer with { High = a, HighBy = operation };
            if (b < layer.High - Thinnest) left[kept++] = layer with { Low = b, LowBy = operation };
        }
        if (to <= from)
            return false;

        var last = kept == 0 ? new Layer((float)Bottom, (float)Bottom, 0, operation) : left[kept - 1];
        _height[c] = last.High;
        _cutBy[c] = last.HighBy;
        // A column that is solid from the bottom up needs no list.
        _layers.Set(c, kept == 0 || kept == 1 && last.Low <= (float)Bottom ? default : left[..kept]);
        return true;
    }

    /// <summary>What one row of cells found while a tilted tool was swept over it.</summary>
    private struct RowCut
    {
        public int First, Last;
        public double Deepest, Shank, Holder;
    }

    /// <summary>Cells to look at in a sweep from which on it is worth spreading its rows over several threads.</summary>
    private const int ParallelCells = 4_000;

    /// <summary>One processor stays free for everything else on the computer; more than a few threads for the rows of one sweep mostly wait for each other.</summary>
    private static readonly ParallelOptions Threads = new() { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 1, 1, 4) };

    /// <summary>A step of the sweep of a tool that stands along <paramref name="frame"/>'s Z, level at the lower of its two ends.</summary>
    private CutResult CutTilted(Vec3 a, Vec3 b, PlaneFrame frame, in ToolProfile tool, byte operation, double? rise)
    {
        if (tool.Form is not null)
            return CutTiltedForm(a, b, frame, tool, operation, rise);
        // The holder first, against the material as it is before this cut.
        double holder = 0;
        foreach (var piece in OnlyCuts ? [] : tool.Holder)
            holder = Meets(a, b, frame, piece, holder);
        double shank = !OnlyCuts && tool.ShankRadius > tool.Radius + 1e-6 ? Meets(TiltedSweep.Cylinder(a, b, frame, tool.ShankRadius, tool.FluteLength)) : 0;
        // What the flutes reach on the way down is no longer there when a neck comes.
        double passed = tool.ShankRadius < tool.Radius - RapidSideTolerance ? Math.Abs(frame.ToPlane(b - a).Z) : 0;
        var cut = Remove(TiltedSweep.Cutter(a, b, frame, tool), tool.FluteLength + passed, operation);
        return cut with { Holder = holder, Shank = Math.Max(cut.Shank, shank) };
    }

    /// <summary>The highest corner of the stock along a tilted tool's axis: a part of the tool above it is clear of everything.</summary>
    private double Farthest(in TiltedSweep sweep)
    {
        double most = double.NegativeInfinity;
        foreach (double x in (ReadOnlySpan<double>)[Stock.Min.X, Stock.Max.X])
        {
            foreach (double y in (ReadOnlySpan<double>)[Stock.Min.Y, Stock.Max.Y])
                most = Math.Max(most, Math.Max(sweep.Along(x, y, Bottom), sweep.Along(x, y, Top)));
        }
        return most;
    }

    /// <summary>A cone is looked at in cylinders that are nowhere farther from it than this, mm.</summary>
    private const double ConeStep = 0.05;

    /// <summary>How far material stands over the lower end of a piece of a tilted tool, inside it, when that is more than is known already.</summary>
    private double Meets(Vec3 a, Vec3 b, PlaneFrame frame, in OutlinePiece piece, double most)
    {
        // The cylinder round a cone first, and its halves only when that is not clear.
        double found = Meets(TiltedSweep.Cylinder(a, b, frame, piece.Radius, piece.Bottom, piece.End));
        if (found <= most)
            return most;
        if (Math.Abs(piece.RadiusTop - piece.RadiusBottom) <= ConeStep)
            return found;
        var (lower, upper) = piece.Halves();
        return Meets(a, b, frame, upper, Meets(a, b, frame, lower, most));
    }

    /// <summary>How far material stands above the lower face of a cylinder about the tool's axis, inside it (0 = clear).</summary>
    private double Meets(TiltedSweep sweep) => Sweep(sweep, static (Heightmap map, int c, double x, double y, in TiltedSweep sweep, double _, byte _, RowCut row) =>
    {
        if (!sweep.Reach(x, y, map.Bottom, map._height[c], out double low, out double high))
            return row;
        int n = map.LayersOf(c % map.Nx, c / map.Nx, out var layer, out var all);
        for (int k = 0; k < n; k++)
        {
            if (!all.IsEmpty) layer = all[k];
            double a = Math.Max(low, layer.Low), b = Math.Min(high, layer.High);
            if (b > a)
                row.Holder = Math.Max(row.Holder, Math.Max(sweep.Along(x, y, a), sweep.Along(x, y, b)) - sweep.Level);
        }
        return row;
    }, 0, 0).Holder;

    private CutResult Remove(TiltedSweep sweep, double fluteLength, byte operation)
    {
        _layers ??= new LayerGrid(Nx, Ny);
        return Sweep(sweep, static (Heightmap map, int c, double x, double y, in TiltedSweep sweep, double fluteLength, byte operation, RowCut row) =>
        {
            if (!sweep.Reach(x, y, map.Bottom, map._height[c], out double low, out double high, map.Top)
                || !map.RemoveLayers(c, (float)low, (float)high, operation, out float from, out float to))
                return row;
            row.Deepest = Math.Max(row.Deepest, Math.Max(sweep.Above(x, y, from), sweep.Above(x, y, to)));
            row.Shank = Math.Max(row.Shank, Math.Max(sweep.Along(x, y, from), sweep.Along(x, y, to)) - sweep.Level - fluteLength);
            int i = c % map.Nx;
            row.First = Math.Min(row.First, i);
            row.Last = Math.Max(row.Last, i);
            return row;
        }, fluteLength, operation);
    }

    private delegate RowCut CellAction(Heightmap map, int c, double x, double y, in TiltedSweep sweep, double fluteLength, byte operation, RowCut row);

    /// <summary>The cells a tilted sweep may meet: the first row, the range of columns in each, and how many they are; null when there are none.</summary>
    internal (int Row, (int I0, int I1)[] Ranges, long Cells)? CellsUnder(in TiltedSweep sweep)
    {
        if (Farthest(sweep) <= sweep.Level || sweep.Over(Stock) is not { } shadow)
            return null;
        int j0 = Math.Max(0, (int)Math.Floor((shadow.MinY - Stock.Min.Y) / Cell)), j1 = Math.Min(Ny - 1, (int)Math.Floor((shadow.MaxY - Stock.Min.Y) / Cell));
        if (j0 > j1)
            return null;
        var ranges = new (int I0, int I1)[j1 - j0 + 1];
        long cells = 0;
        for (int j = j0; j <= j1; j++)
        {
            ranges[j - j0] = shadow.Row(CellY(j), out double x0, out double x1)
                ? (Math.Max(0, (int)Math.Floor((x0 - Stock.Min.X) / Cell)), Math.Min(Nx - 1, (int)Math.Floor((x1 - Stock.Min.X) / Cell)))
                : (0, -1);
            cells += Math.Max(0, ranges[j - j0].I1 - ranges[j - j0].I0 + 1);
        }
        return cells == 0 ? null : (j0, ranges, cells);
    }

    /// <summary>
    /// The blocks of cells where some material may be as high as a tilted sweep, in rows from that of the cells <paramref name="j0"/> on;
    /// null when there are none. The rest, most of them, need no look at their cells.
    /// </summary>
    private (bool[] Blocks, int Count)? BlocksToLookAt(in TiltedSweep sweep, int j0, (int I0, int I1)[] ranges)
    {
        const int Size = 1 << BlockBits;
        int across = BlocksAcross, b0 = j0 >> BlockBits, b1 = (j0 + ranges.Length - 1) >> BlockBits;
        if (_blockTops is null)
        {
            _blockTops = new float[across * ((Ny >> BlockBits) + 1)];
            Array.Fill(_blockTops, float.NaN);
        }
        var look = new bool[(b1 - b0 + 1) * across];
        int count = 0;
        Span<(double Base, double Slope)> front = stackalloc (double, double)[TiltedSweep.Planes], back = stackalloc (double, double)[TiltedSweep.Planes];
        for (int b = b0; b <= b1; b++)
        {
            int first = Math.Max(b * Size, j0), last = Math.Min(b * Size + Size, j0 + ranges.Length) - 1, i0 = int.MaxValue, i1 = -1;
            for (int j = first; j <= last; j++)
            {
                if (ranges[j - j0] is var (from, to) && from <= to)
                    (i0, i1) = (Math.Min(i0, from), Math.Max(i1, to));
            }
            sweep.Under(CellY(first), front);
            sweep.Under(CellY(last), back);
            for (int a = i0 >> BlockBits; i1 >= 0 && a <= i1 >> BlockBits; a++)
            {
                double x0 = CellX(a * Size), x1 = CellX(a * Size + Size - 1), under = double.NegativeInfinity;
                for (int k = 0; k < TiltedSweep.Planes; k++)
                {
                    // A plane is lowest over one of the corners.
                    under = Math.Max(under, Math.Min(front[k].Base + Math.Min(front[k].Slope * x0, front[k].Slope * x1),
                        back[k].Base + Math.Min(back[k].Slope * x0, back[k].Slope * x1)));
                }
                ref float top = ref _blockTops[b * across + a];
                if (float.IsNaN(top))
                    top = TopOf(a, b);
                if (top > under && top > (float)Bottom)
                {
                    look[(b - b0) * across + a] = true;
                    count++;
                }
            }
        }
        return count > 0 ? (look, count) : null;

        float TopOf(int a, int b)
        {
            float top = (float)Bottom;
            for (int j = b * Size; j < Math.Min(b * Size + Size, Ny); j++)
            {
                foreach (float h in _height.AsSpan(j * Nx + a * Size, Math.Min(Size, Nx - a * Size)))
                    top = Math.Max(top, h);
            }
            return top;
        }
    }

    /// <summary>Does something with every cell that has material and may be met by a tilted sweep.</summary>
    private CutResult Sweep(TiltedSweep sweep, CellAction action, double fluteLength, byte operation)
    {
        if (CellsUnder(sweep) is not var (j0, ranges, _))
            return default;
        var xs = CellXs;
        var rows = new RowCut[ranges.Length];
        if (BlocksToLookAt(sweep, j0, ranges) is not var (blocks, count))
            return default;
        var around = sweep.PlanesAround();
        void Row(int at)
        {
            var row = new RowCut { First = int.MaxValue, Last = -1 };
            int j = j0 + at;
            double y = CellY(j);
            Span<(double Base, double Slope)> under = stackalloc (double, double)[TiltedSweep.Planes];
            sweep.Under(y, under);
            // Leave out the cells where the tool is above the whole stock.
            var (i0, i1) = ranges[at];
            foreach (var (height, slope) in under)
            {
                double edge = (Top - height) / slope;
                if (slope > 1e-9 && edge < Stock.Max.X) i1 = Math.Min(i1, (int)Math.Ceiling((edge - Stock.Min.X) / Cell));
                if (slope < -1e-9 && edge > Stock.Min.X) i0 = Math.Max(i0, (int)Math.Floor((edge - Stock.Min.X) / Cell) - 1);
            }
            var (p0, p1, p2, p3) = (under[0], under[1], under[2], under[3]);
            Span<(double Base, double Slope)> closer = stackalloc (double, double)[around.Length];
            int planes = 0;
            foreach (var (height, slopeX, slopeY) in around)
            {
                if (double.IsFinite(height))
                    closer[planes++] = (height + slopeY * y, slopeX);
            }
            closer = closer[..planes];
            float bottom = (float)Bottom;
            var heights = _height.AsSpan(j * Nx, Nx);
            var near = blocks.AsSpan(((j >> BlockBits) - (j0 >> BlockBits)) * BlocksAcross, BlocksAcross);
            for (int i = i0; i <= i1; i++)
            {
                if (!near[i >> BlockBits])
                {
                    i |= (1 << BlockBits) - 1; // on to the next block
                    continue;
                }
                // The tool passes above the column: most cells of a later pass.
                float top = heights[i];
                double x = xs[i];
                if (top <= p1.Base + p1.Slope * x || top <= p2.Base + p2.Slope * x || top <= p0.Base + p0.Slope * x + 1e-6
                    || top <= p3.Base + p3.Slope * x || top <= bottom)
                    continue;
                bool above = false;
                foreach (ref readonly var plane in closer)
                {
                    if (top <= plane.Base + plane.Slope * x)
                    {
                        above = true;
                        break;
                    }
                }
                if (above)
                    continue;
                row = action(this, j * Nx + i, x, y, sweep, fluteLength, operation, row);
            }
            rows[at] = row;
        }
        if (count << (2 * BlockBits) >= ParallelCells && Environment.ProcessorCount > 1)
        {
            Parallel.For(0, rows.Length, Threads, Row);
        }
        else
        {
            for (int at = 0; at < rows.Length; at++)
                Row(at);
        }

        var result = default(CutResult);
        for (int at = 0; at < rows.Length; at++)
        {
            var row = rows[at];
            result = result.Max(new CutResult(row.Deepest, row.Shank, row.Holder));
            if (row.Last >= 0)
                MarkDirty(row.First, row.Last, j0 + at);
        }
        return result;
    }
}
