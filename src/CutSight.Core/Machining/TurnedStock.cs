using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>Material in one slice of a turned part, from one radius to another, and the moves that cut it there (−1: the blank).</summary>
public readonly record struct TurnedRing(float Inner, float Outer, int InnerBy = -1, int OuterBy = -1);

/// <summary>What a cut took from the slices.</summary>
/// <param name="Radial">The most in one slice, along the radius, mm.</param>
/// <param name="Axial">How long the part is that lost material, mm.</param>
public readonly record struct TurnedCut(double Radial, double Axial)
{
    /// <summary>How deep the tool went, from the side it is the least: a wall that is only touched has no depth.</summary>
    public double Depth => Math.Min(Radial, Axial);
}

/// <summary>A convex shape that took something from a turned part, and how it does beyond the axis.</summary>
internal sealed class TurnedShape(IReadOnlyList<TurnPoint> points, bool oneSide, bool turns)
{
    private readonly double _from = points.Min(p => p.Z), _to = points.Max(p => p.Z);

    /// <summary>Whether a place is gone with it, as <see cref="TurnedStock.Cut"/> has it.</summary>
    public bool Takes(double z, double r)
    {
        if (z < _from || z > _to)
            return false;
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        for (int k = 0; k < points.Count; k++)
        {
            var (a, b) = (points[k], points[(k + 1) % points.Count]);
            if (Math.Min(a.Z, b.Z) > z || Math.Max(a.Z, b.Z) < z)
                continue;
            double t = Math.Abs(b.Z - a.Z) > 1e-12 ? (z - a.Z) / (b.Z - a.Z) : 0, at = a.R + (b.R - a.R) * t, other = Math.Abs(b.Z - a.Z) > 1e-12 ? at : b.R;
            (low, high) = (Math.Min(low, Math.Min(at, other)), Math.Max(high, Math.Max(at, other)));
        }
        if (high <= low || (oneSide && high <= 0))
            return false;
        (low, high) = low >= 0 ? (low, high) : high <= 0 ? (-high, -low) : (0, turns ? Math.Max(-low, high) : high);
        return r >= low && r <= high;
    }
}

/// <summary>
/// The stock of a lathe: slices across the spindle's axis, each with the rings of material left in it. The part turns, so what the insert covers
/// at one side goes away all round; a thread is drawn as rings, one a turn.
/// </summary>
public sealed class TurnedStock
{
    private const float Touch = 1e-5f;

    /// <summary>The rings of each slice, from the axis out. The arrays are replaced and never changed, so a copy shares them.</summary>
    private readonly TurnedRing[][] _rings;

    /// <summary>The last move that took something from a slice, −1 for none: the one that made a wall beside an empty slice.</summary>
    private readonly int[] _lastBy;

    /// <summary>What driven tools took, which is not round; null while there is nothing.</summary>
    public MilledVoid? Milled { get; private set; }

    private readonly double[] _low, _high; // of the shape being cut, at each slice

    public TurnedStock(StockBox bar)
    {
        Bar = bar;
        double length = bar.Max.Z - bar.Min.Z;
        int parts = Math.Clamp((int)Math.Ceiling(length / 0.01), 1, 4000);
        Step = length / parts;
        TurnedRing[] full = [new TurnedRing((float)(bar.Bore / 2), (float)(bar.Diameter / 2))];
        _rings = new TurnedRing[parts + 1][];
        Array.Fill(_rings, full);
        _lastBy = new int[parts + 1];
        Array.Fill(_lastBy, -1);
        (_low, _high) = (new double[parts + 1], new double[parts + 1]);
    }

    private TurnedStock(TurnedStock other)
    {
        (Bar, Step) = (other.Bar, other.Step);
        _rings = (TurnedRing[][])other._rings.Clone();
        _lastBy = (int[])other._lastBy.Clone();
        (_low, _high) = (new double[_rings.Length], new double[_rings.Length]);
        Milled = other.Milled?.Clone();
    }

