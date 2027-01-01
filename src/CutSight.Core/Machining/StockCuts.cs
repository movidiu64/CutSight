using System.Collections.Concurrent;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>What one piece of a tool's way takes out of the stock, exact and not on a grid, with the box it lies in.</summary>
internal abstract class StockCut
{
    public Vec3 Min { get; protected init; }

    public Vec3 Max { get; protected init; }

    /// <summary>Whether the tool goes over a point that is in the box.</summary>
    public abstract bool Takes(Vec3 p);

    public bool Has(Vec3 p) => p.X >= Min.X && p.X <= Max.X && p.Y >= Min.Y && p.Y <= Max.Y && p.Z >= Min.Z && p.Z <= Max.Z;

    /// <summary>Whether the tool may take something within a distance of a point; yes too when that is not sure.</summary>
    public virtual bool Reaches(Vec3 p, double distance) => Near(p.X, p.Y, distance) && p.Z >= Min.Z - distance && p.Z <= Max.Z + distance;

    public bool Near(double x, double y, double distance) =>
        x >= Min.X - distance && x <= Max.X + distance && y >= Min.Y - distance && y <= Max.Y + distance;
}

/// <summary>A tool that only cuts from above, upright in its own plane: all over its lower surface is gone.</summary>
internal abstract class UprightCut : StockCut
{
    protected UprightCut(ToolProfile tool, Vec3 min, Vec3 max)
    {
        Tool = tool;
        double r = tool.Radius;
        Min = new(min.X - r, min.Y - r, tool.IsWire ? double.NegativeInfinity : min.Z);
        Max = new(max.X + r, max.Y + r, double.PositiveInfinity);
    }

    protected ToolProfile Tool { get; }

    /// <summary>The lowest that the tool comes at a point seen from above; infinite where it does not reach.</summary>
    public abstract double LowestAt(double x, double y);

    public override bool Takes(Vec3 p) => p.Z >= LowestAt(p.X, p.Y);
}

/// <summary>Along a straight line.</summary>
internal sealed class StraightCut(Vec3 a, Vec3 b, ToolProfile tool) : UprightCut(tool, Vec3.Min(a, b), Vec3.Max(a, b))
{
    public override double LowestAt(double x, double y)
    {
        double ux = b.X - a.X, uy = b.Y - a.Y, px = x - a.X, py = y - a.Y, length2 = ux * ux + uy * uy;
        double t = length2 > 0 ? Math.Clamp((px * ux + py * uy) / length2, 0, 1) : 0, ex = px - t * ux, ey = py - t * uy, away2 = ex * ex + ey * ey;
        if (away2 > Tool.Radius * Tool.Radius)
            return double.PositiveInfinity;
        double length = Math.Sqrt(length2);
        if (length < 1e-9 || Math.Abs(b.Z - a.Z) < 1e-12 || Tool.IsWire || Tool.Form is not null)
            return Math.Min(a.Z, b.Z) + Tool.HeightAt(Math.Sqrt(away2));
        double beside = (px * uy - py * ux) / length;
        return a.Z + Tool.LowestAt((px * ux + py * uy) / length, beside * beside, length, (b.Z - a.Z) / length);
    }
}

/// <summary>Along a level arc. Taken as the arc it is, not as chords: a radius is measured on it.</summary>
/// <param name="turn">How far it goes, positive counterclockwise, radians.</param>
internal sealed class ArcCut(Vec3 start, Vec3 end, Vec3 centre, double radius, double turn, ToolProfile tool)
    : UprightCut(tool, new(centre.X - radius, centre.Y - radius, start.Z), new(centre.X + radius, centre.Y + radius, start.Z))
{
    private readonly double _from = Math.Atan2(start.Y - centre.Y, start.X - centre.X);

    public override double LowestAt(double x, double y)
    {
        double px = x - centre.X, py = y - centre.Y, away = Math.Abs(Math.Sqrt(px * px + py * py) - radius);
        if (away > Tool.Radius)
            return double.PositiveInfinity;
        double angle = Math.Atan2(py, px) - _from;
        angle = (turn < 0 ? -angle : angle) % (2 * Math.PI);
        if (angle < 0)
            angle += 2 * Math.PI;
        if (angle > Math.Abs(turn))
            away = Math.Min(Distance(start), Distance(end));
        return away <= Tool.Radius ? start.Z + Tool.HeightAt(away) : double.PositiveInfinity;

        double Distance(Vec3 p) => Math.Sqrt((x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y));
    }
}

