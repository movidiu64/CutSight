using System.Collections.Concurrent;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Core.Parts;

/// <summary>
/// Finds where a model lies on the stock that a program has cut, when its zero is another one: every side of it up, turned by quarters, and
/// moved to where the most of its surface is the surface that was cut and the least of it is cut away.
/// </summary>
/// <remarks>
/// It looks for the best place, so an error that moves everything alike, as a wrong zero does, is not seen in the comparison afterwards: the
/// numbers of the place have to be looked at. Along Z it is exact, to the sides as exact as the grid: the roundest number is taken of those
/// that fit alike.
/// </remarks>
/// <param name="Place">Where the model lies.</param>
/// <param name="IsOnlyOne">False when it fits as well with another side up, or turned.</param>
public sealed record ModelFit(PartPlace Place, bool IsOnlyOne)
{
    /// <summary>Cells along the longer side of the grids that it is looked for in, coarse to fine, and how many places are followed in each.</summary>
    private static readonly (int Cells, int Places)[] Grids = [(64, 48), (128, 16), (256, 8), (400, 6)];

    /// <summary>How many points may be looked at in the first grid. With more places to try, fewer points of each are.</summary>
    private const double Most = 3e8;

    /// <summary>A surface this near is the same, mm.</summary>
    private const double Near = 0.05;

    /// <summary>A model more than so many times as large as the stock is not looked for in it.</summary>
    private const double MostOver = 5;

    /// <summary>What a place is worth less when the tool has cut into the model than when material is left.</summary>
    private const float Gouge = 2;

    /// <param name="Way">Which of the ways the model can lie.</param>
    /// <param name="Move">From the turned model to the program.</param>
    private readonly record struct Try(int Way, Vec3 Move, double Score);

    /// <param name="cut">The stock as the program leaves it.</param>
    /// <param name="now">How the model lies now: taken when another way is no better.</param>
    /// <param name="unit">Of the program: 25.4 for inches.</param>
    /// <returns>Null when it fits nowhere.</returns>
    public static ModelFit? Find(StlMesh model, Heightmap cut, PartPlace? now = null, double unit = 1, CancellationToken cancel = default)
    {
        var ways = PartPlace.Ways.OrderBy(w => now is not null && w.Up == (now.Up ?? PartFace.Top) && w.Turn == now.Turn ? 0 : 1).Select(w => new Lying(model, w.Rotation)).ToArray();
        var size = cut.Stock.Size;
        double hair = cut.Cell + Near;
        var fitting = Enumerable.Range(0, ways.Length).Where(w => ways[w].Box.Size is var s && s.X <= size.X + hair && s.Y <= size.Y + hair).ToList();
        if (fitting.Count == 0) // the stock is a guess round the cuts, or too small; a model of many times its size is in another unit
            fitting = [.. Enumerable.Range(0, ways.Length).Where(w => ways[w].Box.Size is var s && s.X <= MostOver * size.X + hair && s.Y <= MostOver * size.Y + hair)];
        if (fitting.Count == 0)
            return null;

        IReadOnlyList<Try> tries = [];
        int last = 0;
        foreach (var (cells, places) in Grids)
        {
            cancel.ThrowIfCancellationRequested();
            int step = Math.Max(1, (int)Math.Ceiling(Math.Max(cut.Nx, cut.Ny) / (double)cells));
            if (step == last)
                break;
            var grid = new Grid(cut, step);
            var tops = new ConcurrentDictionary<int, Tops>();
            Tops Of(int way) => tops.GetOrAdd(way, w => new Tops(ways[w], grid.Pitch));
            tries = Best(last == 0 ? grid.Everywhere(fitting, Of, cancel) : grid.Around(tries, Of, cancel), places, grid.Pitch);
            last = step;
        }
        if (tries.Count == 0 || tries[0].Score <= 0)
            return null;

        // Between the cells, for the ways that are about as good.
        double close = tries[0].Score * 0.97;
        var exact = tries.Where(t => t.Score >= close).GroupBy(t => t.Way).Select(g => g.First()).Take(6).Select(t => Exactly(ways[t.Way], cut, t, cancel)).ToList();
        double best = exact.Max(e => e.Try.Score);
        if (best <= 0)
            return null;
        double alike = Math.Max(4, best * 0.001);
        var found = exact.Where(e => e.Try.Score >= best - alike).OrderBy(e => e.Try.Way).ToList();
        var (chosen, free) = found[0];

        var place = PartPlace.Of(ways[chosen.Way].Way with { T = chosen.Move }, model.Bounds);
        // The zero is counted the other way: it goes to the left when the model goes to the right.
        var shift = new Vec3(Roundest(place.Shift.X, free.X, unit), Roundest(place.Shift.Y, free.Y, unit), Roundest(place.Shift.Z, 0.0006, unit));
        return new(place with { Shift = shift }, found.Count == 1);
    }

