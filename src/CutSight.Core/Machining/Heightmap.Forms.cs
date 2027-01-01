using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>
/// Tools of a custom shape (<see cref="ToolForm"/>). One that is nowhere thinner than below cuts from above, as any mill does. The others, a
/// T-slot cutter or a dovetail, leave material over them: the columns they cut keep their layers, as under a tilted tool.
/// </summary>
public sealed partial class Heightmap
{
    /// <summary>Stretches that one tool can take out of a column: with more, two that are next to each other count as one.</summary>
    private const int MostStretches = 16;

    /// <summary>A level piece of the way of an upright tool that also cuts under material.</summary>
    /// <param name="z">Its lower end.</param>
    /// <param name="rise">How much higher the tip is at the other end of the piece.</param>
    /// <param name="highest">As high as the tip comes on the whole piece: what the head passed there, it has opened, in however many parts it is cut.</param>
    private CutResult CutLevelUnder(double ax, double ay, double bx, double by, double z, double rise, double highest, in ToolProfile tool, byte operation)
    {
        if (z >= Top)
            return default;
        var form = tool.Form!;
        double holder = 0, shank = 0;
        foreach (var piece in OnlyCuts ? [] : tool.Holder)
            holder = Math.Max(holder, Above(ax, ay, bx, by, piece, z, rise));
        // On its way down the neck is where the cutter has been just before; a shank thicker than that has to find room by itself.
        foreach (var piece in OnlyCuts ? [] : form.Shank)
            shank = Math.Max(shank, piece.Radius < form.Radius ? Above(ax, ay, bx, by, piece, z + rise) : Above(ax, ay, bx, by, piece, z, rise));

        if (_besideLow is not null && !OnlyCuts)
            MeetBeside(new Vec3(ax, ay, z), new Vec3(bx, by, z + rise), tool); // it takes that away too

        double r = tool.Radius, ux = bx - ax, uy = by - ay, len2 = ux * ux + uy * uy, inverse = len2 > 0 ? 1 / len2 : 0, deepest = 0;
        var (i0, j0, i1, j1) = CellsIn((Math.Min(ax, bx), Math.Min(ay, by), Math.Max(ax, bx), Math.Max(ay, by)), r);
        float floor = Math.Max((float)z, (float)Bottom);
        var xs = CellXs;
        Span<(double Low, double High)> stretches = stackalloc (double, double)[MostStretches];
        for (int j = j0; j <= j1; j++)
        {
            double py = CellY(j) - ay;
            int from = int.MaxValue, to = -1; // of the row, that were cut
            for (int i = i0; i <= i1; i++)
            {
                int c = j * Nx + i;
                if (_height[c] <= floor || (_outside is not null && _outside[c]))
                    continue;
                double px = xs[i] - ax, t = Math.Clamp((px * ux + py * uy) * inverse, 0, 1), ex = px - t * ux, ey = py - t * uy, d2 = ex * ex + ey * ey;
                if (d2 > r * r)
                    continue;
                // Where it was a moment ago its lower side finds nothing any more: that is most of the cells.
                double d = Math.Sqrt(d2);
                int first = form.FirstAt(d);
                if (first == form.Slabs.Length || (float)(z + FormProfile.LowestAt(form.Slabs[first], d)) >= _height[c])
                    continue;
                double taken = TakeOut(c, stretches[..form.HeightsAt(d, first, stretches)], z, z + rise, highest + form.Flutes, operation);
                if (taken <= 0)
                    continue;
                deepest = Math.Max(deepest, taken);
                (from, to) = (Math.Min(from, i), i);
            }
            if (to >= 0)
                MarkDirty(from, to, j);
        }
        return new CutResult(deepest, shank, holder);
    }

    /// <summary>Takes stretches out of a column, each from its lower end moved up by one amount to its upper end moved up by another. Returns the most that went at once.</summary>
    /// <param name="head">Up to where the tool cuts: over it is only its neck.</param>
    private double TakeOut(int c, ReadOnlySpan<(double Low, double High)> stretches, double low, double high, double head, byte operation)
    {
        float top = _height[c];
        byte opened = OpenedBy(c);
        double most = TakeStretches(c, stretches, low, high, operation);
        // Deeper in a column that was open already: the walls over its head are still those of the operation that opened it.
        if (_height[c] < top && opened != 0 && opened != operation && head < Top)
            (_openedBy ??= new ushort[_height.Length])[c] = (ushort)(operation << 8 | opened);
        return most;
    }

