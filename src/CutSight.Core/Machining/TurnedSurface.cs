using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>A line of a turned part's outline, that a face of it is when it turns.</summary>
/// <param name="Out">The direction away from the material.</param>
/// <param name="By">The move that cut it, −1 for the blank.</param>
public readonly record struct TurnedFace(TurnPoint From, TurnPoint To, TurnPoint Out, int By);

/// <summary>Material between two slices, for the face of the section.</summary>
public readonly record struct TurnedBand(double Z0, double Inner0, double Outer0, double Z1, double Inner1, double Outer1);

/// <summary>Where a ray meets a turned part.</summary>
/// <param name="By">The move that cut the place, −1 for the blank.</param>
/// <param name="OnSection">On the face of the quarter that is cut away.</param>
public readonly record struct TurnedHit(Vec3 Point, int By, bool OnSection);

/// <summary>
/// The outline of a turned part. Slices are joined where their rings lie over each other, and closed with a wall across the axis where a
/// ring or the gap between two ends.
/// </summary>
public sealed class TurnedSurface
{
    private readonly TurnedStock _stock;
    private readonly List<TurnedFace> _faces = [];
    private readonly List<TurnedBand> _bands = [];

    public TurnedSurface(TurnedStock stock)
    {
        _stock = stock;
        int last = stock.Slices - 1;
        foreach (var ring in stock.RingsOf(0))
            Wall(0, ring.Inner, ring.Outer, -1, -1);
        for (int i = 0; i < last; i++)
        {
            if (ReferenceEquals(stock.RingsOf(i), stock.RingsOf(i + 1)))
                Same(i);
            else
                Join(i);
        }
        foreach (var ring in stock.RingsOf(last))
            Wall(last, ring.Inner, ring.Outer, 1, -1);
        _faces.AddRange(_open.Values);
        _bands.AddRange(_openBands.Values);
    }

    public IReadOnlyList<TurnedFace> Faces => _faces;

    public IReadOnlyList<TurnedBand> Bands => _bands;

    // Faces and bands that the next slice may make longer, by the slice, the ring and the side they end at.
    private Dictionary<(int Slice, int Ring, bool Outer), TurnedFace> _open = [];
    private Dictionary<(int Slice, int Ring), TurnedBand> _openBands = [];

    private void Same(int i)
    {
        var rings = _stock.RingsOf(i);
        for (int k = 0; k < rings.Count; k++)
            Connect(i, k, k, k, k);
        Settle(i);
    }

    private void Join(int i)
    {
        var (a, b) = (_stock.RingsOf(i), _stock.RingsOf(i + 1));
        int m = 0, n = 0;
        while (m < a.Count || n < b.Count)
        {
            if (n >= b.Count || (m < a.Count && a[m].Outer <= b[n].Inner))
            {
                Wall(i, a[m].Inner, a[m].Outer, 1, Beside(i + 1, a[m]));
                m++;
                continue;
            }
            if (m >= a.Count || b[n].Outer <= a[m].Inner)
            {
                Wall(i + 1, b[n].Inner, b[n].Outer, -1, Beside(i, b[n]));
                n++;
                continue;
            }
            // Rings that lie over each other, one after the other, are one body with gaps on either side.
            int m0 = m, n0 = n;
            while (true)
            {
                if (m + 1 < a.Count && a[m + 1].Inner < b[n].Outer)
                {
                    Wall(i, a[m].Outer, a[m + 1].Inner, -1, a[m].OuterBy);
                    m++;
                }
                else if (n + 1 < b.Count && b[n + 1].Inner < a[m].Outer)
                {
                    Wall(i + 1, b[n].Outer, b[n + 1].Inner, 1, b[n].OuterBy);
                    n++;
                }
                else
                {
                    break;
                }
            }
            Connect(i, m0, n0, m, n);
            m++;
            n++;
        }
        Settle(i);
    }