    /// <summary>The number with the fewest digits that is no farther than this.</summary>
    internal static double Roundest(double value, double free, double unit)
    {
        foreach (double step in new[] { 1, 0.5, 0.1, 0.05, 0.01, 0.005, 0.001 })
        {
            double round = Math.Round(value / unit / step) * step * unit;
            if (Math.Abs(round - value) <= free)
                return Math.Round(round, 6) + 0.0;
        }
        return Math.Round(value, 4) + 0.0;
    }

    /// <summary>The best ones, without those that are only next to a better one.</summary>
    private static List<Try> Best(IEnumerable<Try> tries, int most, double near)
    {
        var best = new List<Try>();
        foreach (var next in tries.OrderByDescending(t => t.Score).ThenBy(t => t.Way))
        {
            if (best.Any(b => b.Way == next.Way && Math.Abs(b.Move.X - next.Move.X) < 1.5 * near && Math.Abs(b.Move.Y - next.Move.Y) < 1.5 * near && Math.Abs(b.Move.Z - next.Move.Z) < Near))
                continue;
            best.Add(next);
            if (best.Count == most)
                break;
        }
        return best;
    }

    /// <summary>What it is worth that the stock ends here and the model there. Where a point is off by less than <paramref name="far"/> it still counts in part: slopes are met only roughly in a coarse grid.</summary>
    private static float Worth(float off, float far) => off >= 0 ? Math.Max(0, 1 - off / far) : 1 - (1 + Gouge) * Math.Min(1, -off / far);

    /// <summary>The model turned one way.</summary>
    private sealed class Lying(StlMesh model, Affine3 way)
    {
        public Affine3 Way { get; } = way;

        public Bounds3 Box { get; } = Bounds3.Empty.Include(way.Apply(model.Bounds.Min)).Include(way.Apply(model.Bounds.Max));

        /// <summary>Its top over the points of a grid, when it is moved there.</summary>
        public float[] Tops(Vec3 move, double x0, double y0, double pitchX, double pitchY, int nx, int ny)
        {
            var heights = new float[nx * ny];
            PartTop.Tops(model, Way with { T = move }, heights, x0, y0, pitchX, pitchY, nx, 0, ny);
            return heights;
        }
    }

    /// <summary>The model from above, in a grid of its own.</summary>
    private sealed class Tops
    {
        public Tops(Lying model, double pitch)
        {
            (Box, Pitch) = (model.Box, pitch);
            (Nx, Ny) = (Math.Max(1, (int)Math.Ceiling(Box.Size.X / pitch)), Math.Max(1, (int)Math.Ceiling(Box.Size.Y / pitch)));
            Heights = model.Tops(default, Box.Min.X + pitch / 2, Box.Min.Y + pitch / 2, pitch, pitch, Nx, Ny);
            Count = Heights.Count(z => !float.IsNaN(z));
        }

        public Bounds3 Box { get; }
        public double Pitch { get; }
        public int Nx { get; }
        public int Ny { get; }
        public float[] Heights { get; }

        /// <summary>How many of its points have some of the model below them.</summary>
        public int Count { get; }
    }

    /// <summary>The stock, looked at in every so many cells.</summary>
    private sealed class Grid
    {
        private readonly float[] _heights;
        private readonly double _x0, _y0;
        private readonly int _nx, _ny;
        private readonly Bounds3 _stock;
        private readonly float _far;

        public Grid(Heightmap cut, int step)
        {
            Pitch = step * cut.Cell;
            (_nx, _ny) = (Math.Max(1, cut.Nx / step), Math.Max(1, cut.Ny / step));
            // The middle of so many cells: a cell when they are odd, else half a cell beside it, which is less than the grid is worth.
            (_x0, _y0) = (cut.CellX(step / 2), cut.CellY(step / 2));
            _heights = new float[_nx * _ny];
            for (int j = 0; j < _ny; j++)
            {
                for (int i = 0; i < _nx; i++)
                    _heights[j * _nx + i] = cut[i * step + step / 2, j * step + step / 2];
            }
            _stock = new(cut.Stock.Min, cut.Stock.Max);
            _far = (float)Math.Max(Near, 0.7 * Pitch);
        }

