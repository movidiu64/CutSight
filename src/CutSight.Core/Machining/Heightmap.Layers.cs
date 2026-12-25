using CutSight.Core.Geometry;

namespace CutSight.Core.Machining;

/// <summary>Material of a column between two heights, with the operations that cut its lower and its upper face (0 = never cut).</summary>
public readonly record struct Layer(float Low, float High, byte LowBy, byte HighBy);

/// <summary>
/// Tilted tools (3+2 machining) also cut under material. A column they cut like that keeps all its layers of
/// material, from the bottom up; the others stay a single height.
/// </summary>
public sealed partial class Heightmap
{
    /// <summary>Layers of the columns that are not simply solid from the bottom to their height. The arrays are never changed, so copies share them.</summary>
    private Layer[]?[]? _layers;

    /// <summary>Whether a tilted tool has cut the stock: then <see cref="LayersOf"/> tells what is in each column.</summary>
    public bool HasLayers => _layers is not null;

    /// <summary>The material of a column, from the bottom up; returns how many layers there are (none: nothing left).</summary>
    public int LayersOf(int i, int j, out Layer first, out Layer[]? all)
    {
        int c = j * Nx + i;
        all = _layers?[c];
        if (all is not null)
        {
            first = all[0];
            return all.Length;
        }
        float low = _floor is null ? (float)Bottom : _floor[c];
        first = new Layer(low, _height[c], low > (float)Bottom ? WireBy(c) : (byte)0, _cutBy[c]);
        return (_outside is null || !_outside[c]) && _height[c] > low + Thinnest ? 1 : 0;
    }

    private byte WireBy(int c) => _wireBy is null ? (byte)0 : _wireBy[c];

    /// <summary>Whether every column is solid from the bottom to its height: no holes from the side, pieces taken out or leaning kerfs.</summary>
    internal bool IsPlain => _layers is null && _floor is null && _gapLow is null && _outside is null;

    /// <summary>Whether a column has holes or gaps between its material.</summary>
    internal bool HasSeveralLayers(int i, int j) => _layers?[j * Nx + i] is { Length: > 1 } || Gap(i, j) is not null;