/// <summary>A tool that stands along the axis of a plane of its own: an upright one in the coordinates of that plane.</summary>
internal sealed class FramedCut : StockCut
{
    private readonly PlaneFrame _frame;
    private readonly UprightCut _inPlane;

    /// <param name="reach">How far along its axis the stock can be.</param>
    public FramedCut(UprightCut inPlane, PlaneFrame frame, double reach)
    {
        (_inPlane, _frame) = (inPlane, frame);
        var box = Bounds3.Empty;
        for (int k = 0; k < 8; k++)
        {
            box = box.Include(frame.ToPart(new((k & 1) == 0 ? inPlane.Min.X : inPlane.Max.X, (k & 2) == 0 ? inPlane.Min.Y : inPlane.Max.Y,
                inPlane.Min.Z + ((k & 4) == 0 ? 0 : reach))));
        }
        const double hair = 1e-9; // turned back, a point on the rim is not quite there
        (Min, Max) = (box.Min - new Vec3(hair, hair, hair), box.Max + new Vec3(hair, hair, hair));
    }

    public override bool Takes(Vec3 p) => _inPlane.Takes(_frame.ToPlane(p));

    // Its box is that of a long tool that leans: far too large.
    public override bool Reaches(Vec3 p, double distance) => base.Reaches(p, distance) && _inPlane.Reaches(_frame.ToPlane(p), distance);
}

/// <summary>A tool of a custom shape, upright or tilted. Seen from it, a point goes along a straight line.</summary>
internal sealed class FormCut : StockCut
{
    private readonly PlaneFrame? _frame;
    private readonly FormProfile _form;
    private readonly Vec3 _a, _way;

    public FormCut(Vec3 a, Vec3 b, PlaneFrame? frame, FormProfile form, StockBox stock)
    {
        (_frame, _form) = (frame, form);
        double r = form.Radius;
        Min = new(Math.Min(a.X, b.X) - r, Math.Min(a.Y, b.Y) - r, double.NegativeInfinity);
        Max = new(Math.Max(a.X, b.X) + r, Math.Max(a.Y, b.Y) + r, double.PositiveInfinity);
        if (frame is { } tilted)
        {
            var area = TiltedSweep.Cylinder(a, b, tilted, r, 0).Over(stock);
            Min = area is { } low ? new(low.MinX, low.MinY, double.NegativeInfinity) : new(double.MaxValue, double.MaxValue, double.MaxValue);
            Max = area is { } high ? new(high.MaxX, high.MaxY, double.PositiveInfinity) : new(double.MinValue, double.MinValue, double.MinValue);
            (a, b) = (tilted.ToPlane(a), tilted.ToPlane(b));
        }
        (_a, _way) = (a, b - a);
    }

    public override bool Takes(Vec3 p)
    {
        var q = (_frame is { } frame ? frame.ToPlane(p) : p) - _a;
        bool stays = _way.Length < 1e-9;
        foreach (var slab in _form.Slabs)
        {
            double from = 0, to = 1;
            if (stays ? q.Z >= slab.Bottom && q.Z <= slab.Top && FormProfile.RadiusAlong(slab, q.Z, 0).At is var r && q.X * q.X + q.Y * q.Y <= r * r
                : FormProfile.Meets(slab, q.X, q.Y, q.Z, -_way.X, -_way.Y, -_way.Z, ref from, ref to))
                return true;
        }
        return false;
    }
}