        public double Pitch { get; }

        /// <summary>All places in the stock, at the heights at which one of the larger flat faces of the model comes to one that was cut.</summary>
        public IEnumerable<Try> Everywhere(IReadOnlyList<int> ways, Func<int, Tops> of, CancellationToken cancel)
        {
            var levels = Levels(_heights);
            var jobs = new List<(int Way, Tops Tops, int S, double Z, int FromT, int ToT)>();
            foreach (int way in ways)
            {
                var tops = of(way);
                if (tops.Count == 0)
                    continue;
                var (fromS, toS) = Range(_stock.Min.X, _stock.Size.X, tops.Box.Size.X, _x0);
                var (fromT, toT) = Range(_stock.Min.Y, _stock.Size.Y, tops.Box.Size.Y, _y0);
                var heights = new List<double>();
                foreach (double z in levels.SelectMany(l => Levels(tops.Heights).Select(m => (double)l - m)).Append(levels.Max() - tops.Box.Max.Z))
                {
                    if (tops.Box.Max.Z + z <= _stock.Max.Z + Near && !heights.Exists(h => Math.Abs(h - z) < 0.004))
                        heights.Add(z);
                }
                jobs.AddRange(heights.SelectMany(z => Enumerable.Range(fromS, toS - fromS + 1).Select(s => (way, tops, s, z, fromT, toT))));
            }
            double points = jobs.Sum(j => (double)(j.ToT - j.FromT + 1)) * _heights.Length;
            int every = Math.Max(1, (int)Math.Ceiling(points / Most));
            while (every > 1 && (_nx % every == 0 || every % 2 == 0))
                every++; // or only some columns would be looked at
            var found = new ConcurrentBag<Try>();
            Parallel.ForEach(jobs, new ParallelOptions { CancellationToken = cancel }, job =>
            {
                var best = new Try(-1, default, double.NegativeInfinity);
                for (int t = job.FromT; t <= job.ToT; t++)
                {
                    double score = Score(job.Tops, job.S, t, job.Z, every);
                    if (score > best.Score)
                        best = new(job.Way, MoveOf(job.Tops, job.S, t, job.Z), score);
                }
                found.Add(best);
            });
            return found;

            // By how many points the model may be moved to stay in the stock, or the stock in it.
            (int From, int To) Range(double min, double size, double model, double first)
            {
                double room = size - model, at = (min + Pitch / 2 - first) / Pitch;
                return ((int)Math.Floor(at + Math.Min(room, 0) / Pitch) - 1, (int)Math.Ceiling(at + Math.Max(room, 0) / Pitch) + 1);
            }
        }

        /// <summary>The places next to those that were good in a coarser grid.</summary>
        public IEnumerable<Try> Around(IReadOnlyList<Try> tries, Func<int, Tops> of, CancellationToken cancel)
        {
            var found = new ConcurrentBag<Try>();
            Parallel.ForEach(tries, new ParallelOptions { CancellationToken = cancel }, near =>
            {
                var tops = of(near.Way);
                int s = (int)Math.Round((near.Move.X + tops.Box.Min.X + Pitch / 2 - _x0) / Pitch), t = (int)Math.Round((near.Move.Y + tops.Box.Min.Y + Pitch / 2 - _y0) / Pitch);
                for (int b = t - 3; b <= t + 3; b++)
                {
                    for (int a = s - 3; a <= s + 3; a++)
                        found.Add(new(near.Way, MoveOf(tops, a, b, near.Move.Z), Score(tops, a, b, near.Move.Z, 1)));
                }
            });
            return found;
        }

        private Vec3 MoveOf(Tops tops, int s, int t, double z) => new(_x0 + s * Pitch - tops.Box.Min.X - Pitch / 2, _y0 + t * Pitch - tops.Box.Min.Y - Pitch / 2, z);

        /// <summary>The first point of the model lies on point s, t of the stock.</summary>
        private double Score(Tops tops, int s, int t, double z, int every)
        {
            float up = (float)z, under = (float)(tops.Box.Min.Z + z + Near);
            double sum = 0;
            int covered = 0;
            var model = tops.Heights;
            for (int k = 0; k < _heights.Length; k += every)
            {
                int i = k % _nx - s, j = k / _nx - t;
                float height = _heights[k], top = (uint)i < (uint)tops.Nx && (uint)j < (uint)tops.Ny ? model[j * tops.Nx + i] : float.NaN;
                if (float.IsNaN(top))
                {
                    if (height <= under)
                        sum++; // cut away beside the model
                    continue;
                }
                covered++;
                sum += Worth(height - top - up, _far);
            }
            // What stands out of the stock is not there either.
            return sum * every - Gouge * Math.Max(0, tops.Count - (double)covered * every - (every > 1 ? tops.Count * 0.05 : 0));
        }