    /// <summary>Other material in the slices of the same bar.</summary>
    internal TurnedStock(TurnedStock like, TurnedRing[][] rings) : this(like)
    {
        _rings = rings;
        Milled = null;
        Array.Fill(_lastBy, -1);
    }

    public StockBox Bar { get; }

    /// <summary>From one slice to the next, mm.</summary>
    public double Step { get; }

    public int Slices => _rings.Length;

    /// <summary>Goes up with every cut that took something.</summary>
    public int Version { get; private set; }

    public double ZOf(int slice) => Bar.Min.Z + slice * Step;

    public IReadOnlyList<TurnedRing> RingsOf(int slice) => _rings[slice];

    public int LastCutOf(int slice) => _lastBy[slice];

    public TurnedStock Clone() => new(this);

    public void CopyFrom(TurnedStock other)
    {
        Array.Copy(other._rings, _rings, _rings.Length);
        Array.Copy(other._lastBy, _lastBy, _lastBy.Length);
        Milled = other.Milled?.Clone();
        Version++;
    }

    public int SliceAt(double z) => Math.Clamp((int)Math.Round((z - Bar.Min.Z) / Step), 0, _rings.Length - 1);

    /// <summary>Whether there is material at a place of the part, also beside what driven tools cut.</summary>
    public bool SolidAt(Vec3 p) => SolidAt(p.Z, Math.Sqrt(p.X * p.X + p.Y * p.Y)) && Milled?.At(p) is null;

    /// <summary>Takes away what a driven tool covers on a part of a move.</summary>
    internal MilledVoid.Taken Mill(Move move, ToolDefinition tool, double from, double to, int by)
    {
        Milled ??= new MilledVoid(Bar);
        var taken = Milled.Go(this, move, MilledVoid.CutterOf(tool), from, to, by, remove: true);
        if (taken.Cells > 0)
            Version++;
        return taken;
    }

    /// <summary>How deep a driven tool, or its holder, stands in the material on a part of a move.</summary>
    internal double ProbeMill(Move move, IReadOnlyList<MilledVoid.Slab> shape, double from, double to, double smallerBy) =>
        (Milled ??= new MilledVoid(Bar)).Go(this, move, shape, from, to, -1, remove: false, smallerBy).Depth;

    public bool SolidAt(double z, double radius)
    {
        int slice = (int)Math.Round((z - Bar.Min.Z) / Step);
        return z >= Bar.Min.Z && z <= Bar.Max.Z && slice >= 0 && slice < _rings.Length && Array.Exists(_rings[slice], r => radius >= r.Inner && radius <= r.Outer);
    }

    /// <summary>Volume of the material left, mm³.</summary>
    public double Volume => RoundVolume - (Milled?.VolumeIn(this) ?? 0);

    private double RoundVolume => Enumerable.Range(0, _rings.Length).Sum(i =>
        _rings[i].Sum(r => Math.PI * ((double)r.Outer * r.Outer - (double)r.Inner * r.Inner)) * (i == 0 || i == _rings.Length - 1 ? Step / 2 : Step));

    /// <summary>When set, all the shapes that take something are kept here too: what is left is exactly what is outside of them.</summary>
    internal List<TurnedShape>? Shapes { get; set; }

    /// <summary>Takes away what a convex shape covers. The other side of the axis counts too: the part turns through it.</summary>
    /// <param name="turns">A tool that turns itself cuts on both sides of the axis; an insert only on the side it stands on.</param>
    public TurnedCut Cut(IReadOnlyList<TurnPoint> shape, int by, bool turns = true) => Take(shape, 0, by, remove: true, turns);

    /// <summary>How deep a convex shape stands in the material, when it is a little smaller all round: what only touches is clear.</summary>
    public TurnedCut Probe(IReadOnlyList<TurnPoint> shape, double smallerBy, bool turns = true) => Take(shape, smallerBy, 0, remove: false, turns);