    private double TakeStretches(int c, ReadOnlySpan<(double Low, double High)> stretches, double low, double high, byte operation)
    {
        double most = 0;
        foreach (var stretch in stretches)
        {
            float from = Math.Max((float)(low + stretch.Low), (float)Bottom), to = (float)Math.Min(high + stretch.High, Top + 1);
            if (from >= _height[c])
                break;
            if (to >= _height[c] && Listed(c).IsEmpty && _gapLow is null && _floor is null)
            {
                // Nothing stays above it: a plain column stays one.
                most = Math.Max(most, _height[c] - from);
                (_height[c], _cutBy[c]) = (from, operation);
                break;
            }
            _layers ??= new LayerGrid(Nx, Ny);
            if (RemoveLayers(c, from, to, operation, out float a, out float b))
                most = Math.Max(most, b - a);
        }
        return most;
    }

    /// <summary>A straight sweep of a custom shape that stands along <paramref name="frame"/>'s Z. Each of its pieces has no hollows, so it takes one stretch out of a column.</summary>
    private CutResult CutTiltedForm(Vec3 from, Vec3 to, PlaneFrame frame, in ToolProfile tool, byte operation, double? rise)
    {
        double holder = 0, shank = 0;
        foreach (var piece in OnlyCuts ? [] : tool.Holder)
            holder = Meets(from, to, frame, piece, holder);
        foreach (var piece in OnlyCuts ? [] : tool.Shank)
            shank = Meets(from, to, frame, piece, shank);

        _layers ??= new LayerGrid(Nx, Ny);
        var form = tool.Form!;
        var cut = Level(from, to, tool);
        // What it leaves over it, it still takes where the higher end of the step is.
        double first = frame.ToPlane(from).Z, last = frame.ToPlane(to).Z, highest = rise is { } more ? Math.Min(first, last) + more : Math.Max(first, last);
        if (form.CutsUnder && highest - Math.Min(first, last) > 1e-9)
            cut = cut.Max(Level(from + frame.Z * (highest - first), to + frame.Z * (highest - last), tool));
        return cut with { Holder = holder, Shank = shank };

        CutResult Level(Vec3 from, Vec3 to, in ToolProfile tool)
        {
            var way = new FormSweep(from, to, frame);
            return Sweep(TiltedSweep.Cylinder(from, to, frame, tool.Radius, 0), (Heightmap map, int c, double x, double y, in TiltedSweep sweep, double _, byte by, RowCut row) =>
            {
                // Within the cylinder round the whole tool first: that leaves out most cells.
                if (!sweep.Reach(x, y, map.Bottom, map._height[c], out double low, out double high))
                    return row;
                Span<(double Low, double High)> stretches = stackalloc (double, double)[MostStretches];
                int count = way.StretchesAt(form, x, y, low, high, stretches);
                double taken = count == 0 ? 0 : map.TakeOut(c, stretches[..count], 0, 0, stretches[count - 1].High, by);
                if (taken <= 0)
                    return row;
                row.Deepest = Math.Max(row.Deepest, taken);
                int i = c % map.Nx;
                (row.First, row.Last) = (Math.Min(row.First, i), Math.Max(row.Last, i));
                return row;
            }, 0, operation);
        }
    }
}

