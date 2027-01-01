using CutSight.Core.Geometry;

namespace CutSight.Core.Machining;

using Sample = FaceFit.Sample;
using Triangle = SurfaceTiles.Triangle;

/// <summary>
/// Finds the face of the cut stock that is pointed at. The drawn surface tells what is beside what; where the material ends exactly
/// comes from the cuts themselves (<see cref="StockProbe"/>). Points round the place give a plane, a cylinder and so on; each is followed as
/// far as the material goes along it, and the one that explains most of the surface is the face.
/// Not for several threads at once.
/// </summary>
public sealed partial class StockFaces(StockProbe probe)
{
    /// <summary>How near the points must be to a surface, mm: as cut; an arc of a CAM made of short lines; rows of a ball mill.</summary>
    private static readonly double[] Tolerances = [0.0006, 0.003, 0.01, 0.03];

    /// <summary>How many triangles a surface that is none of the known ones is shown with at most.</summary>
    private const int MostFree = 60_000;

    private readonly Heightmap _map = probe.Map;
    private readonly SurfaceTiles _tiles = new(probe.Map);
    private readonly List<StockFace> _found = [];
    private readonly double _cell = probe.Map.Cell;
    private readonly double _beside = Math.Clamp(0.1 * probe.Map.Cell, 0.004, 0.03); // how far beside a point its direction is taken

    /// <summary>The face that a ray meets first; null when it meets none.</summary>
    public StockFace? At(Vec3 origin, Vec3 direction, CancellationToken cancel = default)
    {
        direction = direction.Unit();
        if (Solid(origin))
            return null; // it looks at the face of a section: nothing has cut that
        _tiles.Trim();
        // The columns meet it near to where the drawn surface does; not so near where a wall leans.
        if (_map.Raycast(origin, direction) is not { } rough
            || (_tiles.Hit(origin, direction, rough.Point, 4) ?? _tiles.Hit(origin, direction, rough.Point, 24)) is not { } hit)
            return null;
        var normal = NormalOf(hit.Triangle);
        var point = Along(hit.At, direction) ?? Exact(hit.At, normal) ?? hit.At;
        foreach (var known in _found)
        {
            if (known.Triangles!.Contains(hit.Triangle) && (known.Shape == FaceShape.Free || Math.Abs(known.Model.Distance(point)) <= 1.5 * known.Tolerance))
                return known with { Point = point, Normal = known.Out(point) };
        }
        var face = Find(hit.Triangle, point, normal, cancel);
        Keep(face);
        if (Off(face) > 1.5 * Tolerances[0] && Clearer(face, hit.Triangle, point, normal, cancel) is { } clear)
            return clear with { Point = point, Normal = clear.Out(point) };
        return face;
    }

    private static double Off(StockFace face) => Math.Max(face.Tolerance, face.Deviation);

    /// <summary>
    /// Where two faces go over into each other some surface between the two is always near to both. So one that is known only roughly is
    /// asked for again a little to the sides, and what is found there and goes through the place exactly is meant.
    /// </summary>
    private StockFace? Clearer(StockFace rough, Triangle start, Vec3 point, Vec3 normal, CancellationToken cancel)
    {
        var (u, v) = FaceFit.Across(normal);
        foreach (var way in new[] { u, u * -1, v, v * -1 })
        {
            // As far as the rough one goes; over an edge there is another face for sure.
            Triangle t = start, last = start;
            for (int step = 0; step < 100 && rough.Triangles!.Contains(t); step++)
            {
                var on = Enumerable.Range(0, 3).Select(side => _tiles.Over(t, side)).OfType<Triangle>().Select(n => (Triangle: n, Way: Vec3.Dot(MiddleOf(n) - MiddleOf(t), way))).ToList();
                if (on.Count == 0 || on.Max(n => n.Way) <= 0)
                    break;
                (last, t) = (t, on.MaxBy(n => n.Way).Triangle);
            }
            if (rough.Triangles!.Contains(t) || Vec3.Dot(NormalOf(t), NormalOf(last)) < 0.99)
                continue;
            var near = NormalOf(t);
            var other = _found.Find(f => f.Triangles!.Contains(t));
            if (other is null)
                Keep(other = Find(t, Exact(MiddleOf(t), near) ?? MiddleOf(t), near, cancel));
            if (other.Shape != FaceShape.Free && Off(other) < Off(rough) && Math.Abs(other.Model.Distance(point)) <= 1.5 * other.Tolerance)
                return other;
        }
        return null;
    }

    private void Keep(StockFace face)
    {
        _found.Insert(0, face);
        if (_found.Count > 24)
            _found.RemoveAt(24);
    }

    private bool Solid(Vec3 p) => probe.IsMaterial(p);

    /// <summary>Where a ray goes into the material near a point.</summary>
    private Vec3? Along(Vec3 near, Vec3 direction)
    {
        double step = 0.1 * _cell;
        for (int k = -20; k <= 20; k++)
        {
            if (Solid(near + direction * (k * step)))
                return k == -20 ? null : Between(near + direction * ((k - 1) * step), near + direction * (k * step));
        }
        return null;
    }

    private Vec3 Between(Vec3 free, Vec3 solid)
    {
        for (int k = 0; k < 40 && Vec3.Distance(free, solid) > 1e-7; k++)
        {
            var middle = (free + solid) * 0.5;
            if (Solid(middle)) solid = middle;
            else free = middle;
        }
        return (free + solid) * 0.5;
    }

    /// <summary>The surface beside a point, along a direction out of the material.</summary>
    private Vec3? Exact(Vec3 near, Vec3 normal, double least = 0)
    {
        for (double reach = least > 0 ? least : 0.05 * _cell; reach <= (least > 0 ? least : 2.5 * _cell); reach *= 2.5)
        {
            var (inside, outside) = (near - normal * reach, near + normal * reach);
            if (Solid(inside) && !Solid(outside))
                return Between(outside, inside);
        }
        return null;
    }

    /// <summary>The surface beside a point with its direction; null at an edge, which has none.</summary>
    /// <remarks>A low step is narrower than what is looked at usually: then the directions are taken nearer to the point.</remarks>
    private Sample? SampleAt(Vec3 near, Vec3 normal) => SampleAt(near, normal, _beside) ?? SampleAt(near, normal, 0.12 * _beside);