    private TurnedCut Take(IReadOnlyList<TurnPoint> shape, double smallerBy, int by, bool remove, bool turns)
    {
        double from = shape.Min(p => p.Z) + smallerBy, to = shape.Max(p => p.Z) - smallerBy;
        int first = Math.Max(0, (int)Math.Ceiling((from - Bar.Min.Z) / Step - 1e-6)), last = Math.Min(_rings.Length - 1, (int)Math.Floor((to - Bar.Min.Z) / Step + 1e-6));
        if (first > last)
            return default;
        for (int i = first; i <= last; i++)
            (_low[i], _high[i]) = (double.PositiveInfinity, double.NegativeInfinity);
        for (int k = 0; k < shape.Count; k++)
        {
            var (a, b) = (shape[k], shape[(k + 1) % shape.Count]);
            if (a.Z > b.Z)
                (a, b) = (b, a);
            int i0 = Math.Max(first, (int)Math.Ceiling((a.Z - Bar.Min.Z) / Step - 1e-6)), i1 = Math.Min(last, (int)Math.Floor((b.Z - Bar.Min.Z) / Step + 1e-6));
            double slope = b.Z - a.Z > 1e-9 ? (b.R - a.R) / (b.Z - a.Z) : 0;
            for (int i = i0; i <= i1; i++)
            {
                double r = a.R + slope * Math.Clamp(ZOf(i) - a.Z, 0, b.Z - a.Z);
                double other = slope == 0 ? b.R : r; // an edge across the axis covers from one end to the other
                _low[i] = Math.Min(_low[i], Math.Min(r, other));
                _high[i] = Math.Max(_high[i], Math.Max(r, other));
            }
        }

        // What an insert has beyond the axis does not cut there, unless all of it works on that side.
        bool oneSide = !turns && shape.Max(p => p.R) > 1e-6;
        double deepest = 0;
        int touched = 0;
        for (int i = first; i <= last; i++)
        {
            double low = _low[i] + smallerBy, high = _high[i] - smallerBy;
            if (high <= low || (oneSide && high <= 0))
                continue;
            (low, high) = low >= 0 ? (low, high) : high <= 0 ? (-high, -low) : (0, turns ? Math.Max(-low, high) : high);
            double taken = remove ? Remove(i, (float)low, (float)high, by) : Covered(i, low, high);
            if (taken <= Touch)
                continue;
            deepest = Math.Max(deepest, taken);
            touched++;
        }
        if (remove && touched > 0)
        {
            Version++;
            Shapes?.Add(new(shape, oneSide, turns));
        }
        return new TurnedCut(deepest, touched * Step);
    }

    private double Covered(int slice, double low, double high)
    {
        double sum = 0;
        foreach (var ring in _rings[slice])
            sum += Math.Max(0, Math.Min(ring.Outer, high) - Math.Max(ring.Inner, low));
        return sum;
    }

    private double Remove(int slice, float low, float high, int by)
    {
        double taken = Covered(slice, low, high);
        if (taken <= Touch)
            return 0;
        var left = new List<TurnedRing>(2);
        foreach (var ring in _rings[slice])
        {
            if (ring.Outer <= low || ring.Inner >= high)
            {
                left.Add(ring);
                continue;
            }
            if (low - ring.Inner > Touch)
                left.Add(ring with { Outer = low, OuterBy = by });
            if (ring.Outer - high > Touch)
                left.Add(ring with { Inner = high, InnerBy = by });
        }
        _rings[slice] = [.. left];
        _lastBy[slice] = by;
        return taken;
    }

    /// <summary>Where a part lies free, with a cut through all of the bar between it and the chuck; null when everything is in one piece.</summary>
    internal double? FreePart()
    {
        int held = Array.FindIndex(_rings, r => r.Length > 0), cut = held < 0 ? -1 : Array.FindIndex(_rings, held, r => r.Length == 0);
        return cut >= 0 && Array.FindIndex(_rings, cut, r => r.Length > 0) >= 0 ? ZOf(cut) : null;
    }

    /// <summary>Takes away what is left of a place: it stays in the main spindle when the second one takes the part.</summary>
    internal void DropLeftOf(double z)
    {
        bool any = false;
        for (int i = 0; i < _rings.Length && ZOf(i) < z - 1e-6; i++)
        {
            any |= _rings[i].Length > 0;
            _rings[i] = [];
        }
        if (any)
            Version++;
    }