        /// <summary>The heights that most of the surface has.</summary>
        private static List<float> Levels(float[] heights) =>
            [.. heights.Where(z => !float.IsNaN(z)).GroupBy(z => (int)Math.Round(z * 100)).OrderByDescending(g => g.Count()).Take(5).Select(g => g.Order().ElementAt(g.Count() / 2))];
    }

    /// <summary>Moves the model between the cells of the finest grid: where it can be moved to either side and is as good, it lies in the middle.</summary>
    /// <returns>And how far it can be moved then, to each side.</returns>
    private static (Try Try, (double X, double Y) Free) Exactly(Lying model, Heightmap cut, Try near, CancellationToken cancel)
    {
        const int Steps = 12, Within = 8; // eighths of a cell
        const int Lines = 120;
        var move = near.Move;
        double longest = Math.Max(cut.Nx, cut.Ny);
        (double X, double Y) free = default;
        // The last grid was so many cells wide: first within one of its cells, then within one of the stock.
        foreach (double step in new[] { Math.Ceiling(longest / Grids[^1].Cells) * cut.Cell / Within, cut.Cell / Within })
        {
            for (int axis = 0; axis < 2; axis++)
            {
                cancel.ThrowIfCancellationRequested();
                // Every cell along the axis, on a number of lines beside each other.
                var points = axis == 0 ? new Points(cut, 1, Math.Max(1, cut.Ny / Lines)) : new Points(cut, Math.Max(1, cut.Nx / Lines), 1);
                var scores = new double[2 * Steps + 1];
                Vec3 At(int k) => axis == 0 ? move with { X = move.X + (k - Steps) * step } : move with { Y = move.Y + (k - Steps) * step };
                Parallel.For(0, scores.Length, k => scores[k] = points.Score(model, At(k)));
                double best = scores.Max(), enough = best - Math.Max(2, Math.Abs(best) * 0.0002);
                int first = Array.IndexOf(scores, best), end = first;
                while (first > 0 && scores[first - 1] >= enough) first--;
                while (end < scores.Length - 1 && scores[end + 1] >= enough) end++;
                double half = Math.Max(end - first, 1) * step / 2;
                move = (At(first) + At(end)) * 0.5;
                free = axis == 0 ? (half, free.Y) : (free.X, half);
            }
            int every = Math.Max(1, (int)(longest / 400));
            move = move with { Z = move.Z + new Points(cut, every, every).Higher(model, move) };
        }
        int all = Math.Max(1, (int)(longest / 500));
        return (near with { Move = move, Score = new Points(cut, all, all).Score(model, move) }, free);
    }

    /// <summary>Some cells of the stock, with the model met exactly in their middle.</summary>
    private sealed class Points(Heightmap cut, int everyX, int everyY)
    {
        private readonly int _nx = Math.Max(1, cut.Nx / everyX), _ny = Math.Max(1, cut.Ny / everyY);

        private float Cut(int k) => cut[k % _nx * everyX, k / _nx * everyY];

        private float[] Tops(Lying model, Vec3 at) => model.Tops(at, cut.CellX(0), cut.CellY(0), everyX * cut.Cell, everyY * cut.Cell, _nx, _ny);

        public double Score(Lying model, Vec3 at)
        {
            var tops = Tops(model, at);
            float under = (float)(model.Box.Min.Z + at.Z + Near);
            double sum = 0;
            for (int k = 0; k < tops.Length; k++)
                sum += float.IsNaN(tops[k]) ? Cut(k) <= under ? 1 : 0 : Worth(Cut(k) - tops[k], (float)Near);
            return sum;
        }

        /// <summary>How much higher the stock is where both are about the same: half of it is higher than that, and half lower.</summary>
        public double Higher(Lying model, Vec3 at)
        {
            var tops = Tops(model, at);
            var off = new List<float>();
            for (int k = 0; k < tops.Length; k++)
            {
                if (Cut(k) - tops[k] is > -0.5f and < 0.5f and var d)
                    off.Add(d);
            }
            if (off.Count == 0)
                return 0;
            off.Sort();
            return Math.Abs(off[off.Count / 2]) < 5e-4 ? 0 : off[off.Count / 2];
        }
    }
}