    /// <summary>The material of a column from the bottom up, with a leaning wire's kerf left out.</summary>
    /// <param name="buffer">Room for two layers, used when the column has no list of its own.</param>
    internal ReadOnlySpan<Layer> Solid(int i, int j, Span<Layer> buffer)
    {
        int n = LayersOf(i, j, out var layer, out var all);
        if (all is not null)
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
        _layers = new Layer[]?[_height.Length];
        double outside = bar.Diameter / 2, inside = bar.Bore / 2;
        for (int j = 0; j < Ny; j++)
        {
            double y = CellY(j) - bar.CentreY;
            float High(double radius) => (float)Math.Sqrt(Math.Max(0, radius * radius - y * y));
            float half = Math.Max(High(outside), 2 * Thinnest), hole = High(inside), middle = (float)bar.CentreZ;
            Layer[] column = hole > 0
                ? [new Layer(middle - half, middle - hole, 0, 0), new Layer(middle + hole, middle + half, 0, 0)]
                : [new Layer(middle - half, middle + half, 0, 0)];
            Array.Fill(_layers, column, j * Nx, Nx); // one for the row: the arrays are never changed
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
        var layers = _layers![c];
        var plain = new Layer((float)Bottom, _height[c], 0, _cutBy[c]);
        int n = layers?.Length ?? 1;
        Layer At(int k) => layers is null ? plain : layers[k];
        int kept = 0;
        for (int k = 0; k < n; k++)
        {
            var layer = At(k);
            float a = Math.Max(layer.Low, low), b = Math.Min(layer.High, high);
            if (b <= a)
            {
                kept++;
                continue;
            }
            from = Math.Min(from, a);
            to = Math.Max(to, b);
            if (a > layer.Low + Thinnest) kept++;
            if (b < layer.High - Thinnest) kept++;
        }
        if (to <= from)
            return false;

        if (kept == 0)
        {
            _height[c] = (float)Bottom;
            _cutBy[c] = operation;
            _layers[c] = null;
            return true;
        }
        var left = kept == 1 ? null : new Layer[kept];
        var last = default(Layer);
        int at = 0;
        for (int k = 0; k < n; k++)
        {
            var layer = At(k);
            float a = Math.Max(layer.Low, low), b = Math.Min(layer.High, high);
            if (b <= a)
            {
                Add(layer);
                continue;
            }
            if (a > layer.Low + Thinnest) Add(layer with { High = a, HighBy = operation });
            if (b < layer.High - Thinnest) Add(layer with { Low = b, LowBy = operation });
        }
        void Add(Layer layer)
        {
            last = layer;
            if (left is not null) left[at++] = layer;
        }
        _height[c] = last.High;
        _cutBy[c] = last.HighBy;
        _layers[c] = left ?? (last.Low > (float)Bottom ? [last] : null);
        return true;
    }

    /// <summary>What one row of cells found while a tilted tool was swept over it.</summary>
    private struct RowCut
    {
        public int First, Last;
        public double Deepest, Shank, Holder;
    }

    /// <summary>Cells of a sweep's area from which on it is worth spreading its rows over several threads.</summary>
    private const int ParallelCells = 30_000;

    /// <summary>A straight sweep of a tool that stands along <paramref name="frame"/>'s Z.</summary>
    private CutResult CutTilted(Vec3 a, Vec3 b, PlaneFrame frame, in ToolProfile tool, byte operation)
    {
        var result = default(CutResult);
        int steps = TiltedSweep.Steps(a, b, frame, Cell * 0.5);
        var from = a;
        for (int k = 1; k <= steps; k++)
        {
            var to = k == steps ? b : Vec3.Lerp(a, b, (double)k / steps);
            if (tool.Form is not null)
            {
                result = result.Max(CutTiltedForm(from, to, frame, tool, operation));
                from = to;
                continue;
            }
            // The holder first, against the material as it is before this cut.
            double holder = 0;
            foreach (var (radius, bottom) in tool.Holder)
                holder = Math.Max(holder, Meets(TiltedSweep.Cylinder(from, to, frame, radius, bottom)));
            double shank = tool.ShankRadius > tool.Radius + 1e-6 ? Meets(TiltedSweep.Cylinder(from, to, frame, tool.ShankRadius, tool.FluteLength)) : 0;
            var cut = Remove(TiltedSweep.Cutter(from, to, frame, tool), tool.FluteLength, operation);
            result = result.Max(cut with { Holder = holder, Shank = Math.Max(cut.Shank, shank) });
            from = to;
        }
        return result;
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

    /// <summary>How far material stands above the lower face of a cylinder about the tool's axis, inside it (0 = clear).</summary>
    private double Meets(TiltedSweep sweep) => Sweep(sweep, static (Heightmap map, int c, double x, double y, in TiltedSweep sweep, double _, byte _, RowCut row) =>
    {
        if (!sweep.Reach(x, y, map.Bottom, map._height[c], out double low, out double high))
            return row;
        int n = map.LayersOf(c % map.Nx, c / map.Nx, out var layer, out var all);
        for (int k = 0; k < n; k++)
        {
            if (all is not null) layer = all[k];
            double a = Math.Max(low, layer.Low), b = Math.Min(high, layer.High);
            if (b > a)
                row.Holder = Math.Max(row.Holder, Math.Max(sweep.Along(x, y, a), sweep.Along(x, y, b)) - sweep.Level);
        }
        return row;
    }, 0, 0).Holder;

    private CutResult Remove(TiltedSweep sweep, double fluteLength, byte operation)
    {
        _layers ??= new Layer[]?[_height.Length];
        return Sweep(sweep, static (Heightmap map, int c, double x, double y, in TiltedSweep sweep, double fluteLength, byte operation, RowCut row) =>
        {
            if (!sweep.Reach(x, y, map.Bottom, map._height[c], out double low, out double high)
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

    /// <summary>Does something with every cell that has material and may be met by a tilted sweep.</summary>
    private CutResult Sweep(TiltedSweep sweep, CellAction action, double fluteLength, byte operation)
    {
        if (CellsUnder(sweep) is not var (j0, ranges, cells))
            return default;
        var xs = CellXs;
        var rows = new RowCut[ranges.Length];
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
            float bottom = (float)Bottom;
            var heights = _height.AsSpan(j * Nx, Nx);
            for (int i = i0; i <= i1; i++)
            {
                // The tool passes above the column: most cells of a later pass.
                float top = heights[i];
                double x = xs[i];
                if (top <= p1.Base + p1.Slope * x || top <= p2.Base + p2.Slope * x || top <= p0.Base + p0.Slope * x + 1e-6
                    || top <= p3.Base + p3.Slope * x || top <= bottom)
                    continue;
                row = action(this, j * Nx + i, x, y, sweep, fluteLength, operation, row);
            }
            rows[at] = row;
        }
        if (cells >= ParallelCells && Environment.ProcessorCount > 1)
        {
            Parallel.For(0, rows.Length, Row);
        }
        else
        {
            for (int at = 0; at < rows.Length; at++)
                Row(at);
        }

        var result = default(CutResult);
        int ci0 = int.MaxValue, cj0 = int.MaxValue, ci1 = -1, cj1 = -1;
        for (int at = 0; at < rows.Length; at++)
        {
            var row = rows[at];
            result = result.Max(new CutResult(row.Deepest, row.Shank, row.Holder));
            if (row.Last < 0)
                continue;
            ci0 = Math.Min(ci0, row.First);
            ci1 = Math.Max(ci1, row.Last);
            cj0 = Math.Min(cj0, j0 + at);
            cj1 = j0 + at;
        }
        if (ci1 >= 0)
        {
            Dirty = Dirty is { } d
                ? (Math.Min(d.I0, ci0), Math.Min(d.J0, cj0), Math.Max(d.I1, ci1), Math.Max(d.J1, cj1))
                : (ci0, cj0, ci1, cj1);
        }
        return result;
    }
}
