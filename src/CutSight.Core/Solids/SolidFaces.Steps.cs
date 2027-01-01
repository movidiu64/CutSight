using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Core.Solids;

// A step lower than a cell or two is drawn as a slope from the one level to the other. Where its wall stands is asked of the cuts.
internal sealed partial class SolidFaces
{
    /// <summary>Levels nearer to each other than this are taken as one, mm.</summary>
    private const double LeastStep = 0.0025;

    private sealed class Slope(int triangle, List<FaceFit.Sample> samples)
    {
        public int Triangle => triangle;

        /// <summary>Places on the wall, exact: near its foot, at half its height, near its top.</summary>
        public List<FaceFit.Sample> Samples => samples;

        public int Number { get; set; } = None;
    }

    /// <summary>Gives the slopes between two levels to the walls that they stand for.</summary>
    private void FindSteps()
    {
        var levels = new int[Mesh.Points.Count][]; // the faces that a corner is exactly on
        for (int k = 0; k < Mesh.Corners.Length; k++)
        {
            if (Of[k / 3] is not (>= 0 and var number) || Models[number].Model.Distance(Mesh.Points[Mesh.Corners[k]]) is > 2e-4 or < -2e-4)
                continue;
            ref var own = ref levels[Mesh.Corners[k]];
            if (own is null || !own.Contains(number))
                own = [.. own ?? [], number];
        }
        var found = new Slope?[Mesh.Count];
        Parallel.For(0, Mesh.Count, new ParallelOptions { CancellationToken = _cancel }, t => found[t] = SlopeAt(t, levels));
        var slopes = found.OfType<Slope>().ToDictionary(s => s.Triangle);
        foreach (var start in slopes.Values.OrderBy(s => s.Triangle))
        {
            _cancel.ThrowIfCancellationRequested();
            if (start.Number == None && start.Samples.Count > 0)
                FindWall(start);
        }
        // Between two walls, in a corner, the slope belongs to the one beside it.
        var open = new Queue<Slope>(slopes.Values.Where(s => s.Number != None).OrderBy(s => s.Triangle));
        while (open.TryDequeue(out var slope))
        {
            Of[slope.Triangle] = _stepOf[slope.Triangle] = slope.Number;
            _isStep[slope.Triangle] = true;
            foreach (var next in Beside(slope))
            {
                if (next.Number != None)
                    continue;
                next.Number = slope.Number;
                open.Enqueue(next);
            }
        }
        // Its rims are where the wall meets the two levels, not a part of a cell beside that.
        foreach (var group in slopes.Values.Where(s => s.Number != None).SelectMany(s => Enumerable.Range(3 * s.Triangle, 3).Select(k => (Corner: Mesh.Corners[k], s.Number))).GroupBy(s => s.Corner))
        {
            if (levels[group.Key] is not { Length: 1 } level)
                continue;
            var at = Mesh.Points[group.Key];
            var near = group.Select(s => s.Number).Distinct().Select(n => SolidMeet.Cross(Models[level[0]].Model, Models[n].Model, at, 2 * _cell)).OfType<Vec3>().ToList();
            if (near.Count > 0)
                Mesh.Points[group.Key] = near.MinBy(p => Vec3.Distance(p, at));
        }

        void FindWall(Slope start)
        {
            foreach (int most in new[] { 60, 16, 6 })
            {
                var near = Joined(start, s => s.Samples.Count > 0 && s.Number == None, most).SelectMany(s => s.Samples).ToList();
                if (near.Count < 9)
                    return;
                foreach (var model in new[] { FaceFit.Plane(near, _faces.Probe.Axes) }.OfType<FaceModel>().Concat(FaceFit.Round(near, _faces.Probe.Axes)))
                {
                    if (!near.TrueForAll(s => IsOn(model, s, StockFaces.Finest)))
                        continue;
                    bool hollow = Vec3.Dot(model.Normal(near[0].At), near[0].Normal) < 0;
                    var all = Joined(start, s => s.Samples.Count > 0 && s.Number == None && s.Samples.TrueForAll(p => IsOn(model, p, 1.5 * StockFaces.Finest)), int.MaxValue);
                    var region = new StockRegion(model, hollow, StockFaces.Finest, [.. all.Select(s => _triangles[s.Triangle])]);
                    int number = Models.FindIndex(m => m.Model.Shape == model.Shape && m.Hollow == hollow && m.Tolerance <= StockFaces.Finest
                        && all.TrueForAll(s => s.Samples.TrueForAll(p => IsOn(m.Model, p, 1.5 * StockFaces.Finest))));
                    if (number < 0)
                    {
                        number = Models.Count;
                        Models.Add(region);
                    }
                    foreach (var s in all)
                        s.Number = number;
                    return;
                }
            }
        }

        static bool IsOn(FaceModel model, FaceFit.Sample s, double within) =>
            Math.Abs(model.Distance(s.At)) <= within && Math.Abs(Vec3.Dot(model.Normal(s.At), s.Normal)) > 0.999;

        List<Slope> Joined(Slope start, Func<Slope, bool> wanted, int most)
        {
            var list = new List<Slope> { start };
            var seen = new HashSet<Slope> { start };
            for (int k = 0; k < list.Count && list.Count < most; k++)
            {
                foreach (var next in Beside(list[k]))
                {
                    if (!seen.Contains(next) && wanted(next))
                    {
                        seen.Add(next);
                        list.Add(next);
                    }
                }
            }
            return list;
        }

        IEnumerable<Slope> Beside(Slope s)
        {
            for (int k = 3 * s.Triangle; k < 3 * s.Triangle + 3; k++)
            {
                if (slopes.TryGetValue(Mesh.Over[k] / 3, out var next))
                    yield return next;
            }
        }
    }

    /// <summary>A triangle with corners on two levels that lie one over the other; null when it is none.</summary>
    private Slope? SlopeAt(int t, int[][] levels)
    {
        var all = Enumerable.Range(3 * t, 3).Select(k => levels[Mesh.Corners[k]] ?? []).ToList();
        var middle = Mesh.Middle(t);
        foreach (int a in all.SelectMany(l => l).Distinct())
        {
            foreach (int b in all.Where(l => !l.Contains(a)).SelectMany(l => l).Distinct())
            {
                var (upper, lower) = (Models[a], Models[b]);
                var way = upper.Out(middle);
                // How far the one is over the other; each pair is come to both ways.
                double high = Level(lower) - Level(upper);
                if (high is < LeastStep || high > 1.5 * _cell || Vec3.Dot(way, lower.Out(middle)) < 0.999 || Vec3.Dot(_normals[t], way) is > 0.9999 or < -0.1)
                    continue;
                var aside = (_normals[t] - way * Vec3.Dot(_normals[t], way)).Unit();
                var foot = upper.Model.Foot(middle);
                var samples = new[] { 0.25, 0.5, 0.75 }.Select(part => _faces.SampleOf(foot - way * (part * high), aside, 0.2 * high)).ToList();
                return new(t, samples.TrueForAll(s => s is not null) ? [.. samples.Select(s => new FaceFit.Sample(s!.Value.At, s.Value.Normal))] : []);

                double Level(StockRegion r) => r.Model.Distance(middle) * (r.Hollow ? -1 : 1);
            }
        }
        return null;
    }
}