    /// <summary>The move that made the wall of a ring towards a slice where it has nothing over it.</summary>
    private int Beside(int slice, TurnedRing ring)
    {
        foreach (var other in _stock.RingsOf(slice))
        {
            if (other.Outer <= ring.Inner && other.OuterBy >= 0)
                return other.OuterBy;
            if (other.Inner >= ring.Outer && other.InnerBy >= 0)
                return other.InnerBy;
        }
        return _stock.LastCutOf(slice);
    }

    /// <summary>The faces between two slices: from the inside of the first rings and the outside of the last ones.</summary>
    private void Connect(int i, int innerA, int innerB, int outerA, int outerB)
    {
        var (a, b) = (_stock.RingsOf(i), _stock.RingsOf(i + 1));
        double z0 = _stock.ZOf(i), z1 = _stock.ZOf(i + 1);
        var (low0, low1, high0, high1) = (a[innerA], b[innerB], a[outerA], b[outerB]);
        if (low0.Inner > 0 || low1.Inner > 0)
            Line(i, innerA, innerB, false, new(z0, low0.Inner), new(z1, low1.Inner), low0.Inner > low1.Inner ? low0.InnerBy : low1.InnerBy);
        Line(i, outerA, outerB, true, new(z0, high0.Outer), new(z1, high1.Outer), high0.Outer < high1.Outer ? high0.OuterBy : high1.OuterBy);

        var band = new TurnedBand(z0, low0.Inner, high0.Outer, z1, low1.Inner, high1.Outer);
        if (_openBands.Remove((i, innerA), out var before))
        {
            double t = (z1 - before.Z0) / (before.Z1 - before.Z0);
            if (Math.Abs(before.Inner0 + (before.Inner1 - before.Inner0) * t - band.Inner1) < Straight
                && Math.Abs(before.Outer0 + (before.Outer1 - before.Outer0) * t - band.Outer1) < Straight)
                band = before with { Z1 = z1, Inner1 = band.Inner1, Outer1 = band.Outer1 };
            else
                _bands.Add(before);
        }
        _nextBands[(i + 1, innerB)] = band;
    }

    private const double Straight = 2e-4; // mm off the line that is still one line

    private void Line(int i, int ringA, int ringB, bool outer, TurnPoint from, TurnPoint to, int by)
    {
        if (_open.Remove((i, ringA, outer), out var before))
        {
            double t = (to.Z - before.From.Z) / (before.To.Z - before.From.Z);
            if (before.By == by && Math.Abs(before.From.R + (before.To.R - before.From.R) * t - to.R) < Straight)
                from = before.From;
            else
                _faces.Add(before);
        }
        double length = Math.Sqrt((to.Z - from.Z) * (to.Z - from.Z) + (to.R - from.R) * (to.R - from.R)), side = outer ? 1 : -1;
        _next[(i + 1, ringB, outer)] = new TurnedFace(from, to, new(-side * (to.R - from.R) / length, side * (to.Z - from.Z) / length), by);
    }

    private Dictionary<(int, int, bool), TurnedFace> _next = [];
    private Dictionary<(int, int), TurnedBand> _nextBands = [];

    /// <summary>What did not go on in the next slice is done.</summary>
    private void Settle(int i)
    {
        _faces.AddRange(_open.Values);
        _bands.AddRange(_openBands.Values);
        _open.Clear();
        _openBands.Clear();
        (_open, _next) = (_next, _open);
        (_openBands, _nextBands) = (_nextBands, _openBands);
    }

    private void Wall(int slice, double inner, double outer, int side, int by)
    {
        if (outer - inner > 1e-6)
            _faces.Add(new TurnedFace(new(_stock.ZOf(slice), inner), new(_stock.ZOf(slice), outer), new(side, 0), by));
    }

    // ---------------------------------------------------------------- the quarter that is cut away