/// <summary>A straight piece of the way of a custom shape, level along its axis: the lower of its two ends counts.</summary>
internal readonly struct FormSweep
{
    private readonly PlaneFrame _frame;
    private readonly Vec3 _a;
    private readonly double _bx, _by, _ux, _uy, _length, _dx, _dy, _dz;

    public FormSweep(Vec3 a, Vec3 b, PlaneFrame frame)
    {
        _frame = frame;
        var (start, end) = (frame.ToPlane(a), frame.ToPlane(b));
        _a = start with { Z = Math.Min(start.Z, end.Z) };
        (_bx, _by) = (end.X - start.X, end.Y - start.Y);
        _length = Math.Sqrt(_bx * _bx + _by * _by);
        (_ux, _uy) = _length > 1e-12 ? (_bx / _length, _by / _length) : (1, 0);
        (_dx, _dy, _dz) = (frame.X.Z, frame.Y.Z, frame.Z.Z);
    }

    /// <summary>The stretches of the vertical line through a point of the part that the tool goes over, from the lowest up; returns how many there are.</summary>
    public int StretchesAt(FormProfile form, double x, double y, double bottom, double top, Span<(double Low, double High)> into)
    {
        var q = _frame.ToPlane(new Vec3(x, y, 0)) - _a;
        double dx = _dx, dy = _dy, dz = _dz;
        // Along the way of the axis and beside it: at the point, and how they grow up the line.
        double along = q.X * _ux + q.Y * _uy, forth = dx * _ux + dy * _uy, side = q.Y * _ux - q.X * _uy, slope = dy * _ux - dx * _uy, length = _length;
        int count = 0;
        foreach (var group in form.Groups)
        {
            if (Misses(group.Bottom, group.Top, group.Radius))
                continue;
            foreach (var slab in form.Slabs.AsSpan(group.From, group.To - group.From))
            {
                if (Misses(slab.Bottom, slab.Top, Math.Max(slab.RadiusBottom, slab.RadiusTop)))
                    continue;
                double low = double.PositiveInfinity, high = double.NegativeInfinity;
                Take(slab, q.X, q.Y, q.Z, bottom, top, ref low, ref high);
                if (length > 1e-9)
                {
                    Take(slab, q.X - _bx, q.Y - _by, q.Z, bottom, top, ref low, ref high);
                    // Between the two places the side of the tool runs straight.
                    var (r, dr) = FormProfile.RadiusAlong(slab, q.Z, dz);
                    double from = bottom, to = top;
                    if (FormProfile.Clip(q.Z, dz, slab.Bottom, slab.Top, ref from, ref to) && FormProfile.Clip(along, forth, 0, length, ref from, ref to)
                        && FormProfile.Clip(side - r, slope - dr, double.NegativeInfinity, 0, ref from, ref to) && FormProfile.Clip(-side - r, -slope - dr, double.NegativeInfinity, 0, ref from, ref to))
                        (low, high) = (Math.Min(low, from), Math.Max(high, to));
                }
                if (high > low)
                    Insert(low, high, into, ref count);
            }
        }
        return count;

        // Farther from the way all along these heights than the tool is wide there: so are most pieces of a round side.
        bool Misses(double low, double high, double radius)
        {
            double from = bottom, to = top;
            if (!FormProfile.Clip(q.Z, dz, low, high, ref from, ref to))
                return true;
            double a = side + slope * from, b = side + slope * to, beside = a > 0 == b > 0 ? Math.Min(Math.Abs(a), Math.Abs(b)) : 0;
            double c = along + forth * from, d = along + forth * to, past = Math.Max(0, Math.Max(-Math.Max(c, d), Math.Min(c, d) - length));
            return beside * beside + past * past > (radius + 1e-6) * (radius + 1e-6);
        }

        void Take(in FormSlab slab, double x, double y, double z, double from, double to, ref double low, ref double high)
        {
            if (FormProfile.Meets(slab, x, y, z, dx, dy, dz, ref from, ref to))
                (low, high) = (Math.Min(low, from), Math.Max(high, to));
        }
    }

    /// <summary>Puts a stretch between those that are there, joined with the ones it touches.</summary>
    private static void Insert(double low, double high, Span<(double Low, double High)> into, ref int count)
    {
        const double near = 1e-5;
        int at = 0;
        while (at < count && into[at].High < low - near)
            at++;
        int end = at;
        for (; end < count && into[end].Low <= high + near; end++)
            (low, high) = (Math.Min(low, into[end].Low), Math.Max(high, into[end].High));
        if (end == at)
        {
            if (count == into.Length)
            {
                // No room: with the one next to it.
                at = Math.Min(at, count - 1);
                into[at] = (Math.Min(low, into[at].Low), Math.Max(high, into[at].High));
                return;
            }
            into[at..count].CopyTo(into[(at + 1)..]);
            count++;
        }
        else
        {
            into[end..count].CopyTo(into[(at + 1)..]);
            count -= end - at - 1;
        }
        into[at] = (low, high);
    }
}