/// <summary>One short piece of a leaning wire.</summary>
internal sealed class LeaningCut : StockCut
{
    private readonly RuledPiece _piece;
    private readonly double _plane, _span, _radius;

    public LeaningCut(RuledPiece piece, double programPlane, double otherPlane, double radius, StockBox stock)
    {
        (_piece, _plane, _span, _radius) = (piece, programPlane, otherPlane - programPlane, radius);
        // The wire runs straight on above and below the two planes, to the ends of the stock.
        var (x0, y0, x1, y1) = piece.Bounds((stock.Min.Z - _plane) / _span, (stock.Max.Z - _plane) / _span);
        (Min, Max) = (new(x0 - radius, y0 - radius, double.NegativeInfinity), new(x1 + radius, y1 + radius, double.PositiveInfinity));
    }

    public override bool Takes(Vec3 p) => _piece.Distance(p.X, p.Y, (p.Z - _plane) / _span) <= _radius;
}

/// <summary>The cuts of a program in a tree of boxes, so that only the few near a point are looked at.</summary>
internal sealed class StockCuts
{
    private const int Leaf = 6;
    private const int MostBlocks = 20_000;

    private readonly StockCut[] _cuts;
    private readonly List<(Vec3 Min, Vec3 Max, int First, int Count, int Second)> _nodes = []; // Count 0: two nodes, the next one and Second
    private readonly double _block;
    private readonly ConcurrentDictionary<(int, int, int), StockCut[]> _blocks = []; // those that reach into a cube, once a point in it was asked for

    [ThreadStatic]
    private static (StockCuts Of, StockCut Cut) _last; // that took a point: the next one is mostly near it

    /// <param name="block">The side of the cubes for which it is kept which cuts reach into them, mm.</param>
    public StockCuts(List<StockCut> cuts, double block = 2)
    {
        (_cuts, _block) = ([.. cuts], block);
        if (_cuts.Length > 0)
            Build(0, _cuts.Length);
    }

    /// <summary>Something cuts other than from right above.</summary>
    public bool HasUnder => _cuts.Any(c => c is not UprightCut);

    private int Build(int first, int count)
    {
        var (min, max) = (_cuts[first].Min, _cuts[first].Max);
        Vec3 low = Middle(_cuts[first]), high = low;
        for (int k = first + 1; k < first + count; k++)
        {
            (min, max) = (Vec3.Min(min, _cuts[k].Min), Vec3.Max(max, _cuts[k].Max));
            var middle = Middle(_cuts[k]);
            (low, high) = (Vec3.Min(low, middle), Vec3.Max(high, middle));
        }
        int node = _nodes.Count;
        _nodes.Add((min, max, first, count, 0));
        var size = high - low;
        if (count <= Leaf || Math.Max(size.X, Math.Max(size.Y, size.Z)) < 1e-9)
            return node;
        int axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
        var keys = new double[count];
        for (int k = 0; k < count; k++)
        {
            var middle = Middle(_cuts[first + k]);
            keys[k] = axis == 0 ? middle.X : axis == 1 ? middle.Y : middle.Z;
        }
        keys.AsSpan().Sort(_cuts.AsSpan(first, count));
        int half = count / 2;
        Build(first, half);
        int second = Build(first + half, count - half);
        _nodes[node] = (min, max, first, 0, second);
        return node;

        // An upright cut has no upper end: what counts is where its lower one is.
        static Vec3 Middle(StockCut cut) => new((cut.Min.X + cut.Max.X) / 2, (cut.Min.Y + cut.Max.Y) / 2,
            double.IsFinite(cut.Min.Z) ? double.IsFinite(cut.Max.Z) ? (cut.Min.Z + cut.Max.Z) / 2 : cut.Min.Z : 0);
    }

