using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>What a driven tool took from a turned part along one ray from the axis, and the moves that made its two ends.</summary>
public readonly record struct MilledSpan(float Low, float High, int LowBy, int HighBy);

/// <summary>
/// What driven tools have cut from a turned part: holes, flats and grooves, which are not round. The room round the axis is a grid of slices
/// along Z and sectors about it; each cell holds the spans along its ray that are gone. The rings of <see cref="TurnedStock"/> stay round: the
/// part is what is in them and not in here, whichever was cut first.
/// </summary>
public sealed class MilledVoid
{
    private const float Touch = 1e-5f;

    /// <summary>
    /// The spans of the cells of one slice. Nearly every cell has one or none: those lie side by side and are changed in place, since an
    /// array for each would leave a great many small ones to clean up while the program plays.
    /// </summary>
    private sealed class Row(int sectors)
    {
        private readonly MilledSpan[] _one = new MilledSpan[sectors]; // empty (Low = High) for none
        private MilledSpan[]?[]? _more; // the cells with several

        public Row(Row other) : this(other._one.Length)
        {
            other._one.CopyTo(_one, 0);
            _more = (MilledSpan[]?[]?)other._more?.Clone(); // these are replaced, never changed
        }

        public ReadOnlySpan<MilledSpan> this[int sector] => _more?[sector] is { } more ? more : _one[sector] is var one && one.High > one.Low ? _one.AsSpan(sector, 1) : default;

        public void Set(int sector, ReadOnlySpan<MilledSpan> spans)
        {
            _one[sector] = spans[0];
            if (spans.Length > 1)
                (_more ??= new MilledSpan[_one.Length][])[sector] = spans.ToArray();
            else if (_more is not null)
                _more[sector] = null;
        }
    }

    // A row is replaced when it is shared with a copy, so copies are cheap.
    private readonly Row?[] _rows;
    private readonly bool[] _own;
    private readonly double[] _sin, _cos;

    // The last cut that changed each block of sectors in each row, or a cell next to it; 0 for none. Cuts are numbered across all copies, so
    // of two states of one part the same number means the same cells.
    private readonly long[] _changed;
    private static long _lastCut;

    internal MilledVoid(StockBox bar)
    {
        Bottom = bar.Min.Z;
        double length = bar.Max.Z - bar.Min.Z;
        Radius = bar.Diameter / 2;
        int rows = Math.Clamp((int)Math.Ceiling(length / 0.125), 1, 1000);
        Step = length / rows;
        // A multiple of 96, so that flats, squares and hexagons have their corners on a ray and the round faces fit beside.
        Sectors = Math.Clamp((int)Math.Ceiling(2 * Math.PI * Radius / 0.2 / 96) * 96, 384, 1152);
        _rows = new Row?[rows + 1];
        _own = new bool[rows + 1];
        _changed = new long[(rows + 1) * Blocks];
        (_sin, _cos) = (new double[Sectors], new double[Sectors]);
        for (int k = 0; k < Sectors; k++)
            (_sin[k], _cos[k]) = Math.SinCos(AngleOf(k));
    }

    private MilledVoid(MilledVoid other)
    {
        (Bottom, Radius, Step, Sectors, _sin, _cos) = (other.Bottom, other.Radius, other.Step, other.Sectors, other._sin, other._cos);
        _rows = (Row?[])other._rows.Clone();
        _own = new bool[_rows.Length];
        Array.Clear(other._own); // from now on both share them
        _changed = (long[])other._changed.Clone();
    }

    /// <summary>The sectors are looked after in so many blocks, for a surface that is made again only where a cut changed it.</summary>
    internal const int Blocks = 12;

    /// <summary>The number of the last cut that changed something in a block of sectors, or right beside it, on some slices; 0 for none.</summary>
    internal long LastChange(int block, int firstSlice, int lastSlice)
    {
        long last = 0;
        for (int j = Math.Max(firstSlice, 0), end = Math.Min(lastSlice, _rows.Length - 1); j <= end; j++)
            last = Math.Max(last, _changed[j * Blocks + block]);
        return last;
    }

    public double Bottom { get; }

    public double Radius { get; }

    /// <summary>From one slice to the next, mm.</summary>
    public double Step { get; }

    public int Sectors { get; }

    public int Slices => _rows.Length;

    public double ZOf(int slice) => Bottom + slice * Step;

