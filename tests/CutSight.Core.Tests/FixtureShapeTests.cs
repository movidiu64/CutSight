using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Tools and wires against the fixture as it is: a small overlap at a side, a slope, a clamp far away that must not matter, and a wire that leans.</summary>
public class FixtureShapeTests
{
    private static StockBox Block(double x0, double y0, double z0, double x1, double y1, double z1) => new(new Vec3(x0, y0, z0), new Vec3(x1, y1, z1));

    private static Toolpath Mill(string moves) => Interpreter.Run($"(CUTSIGHT T1 D10 FL20 SH14 SO40 HOLDER D24 L40)\nG21 G90\nT1 M6\n{moves}\nM30");

    // Past a clamp from X40, with the tip so high that only this part of the tool is beside it.
    private static Toolpath Past(ToolPart part, double overlap)
    {
        var (radius, z) = part switch { ToolPart.Cutter => (5.0, 5), ToolPart.Shank => (7.0, -14), _ => (12.0, -33) };
        return Mill(FormattableString.Invariant($"G0 X{40 - radius + overlap:0.###} Y-60. Z60.\nG0 Z{z}.\nG1 Y60. F300\nG0 Z60."));
    }

    [Theory]
    [InlineData(ToolPart.Cutter)]
    [InlineData(ToolPart.Shank)]
    [InlineData(ToolPart.Holder)]
    public void A_small_overlap_at_the_side_is_told(ToolPart part)
    {
        foreach (double length in new[] { 0.4, 17, 700 })
        {
            var clamp = new SimpleFixture(null, [Block(40, -length / 2, -40, 60, length / 2, 10)]);
            foreach (double overlap in new[] { 0.04, 0.1, 0.23, 1.5 })
            {
                var hit = FixtureCheck.Run(Past(part, overlap), clamp, null).Hits.FirstOrDefault(h => h.Line == 5);
                Assert.True(hit?.Part == part, $"{part} {overlap} mm in a clamp of {length} mm: {hit}");
            }
            foreach (double gap in new[] { 0, 0.04, 0.3 })
            {
                var path = Past(part, -gap);
                Assert.Empty(FixtureCheck.Run(path, clamp, null).Hits);
                Assert.Equal(gap, Assert.Single(FixtureClearance.Find(path, clamp, null)).Distance, 0.006);
            }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("G68.2 X0 Y0 Z0 I0 J20. K0\nG53.1\n")] // leaning
    public void What_stands_far_away_changes_nothing(string plane)
    {
        var random = new Random(41);
        int told = 0;
        for (int k = 0; k < 40; k++)
        {
            double Number(double from, double to) => Math.Round(from + random.NextDouble() * (to - from), 2);
            double x = Number(-30, 30), y = Number(-30, 30);
            var near = Block(x, y, -30, x + Number(1, 15), y + Number(1, 15), Number(5, 12));
            string moves = FormattableString.Invariant($"{plane}G0 X{x + Number(-12, 25)} Y-60. Z80.\nG0 Z{Number(0, 8)}\nG1 X{x + Number(-12, 25)} Y60. F300\nG0 Z80.");
            var path = Mill(moves);
            var alone = FixtureCheck.Run(path, new SimpleFixture(null, [near]), null).Hits;
            var both = FixtureCheck.Run(path, new SimpleFixture(null, [near, Block(400, 300, -30, 903, 321, 10)]), null).Hits;
            told += alone.Count > 0 ? 1 : 0;
            Assert.True(alone.Count == both.Count, $"{k}: {alone.Count} alone, {both.Count} with another\n{moves}");
            foreach (var (a, b) in alone.Zip(both))
            {
                Assert.Equal((a.Line, a.Part), (b.Line, b.Part));
                Assert.Equal(a.Depth, b.Depth, plane == "" ? 1e-9 : 0.05);
            }
        }
        Assert.InRange(told, 10, 38);
    }

    [Theory]
    [InlineData("FLAT")]
    [InlineData("BALL")]
    [InlineData("R2")]
    [InlineData("DRILL")]
    public void A_slope_is_as_deep_in_the_tool_as_points_all_over_it_say(string shape)
    {
        var random = new Random(7);
        var tool = Interpreter.Run($"(CUTSIGHT T1 D10 {shape} FL20 SH14 SO40 HOLDER D24 L40)\nT1 M6\nG0 X0 Y0 Z10.\nM30").Tools[1];
        var reach = new ToolReach(tool, nose: false);
        var profile = tool.Profile(48).OrderBy(p => p.Z).ToList();
        int met = 0, deeper = 0;
        for (int k = 0; k < 400; k++)
        {
            Vec3 Corner() => new(random.NextDouble() * 40 - 20, random.NextDouble() * 40 - 20, random.NextDouble() * 60 - 5);
            var (a, b, c) = (Corner(), Corner(), Corner());
            // The test looks for itself: at points all over the triangle, how far they are over the lowest place of the tool at that radius.
            double most = double.NegativeInfinity;
            const int n = 150;
            for (int i = 0; i <= n; i++)
            {
                for (int j = 0; i + j <= n; j++)
                {
                    var p = a + (b - a) * ((double)i / n) + (c - a) * ((double)j / n);
                    double r = Math.Sqrt(p.X * p.X + p.Y * p.Y) + ToolReach.Side; // what only touches the side does not count
                    int at = profile.FindIndex(q => q.Radius >= r);
                    if (at < 0)
                        continue;
                    var (low, high) = (profile[Math.Max(0, at - 1)], profile[at]);
                    double z = high.Radius - low.Radius < 1e-9 ? low.Z : low.Z + (high.Z - low.Z) * Math.Max(0, (r - low.Radius) / (high.Radius - low.Radius));
                    most = Math.Max(most, p.Z - z);
                }
            }
            // The deepest place is found, not only one near it; and as the points lie close together, it is not much deeper than they say.
            double depth = reach.Meets(a, b, c)?.Depth ?? 0;
            double area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
            double gx = ((b.Z - a.Z) * (c.Y - a.Y) - (c.Z - a.Z) * (b.Y - a.Y)) / area, gy = ((c.Z - a.Z) * (b.X - a.X) - (b.Z - a.Z) * (c.X - a.X)) / area;
            Assert.True(depth > most - 0.02, $"{shape} {k}: {depth:0.###}, by points {most:0.###}: {a} {b} {c}");
            deeper += depth > Math.Max(most, 0) + 0.4 * (2 + Math.Sqrt(gx * gx + gy * gy)) ? 1 : 0;
            met += depth > 0 ? 1 : 0;
        }
        Assert.InRange(met, 100, 399);
        Assert.InRange(deeper, 0, 8); // a corner that just reaches a ring of the tool, between the points
    }

    [Fact]
    public void All_lines_with_a_contact_are_told()
    {
        string moves = string.Join("\n", Enumerable.Range(0, 450).Select(k => k % 2 == 0 ? "X24." : "X0."));
        var run = FixtureCheck.Run(Mill("G0 X0 Y0 Z30.\nG0 Z5.\nG1 F100\n" + moves), new SimpleFixture(null, [Block(10, -2, -20, 14, 2, 10)]), null);
        Assert.Equal(450, run.Hits.Count);
    }

    /// <summary>A square 50 × 50 from X5 Y0, with the wire leaning on every side of it.</summary>
    private static Toolpath Wire(double height, double angle, int side) => Interpreter.Run(FormattableString.Invariant(
        $"(CUTSIGHT CONTROL sodick-wire)\n(CUTSIGHT WIRE D0.25 G0)\nH000 = +000000.000000;\nTP {height:0.0};\nTN 0.;\nG92 X0 Y0;\nG{side} A0.;\nG01 X5.;\nA{angle:0.0};\nG01 X55.;\nY50.;\nX5.;\nY0.;\nG50 A0.;\nG01 X0.;\nM02;"),
        new InterpreterOptions { Dialect = ControlCatalog.All[ControlCatalog.Auto].Dialect });

    [Theory]
    [InlineData(51)]
    [InlineData(52)]
    public void A_leaning_wire_is_where_it_is_at_the_height_of_the_clamp(int side)
    {
        foreach (var (height, angle) in new[] { (20.0, 10.0), (45, 4), (30, 15) })
        {
            var path = Wire(height, angle, side);
            Assert.NotNull(path.TaperPath);
            // Along Y0 it is at 0 on the program plane, and goes to the right (G51) or to the left (G52) on the way down; above, the other way.
            foreach (double z in new[] { -30, 0.2, height / 2, height - 0.2, height + 25 })
            {
                double y = (side == 51 ? -1 : 1) * (height - z) * Math.Tan(angle * Math.PI / 180);
                Assert.Equal([9], Lines(z, y));
                Assert.Empty(Lines(z, y + 0.4));
                Assert.Empty(Lines(z, y - 0.4));
                Assert.Equal(0.4 - 0.125 - 0.1, Assert.Single(FixtureClearance.Find(path, Clamp(z, y + 0.4), null)).Distance, 0.02);
            }

            IEnumerable<int> Lines(double z, double y) => FixtureCheck.Run(path, Clamp(z, y), null).Hits.Select(h => h.Line);

            // A thin bar beside the wire at one height.
            static SimpleFixture Clamp(double z, double y) => new(null, [Block(27, y - 0.1, z - 0.02, 33, y + 0.1, z + 0.02)]);
        }
    }

    [Fact]
    public void A_wire_that_swings_round_a_corner_goes_through_what_is_there()
    {
        // At the corner X55 Y0 the wire stands on the program plane and swings below, 20 mm down on a circle of 3.5 mm outside of it.
        var path = Wire(20, 10, 51);
        double reach = 20 * Math.Tan(10 * Math.PI / 180);
        var swings = Enumerable.Range(0, path.Moves.Count).Where(i => path.Swings(i).Count > 0).ToList();
        foreach (int index in swings)
        {
            var corner = path.Moves[index].End;
            var way = path.Swings(index)[0];
            var middle = ToolpathTimeline.PointAt(way, 0.5);
            Assert.InRange(Vec3.Distance(new(middle.X, middle.Y, 0), new(corner.X, corner.Y, 0)), 0.5 * reach, 1.5 * reach);
            var bolt = new SimpleFixture(null, [Block(middle.X - 0.1, middle.Y - 0.1, 0, middle.X + 0.1, middle.Y + 0.1, 0.1)]);
            Assert.Contains(FixtureCheck.Run(path, bolt, null).Hits, h => h.MoveIndex == index);
        }
    }

    [Fact]
    public void A_round_clamp_is_as_wide_as_it_is()
    {
        var bolt = new SimpleFixture(null, [StockBox.Cylinder(0, 0, 120, 0, 20)]);
        for (int k = 0; k < 24; k++)
        {
            double a = (k + 0.5) * Math.PI / 24;
            string At(double r) => FormattableString.Invariant($"X{r * Math.Cos(a):0.####} Y{r * Math.Sin(a):0.####}");
            Assert.Single(FixtureCheck.Run(Mill($"G0 {At(64.95)} Z50.\nG0 Z5.\nG0 Z50."), bolt, null).Hits.DistinctBy(h => h.Part));
            Assert.Empty(FixtureCheck.Run(Mill($"G0 {At(65)} Z50.\nG0 Z5.\nG0 Z50."), bolt, null).Hits);
        }
    }
}