    private Sample? SampleAt(Vec3 near, Vec3 normal, double beside)
    {
        for (int round = 0; round < 3; round++)
        {
            if (Exact(near, normal) is not { } at)
                return null;
            var (u, v) = FaceFit.Across(normal);
            if (Slope(at, u, normal, beside) is not { } along || Slope(at, v, normal, beside) is not { } across)
                return null;
            var better = (normal - u * along - v * across).Unit();
            if (Vec3.Dot(better, normal) > 0.98)
                return new(at, better);
            (near, normal) = (at, better);
        }
        return null;
    }

    private double? Slope(Vec3 at, Vec3 way, Vec3 normal, double beside)
    {
        if (Exact(at + way * beside, normal, 2 * beside) is not { } next || Exact(at - way * beside, normal, 2 * beside) is not { } last)
            return null;
        double up = Vec3.Dot(next - at, normal), down = Vec3.Dot(last - at, normal);
        return Math.Abs(up + down) > 0.12 * beside ? null : (up - down) / (2 * beside);
    }

    private Vec3 NormalOf(Triangle t) => _tiles.NormalOf(t);

    private double AreaOf(Triangle t) => _tiles.AreaOf(t);

    private Vec3 MiddleOf(Triangle t)
    {
        var (a, b, c) = _tiles.CornersOf(t);
        return (a.At + b.At + c.At) / 3;
    }

    /// <summary>A surface tried, and the part of the stock that lies on it.</summary>
    /// <param name="Beside">The triangles round it, which do not.</param>
    /// <param name="Whole">Whether it was followed to all its edges.</param>
    private sealed record Region(FaceModel Model, bool Hollow, double Tolerance, SurfaceTiles.Set Triangles, List<Triangle> Beside, double Area, bool Whole)
    {
        public Vec3 Out(Vec3 p) => Hollow ? Model.Normal(p) * -1 : Model.Normal(p);
    }

    private StockFace Find(Triangle start, Vec3 point, Vec3 normal, CancellationToken cancel) =>
        RegionAt(start, point, normal, out var better, cancel) is { } region ? Face(region, point, cancel) : Free(start, point, better, cancel);

    /// <summary>The largest part of the surface round a place that is one plane, cylinder and so on; null where it is none.</summary>
    /// <param name="better">The direction out of the material there, exact where there is one.</param>
    private Region? RegionAt(Triangle start, Vec3 point, Vec3 normal, out Vec3 better, CancellationToken cancel)
    {
        var seed = SampleAt(point, normal);
        better = seed?.Normal ?? normal;
        Region? best = null;
        var tried = new List<(FaceModel Model, double Tolerance)>();
        // The plane through the place itself first: most faces are one, and then it is all found.
        if (seed is { } s && Follow(new(FaceShape.Plane, s.Normal, s.At), false, Tolerances[0], 6 * _cell) is { } flat && IsDistinct(flat))
            best = flat;
        bool ends = best is not null && Softness(best) <= 0.3; // at edges: nothing rougher is wanted
        if (!ends)
        {
            var candidates = new List<(FaceModel Model, bool Hollow, double Tolerance, double Reach, int Order)>();
            foreach (double cells in new[] { 64.0, 32, 16, 8, 4, 2 })
            {
                cancel.ThrowIfCancellationRequested();
                var samples = seed is { } middle && cells < 10 ? Around(middle, cells * _cell, 60) : Samples(start, point, cells * _cell, 60);
                if (samples.Count < 12 && seed is not null && cells < 10) // a low step: most places round it are on other faces
                    samples = Samples(start, point, cells * _cell, 60);
                if (samples.Count < 12)
                    continue;
                int order = 0;
                foreach (var first in new[] { FaceFit.Plane(samples, probe.Axes) }.OfType<FaceModel>().Concat(FaceFit.Round(samples, probe.Axes)))
                {
                    order++;
                    if (Fitted(first, samples, point) is { } fitted)
                        candidates.Add((fitted.Model, fitted.Hollow, fitted.Tolerance, cells * _cell, ((int)first.Shape * 100) + order));
                }
            }
            // Another one takes its place only when it explains that much more; so it has to go through what is known of the best.
            var known = best is null ? [] : Known(best);
            int followed = 0;
            double level = 0;
            foreach (var c in candidates.OrderBy(c => c.Tolerance).ThenBy(c => (int)c.Model.Shape).ThenByDescending(c => c.Reach).ThenBy(c => c.Order))
            {
                cancel.ThrowIfCancellationRequested();
                if (tried.Exists(t => t.Tolerance == c.Tolerance && Same(t.Model, c.Model, c.Tolerance, point, c.Reach)))
                    continue;
                if (c.Tolerance != level)
                {
                    (level, followed) = (c.Tolerance, 0);
                    if (best is not null && Softness(best) <= 0.3)
                        break;
                }
                if (known.Count > 0 && known.Count(p => Math.Abs(c.Model.Distance(p)) <= 3 * c.Tolerance) < 0.7 * known.Count)
                    continue;
                if (++followed > (level > 0.005 ? 3 : 5))
                    continue;
                tried.Add((c.Model, c.Tolerance));
                if (Follow(c.Model, c.Hollow, c.Tolerance, 2 * c.Reach) is not { } region)
                    continue;
                tried.Add((region.Model, c.Tolerance));
                double more = best is null ? 0 : best.Tolerance < c.Tolerance ? 2 : 1.3;
                if (region.Area > more * (best?.Area ?? 0) && IsDistinct(region) && !(best is not null && Steps(best, region)))
                    (best, known) = (region, Known(region));
            }
        }
        if (best is not null && best.Tolerance > Tolerances[0])
            best = Sharper(best);
        if (best is not null && best.Model.Shape != FaceShape.Plane)
            best = Flatter(best);
        return best;

        List<Vec3> Known(Region region) => [.. Spread(region.Triangles.All, 20, _ => true, t => region.Out(MiddleOf(t)), region.Model, 2 * region.Tolerance).Select(s => s.At)];

        // Found among points of another face too, it was known only roughly: by its own points it may be known better, or be a simpler one.
        Region Sharper(Region region)
        {
            var samples = Spread(region.Triangles.All, 80, _ => true, t => region.Out(MiddleOf(t)), region.Model);
            if (samples.Count < 12)
                return region;
            var better = new[] { FaceFit.Plane(samples, probe.Axes) }.OfType<FaceModel>().Concat(FaceFit.Round(samples, probe.Axes))
                .Select(m => Fitted(m, samples, point)).Where(f => f is { } x && x.Tolerance < region.Tolerance).Select(f => f!.Value)
                .OrderBy(f => f.Tolerance).ThenBy(f => (int)f.Model.Shape).Take(4);
            foreach (var (model, hollow, tolerance) in better)
            {
                if (Follow(model, hollow, tolerance, 8 * _cell) is { } own && own.Area > 0.6 * region.Area)
                    return own;
            }
            return region;
        }

        // Bent by no more than what the short lines of a CAM leave, it is flat.
        Region Flatter(Region region)
        {
            var samples = Spread(region.Triangles.All, 40, _ => true, t => region.Out(MiddleOf(t)), region.Model, 2 * region.Tolerance);
            double tolerance = Math.Max(region.Tolerance, Tolerances[1]);
            return FaceFit.Plane(samples, probe.Axes) is { } plane && FaceFit.Worst(plane, samples) <= tolerance
                && Follow(plane, false, tolerance, 8 * _cell) is { } flat && flat.Area > 0.8 * region.Area ? flat : region;
        }

        // First near the place, to know the surface better; then all of it, again when it was not known well enough for that.
        Region? Follow(FaceModel model, bool hollow, double tolerance, double reach)
        {
            for (int round = 0; round < 4; round++)
            {
                cancel.ThrowIfCancellationRequested();
                var region = Grow(model, hollow, tolerance, start, point, reach, cancel);
                if (Refit(region) is not { } better)
                    return round > 0 && double.IsInfinity(reach) && region.Triangles.All.Count > 0 ? region : null;
                if (region.Whole && (round > 2 || Same(better, model, 0.1 * tolerance, region)))
                    return region with { Model = better };
                (model, reach) = (better, region.Whole || round > 0 ? double.PositiveInfinity : 6 * reach);
            }
            return null;
        }
    }