    /// <summary>The angle of a ray, radians.</summary>
    public double AngleOf(int sector) => 2 * Math.PI * sector / Sectors;

    public (double Cos, double Sin) RayOf(int sector) => (_cos[sector], _sin[sector]);

    public bool HasCuts(int slice) => slice >= 0 && slice < _rows.Length && _rows[slice] is not null;

    /// <summary>What is gone along a ray, from the axis out.</summary>
    public IReadOnlyList<MilledSpan> SpansOf(int slice, int sector) => SpansAt(slice, sector).ToArray();

    /// <summary>The same without a copy, for the drawing, which asks for millions; only good until the next cut.</summary>
    internal ReadOnlySpan<MilledSpan> SpansAt(int slice, int sector) => _rows[slice] is { } row ? row[sector] : default;

    internal MilledVoid Clone() => new(this);

    public int SliceAt(double z) => Math.Clamp((int)Math.Round((z - Bottom) / Step), 0, _rows.Length - 1);

    public int SectorAt(double x, double y)
    {
        int sector = (int)Math.Round(Math.Atan2(y, x) / (2 * Math.PI) * Sectors);
        return sector < 0 ? sector + Sectors : sector >= Sectors ? sector - Sectors : sector;
    }

    /// <summary>The span a point is in; null where nothing is gone.</summary>
    public MilledSpan? At(Vec3 p)
    {
        if (_rows[SliceAt(p.Z)] is not { } row)
            return null;
        double r = Math.Sqrt(p.X * p.X + p.Y * p.Y);
        foreach (var span in row[SectorAt(p.X, p.Y)])
        {
            if (r > span.Low && (r < span.High || span.High > Radius - 1e-4)) // open to the outside
                return span;
        }
        return null;
    }

    /// <summary>What is gone of the material in the rings, mm³.</summary>
    internal double VolumeIn(TurnedStock stock)
    {
        double sum = 0;
        for (int j = 0; j < _rows.Length; j++)
        {
            if (_rows[j] is not { } row)
                continue;
            var rings = stock.RingsOf(stock.SliceAt(ZOf(j)));
            double slice = 0;
            for (int k = 0; k < Sectors; k++)
            {
                foreach (var span in row[k])
                {
                    foreach (var ring in rings)
                    {
                        double a = Math.Max(ring.Inner, span.Low), b = Math.Min(ring.Outer, span.High);
                        slice += b > a ? b * b - a * a : 0;
                    }
                }
            }
            sum += slice * Math.PI / Sectors * (j == 0 || j == _rows.Length - 1 ? Step / 2 : Step);
        }
        return sum;
    }

    // ---------------------------------------------------------------- the tool

    /// <summary>A piece of a tool: from one height over the tip to another, with the radius at both.</summary>
    internal readonly record struct Slab(double Bottom, double Top, double RadiusBottom, double RadiusTop);

    /// <summary>What a driven tool cuts with, from its tip up to its holder.</summary>
    internal static IReadOnlyList<Slab> CutterOf(ToolDefinition tool)
    {
        var profile = new ToolProfile(tool);
        double r = profile.Radius, reach = Math.Max(profile.StickOut, 1);
        var slabs = new List<Slab>();
        if (tool.Form is { } form)
            return [.. form.Between(0, reach).Where(s => Math.Max(s.RadiusBottom, s.RadiusTop) > 1e-3).Select(s => new Slab(s.Bottom, s.Top, s.RadiusBottom, s.RadiusTop))];
        if (tool.Shape is ToolShape.Ball or ToolShape.Bull or ToolShape.Drill)
        {
            int parts = tool.Shape == ToolShape.Drill ? 1 : 12;
            double flat = tool.Shape == ToolShape.Drill ? 0 : r - tool.EffectiveCornerRadius, last = flat, height = 0;
            for (int i = 1; i <= parts; i++)
            {
                double at = tool.Shape == ToolShape.Drill ? r : flat + (r - flat) * Math.Sin(i * Math.PI / 2 / parts), top = profile.HeightAt(at);
                if (top - height > 1e-9)
                    slabs.Add(new Slab(height, top, last, at));
                (last, height) = (at, top);
            }
            slabs.Add(new Slab(height, Math.Max(reach, height + 1e-3), r, r));
            return slabs;
        }
        return [new Slab(0, reach, r, r)];
    }