    /// <summary>Everything right of a Z is taken away: the bar that stays in the main spindle.</summary>
    internal void DropRightOf(double z)
    {
        for (int i = _rings.Length - 1; i >= 0 && ZOf(i) >= z - 1e-6; i--)
            _rings[i] = [];
        Version++;
    }

    // ---------------------------------------------------------------- the shapes of the tools

    /// <summary>
    /// All of a tool that can run into something: what cuts, and of what holds it the parts whose size the program gives (a drill always has a
    /// holder, of a common size when nothing is said).
    /// </summary>
    internal static IReadOnlyList<(IReadOnlyList<TurnPoint> Shape, ToolPart Part)> PartsOf(ToolDefinition tool)
    {
        var parts = CuttersOf(tool).Select(shape => (Shape: shape, Part: ToolPart.Cutter)).ToList();
        if (tool.Turning is not { } insert)
        {
            double way = tool.Backward ? -1 : 1;
            // A shank that is thicker than what cuts has no room in the hole.
            if (tool.Form is { } form)
                parts.AddRange(form.Between(tool.EffectiveFluteLength, tool.EffectiveStickOut).Where(s => Math.Max(s.RadiusBottom, s.RadiusTop) > tool.Diameter / 2 + 0.02).Select(s => (Outline(s, tool.Backward), ToolPart.Shank)));
            parts.AddRange(tool.HolderCylinders.Select(h =>
                ((IReadOnlyList<TurnPoint>)[new(way * h.Bottom, -h.Radius), new(way * (h.Bottom + 30), -h.Radius), new(way * (h.Bottom + 30), h.Radius), new(way * h.Bottom, h.Radius)], ToolPart.Holder)));
            return parts;
        }
        if (insert.Shank is not null)
            parts.AddRange(ShankOf(insert));
        if (insert.Shank is not null && TurningOutline.Clamping(insert) is { Count: > 0 } clamping)
            parts.Add((clamping, ToolPart.Holder));
        return parts;
    }

    /// <summary>The shank or bar of an insert with its head.</summary>
    private static IEnumerable<(IReadOnlyList<TurnPoint> Shape, ToolPart Part)> ShankOf(TurningTool insert)
    {
        yield return (TurningOutline.Shank(insert), ToolPart.Shank);
        if (TurningOutline.Head(insert) is { Count: > 2 } head)
            yield return (head, ToolPart.Shank);
    }

    /// <summary>A drawn shank has to stand this deep in something before it is told: its size is only a usual one.</summary>
    internal const double AssumedTolerance = 0.5;

    /// <summary>
    /// The shank of a tool that does not say its size, as it is drawn: what it runs into is told as a warning, because the real one can be smaller.
    /// Empty when the size is given.
    /// </summary>
    internal static IReadOnlyList<(IReadOnlyList<TurnPoint> Shape, ToolPart Part)> AssumedPartsOf(ToolDefinition tool) =>
        tool.Turning is { Shank: null } insert ? [.. ShankOf(insert)] : [];

    /// <summary>What cuts, in shapes without hollows: a way is swept with the smallest one round both its ends, which would fill the steps of a step drill.</summary>
    internal static IReadOnlyList<IReadOnlyList<TurnPoint>> CuttersOf(ToolDefinition tool) => tool.Form is not { } form ? [ShapeOf(tool)]
        : [.. form.Profile(tool.EffectiveFluteLength, tool.EffectiveStickOut).Slabs.Where(s => s.Bottom < tool.EffectiveStickOut - 1e-6 && Math.Max(s.RadiusBottom, s.RadiusTop) > 1e-3).Select(s => Outline(s, tool.Backward))];

    /// <summary>A piece of a tool that turns, from its side.</summary>
    private static IReadOnlyList<TurnPoint> Outline(FormSlab s, bool backward)
    {
        double way = backward ? -1 : 1;
        return [new(way * s.Bottom, -s.RadiusBottom), new(way * s.Top, -s.RadiusTop), new(way * s.Top, s.RadiusTop), new(way * s.Bottom, s.RadiusBottom)];
    }