    /// <summary>With a quarter cut away, the one that is not there: between X, where the path is, and the viewer (+Y).</summary>
    public static bool InCutAway(Vec3 p) => p.X > 0 && p.Y > 0;

    /// <summary>The first place of the part on a ray.</summary>
    public static TurnedHit? Raycast(TurnedStock stock, Vec3 origin, Vec3 direction, bool cutAway)
    {
        double length = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y + direction.Z * direction.Z);
        var d = direction * (1 / length);
        // The stretch of the ray inside the box of the bar.
        double radius = stock.Bar.Diameter / 2, from = 0, to = double.PositiveInfinity;
        foreach (var (at, along, low, high) in new[] { (origin.X, d.X, -radius, radius), (origin.Y, d.Y, -radius, radius), (origin.Z, d.Z, stock.Bar.Min.Z, stock.Bar.Max.Z) })
        {
            if (Math.Abs(along) < 1e-12)
            {
                if (at < low || at > high)
                    return null;
                continue;
            }
            double t0 = (low - at) / along, t1 = (high - at) / along;
            from = Math.Max(from, Math.Min(t0, t1));
            to = Math.Min(to, Math.Max(t0, t1));
        }
        double step = Math.Max(stock.Step, 0.01);
        for (double t = from; t <= to; t += step)
        {
            var p = origin + d * t;
            if ((cutAway && InCutAway(p)) || !Solid(p))
                continue;
            // Closer, between the last place that was free and this one.
            double free = t - step, solid = t;
            for (int k = 0; k < 20; k++)
            {
                double middle = (free + solid) / 2;
                var q = origin + d * middle;
                if ((cutAway && InCutAway(q)) || !Solid(q))
                    free = middle;
                else
                    solid = middle;
            }
            var hit = origin + d * solid;
            var before = origin + d * (solid - Math.Min(step, 1e-3));
            if (cutAway && InCutAway(before) && Solid(before with { X = Math.Abs(before.X) }))
                return new TurnedHit(hit, -1, true);
            return new TurnedHit(hit, CutBy(hit, before), false);
        }
        return null;

        bool Solid(Vec3 p) => stock.SolidAt(p);

        // The edge of the rings nearest to the place, or the wall that faces the ray.
        int CutBy(Vec3 hit, Vec3 before)
        {
            double r = Math.Sqrt(hit.X * hit.X + hit.Y * hit.Y);
            if (stock.Milled?.At(before) is { } span)
                return Math.Abs(span.High - r) < Math.Abs(span.Low - r) ? span.HighBy : span.LowBy;
            int slice = Math.Clamp((int)Math.Round((hit.Z - stock.Bar.Min.Z) / stock.Step), 0, stock.Slices - 1);
            int there = Math.Clamp((int)Math.Round((before.Z - stock.Bar.Min.Z) / stock.Step), 0, stock.Slices - 1);
            double best = double.PositiveInfinity;
            int by = stock.LastCutOf(slice);
            foreach (var ring in stock.RingsOf(slice))
            {
                if (Math.Abs(ring.Outer - r) < best)
                    (best, by) = (Math.Abs(ring.Outer - r), ring.OuterBy);
                if (Math.Abs(ring.Inner - r) < best)
                    (best, by) = (Math.Abs(ring.Inner - r), ring.InnerBy);
            }
            if (best < 2 * stock.Step || (slice == there && slice > 0 && slice < stock.Slices - 1))
                return by;
            // On a wall: what was cut beside it.
            int beside = Math.Clamp(slice + Math.Sign(before.Z - hit.Z), 0, stock.Slices - 1);
            if (beside == slice)
                return -1;
            foreach (var ring in stock.RingsOf(beside))
            {
                if (Math.Abs(ring.Outer - r) < best)
                    (best, by) = (Math.Abs(ring.Outer - r), ring.OuterBy);
            }
            return best < double.PositiveInfinity && by >= 0 ? by : stock.LastCutOf(beside);
        }
    }
}