    /// <summary>The holder of a driven tool, each cylinder a little smaller: what only touches is clear.</summary>
    internal static IReadOnlyList<Slab> HolderOf(ToolDefinition tool) =>
        [.. tool.HolderCylinders.Select((h, i) => new Slab(h.Bottom, i + 1 < tool.HolderCylinders.Count ? tool.HolderCylinders[i + 1].Bottom : h.Bottom + 40, h.Radius, h.Radius))
            .Where(s => s.Top > s.Bottom)];

    /// <summary>The axis a driven tool stands along, from its tip up.</summary>
    /// <param name="fraction">How far through the move: the part may turn under the tool.</param>
    internal static Vec3 AxisOf(Move move, double fraction) => move.Driven is { Radial: true } driven
        ? Lathe.Turned(new Vec3(1, 0, 0), driven.StartC + (driven.EndC - driven.StartC) * fraction) : new Vec3(0, 0, move.Second is null ? 1 : -1);

    // ---------------------------------------------------------------- cutting

    /// <summary>What a cut took: the most along one ray, and in how many cells.</summary>
    internal readonly record struct Taken(double Depth, int Cells);

    /// <summary>
    /// Goes over a part of a move with a shape. The way a shape without hollows sweeps along a straight line has none either, so on each ray
    /// one span is gone: from the least to the most of the places the tool stands at.
    /// </summary>
    /// <param name="stock">The rings, for what is still there.</param>
    /// <param name="smallerBy">For a probe: how much smaller the shape is all round.</param>
    internal Taken Go(TurnedStock stock, Move move, IReadOnlyList<Slab> shape, double from, double to, int by, bool remove, double smallerBy = 0)
    {
        double deepest = 0;
        int cells = 0;
        var parts = WithoutHollows(shape);
        int pieces = move.IsArc ? Math.Max(1, (int)Math.Ceiling((ArcMath.Tessellate(move).Count - 1) * (to - from))) : 1;
        var (last, stood) = (ToolpathTimeline.PointAt(move, from), AxisOf(move, from));
        for (int i = 1; i <= pieces; i++)
        {
            double at = from + (to - from) * i / pieces;
            var (next, axis) = (ToolpathTimeline.PointAt(move, at), AxisOf(move, at));
            foreach (var part in parts)
            {
                var taken = Along(stock, last, next, stood, axis, part, by, remove, smallerBy);
                (deepest, cells) = (Math.Max(deepest, taken.Depth), cells + taken.Cells);
            }
            (last, stood) = (next, axis);
        }
        return new Taken(deepest, cells);
    }

    /// <summary>A shape in parts that have no hollows: the steps of a holder, or of a custom tool, one by one.</summary>
    private static List<IReadOnlyList<Slab>> WithoutHollows(IReadOnlyList<Slab> shape)
    {
        var parts = new List<IReadOnlyList<Slab>>();
        int first = 0;
        for (int i = 1; i <= shape.Count; i++)
        {
            if (i < shape.Count && Math.Abs(shape[i].RadiusBottom - shape[i - 1].RadiusTop) < 1e-6 && SlopeOf(shape[i]) <= SlopeOf(shape[i - 1]) + 1e-6)
                continue;
            parts.Add([.. shape.Skip(first).Take(i - first)]);
            first = i;
        }
        return parts;

        static double SlopeOf(Slab s) => (s.RadiusTop - s.RadiusBottom) / (s.Top - s.Bottom);
    }

    private float[] _low = [], _high = [];
    private (double Low, double High)[] _sameSpans = [];