    /// <summary>What a tool covers in the plane of the moves, about its programmed point; null for one that cannot be shown.</summary>
    public static IReadOnlyList<TurnPoint> ShapeOf(ToolDefinition tool)
    {
        if (tool.Turning is { } insert)
            return TurningOutline.Insert(insert);
        double r = Math.Max(tool.Diameter / 2, 0.05), length = tool.EffectiveStickOut;
        var half = new List<TurnPoint>();
        switch (tool.Shape)
        {
            case ToolShape.Drill:
                half.Add(new(0, 0));
                half.Add(new(Math.Min(r / Math.Tan(tool.EffectivePointAngle / 2 * Math.PI / 180), length), r));
                break;
            case ToolShape.Form:
                return Half([.. tool.Form!.Between(0, length).SelectMany(s => new TurnPoint[] { new(s.Bottom, s.RadiusBottom), new(s.Top, s.RadiusTop) }).Select(p => tool.Backward ? p with { Z = -p.Z } : p)]);
            case ToolShape.Ball:
                for (int i = 0; i <= 12; i++)
                    half.Add(new(r * (1 - Math.Cos(i * Math.PI / 24)), r * Math.Sin(i * Math.PI / 24)));
                break;
            default:
                half.Add(new(0, r));
                break;
        }
        half.Add(new(length, r));
        if (tool.Backward)
            half = [.. half.Select(p => p with { Z = -p.Z })];
        return Half(half);

        static IReadOnlyList<TurnPoint> Half(IReadOnlyList<TurnPoint> half) => [.. half, .. half.Reverse().Where(p => p.R > 0).Select(p => p with { R = -p.R })];
    }