    /// <summary>
    /// Whether a rough surface takes two levels for one: a pocket of some hundredths and the face round it. Both are then exactly as the rough one
    /// lies, only higher or lower; rows of a ball mill and the short lines of an arc lean against it.
    /// </summary>
    private bool Steps(Region exact, Region rough)
    {
        if (exact.Tolerance > Tolerances[0] || rough.Tolerance <= Tolerances[0])
            return false;
        return Spread(rough.Triangles.All, 160, _ => true, t => rough.Out(MiddleOf(t)), rough.Model).Count(s =>
            Vec3.Dot(s.Normal, rough.Out(s.At)) > 1 - 1e-6 && Vec3.Dot(s.Normal, exact.Out(s.At)) > 1 - 1e-6 && Math.Abs(exact.Model.Distance(s.At)) > LeastStep) > 4;
    }

    /// <summary>A lower step than this is none, mm.</summary>
    private const double LeastStep = 0.0025;

    /// <summary>Whether two surfaces are as good as one all over a region.</summary>
    private bool Same(FaceModel a, FaceModel b, double tolerance, Region over)
    {
        var all = over.Triangles.All;
        int step = Math.Max(all.Count / 60, 1);
        for (int k = 0; k < all.Count; k += step)
        {
            if (Math.Abs(a.Distance(b.Foot(MiddleOf(all[k])))) > tolerance)
                return false;
        }
        return true;
    }

    private static bool Same(FaceModel a, FaceModel b, double tolerance, Vec3 at, double reach)
    {
        if (a.Shape != b.Shape)
            return false;
        // The same where they were found: beside the place, some way off in two directions.
        var foot = b.Foot(at);
        var (u, v) = FaceFit.Across(b.Normal(foot));
        foreach (var p in new[] { foot, b.Foot(foot + u * reach), b.Foot(foot - u * reach), b.Foot(foot + v * reach), b.Foot(foot - v * reach) })
        {
            if (Math.Abs(a.Distance(p)) > 0.3 * tolerance)
                return false;
        }
        return true;
    }

    /// <summary>How well a surface goes through points: without the few that are of another face.</summary>
    private static (FaceModel Model, bool Hollow, double Tolerance)? Fitted(FaceModel model, List<Sample> samples, Vec3 point)
    {
        for (int round = 0; round < 4; round++)
        {
            var off = samples.Select(s => Math.Abs(model.Distance(s.At))).Order().ToList();
            double limit = Math.Max(3 * off[(int)(0.75 * (off.Count - 1))], 1e-6);
            if (off[^1] <= limit)
                break;
            var near = samples.Where(s => Math.Abs(model.Distance(s.At)) <= limit).ToList();
            if (FaceFit.Improve(model, near, freeAxis: false) is not { } better)
                break;
            model = model.Shape == FaceShape.Plane ? FaceFit.Plane(near, [model.Axis]) ?? model : better;
        }
        bool hollow = samples.Sum(s => Vec3.Dot(model.Normal(s.At), s.Normal)) < 0;
        foreach (double tolerance in Tolerances)
        {
            if (Math.Abs(model.Distance(point)) > tolerance)
                continue;
            double like = Math.Cos((tolerance < 0.002 ? 2 : tolerance < 0.005 ? 8 : 25) * Math.PI / 180);
            int on = samples.Count(s => Math.Abs(model.Distance(s.At)) <= tolerance && Vec3.Dot(model.Normal(s.At), s.Normal) * (hollow ? -1 : 1) >= like);
            // Freely curved surfaces look round to some hundredths, with a radius that nobody has made.
            if (tolerance > 0.02 && model.Shape != FaceShape.Plane)
                break;
            if (on >= 0.8 * samples.Count)
                return (model, hollow, tolerance);
        }
        return null;
    }

