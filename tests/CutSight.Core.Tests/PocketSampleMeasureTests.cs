using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using Xunit.Abstractions;

namespace CutSight.Core.Tests;

/// <summary>Clicks on the pocket sample the way the viewer makes them (printed with a detailed test log).</summary>
public class PocketSampleMeasureTests(ITestOutputHelper output)
{
    private static Toolpath Sample() =>
        Interpreter.Run(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", "mill-3axis-pocket-profile.nc")));

    private void Dump(string name, ProbeResult r)
    {
        output.WriteLine($"{name}: {r.Kind} at {r.Point} normal {r.Normal}");
        foreach (var d in r.Dimensions)
            output.WriteLine($"   {d.Label} {d.Axis} {d.Span.Length:0.0000}  {d.Span.A} -> {d.Span.B} material={d.Span.Material}");
    }

    public static TheoryData<string> Stocks() => new() { "auto", "bar" };

    [Theory]
    [MemberData(nameof(Stocks))]
    public void Clicks_on_the_pocket_sample(string kind)
    {
        var tp = Sample();
        var auto = StockBox.Auto(tp)!;
        var stock = kind == "bar" ? auto.AsCylinder() : auto;
        output.WriteLine($"stock {stock}");
        var map = MaterialSimulation.RunAll(tp, stock, 800).Result;
        var probe = StockProbe.ForAll(tp, map);
        output.WriteLine($"cell {map.Cell}");

        var iso = new Vec3(-1, 1, -1); // looking down from the front-left... and two other views
        foreach (var dir in new[] { iso, new Vec3(1, 1, -1), new Vec3(0, 0, -1), new Vec3(-1, -1, -0.8) })
        {
            output.WriteLine($"--- view direction {dir}");
            foreach (var (name, target) in new[]
            {
                ("pocket floor centre", new Vec3(0.3, 0.2, -5)),
                ("pocket floor near +X wall", new Vec3(18, 1, -5)),
                ("pocket wall +X", new Vec3(20, 2, -3)),
                ("pocket wall -X", new Vec3(-20, 2, -3)),
                ("pocket wall +Y", new Vec3(1, 15, -3)),
                ("top between pocket and ring", new Vec3(27, 1, 0)),
                ("ring floor", new Vec3(40, 1, -3)),
                ("ring wall R35", new Vec3(35, 0.5, -1.5)),
            })
            {
                var hit = map.Raycast(target - dir * 200, dir);
                if (hit is not StockHit h)
                {
                    output.WriteLine($"{name}: miss");
                    continue;
                }
                output.WriteLine($"{name}: hit {h.Point} side={h.OnSide}");
                var result = StockMeasure.Probe(probe, map, h, dir);
                Dump(name, result);
                if (result.Kind == ProbeKind.Wall && name.StartsWith("pocket wall"))
                {
                    // A pocket wall: the gap is the pocket, the wall behind it reaches the ring at R35.
                    double size = name.EndsWith('X') ? 40 : 30;
                    Assert.Equal(size, result.Dimensions.Single(d => d.Label == "Gap").Span.Length, 3);
                    Assert.Equal(name.EndsWith('X') ? 20 : 15, Math.Abs(name.EndsWith('X') ? result.Point.X : result.Point.Y), 3);
                }
            }
        }

        // The floor seen from straight above must give the pocket.
        var top = StockMeasure.Probe(probe, map, map.Raycast(new Vec3(0.3, 0.2, 50), new Vec3(0, 0, -1))!.Value);
        Assert.Equal(40, top.Dimensions.Single(d => d.Axis == "X").Span.Length, 3);
        Assert.Equal(30, top.Dimensions.Single(d => d.Axis == "Y").Span.Length, 3);
    }
}
