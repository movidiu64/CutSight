using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>What a leaning tool takes out of a vertical line, against the same line looked at point by point.</summary>
public class TiltedSweepTests
{
    public static TheoryData<string> Tools => new("flat", "ball", "bull", "drill");

    private static ToolDefinition Tool(string name) =>
        new(1, name switch { "ball" => ToolShape.Ball, "bull" => ToolShape.Bull, "drill" => ToolShape.Drill, _ => ToolShape.Flat }, 10, name == "bull" ? 2 : 0, 40, 60);

    /// <summary>The lowest that the tool's surface comes over a point while the tip goes from 0 to <paramref name="way"/>: looked for from place to place.</summary>
    private static double Lowest(in ToolProfile profile, Vec3 p, Vec3 way)
    {
        double w2 = way.X * way.X + way.Y * way.Y, past = (p.X * way.X + p.Y * way.Y) / w2, beside2 = Math.Pow(p.X * way.Y - p.Y * way.X, 2) / w2;
        if (beside2 > profile.Radius * profile.Radius)
            return double.PositiveInfinity;
        double half = Math.Sqrt((profile.Radius * profile.Radius - beside2) / w2), from = Math.Max(0, past - half), to = Math.Min(1, past + half);
        if (from > to)
            return double.PositiveInfinity;
        double At(in ToolProfile profile, double t) =>
            t * way.Z + profile.HeightAt(Math.Min(profile.Radius, Math.Sqrt(beside2 + (t - past) * (t - past) * w2)));
        for (int k = 0; k < 50 && way.Z != 0; k++)
        {
            double a = from + (to - from) / 3, b = to - (to - from) / 3;
            if (At(profile, a) < At(profile, b)) to = b;
            else from = a;
        }
        return way.Z != 0 ? Math.Min(At(profile, from), At(profile, to)) : At(profile, Math.Clamp(past, 0, 1));
    }

    /// <summary>An upright tool down and up slopes, gentle and steep: each column is as high as calculated.</summary>
    [Theory]
    [MemberData(nameof(Tools))]
    public void A_slope_is_cut_as_it_is(string name)
    {
        var profile = new ToolProfile(Tool(name));
        foreach (var way in new Vec3[] { new(20, 5, -1), new(14, -9, 6), new(-3, 12, -12), new(0.8, 0.5, -11), new(0.3, 0.2, 0.1), new(-25, 0, 3) })
        {
            var map = new Heightmap(new StockBox(new Vec3(0, 0, -20), new Vec3(60, 50, 0)), 120);
            var a = new Vec3(30.03, 24.98, way.Z > 0 ? -1 - way.Z : -1);
            map.Cut(new Move(0, 0, MoveKind.Linear, a, a + way, default, default, 500, 1, 1000, default), Tool(name), 1);
            double worst = 0;
            for (int j = 0; j < map.Ny; j++)
            {
                for (int i = 0; i < map.Nx; i++)
                {
                    double height = Math.Min(0, a.Z + Lowest(profile, new Vec3(map.CellX(i), map.CellY(j), 0) - a, way));
                    worst = Math.Max(worst, Math.Abs(height - map[i, j]));
                }
            }
            Assert.True(worst < 2e-5, $"{worst} mm off on the way {way}");
        }
    }

    [Theory]
    [MemberData(nameof(Tools))]
    public void A_line_loses_what_is_inside_the_tool_on_its_way(string name)
    {
        var profile = new ToolProfile(Tool(name));
        var random = new Random(11);
        double Next(double most) => (2 * random.NextDouble() - 1) * most;
        double worst = 0;
        string at = "";
        int met = 0;
        for (int k = 0; k < 20_000; k++)
        {
            var z0 = new Vec3(Next(1), Next(1), 0.05 + random.NextDouble());
            z0 *= 1 / z0.Length;
            var x0 = new Vec3(z0.Z, 0, -z0.X);
            x0 *= 1 / x0.Length;
            var frame = new PlaneFrame(x0, new Vec3(z0.Y * x0.Z - z0.Z * x0.Y, z0.Z * x0.X - z0.X * x0.Z, z0.X * x0.Y - z0.Y * x0.X), z0);
            var a = new Vec3(Next(10), Next(10), Next(10));
            var way = frame.X * Next(8) + frame.Y * Next(8);
            if (k % 3 == 0)
                way *= 0.01;
            bool slopes = k % 5 == 0;
            if (slopes)
                way += frame.Z * Next(k % 2 == 0 ? 8 : 0.1);
            var w = frame.ToPlane(way) with { Z = slopes ? frame.ToPlane(way).Z : 0 };
            var sweep = TiltedSweep.Cutter(a, a + way, frame, profile);
            double x = Next(15), y = Next(15);
            bool Inside(double z)
            {
                var p = frame.ToPlane(new Vec3(x, y, z) - a);
                return p.Z >= Lowest(profile, p, w);
            }
            const double bottom = -20, top = 20;
            double low = double.NaN, high = double.NaN;
            for (double z = bottom; z <= top; z += 0.02)
            {
                if (!Inside(z))
                    continue;
                (low, high) = (double.IsNaN(low) ? z : low, z);
            }
            bool reached = sweep.Reach(x, y, bottom, top, out double from, out double to);
            if (double.IsNaN(low))
            {
                if (reached && to - from > 0.02)
                    (worst, at) = Math.Max(worst, to - from) is var more && more > worst ? (more, $"{k}: {from} to {to}, nothing there") : (worst, at);
                continue;
            }
            met++;
            double off = !reached ? high - low : Math.Max(Math.Max(from - low, low - 0.02 - from), Math.Max(high - to, to - high - 0.02));
            if (off > worst)
                (worst, at) = (off, $"{k}: {(reached ? $"{from} to {to}" : "nothing")}, it is {low} to {high}");
        }
        Assert.True(met > 2000, $"{met}");
        Assert.True(worst < 1e-4, $"{worst} mm off, {at}");
    }
}