    /// <summary>Points spread over the surface round a place, without going over sharp edges.</summary>
    private List<Sample> Samples(Triangle start, Vec3 middle, double reach, int count)
    {
        var near = new List<Triangle> { start };
        var seen = new HashSet<Triangle> { start };
        for (int k = 0; k < near.Count && near.Count < 20_000; k++)
        {
            var own = NormalOf(near[k]);
            for (int side = 0; side < 3; side++)
            {
                if (_tiles.Over(near[k], side) is { } next && !seen.Contains(next) && Vec3.Dot(NormalOf(next), own) > 0.75 && IsWithin(next, middle, reach))
                {
                    seen.Add(next);
                    near.Add(next);
                }
            }
        }
        return Spread(near, count, p => Vec3.Distance(p, middle) <= reach, t => NormalOf(t));
    }

    /// <summary>Points close round a place: there the triangles can be larger than the piece that is wanted.</summary>
    private List<Sample> Around(Sample middle, double reach, int count)
    {
        var (u, v) = FaceFit.Across(middle.Normal);
        var found = new Sample?[count];
        Parallel.For(0, count, n =>
        {
            double away = reach * Math.Sqrt((n + 0.5) / count), angle = n * 2.399963229728653; // as the seeds of a sunflower
            found[n] = SampleAt(middle.At + u * (away * Math.Cos(angle)) + v * (away * Math.Sin(angle)), middle.Normal) is { } sample
                && Vec3.Dot(sample.Normal, middle.Normal) > 0.3 ? sample : null;
        });
        return [.. found.OfType<Sample>()];
    }

    /// <summary>Exact points over triangles, as many on each part of the area.</summary>
    /// <param name="on">The surface they lie on, if it is known already.</param>
    /// <param name="near">With it, how near: then only their places are looked for, their directions are those of that surface.</param>
    private List<Sample> Spread(IReadOnlyList<Triangle> triangles, int count, Func<Vec3, bool> wanted, Func<Triangle, Vec3> normal, FaceModel? on = null, double near = 0)
    {
        double all = triangles.Sum(AreaOf);
        var samples = new List<Sample>(count);
        if (all <= 0)
            return samples;
        var places = new List<(Vec3 At, Vec3 Way)>(2 * count);
        double sum = 0;
        int k = 0;
        double end = AreaOf(triangles[0]);
        int tries = 2 * count;
        for (int n = 0; n < tries; n++)
        {
            double at = (n + 0.5) / tries * all;
            while (k < triangles.Count - 1 && sum + end < at)
            {
                sum += end;
                end = AreaOf(triangles[++k]);
            }
            var (a, b, c) = _tiles.CornersOf(triangles[k]);
            // Places inside a triangle that do not repeat (the golden numbers of the plane).
            double u = (0.5 + n * 0.7548776662466927) % 1, v = (0.5 + n * 0.5698402909980532) % 1;
            if (u + v > 1)
                (u, v) = (1 - u, 1 - v);
            var p = a.At + (b.At - a.At) * u + (c.At - a.At) * v;
            if (!wanted(p))
                continue;
            var way = normal(triangles[k]);
            if (on is not null)
            {
                p = on.Foot(p);
                way = on.Normal(p) * (Vec3.Dot(on.Normal(p), way) < 0 ? -1 : 1);
            }
            places.Add((p, way));
        }
        var found = new Sample?[places.Count];
        Parallel.For(0, found.Length, n =>
        {
            var (at, way) = places[n];
            found[n] = near <= 0 ? SampleAt(at, way) : Exact(at, way, near) is { } exact ? new Sample(exact, way) : null;
        });
        samples.AddRange(found.OfType<Sample>());
        return samples;
    }

    private bool IsWithin(Triangle t, Vec3 middle, double reach)
    {
        var (a, b, c) = _tiles.CornersOf(t);
        return Vec3.Distance(Nearest(a.At, b.At, c.At, middle), middle) <= reach;
    }

    /// <summary>The point of a triangle nearest to another.</summary>
    private static Vec3 Nearest(Vec3 a, Vec3 b, Vec3 c, Vec3 p)
    {
        Vec3 n = Vec3.Cross(b - a, c - a);
        if (n.Length > 1e-15 && Vec3.Dot(Vec3.Cross(b - a, p - a), n) >= 0 && Vec3.Dot(Vec3.Cross(c - b, p - b), n) >= 0 && Vec3.Dot(Vec3.Cross(a - c, p - c), n) >= 0)
            return p - n * (Vec3.Dot(p - a, n) / Vec3.Dot(n, n));
        var best = a;
        foreach (var (from, to) in new[] { (a, b), (b, c), (c, a) })
        {
            var d = to - from;
            var q = from + d * Math.Clamp(Vec3.Dot(p - from, d) / Math.Max(Vec3.Dot(d, d), 1e-30), 0, 1);
            if (Vec3.Distance(q, p) < Vec3.Distance(best, p))
                best = q;
        }
        return best;
    }

    /// <summary>The surface that goes best through all that was found of it.</summary>
    private FaceModel? Refit(Region region)
    {
        var samples = Spread(region.Triangles.All, 50, _ => true, t => region.Out(MiddleOf(t)), region.Model, 2 * region.Tolerance);
        if (samples.Count < 5)
            return null;
        samples = Trimmed(region.Model, samples);
        var model = region.Model.Shape == FaceShape.Plane ? FaceFit.Plane(samples, probe.Axes) : FaceFit.Improve(region.Model, samples, freeAxis: false);
        if (model is null)
            return null;
        // Turned a little too, if it is not round one of the directions that the tools had.
        if (model.Shape is not (FaceShape.Plane or FaceShape.Sphere) && !probe.Axes.Any(a => Math.Abs(Vec3.Dot(a, model.Axis)) > 1 - 1e-12)
            && FaceFit.Improve(model, samples, freeAxis: true) is { } turned)
            model = turned;
        if (Trimmed(model, samples) is var own && own.Count < samples.Count && FaceFit.Improve(model, own, freeAxis: false) is { } better)
            model = better;
        return FaceFit.Worst(model, samples) <= 2 * region.Tolerance ? model : null;
    }

    /// <summary>Without the few that are on the start of the next face, where the two are still as good as one.</summary>
    private static List<Sample> Trimmed(FaceModel model, List<Sample> samples)
    {
        var off = samples.Select(s => Math.Abs(model.Distance(s.At))).Order().ToList();
        double limit = Math.Max(4 * off[(int)(0.6 * (off.Count - 1))], 2e-6);
        var kept = samples.Where(s => Math.Abs(model.Distance(s.At)) <= limit).ToList();
        return kept.Count >= Math.Max(8, 0.6 * samples.Count) ? kept : samples;
    }

