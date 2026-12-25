using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Parts;

/// <summary>The outline of a turning body, from its triangles: how far out it reaches at each height, and that as few straight and round steps.</summary>
internal static class ToolOutline
{
    /// <param name="Corner">A corner of the triangles is the farthest place there. The straight lines between corners cut round surfaces short.</param>
    /// <param name="After">The outline jumps before this point: it is at the height of the one before.</param>
    internal readonly record struct Point(double Z, double R, bool Corner, bool After);

    private const double Jump = 0.01;

    /// <summary>The farthest place at every height, from the edges of the triangles: a flat piece is farthest out at its edges.</summary>
    /// <param name="edges">Each from its lower end to its upper one, seen from the axis, heights from 0 to the length.</param>
    public static List<Point> Of(IReadOnlyList<(Vec3 Low, Vec3 High)> edges, double length)
    {
        // Between two neighbouring levels nothing begins or ends.
        var heights = edges.SelectMany(e => new[] { e.Low.Z, e.High.Z }).Concat(Enumerable.Range(0, 1001).Select(k => length * k / 1000)).Order().ToList();
        var levels = new List<double>();
        for (double same = Math.Max(2e-4, length / 200_000); ; same *= 3)
        {
            levels.Clear();
            foreach (double z in heights)
            {
                if (levels.Count == 0 || z - levels[^1] > same)
                    levels.Add(z);
            }
            // Coarser when a great many edges go through a great many levels.
            if (edges.Sum(e => (long)(LevelOf(e.High.Z) - LevelOf(e.Low.Z))) < 200_000_000)
                break;
        }
        int n = levels.Count;
        double[] above = new double[n], below = new double[n];
        bool[] cornerAbove = new bool[n], cornerBelow = new bool[n];
        foreach (var (low, high) in edges)
        {
            int first = LevelOf(low.Z), last = LevelOf(high.Z);
            if (first == last)
                continue;
            for (int k = first; k <= last; k++)
            {
                double t = k == first ? 0 : k == last ? 1 : Math.Clamp((levels[k] - low.Z) / (high.Z - low.Z), 0, 1);
                double x = low.X + (high.X - low.X) * t, y = low.Y + (high.Y - low.Y) * t, r = Math.Sqrt(x * x + y * y);
                bool corner = k == first || k == last;
                if (k < last)
                    Farther(above, cornerAbove, k, r, corner);
                if (k > first)
                    Farther(below, cornerBelow, k, r, corner);
            }
        }
        var points = new List<Point>();
        for (int k = 0; k < n; k++)
        {
            if (k == 0)
                points.Add(new(levels[k], above[k], true, false));
            else if (k == n - 1)
                points.Add(new(levels[k], below[k], true, false));
            else if (Math.Abs(above[k] - below[k]) <= Jump)
                points.Add(above[k] >= below[k] ? new(levels[k], above[k], cornerAbove[k], false) : new(levels[k], below[k], cornerBelow[k], false));
            else
                points.AddRange([new(levels[k], below[k], true, false), new(levels[k], above[k], true, true)]);
        }
        return points;

        int LevelOf(double z)
        {
            int at = levels.BinarySearch(z);
            return at >= 0 ? at : Math.Max(~at - 1, 0); // a level stands for what is a hair above it
        }

        static void Farther(double[] radius, bool[] corners, int k, double r, bool corner)
        {
            if (r > radius[k] + 1e-6)
                (radius[k], corners[k]) = (r, corner);
            else if (r > radius[k] - 1e-6)
                corners[k] |= corner;
        }
    }

    /// <summary>As few steps as follow the outline closely; a rough model gets a little more room, so that they stay few.</summary>
    public static List<FormStep> StepsOf(IReadOnlyList<Point> outline)
    {
        var steps = new List<FormStep>();
        foreach (var (off, most) in new[] { (0.002, 16), (0.004, 24), (0.008, 32), (0.015, 40), (0.03, 60), (0.06, int.MaxValue) })
        {
            steps = Steps(outline, off);
            if (steps.Count <= most)
                break;
        }
        return WithBall(steps);
    }

    /// <summary>A ball at the tip begins on the axis: at its pole the triangles are too small to say it.</summary>
    private static List<FormStep> WithBall(List<FormStep> steps)
    {
        double low = 0;
        for (int i = 0; i < steps.Count && low < 0.02; low += steps[i++].Length)
        {
            var step = steps[i];
            if (step.Radius <= 0)
                continue;
            var (r, z) = ToolForm.CentreOf(step);
            double radius = Math.Abs(step.Radius - Math.Round(step.Radius, 2)) < 0.003 ? Math.Round(step.Radius, 2) : step.Radius;
            if (Math.Abs(r) < 0.02 && Math.Abs(low + z - radius) < 0.02)
                return [new FormStep(0, step.UpperDiameter, Math.Round(low + step.Length, 3), radius), .. steps.Skip(i + 1)];
            break;
        }
        return steps;
    }

