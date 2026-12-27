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
            var sweep = TiltedSweep.Cutter(a, a + way, frame, profile);
            double x = Next(15), y = Next(15);
            bool Inside(double z)
            {
                var p = frame.ToPlane(new Vec3(x, y, z) - a);
                var w = frame.ToPlane(way);
                double t = Math.Clamp((p.X * w.X + p.Y * w.Y) / (w.X * w.X + w.Y * w.Y), 0, 1), d = Math.Sqrt((p.X - t * w.X) * (p.X - t * w.X) + (p.Y - t * w.Y) * (p.Y - t * w.Y));
                return d <= profile.Radius && p.Z >= profile.HeightAt(d);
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