    /// <summary>All of the stock's surface that lies on a model, joined to a place, up to some distance from it.</summary>
    private Region Grow(FaceModel model, bool hollow, double tolerance, Triangle start, Vec3 middle, double reach, CancellationToken cancel)
    {
        var region = new Region(model, hollow, tolerance, new(_tiles), [], 0, true);
        var seen = new SurfaceTiles.Set(_tiles);
        seen.Add(start);
        region.Triangles.Add(start);
        List<Triangle> rim = [start], next = [];
        double area = AreaOf(start), many = 0.5 * 64 * 64 * _cell * _cell;
        bool whole = true;
        while (rim.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            next.Clear();
            foreach (var t in rim)
            {
                for (int side = 0; side < 3; side++)
                {
                    if (_tiles.Over(t, side) is not { } beside)
                        continue;
                    if (area > many)
                        _tiles.Prepare(beside.Tile);
                    if (!seen.Add(beside))
                        continue;
                    if (double.IsFinite(reach) && !IsWithin(beside, middle, reach))
                        whole = false;
                    else
                        next.Add(beside);
                }
            }
            rim.Clear();
            var lies = Lie(region, next);
            for (int k = 0; k < lies.Length; k++)
            {
                if (!lies[k])
                {
                    region.Beside.Add(next[k]);
                    continue;
                }
                region.Triangles.Add(next[k]);
                area += AreaOf(next[k]);
                rim.Add(next[k]);
            }
        }
        return region with { Area = area, Whole = whole };
    }

    private bool[] Lie(Region region, List<Triangle> triangles)
    {
        var lies = new bool[triangles.Count];
        if (lies.Length < 64)
        {
            for (int k = 0; k < lies.Length; k++)
                lies[k] = Lies(region, triangles[k]);
        }
        else
        {
            Parallel.For(0, lies.Length, k => lies[k] = Lies(region, triangles[k]));
        }
        return lies;
    }

    private bool Lies(Region region, Triangle t)
    {
        var model = region.Model;
        var (a, b, c) = _tiles.CornersOf(t);
        double da = Math.Abs(model.Distance(a.At)), db = Math.Abs(model.Distance(b.At)), dc = Math.Abs(model.Distance(c.At)), near = 1.2 * _cell;
        if (da > near || db > near || dc > near)
            return false;
        // A round smaller than some cells is drawn too roughly for its directions to say anything.
        double smallest = model.Shape switch { FaceShape.Plane => double.PositiveInfinity, FaceShape.Torus => Math.Min(model.Round, model.Radius), _ => Math.Abs(model.Radius) };
        double like = smallest < 4 * _cell ? 0.2 : 0.7, size = AreaOf(t);
        var foot = model.Foot((a.At + b.At + c.At) / 3);
        var way = region.Out(foot);
        if (size > 1e-4 * _cell * _cell)
        {
            double straight = Vec3.Dot(NormalOf(t), way);
            // Beside a wall the drawn floor can lie folded in itself.
            if (model.Shape == FaceShape.Plane && size < _cell * _cell && Math.Max(da, Math.Max(db, dc)) < 1e-5)
                return true;
            if (straight < like)
                return false;
            // The heights of the columns are exact: level with all three, nothing has to be looked up.
            if (model.Shape == FaceShape.Plane && straight > 1 - 1e-9 && Math.Abs(way.Z) > 0.99 && Math.Max(da, Math.Max(db, dc)) < 1e-5)
                return true;
        }
        return Ends(foot, way, region.Tolerance);
    }

    /// <summary>Whether the material ends at a point of a model, to a tolerance.</summary>
    private bool Ends(Vec3 foot, Vec3 way, double tolerance)
    {
        double off = 1.2 * tolerance + 1e-5;
        return Solid(foot - way * off) && !Solid(foot + way * off);
    }

    /// <summary>
    /// Whether a surface ends where it is said to: allowed to be three times as rough, no much bigger part of the stock lies on it.
    /// A piece of a freely curved one goes on growing, as it is only near to it.
    /// </summary>
    private bool IsDistinct(Region region)
    {
        var rougher = region with { Tolerance = 3 * region.Tolerance };
        var seen = new SurfaceTiles.Set(_tiles);
        var queue = new Queue<Triangle>();
        double more = 0;
        foreach (var t in region.Beside)
            Look(t);
        while (queue.TryDequeue(out var t) && more < 0.6 * region.Area)
        {
            for (int side = 0; side < 3; side++)
            {
                if (_tiles.Over(t, side) is { } next && !region.Triangles.Contains(next))
                    Look(next);
            }
        }
        return more < 0.6 * region.Area;

        void Look(Triangle t)
        {
            if (!seen.Add(t) || !Lies(rougher, t))
                return;
            more += AreaOf(t);
            queue.Enqueue(t);
        }
    }

    /// <summary>How much of its edge goes over into the next face without a clear edge, 0 to 1.</summary>
    private double Softness(Region region)
    {
        double soft = 0, all = 0;
        int step = Math.Max(region.Beside.Count / 150, 1);
        for (int k = 0; k < region.Beside.Count; k += step)
        {
            for (int side = 0; side < 3; side++)
            {
                if (_tiles.Over(region.Beside[k], side) is not { } own || !region.Triangles.Contains(own))
                    continue;
                var (a, b) = Side(region.Beside[k], side);
                double length = Vec3.Distance(a.At, b.At);
                all += length;
                if (IsSoft(region, own, region.Beside[k]))
                    soft += length;
            }
        }
        return all > 0 ? soft / all : 0;
    }