    private Taken Along(TurnedStock stock, Vec3 from, Vec3 to, Vec3 axisFrom, Vec3 axisTo, IReadOnlyList<Slab> shape, int by, bool remove, double smallerBy)
    {
        double most = shape.Max(s => Math.Max(s.RadiusBottom, s.RadiusTop)) - smallerBy, bottom = shape[0].Bottom + smallerBy, top = shape[^1].Top;
        if (most <= 0 || top <= bottom)
            return default;
        // A tool across the axis that is all outside the bar.
        if (Math.Abs(axisFrom.Z) < 1e-9 && Math.Min(from.X * axisFrom.X + from.Y * axisFrom.Y, to.X * axisTo.X + to.Y * axisTo.Y) + bottom >= Radius)
            return default;
        double way = Vec3.Distance(from, to);
        // Along its own axis, as a drill goes, a tool that nowhere gets thinner upwards covers what it covers at the bottom of the way, only
        // longer: one place is enough, and exact.
        double along = (to.X - from.X) * axisFrom.X + (to.Y - from.Y) * axisFrom.Y + (to.Z - from.Z) * axisFrom.Z;
        if (way > 1e-9 && axisFrom == axisTo && Vec3.Distance(to - from, axisFrom * along) < 1e-9 && shape.All(s => s.RadiusTop >= s.RadiusBottom))
        {
            var last = shape[^1];
            shape = last.RadiusBottom == last.RadiusTop ? [.. shape.Take(shape.Count - 1), last with { Top = top + way }]
                : [.. shape, new Slab(top, top + way, last.RadiusTop, last.RadiusTop)];
            from = to = along < 0 ? to : from;
            (top, way) = (top + way, 0);
        }
        int stride = remove ? 1 : 3; // to find a crash it is enough to look every few tenths
        // Between two places the side of the tool runs straight; this close the error on the sides is under a hundredth.
        int stamps = way < 1e-9 ? 1 : (int)Math.Clamp(Math.Ceiling(way / (remove ? Math.Max(Math.Sqrt(8 * most * 0.004), 0.05) : Math.Max(most / 4, 0.2))), 1, 4000) + 1;

        // The slices and the sectors that can be met.
        double up = axisFrom.Z, tilt = Math.Sqrt(Math.Max(0, 1 - up * up));
        double z0 = double.PositiveInfinity, z1 = double.NegativeInfinity;
        foreach (var p in new[] { from, to })
        {
            z0 = Math.Min(z0, p.Z + Math.Min(bottom * up, top * up) - most * tilt);
            z1 = Math.Max(z1, p.Z + Math.Max(bottom * up, top * up) + most * tilt);
        }
        int first = Math.Max(0, (int)Math.Ceiling((z0 - Bottom) / Step - 1e-6)), end = Math.Min(_rows.Length - 1, (int)Math.Floor((z1 - Bottom) / Step + 1e-6));
        if (first > end)
            return default;
        var (start, count) = SectorsOf(from, to, axisFrom, axisTo, bottom, most);
        int slices = end - first + 1;
        if (_low.Length < slices * count)
            (_low, _high) = (new float[slices * count], new float[slices * count]);
        Array.Fill(_low, float.PositiveInfinity, 0, slices * count);
        Array.Fill(_high, float.NegativeInfinity, 0, slices * count);

        if (_sameSpans.Length < count)
            _sameSpans = new (double, double)[count];
        var side = shape[^1];
        for (int i = 0; i < stamps; i++)
        {
            var tip = stamps == 1 ? from : Vec3.Lerp(from, to, (double)i / (stamps - 1));
            var axis = stamps == 1 || axisFrom == axisTo ? axisFrom : Unit(Vec3.Lerp(axisFrom, axisTo, (double)i / (stamps - 1)));
            bool known = false; // on the straight side of a tool along the spindle all slices have the same spans
            for (int j = first; j <= end; j += stride)
            {
                double z = ZOf(j) - tip.Z, height = z * axis.Z;
                bool onSide = tilt < 1e-9 && side.RadiusBottom == side.RadiusTop && height > side.Bottom + smallerBy + 1e-6 && height < side.Top;
                for (int k = 0; k < count; k += stride)
                {
                    int sector = (start + k) % Sectors;
                    double low, high;
                    if (onSide && known)
                        (low, high) = _sameSpans[k];
                    else if (!Span(-tip.X, -tip.Y, z, _cos[sector], _sin[sector], axis, shape, smallerBy, out low, out high))
                        (low, high) = (0, 0);
                    if (onSide && !known)
                        _sameSpans[k] = (low, high);
                    if (high <= low)
                        continue;
                    int cell = (j - first) * count + k;
                    _low[cell] = Math.Min(_low[cell], (float)low);
                    _high[cell] = Math.Max(_high[cell], (float)high);
                }
                if (onSide && !known)
                    known = true;
            }
        }

        double deepest = 0;
        int cells = 0;
        long cut = remove ? Interlocked.Increment(ref _lastCut) : 0;
        for (int j = first; j <= end; j++)
        {
            var rings = stock.RingsOf(stock.SliceAt(ZOf(j)));
            for (int k = 0; k < count; k++)
            {
                int cell = (j - first) * count + k, sector = (start + k) % Sectors;
                float low = _low[cell], high = _high[cell];
                if (high - low <= Touch)
                    continue;
                double taken = Material(rings, SpansAt(j, sector), low, high);
                if (taken > Touch)
                {
                    deepest = Math.Max(deepest, taken);
                    cells++;
                }
                // Also where the bar is turned away already: a cell half in the part must not leave a skin.
                if (remove)
                    Remove(j, sector, low, high, by, cut);
            }
        }
        return new Taken(deepest, cells);
    }