    /// <summary>The convex shape round one that moved from one place to another.</summary>
    public static IReadOnlyList<TurnPoint> Sweep(IReadOnlyList<TurnPoint> shape, Vec3 from, Vec3 to)
    {
        var (a, b) = (new TurnPoint(from.Z, from.X), new TurnPoint(to.Z, to.X));
        if (a == b)
            return [.. shape.Select(p => p + a)];
        var points = shape.Select(p => p + a).Concat(shape.Select(p => p + b)).OrderBy(p => p.Z).ThenBy(p => p.R).ToArray();
        var hull = new List<TurnPoint>(points.Length);
        for (int pass = 0; pass < 2; pass++)
        {
            int start = hull.Count;
            foreach (var p in points)
            {
                while (hull.Count - start >= 2 && Turn(hull[^2], hull[^1], p) <= 0)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            hull.RemoveAt(hull.Count - 1); // the first of the other half
            Array.Reverse(points);
        }
        return hull;

        static double Turn(TurnPoint o, TurnPoint p, TurnPoint q) => (p.Z - o.Z) * (q.R - o.R) - (p.R - o.R) * (q.Z - o.Z);
    }

    // ---------------------------------------------------------------- the blank

    /// <summary>The bar when none is given: round the cuts, between the way the tool cuts and the way it comes back free.</summary>
    public static StockBox? Automatic(Toolpath toolpath)
    {
        double low = double.PositiveInfinity, high = double.NegativeInfinity, face = double.NegativeInfinity;
        double outside = 0, inside = double.PositiveInfinity;
        bool cuts = false, hole = false;
        double milled = 0; // how far out driven tools begin to cut
        double? behind = null; // the other end of a part that a second spindle takes over
        for (int i = 0; i < toolpath.Moves.Count; i++)
        {
            var move = toolpath.Moves[i];
            if (move.NotCutting || move.IsRapid || (move.Second is not null && move.Driven is not null))
                continue;
            // A way back with feed, out and off the face before the next rapid, is not where the bar is.
            if (Math.Abs(move.End.X) > Math.Abs(move.Start.X) && move.End.Z > move.Start.Z && (i + 1 == toolpath.Moves.Count || toolpath.Moves[i + 1].IsRapid))
                continue;
            if (move.Driven is { } driven)
            {
                double half = toolpath.ToolFor(move).Diameter / 2, r = Math.Sqrt(move.Start.X * move.Start.X + move.Start.Y * move.Start.Y);
                milled = Math.Max(milled, driven.Radial ? r - 1 : r + half + 1);
                low = Math.Min(low, Math.Min(move.Start.Z, move.End.Z) - (driven.Radial ? half : 0));
                high = Math.Max(high, Math.Max(move.Start.Z, move.End.Z) + (driven.Radial ? half : 0));
                cuts = true;
                continue;
            }
            if (move.Second is { } side)
            {
                // The other side: how thick the bar is it tells too, where it ends the first side or the zero of this one.
                double r = Math.Max(Math.Abs(move.Start.X), Math.Abs(move.End.X));
                if (Math.Abs(move.End.X - move.Start.X) < 1e-6 && toolpath.ToolFor(move).Turning is { Inside: false })
                    outside = Math.Max(outside, r);
                bool faces = Math.Abs(move.End.Z - move.Start.Z) < 1e-6 && Math.Abs(move.End.X) < Math.Abs(move.Start.X) && move.End.Z > side.Zero - 5;
                behind = Math.Min(behind ?? side.Zero, faces ? move.End.Z : side.Zero);
                continue;
            }
            cuts = true;
            var (z0, z1, r0, r1) = (Math.Min(move.Start.Z, move.End.Z), Math.Max(move.Start.Z, move.End.Z), Math.Min(Math.Abs(move.Start.X), Math.Abs(move.End.X)), Math.Max(Math.Abs(move.Start.X), Math.Abs(move.End.X)));
            low = Math.Min(low, z0);
            high = Math.Max(high, z1);
            var tool = toolpath.ToolFor(move);
            if (tool.Turning is not { } insert)
            {
                (hole, outside) = (true, Math.Max(outside, tool.Diameter / 2 + 1));
                continue;
            }
            bool bores = insert.Inside || insert.Tip is 1 or 2 or 6;
            if (z1 - z0 > r1 - r0)
            {
                if (bores)
                    inside = Math.Min(inside, r0);
                outside = Math.Max(outside, r1);
            }
            else if (!bores)
            {
                face = Math.Max(face, Math.Max(move.Start.Z, move.End.Z));
                if (!insert.Inside)
                    outside = Math.Max(outside, r0);
            }
        }
        if (!cuts)
            return null;
        // A part that comes turned already.
        if (outside == 0)
            outside = milled;

        // The tool comes back over the bar: it is no larger than that.
        double free = double.PositiveInfinity, near = double.PositiveInfinity;
        foreach (var move in toolpath.Moves.Where(m => !m.NotCutting && m.IsRapid && m.Driven is null))
        {
            double r = Math.Min(Math.Abs(move.Start.X), Math.Abs(move.End.X)), z = Math.Min(move.Start.Z, move.End.Z);
            if (r > outside + 1e-6 && z < high)
                free = Math.Min(free, r);
            if (double.IsFinite(face) && z > face + 1e-6 && r < outside)
                near = Math.Min(near, z);
        }
        double radius = outside + (double.IsFinite(free) ? Math.Min((free - outside) / 2, 2.5) : 1);
        double top = double.IsFinite(face) ? face + Math.Min(double.IsFinite(near) ? (near - face) / 2 : 1, 1) : Math.Min(high, Math.Max(0, low + 1));
        double bore = !hole && double.IsFinite(inside) ? Math.Max(0, 2 * inside - 2) : 0;
        double bottom = Math.Min(low, top - 1) - Math.Max(5, (top - low) * 0.1);
        // A part that goes over as a whole is as long as the two sides are; one that is cut off comes from a longer bar.
        if (behind is double end && !toolpath.Stages.Any(s => s.CutAt is not null))
            bottom = Math.Min(end, low);
        return StockBox.Cylinder(0, 0, 2 * radius, bottom, top) with { Bore = bore };
    }
}