    private bool IsSoft(Region region, Triangle own, Triangle next)
    {
        // Without a direction there it is an edge itself.
        if (SampleAt(MiddleOf(next), NormalOf(next)) is not { } beside)
            return false;
        var foot = region.Model.Foot(MiddleOf(own));
        var out_ = region.Out(foot);
        if (Math.Abs(region.Model.Distance(beside.At)) > region.Tolerance)
            return Vec3.Dot(beside.Normal, out_) > 0.9;
        // Still on the surface: a round leaves it slowly, and an edge that is drawn roughly has nothing farther on.
        var way = MiddleOf(next) - foot;
        way -= out_ * Vec3.Dot(way, out_);
        if (way.Length < 1e-9)
            return false;
        for (int cells = 1; cells <= 4; cells *= 2)
        {
            if (SampleAt(beside.At + way.Unit() * (cells * _cell), out_) is not { } farther)
                return false;
            if (Math.Abs(region.Model.Distance(farther.At)) is var gone && gone > region.Tolerance)
                return gone < 0.3 * cells * _cell && Vec3.Dot(farther.Normal, out_) > 0.9;
        }
        return false;
    }

    private (SurfaceTiles.Corner A, SurfaceTiles.Corner B) Side(Triangle t, int side)
    {
        var (a, b, c) = _tiles.CornersOf(t);
        return side switch { 0 => (a, b), 1 => (b, c), _ => (c, a) };
    }

    /// <summary>The surface that is none of the known ones: what goes on smoothly from a place.</summary>
    private StockFace Free(Triangle start, Vec3 point, Vec3 normal, CancellationToken cancel)
    {
        var seen = new SurfaceTiles.Set(_tiles);
        seen.Add(start);
        var queue = new Queue<Triangle>();
        queue.Enqueue(start);
        while (queue.TryDequeue(out var t) && seen.All.Count < MostFree)
        {
            cancel.ThrowIfCancellationRequested();
            var own = NormalOf(t);
            for (int side = 0; side < 3; side++)
            {
                if (_tiles.Over(t, side) is { } next && !seen.Contains(next) && (Vec3.Dot(NormalOf(next), own) > 0.9 || AreaOf(next) < 1e-4 * _cell * _cell))
                {
                    seen.Add(next);
                    queue.Enqueue(next);
                }
            }
        }
        var corners = new List<Vec3>(3 * seen.All.Count);
        foreach (var t in seen.All)
        {
            var (a, b, c) = _tiles.CornersOf(t);
            corners.AddRange([a.At, b.At, c.At]);
        }
        var loops = Loops(seen, (p, _) => p, (_, _) => true);
        return new(new(FaceShape.Free, normal, point), point, normal, false, 0, 0, 0, 0, corners, loops) { Triangles = seen };
    }

    private StockFace Face(Region region, Vec3 point, CancellationToken cancel)
    {
        var model = region.Model;
        var samples = Spread(region.Triangles.All, 100, _ => true, t => region.Out(MiddleOf(t)), model, 2 * region.Tolerance);
        double worst = FaceFit.Worst(model, samples);
        cancel.ThrowIfCancellationRequested();
        var corners = new List<Vec3>(3 * region.Triangles.All.Count);
        foreach (var t in region.Triangles.All)
        {
            var (a, b, c) = _tiles.CornersOf(t);
            corners.AddRange([a.At, b.At, c.At]);
        }
        var loops = Loops(region.Triangles, (p, outwards) => Edge(region, p, outwards), (own, next) => !IsSoft(region, own, next));
        cancel.ThrowIfCancellationRequested();

        var face = new StockFace(model, point, region.Out(point), region.Hollow, worst, 0, 0, 0, corners, loops) { Triangles = region.Triangles, Tolerance = region.Tolerance };
        return model.Shape == FaceShape.Plane ? face : Reach(face);
    }

    /// <summary>
    /// The same face with its ends where it goes over into the next one exactly where the two touch: a wall as long as it is drawn, not with the
    /// first tenth of the radius beside it. For that the faces beside it are found too, so it is only for what is measured.
    /// </summary>
    public StockFace Refined(StockFace face, CancellationToken cancel = default)
    {
        if (face.Shape == FaceShape.Free || face.Loops.All(l => l.Sharp.All(s => s)))
            return face;
        var beside = new List<StockFace>();
        var loops = new List<FaceLoop>();
        foreach (var loop in face.Loops)
        {
            int n = loop.Points.Count;
            var points = loop.Points.ToArray();
            var over = new bool[n];
            var touches = new (Vec3 At, Vec3 Way)?[n];
            for (int k = 0; k < n; k++)
            {
                if (loop.Smooth[k] is not var (next, outwards))
                    continue;
                cancel.ThrowIfCancellationRequested();
                if (Beside(next, outwards) is not { Shape: not FaceShape.Free } other || Touch(face, other, points[k], outwards) is not { } touch)
                    continue;
                touches[k] = (touch, (points[k] - touch).Unit());
                points[k] = touch;
            }
            for (int k = 0; k < n; k++)
            {
                var touch = touches[k];
                if (touch is null)
                {
                    // It ends as beside it: what is farther out is only drawn there.
                    if (loop.Smooth[k] is null)
                        continue;
                    touch = Enumerable.Range(1, Math.Min(12, n / 2)).SelectMany(by => new[] { touches[(k + by) % n], touches[(k + n - by) % n] }).FirstOrDefault(t => t is not null);
                    over[k] = Math.Abs(face.Model.Distance(points[k])) > 3 * face.Tolerance || touch is { } t && Vec3.Dot(points[k] - t.At, t.Way) > 1e-5;
                    if (!over[k])
                        continue;
                }
                if (touch is not var (end, way))
                    continue;
                // The edges that end there have gone too far as well.
                foreach (int step in new[] { 1, n - 1 })
                {
                    for (int at = (k + step) % n; loop.Sharp[at] && Vec3.Distance(points[at], end) < 8 * _cell; at = (at + step) % n)
                        over[at] |= Vec3.Dot(points[at] - end, way) > 1e-5;
                }
            }
            var kept = Enumerable.Range(0, n).Where(k => !over[k]).ToList();
            loops.Add(new([.. kept.Select(k => points[k])], [.. kept.Select(k => loop.Sharp[k])]) { Smooth = [.. kept.Select(k => loop.Smooth[k])] });
        }
        var refined = face with { Loops = loops };
        return face.Shape == FaceShape.Plane ? refined : Reach(refined);

        // A round leaves a plane so slowly that its first triangles still lie on the plane, and say little: those farther on are asked.
        StockFace? Beside(Triangle next, Vec3 outwards)
        {
            for (int step = 0; step < 12; step++)
            {
                var middle = MiddleOf(next);
                if (Math.Abs(face.Model.Distance(middle)) > Math.Max(4 * face.Tolerance, 0.1 * _cell) && FaceOf(next) is var other
                    && (other is null || other.Shape == FaceShape.Free || !Same(face.Model, other.Model, Math.Max(face.Tolerance, other.Tolerance), middle, 4 * _cell)))
                    return other;
                var on = Enumerable.Range(0, 3).Select(side => _tiles.Over(next, side)).OfType<Triangle>().Where(t => !face.Triangles!.Contains(t))
                    .Select(t => (Triangle: t, Way: Vec3.Dot(MiddleOf(t) - middle, outwards))).Where(t => t.Way > 0).ToList();
                if (on.Count == 0)
                    return FaceOf(next);
                next = on.MaxBy(t => t.Way).Triangle;
            }
            return null;
        }

        StockFace? FaceOf(Triangle next)
        {
            if ((beside.Find(f => f.Triangles!.Contains(next)) ?? _found.Find(f => f.Triangles!.Contains(next))) is { } known)
                return known;
            if (beside.Count >= 6)
                return null;
            var normal = NormalOf(next);
            var other = Find(next, Exact(MiddleOf(next), normal) ?? MiddleOf(next), normal, cancel);
            beside.Add(other);
            Keep(other);
            return other;
        }
    }