    private static List<FormStep> Steps(IReadOnlyList<Point> outline, double off)
    {
        var steps = new List<FormStep>();
        double done = 0; // heights are rounded where they are, so that the lengths do not add up what is rounded
        for (int start = 0; start < outline.Count;)
        {
            int end = start + 1;
            while (end < outline.Count && !outline[end].After)
                end++;
            var run = Corners(outline, start, end, off);
            for (int i = 0; i < run.Count - 1;)
            {
                int line = Farthest(i, run.Count - 1, j => LineOff(run, i, j) <= off), arc = Farthest(i, run.Count - 1, j => j - i >= 3 && ArcOf(run, i, j).Off <= off);
                var (radius, to) = arc > line ? (ArcOf(run, i, arc).Radius, arc) : (0, line);
                double r0 = run[i].R, r1 = run[to].R;
                // Along the axis: as wide as its widest place.
                if (radius == 0 && Math.Abs(r1 - r0) <= off)
                    r0 = r1 = run.Skip(i).Take(to - i + 1).Max(p => p.R);
                Add(r0, r1, run[to].Z, radius);
                i = to;
            }
            start = end;
        }
        return steps;

        void Add(double r0, double r1, double z, double radius)
        {
            double top = Math.Round(z, 3), low = Math.Round(2 * r0, 3), high = Math.Round(2 * r1, 3), length = Math.Round(top - done, 3);
            if (length < 0.0005)
                return;
            done = top;
            if (radius == 0 && steps.Count > 0 && steps[^1] is { Radius: 0 } last && last.Diameter == last.UpperDiameter && low == high && low == last.Diameter)
                steps[^1] = last with { Length = Math.Round(last.Length + length, 3) };
            else
                steps.Add(new FormStep(low, high, length, Math.Round(radius, 3)));
        }
    }

    /// <summary>The points of a run that are really on the tool: corners of its triangles, and where two of its surfaces cross.</summary>
    private static List<Point> Corners(IReadOnlyList<Point> outline, int start, int end, double off)
    {
        var kept = new List<Point>();
        int last = start;
        for (int k = start; k < end; k++)
        {
            if (k != start && k != end - 1 && !outline[k].Corner)
                continue;
            Between(last, k);
            kept.Add(outline[k]);
            last = k;
        }
        return kept;

        void Between(int a, int b)
        {
            int worst = -1;
            double most = Math.Max(off, 0.01);
            for (int k = a + 1; k < b; k++)
            {
                double away = Math.Abs(Away(outline[a], outline[b], outline[k]));
                if (away > most)
                    (worst, most) = (k, away);
            }
            if (worst < 0)
                return;
            Between(a, worst);
            kept.Add(outline[worst]);
            Between(worst, b);
        }
    }

    /// <summary>The last place up to which something holds: looked for in steps that double, then between two of them.</summary>
    private static int Farthest(int from, int last, Func<int, bool> holds)
    {
        int good = Math.Min(from + 1, last), step = 1, bad = last + 1;
        for (int at = good + 1; at <= last; at = Math.Min(at + step, last))
        {
            if (holds(at))
                good = at;
            else if (at - from > 5) // an arc needs a few points to be one
            {
                bad = at;
                break;
            }
            if (at == last)
                break;
            step = at - from > 5 ? step * 2 : 1;
        }
        while (bad - good > 1)
        {
            int middle = (good + bad) / 2;
            if (holds(middle)) good = middle;
            else bad = middle;
        }
        return good;
    }

    /// <summary>How far a point is to the outer side of the line from one point to another; below 0 on the inner side.</summary>
    private static double Away(Point a, Point b, Point p)
    {
        double dr = b.R - a.R, dz = b.Z - a.Z, length = Math.Sqrt(dr * dr + dz * dz);
        return length < 1e-12 ? 0 : ((p.R - a.R) * dz - (p.Z - a.Z) * dr) / length;
    }

    private static double LineOff(List<Point> run, int from, int to)
    {
        double most = 0;
        for (int k = from + 1; k < to; k++)
            most = Math.Max(most, Math.Abs(Away(run[from], run[to], run[k])));
        return most;
    }

    /// <summary>The arc from one point to another that is nearest to those between, and how far off they are.</summary>
    private static (double Radius, double Off) ArcOf(List<Point> run, int from, int to)
    {
        var (a, b) = (run[from], run[to]);
        double dr = b.R - a.R, dz = b.Z - a.Z, chord = Math.Sqrt(dr * dr + dz * dz), height = 0;
        for (int k = from + 1; k < to; k++)
        {
            double away = Away(a, b, run[k]);
            if (Math.Abs(away) > Math.Abs(height))
                height = away;
        }
        if (Math.Abs(height) < 1e-6 || dz < 1e-9)
            return (0, double.PositiveInfinity);
        double side = Math.Sign(height), low = 0.8 * Math.Abs(height), high = 1.3 * Math.Abs(height);
        for (int k = 0; k < 40; k++)
        {
            double one = low + (high - low) / 3, two = high - (high - low) / 3;
            if (Off(one) <= Off(two)) high = two;
            else low = one;
        }
        double best = (low + high) / 2, radius = RadiusOf(best);
        // It has to go up all the way, or it is not the side of a tool.
        double centre = radius - best;
        return centre < 0 || centre * dz < Math.Abs(dr) * chord / 2 - 0.01 * chord ? (0, double.PositiveInfinity) : (side * radius, Off(best));

        double RadiusOf(double bulge) => (chord * chord / 4 + bulge * bulge) / (2 * bulge);

        double Off(double bulge)
        {
            double round = RadiusOf(bulge), inside = round - bulge;
            double centreR = (a.R + b.R) / 2 - side * inside * dz / chord, centreZ = (a.Z + b.Z) / 2 + side * inside * dr / chord, most = 0;
            for (int k = from + 1; k < to; k++)
            {
                double r = run[k].R - centreR, z = run[k].Z - centreZ;
                most = Math.Max(most, Math.Abs(Math.Sqrt(r * r + z * z) - round));
            }
            return most;
        }
    }
}