    private static Vec3 Unit(Vec3 v) => v * (1 / v.Length);

    /// <summary>The sectors a tool on its way can be in: the first one and how many.</summary>
    private (int Start, int Count) SectorsOf(Vec3 from, Vec3 to, Vec3 axisFrom, Vec3 axisTo, double bottom, double most)
    {
        double tilt = Math.Sqrt(axisFrom.X * axisFrom.X + axisFrom.Y * axisFrom.Y);
        // The corners of what the tool covers as seen along the spindle; all of it, up the axis, for a tool across.
        var corners = new List<(double X, double Y)>();
        foreach (var (p, axis) in new[] { (from, axisFrom), (to, axisTo) })
        {
            if (tilt < 1e-9)
            {
                for (int i = 0; i < 8; i++)
                    corners.Add((p.X + most * 1.0824 * Math.Cos(i * Math.PI / 4), p.Y + most * 1.0824 * Math.Sin(i * Math.PI / 4)));
                continue;
            }
            double ax = axis.X / tilt, ay = axis.Y / tilt, far = 4 * Radius + 10;
            foreach (double side in new[] { -most, most })
            {
                corners.Add((p.X + axis.X * bottom - ay * side, p.Y + axis.Y * bottom + ax * side));
                corners.Add((p.X + axis.X * bottom - ay * side + ax * far, p.Y + axis.Y * bottom + ax * side + ay * far));
            }
        }
        // All round when the axis of the spindle is inside them: then no direction has all corners on one side.
        double mx = corners.Average(c => c.X), my = corners.Average(c => c.Y), length = Math.Sqrt(mx * mx + my * my);
        if (length < 1e-6)
            return (0, Sectors);
        double middle = Math.Atan2(my, mx), least = 0, largest = 0;
        foreach (var (x, y) in corners)
        {
            double off = Math.IEEERemainder(Math.Atan2(y, x) - middle, 2 * Math.PI);
            (least, largest) = (Math.Min(least, off), Math.Max(largest, off));
        }
        if (largest - least >= Math.PI - 0.01)
            return (0, Sectors);
        int start = (int)Math.Floor((middle + least) / (2 * Math.PI) * Sectors), last = (int)Math.Ceiling((middle + largest) / (2 * Math.PI) * Sectors);
        return (((start % Sectors) + Sectors) % Sectors, Math.Min(Sectors, last - start + 1));
    }