    /// <summary>Where two faces that go over into each other touch, from a point near it straight over the edge.</summary>
    private Vec3? Touch(StockFace face, StockFace other, Vec3 from, Vec3 way)
    {
        var at = from;
        // Straight away from the other: the drawn edge can turn otherwise there.
        var (own, its) = (face.Model.Normal(from), other.Model.Normal(from));
        var over = its - own * Vec3.Dot(its, own);
        if (over.Length > 1e-4)
            way = over.Unit();
        double step = 0.5 * _cell, gone = 0;
        for (int round = 0; round < 8; round++)
        {
            // One goes away from the other with the square of the way: three of its points give the lowest.
            double a = Off(-step), b = Off(0), c = Off(step), bend = a - 2 * b + c;
            if (Math.Abs(bend) < 1e-12)
                return null;
            double by = Math.Clamp(step * (a - c) / (2 * bend), -4 * _cell, 4 * _cell);
            at = face.Model.Foot(at + way * by);
            gone += by;
            if (Math.Abs(by) < 1e-6)
                break;
            step = Math.Clamp(Math.Abs(by), 0.05 * _cell, 0.5 * _cell);
        }
        // Upright, the last column that is drawn of one of the two can be a long way from the other.
        double bent = Math.Max(Bend(face.Model), Bend(other.Model)), far = Math.Max(8 * _cell, Math.Max(1, 1.5 * Math.Sqrt(2 * bent * _cell)));
        return Math.Abs(gone) < far && Math.Abs(other.Model.Distance(at)) < 3 * Math.Max(face.Tolerance, other.Tolerance)
            && Math.Abs(Vec3.Dot(face.Model.Normal(at), other.Model.Normal(at))) > 0.998 ? at : null;

        double Off(double by) => other.Model.Distance(face.Model.Foot(at + way * by));

        static double Bend(FaceModel model) => model.Shape switch { FaceShape.Plane or FaceShape.Free => 0, FaceShape.Torus => model.Round, _ => Math.Abs(model.Radius) };
    }

    /// <summary>How far a round face goes along its axis and round it: by its triangles, to its edges where they are near.</summary>
    private StockFace Reach(StockFace face)
    {
        var model = face.Model;
        var (u, v) = FaceFit.Across(model.Axis);
        double along = double.PositiveInfinity, last = double.NegativeInfinity, narrow = double.PositiveInfinity;
        var angles = new List<double>();
        foreach (var t in face.Triangles!.All)
        {
            if (AreaOf(t) < 0.01 * _cell * _cell)
                continue;
            var (a, b, c) = _tiles.CornersOf(t);
            foreach (var p in new[] { a.At, b.At, c.At })
            {
                if (Math.Abs(model.Distance(p)) > 0.3 * _cell)
                    continue;
                var (z, angle, away) = Of(model.Foot(p));
                (along, last, narrow) = (Math.Min(along, z), Math.Max(last, z), Math.Min(narrow, away));
                angles.Add(angle);
            }
        }
        if (angles.Count == 0)
            return face;
        double from, to, near = 2 * _cell;
        var edges = face.Loops.SelectMany(l => l.Points).Select(Of).ToList();
        from = edges.Where(e => Math.Abs(e.Along - along) < near).Select(e => e.Along).DefaultIfEmpty(along).Min();
        to = edges.Where(e => Math.Abs(e.Along - last) < near).Select(e => e.Along).DefaultIfEmpty(last).Max();
        // To its point, as at the bottom of a drilled hole.
        if (model.Shape == FaceShape.Cone && narrow < 2 * _cell && -model.Radius / Math.Tan(model.Slope) is var tip && tip > from - near && tip < to + near)
            (from, to) = (Math.Min(from, tip), Math.Max(to, tip));

        angles.Sort();
        double gap = angles[0] + 2 * Math.PI - angles[^1], start = angles[0], turn;
        for (int k = 1; k < angles.Count; k++)
        {
            if (angles[k] - angles[k - 1] > gap)
                (gap, start) = (angles[k] - angles[k - 1], angles[k]);
        }
        turn = 2 * Math.PI - gap;
        double radius = model.Shape == FaceShape.Torus ? model.Radius : Math.Max(Math.Abs(model.Radius), 1e-9), before, after,
            step = Math.Min(Math.Max(near / radius, 1.2 * Math.Sqrt(2 * _cell / radius)), 0.6); // where it stands upright one column is a long way round
        // Where a round wall runs along the columns it has long triangles, with a gap between their corners. Its edge tells: it goes round the axis.
        if (gap < Math.Min(near / radius, 1.2) || face.Loops.Any(GoesRound))
            return face with { Low = from, High = to, Turn = 360 };
        var ends = edges.Select(e => Math.IEEERemainder(e.Angle - start - turn / 2, 2 * Math.PI) + turn / 2).ToList(); // from the start on, both ways as far
        before = ends.Where(e => Math.Abs(e) < step).DefaultIfEmpty(0).Min();
        after = ends.Where(e => Math.Abs(e - turn) < step).DefaultIfEmpty(turn).Max();
        return face with { Low = from, High = to, Turn = Math.Min((after - before) * 180 / Math.PI, 360), From = start + before };

        bool GoesRound(FaceLoop loop)
        {
            double round = 0, last = Of(loop.Points[^1]).Angle;
            foreach (var p in loop.Points)
            {
                double angle = Of(p).Angle;
                round += Math.IEEERemainder(angle - last, 2 * Math.PI);
                last = angle;
            }
            return Math.Abs(round) > Math.PI;
        }

        (double Along, double Angle, double Away) Of(Vec3 p)
        {
            var d = p - model.Centre;
            double x = Vec3.Dot(d, u), y = Vec3.Dot(d, v);
            return (Vec3.Dot(d, model.Axis), Math.Atan2(y, x), Math.Sqrt(x * x + y * y));
        }
    }