    /// <summary>Whether any of them takes a point.</summary>
    public bool Take(Vec3 p)
    {
        if (_last.Of == this && _last.Cut.Has(p) && _last.Cut.Takes(p))
            return true;
        foreach (var cut in BlockOf(p))
        {
            if (!cut.Has(p) || !cut.Takes(p))
                continue;
            _last = (this, cut);
            return true;
        }
        return false;
    }

    /// <summary>
    /// How far along a line one cut that takes a point of it goes on without a break; the point itself where none does. What stands right after
    /// that is found however thin it is, if no other cut takes it.
    /// </summary>
    /// <param name="step">How close the places are that are looked at: in a straight cut there are no gaps, in others there can be.</param>
    public double Along(Vec3 p, Vec3 way, double from, double step, double far)
    {
        var start = p + way * from;
        if (Array.Find(BlockOf(start), c => c.Has(start) && c.Takes(start)) is not { } cut)
            return from;
        double last = from;
        while (last < far)
        {
            double next = last + step;
            if (Takes(next))
            {
                last = next;
                continue;
            }
            while (next - last > 1e-6)
            {
                double middle = (last + next) / 2;
                if (Takes(middle)) last = middle;
                else next = middle;
            }
            break;
        }
        return last;

        bool Takes(double at) => p + way * at is var q && cut.Has(q) && cut.Takes(q);
    }

    private StockCut[] BlockOf(Vec3 p)
    {
        var key = ((int)Math.Floor(p.X / _block), (int)Math.Floor(p.Y / _block), (int)Math.Floor(p.Z / _block));
        if (_blocks.TryGetValue(key, out var known))
            return known;
        if (_blocks.Count > MostBlocks)
            _blocks.Clear();
        var middle = new Vec3(key.Item1 + 0.5, key.Item2 + 0.5, key.Item3 + 0.5) * _block;
        double reach = 0.8661 * _block; // to its corners
        var found = new List<StockCut>();
        if (_nodes.Count > 0)
            In(0);
        return _blocks[key] = [.. found];

        void In(int node)
        {
            var (min, max, first, count, second) = _nodes[node];
            if (middle.X < min.X - reach || middle.X > max.X + reach || middle.Y < min.Y - reach || middle.Y > max.Y + reach || middle.Z < min.Z - reach || middle.Z > max.Z + reach)
                return;
            if (count == 0)
            {
                In(node + 1);
                In(second);
                return;
            }
            for (int k = first; k < first + count; k++)
            {
                if (_cuts[k].Reaches(middle, reach))
                    found.Add(_cuts[k]);
            }
        }
    }

    /// <summary>How low the upright ones come at a point seen from above; <paramref name="top"/> where none does.</summary>
    public double LowestAt(double x, double y, double top)
    {
        if (_nodes.Count > 0)
            In(0);
        return top;

        void In(int node)
        {
            var (min, max, first, count, second) = _nodes[node];
            if (x < min.X || x > max.X || y < min.Y || y > max.Y || min.Z >= top)
                return;
            if (count == 0)
            {
                In(node + 1);
                In(second);
                return;
            }
            for (int k = first; k < first + count; k++)
            {
                if (_cuts[k] is UprightCut cut && cut.Min.Z < top && cut.Near(x, y, 0))
                    top = Math.Min(top, cut.LowestAt(x, y));
            }
        }
    }

    /// <summary>Those that reach to within a distance of a point seen from above.</summary>
    public List<StockCut> Near(double x, double y, double distance)
    {
        var near = new List<StockCut>();
        if (_nodes.Count > 0)
            In(0);
        return near;

        void In(int node)
        {
            var (min, max, first, count, second) = _nodes[node];
            if (x < min.X - distance || x > max.X + distance || y < min.Y - distance || y > max.Y + distance)
                return;
            if (count == 0)
            {
                In(node + 1);
                In(second);
                return;
            }
            for (int k = first; k < first + count; k++)
            {
                if (_cuts[k].Near(x, y, distance))
                    near.Add(_cuts[k]);
            }
        }
    }
}