    /// <summary>Where a ray from the axis of the spindle is inside a tool.</summary>
    /// <param name="qx">From the tip of the tool to the axis, at the height of the slice.</param>
    private bool Span(double qx, double qy, double qz, double dx, double dy, Vec3 axis, IReadOnlyList<Slab> shape, double smallerBy, out double low, out double high)
    {
        (low, high) = (double.PositiveInfinity, double.NegativeInfinity);
        double h0 = qx * axis.X + qy * axis.Y + qz * axis.Z, ha = dx * axis.X + dy * axis.Y;
        double q2 = qx * qx + qy * qy + qz * qz, qd = qx * dx + qy * dy;
        for (int i = 0; i < shape.Count; i++)
        {
            var slab = shape[i];
            double bottom = slab.Bottom + smallerBy, top = slab.Top + (i + 1 < shape.Count ? smallerBy : 0);
            if (smallerBy > slab.RadiusBottom && slab.RadiusTop > slab.RadiusBottom)
                bottom += (smallerBy - slab.RadiusBottom) * (slab.Top - slab.Bottom) / (slab.RadiusTop - slab.RadiusBottom);
            // The stretch of the ray between the two heights.
            double t0 = 0, t1 = Radius;
            if (Math.Abs(ha) < 1e-12)
            {
                if (h0 < bottom - 1e-9 || h0 > top + 1e-9)
                    continue;
            }
            else
            {
                double a = (bottom - h0) / ha, b = (top - h0) / ha;
                t0 = Math.Max(t0, Math.Min(a, b));
                t1 = Math.Min(t1, Math.Max(a, b));
            }
            if (t1 <= t0)
                continue;
            // How far from the tool's axis, less its radius there, squared: A t² + 2 B t + C ≤ 0.
            double slope = (slab.RadiusTop - slab.RadiusBottom) / (slab.Top - slab.Bottom), r0 = slab.RadiusBottom - smallerBy + slope * (h0 - slab.Bottom - smallerBy), ra = slope * ha; // the smaller tool stands as much higher
            double A = 1 - ha * ha - ra * ra, B = qd - h0 * ha - r0 * ra, C = q2 - h0 * h0 - r0 * r0;
            if (slope == 0 && r0 <= 0)
                continue;
            if (Math.Abs(A) < 1e-12)
            {
                if (Math.Abs(B) < 1e-12)
                {
                    if (C > 0)
                        continue;
                }
                else if (B > 0)
                {
                    t1 = Math.Min(t1, -C / (2 * B));
                }
                else
                {
                    t0 = Math.Max(t0, -C / (2 * B));
                }
            }
            else
            {
                double under = B * B - A * C;
                if (under <= 0)
                {
                    if (A > 0)
                        continue;
                }
                else
                {
                    double root = Math.Sqrt(under), a = (-B - root) / A, b = (-B + root) / A;
                    if (a > b)
                        (a, b) = (b, a);
                    if (A > 0)
                    {
                        (t0, t1) = (Math.Max(t0, a), Math.Min(t1, b));
                    }
                    else
                    {
                        // A flat cone: inside before the first place or after the second; between the heights only one of them is there.
                        if (t0 < a)
                            t1 = Math.Min(t1, a);
                        else
                            t0 = Math.Max(t0, b);
                    }
                }
            }
            if (t1 <= t0)
                continue;
            (low, high) = (Math.Min(low, t0), Math.Max(high, t1));
        }
        return high > low;
    }

    /// <summary>How much of a span is still material.</summary>
    private static double Material(IReadOnlyList<TurnedRing> rings, ReadOnlySpan<MilledSpan> gone, double low, double high)
    {
        double sum = 0;
        foreach (var ring in rings)
        {
            double a = Math.Max(ring.Inner, low), b = Math.Min(ring.Outer, high);
            if (b <= a)
                continue;
            sum += b - a;
            foreach (var span in gone)
                sum -= Math.Max(0, Math.Min(span.High, b) - Math.Max(span.Low, a));
        }
        return sum;
    }

    private void Remove(int slice, int sector, float low, float high, int by, long cut)
    {
        var row = _rows[slice];
        foreach (var span in SpansAt(slice, sector))
        {
            if (span.Low <= low + Touch && span.High >= high - Touch)
                return;
        }
        int block = Sectors / Blocks;
        _changed[slice * Blocks + sector / block] = cut;
        _changed[slice * Blocks + (sector + 1) % Sectors / block] = cut;
        _changed[slice * Blocks + (sector + Sectors - 1) % Sectors / block] = cut;
        if (row is null)
            (_rows[slice], _own[slice]) = (row = new Row(Sectors), true);
        else if (!_own[slice])
            (_rows[slice], _own[slice]) = (row = new Row(row), true);
        var old = row[sector];
        var joined = new MilledSpan(low, high, by, by);
        // What it does not touch stays, in order, and it goes in between.
        Span<MilledSpan> spans = old.Length < 16 ? stackalloc MilledSpan[old.Length + 1] : new MilledSpan[old.Length + 1];
        int count = 0;
        foreach (var span in old)
        {
            if (span.High < joined.Low - Touch || span.Low > joined.High + Touch)
            {
                spans[count++] = span;
                continue;
            }
            joined = new MilledSpan(Math.Min(span.Low, joined.Low), Math.Max(span.High, joined.High),
                span.Low < joined.Low ? span.LowBy : joined.LowBy, span.High > joined.High ? span.HighBy : joined.HighBy);
        }
        int at = count++;
        for (; at > 0 && spans[at - 1].Low > joined.Low; at--)
            spans[at] = spans[at - 1];
        spans[at] = joined;
        row.Set(sector, spans[..count]);
    }
}