    /// <summary>The place on a face beside a corner of the drawn surface where the face ends.</summary>
    private Vec3? Edge(Region region, Vec3 near, Vec3 outwards)
    {
        var model = region.Model;
        near = model.Foot(near);
        var out_ = region.Out(near);
        outwards = (outwards - out_ * Vec3.Dot(outwards, out_)).Unit();
        var beside = Vec3.Cross(out_, outwards);
        bool On(Vec3 way, double by, out Vec3 at)
        {
            at = model.Foot(near + way * by);
            return Ends(at, region.Out(at), region.Tolerance);
        }
        // The drawn edge can turn otherwise than the real one does there: then a little to the sides.
        for (double reach = 0.1 * _cell; reach <= 2.6 * _cell; reach *= 2)
        {
            foreach (var way in new[] { outwards, (outwards + beside).Unit(), (outwards - beside).Unit(), beside, beside * -1, outwards * -1 })
            {
                if (!On(way, -reach, out var inside) || On(way, reach, out _))
                    continue;
                double a = -reach, b = reach;
                while (b - a > 1e-5)
                {
                    double middle = (a + b) / 2;
                    if (On(way, middle, out var at)) (a, inside) = (middle, at);
                    else b = middle;
                }
                return inside;
            }
        }
        return null;
    }

    /// <summary>The lines round some triangles.</summary>
    /// <param name="place">Where a corner is really, by the direction out of the triangles there; null leaves it out.</param>
    private List<FaceLoop> Loops(SurfaceTiles.Set triangles, Func<Vec3, Vec3, Vec3?> place, Func<Triangle, Triangle, bool> isSharp)
    {
        var ways = new Dictionary<SurfaceTiles.Corner, List<(SurfaceTiles.Corner To, Vec3 Outwards, bool Sharp, Triangle? Beside)>>();
        foreach (var t in triangles.All)
        {
            for (int side = 0; side < 3; side++)
            {
                var next = _tiles.Over(t, side);
                if (next is { } n && triangles.Contains(n))
                    continue;
                var (a, b) = Side(t, side);
                if (!ways.TryGetValue(a, out var list))
                    ways[a] = list = [];
                list.Add((b, Vec3.Cross(b.At - a.At, NormalOf(t)).Unit(), next is { } other && isSharp(t, other), next));
            }
        }
        var loops = new List<FaceLoop>();
        while (ways.Count > 0)
        {
            var from = ways.First().Key;
            var corners = new List<(Vec3 At, Vec3 Outwards, bool Sharp, Triangle? Beside)>();
            var here = from;
            while (ways.TryGetValue(here, out var list))
            {
                var (to, outwards, sharp, beside) = list[^1];
                list.RemoveAt(list.Count - 1);
                if (list.Count == 0)
                    ways.Remove(here);
                corners.Add((here.At, outwards, sharp, beside));
                here = to;
            }
            // Single triangles that are drawn too roughly to be known as part of the face are no holes in it.
            if (corners.Count < 3 || corners.Max(c => Vec3.Distance(c.At, corners[0].At)) < 3 * _cell)
                continue;
            var points = new List<Vec3>(corners.Count);
            var isEdge = new List<bool>(corners.Count);
            var smooth = new List<(Triangle, Vec3)?>(corners.Count);
            for (int k = 0; k < corners.Count; k++)
            {
                var last = corners[(k + corners.Count - 1) % corners.Count];
                var both = last.Outwards + corners[k].Outwards;
                bool sharp = last.Sharp && corners[k].Sharp;
                if ((place(corners[k].At, both.Length > 0.1 ? both.Unit() : corners[k].Outwards) ?? (sharp ? null : corners[k].At)) is not { } at)
                    continue;
                points.Add(at);
                isEdge.Add(sharp);
                var over = corners[k].Sharp ? last : corners[k];
                smooth.Add(!over.Sharp && over.Beside is { } beside ? (beside, over.Outwards) : null);

                // Along a column the drawn edge is one long line, whatever the real one does there.
                var (one, way) = (corners[k], corners[(k + 1) % corners.Count].At - corners[k].At);
                int pieces = Math.Min((int)(way.Length / _cell), 400);
                for (int piece = 1; piece < pieces; piece++)
                {
                    if (place(one.At + way * ((double)piece / pieces), one.Outwards) is not { } on)
                        continue;
                    points.Add(on);
                    isEdge.Add(one.Sharp);
                    smooth.Add(!one.Sharp && one.Beside is { } next ? (next, one.Outwards) : null);
                }
            }
            // The drawn edge turns back a little here and there; the real one does not.
            for (int k = points.Count - 2; k > 0 && points.Count > 8; k--)
            {
                if (isEdge[k] && k + 1 < points.Count && Vec3.Dot(points[k] - points[k - 1], points[k + 1] - points[k]) < 0)
                {
                    points.RemoveAt(k);
                    isEdge.RemoveAt(k);
                    smooth.RemoveAt(k);
                }
            }
            if (points.Count >= 3)
                loops.Add(new(points, isEdge) { Smooth = smooth });
        }
        return [.. loops.OrderByDescending(l => l.Points.Count)];
    }
}
