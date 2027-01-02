using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// The stock at a place of the program is the same however the simulation got there: in one go, picture by picture, or with a jump back and
/// forth. A program that plays shows what the check of the whole program has seen.
/// </summary>
public class CutInPartsTests
{
    private const int Cells = 260;

    public static TheoryData<string> Samples => new(Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "samples"), "*.nc").Select(f => Path.GetFileName(f)!)
        .Where(f => !f.StartsWith("turn-", StringComparison.Ordinal)).Order(StringComparer.Ordinal));

    /// <summary>The first difference between two stocks, or null.</summary>
    private static string? Difference(Heightmap a, Heightmap b)
    {
        for (int j = 0; j < a.Ny; j++)
        {
            for (int i = 0; i < a.Nx; i++)
            {
                int n = a.LayersOf(i, j, out var one, out var all), m = b.LayersOf(i, j, out var other, out var others);
                if (n != m || (n > 0 && one != other) || !all.SequenceEqual(others) || a.Gap(i, j) != b.Gap(i, j) || a[i, j] != b[i, j] || a.IsKerf(i, j) != b.IsKerf(i, j)
                    || a.OpenedBy(i, j) != b.OpenedBy(i, j))
                    return $"cell {i}, {j}: {string.Join(" ", all.IsEmpty ? [one] : all.ToArray())} is {string.Join(" ", others.IsEmpty ? [other] : others.ToArray())}, of {n} and {m} layers";
            }
        }
        return null;
    }

    private static void Same(Toolpath path, StockBox stock, int cells = Cells)
    {
        var run = MaterialSimulation.Run(path, stock, cells);
        var random = new Random(7);
        int count = path.Moves.Count, near = Math.Max(1, count / 12);

        // Each move in parts, as in the pictures of a program that plays slowly.
        var whole = new MaterialSimulation(path, stock, cells);
        var parts = new MaterialSimulation(path, stock, cells);
        for (int i = 0; i < count; i++)
        {
            for (double at = random.NextDouble() / 2; at < 1; at += 0.02 + random.NextDouble() / 2)
                parts.AdvanceTo(i, at);
            parts.AdvanceTo(i, 1, random.NextDouble());
            parts.AdvanceTo(i, 1);
            if (i % near != 0 && i != count - 1)
                continue;
            whole.AdvanceTo(i, 1);
            Assert.True(Difference(whole.Current, parts.Current) is not { } bad, $"in parts, move {i} of {count}, line {path.Moves[i].Line + 1}: {Difference(whole.Current, parts.Current)}");
        }
        Assert.True(Difference(run.Result, parts.Current) is null, $"at the end: {Difference(run.Result, parts.Current)}");

        // Jumps, with the states of the run.
        var jumps = new MaterialSimulation(path, stock, cells);
        jumps.UseStatesOf(run);
        for (int k = 0; k < 12; k++)
        {
            int i = random.Next(count);
            jumps.AdvanceTo(random.Next(count), random.NextDouble());
            jumps.AdvanceTo(i, random.NextDouble());
            jumps.AdvanceTo(i, 1);
            var straight = new MaterialSimulation(path, stock, cells);
            while (!straight.AdvanceTo(i, 1, atMost: TimeSpan.Zero))
            {
            }
            Assert.True(Difference(straight.Current, jumps.Current) is null, $"after a jump, move {i} of {count}, line {path.Moves[i].Line + 1}: {Difference(straight.Current, jumps.Current)}");
        }
    }

    /// <summary>The wall over a T-slot has the colour of the operation that opened it, also when the cutter goes down in several pictures.</summary>
    [Theory]
    [InlineData("G0 X20 Y30\nG0 Z-12\nG1 X80 F300")]
    [InlineData("G0 X50 Y30\nG1 Z-16 F300\nX70\nZ5")]
    public void A_wall_over_a_T_slot_belongs_to_the_same_operation(string moves)
    {
        var path = Interpreter.Run("(CUTSIGHT STOCK X0 Y0 Z-20 X100 Y60 Z0)\n(CUTSIGHT T1 D20 FL30 SO40)\n(CUTSIGHT T2 FORM D18 L4 D8 L30 FL4 SO34)\nG21 G90\nT1 M6\nG0 X-20 Y30 Z5\nG0 Z-10\nG1 X120 F500\nG0 Z50\n"
            + $"T2 M6\n{moves}\nG0 Z50\nM30");
        Same(path, StockBox.Automatic(path)!);
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void A_sample_leaves_the_same_stock_however_it_is_played(string file)
    {
        var (dialect, machine) = ControlCatalog.All[ControlCatalog.Auto];
        var path = Interpreter.Run(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", file)), new InterpreterOptions { Dialect = dialect, Machine = machine });
        Same(path, StockBox.Automatic(path, false)!);
    }

    /// <summary>Every shape of tool on slopes, arcs and helices, upright and leaning, feeding and at rapid.</summary>
    [Theory]
    [InlineData("flat", "D10")]
    [InlineData("ball", "BALL D10")]
    [InlineData("bull nose", "D10 R2")]
    [InlineData("drill", "DRILL D8.5 A118")]
    [InlineData("chamfer", "FORM D1/11 L5 D11 L20")]
    [InlineData("T-slot", "FORM D14 L5 D8 L30")]
    [InlineData("dovetail", "FORM D14/8 L5 D7 L30")]
    public void Every_tool_leaves_the_same_stock_in_parts(string name, string tool)
    {
        foreach (string plane in new[] { "", "G68.2 X30. Y30. Z0. I0. J35. K0.\nG53.1", "G68.2 X30. Y30. Z0. I90. J62. K0.\nG53.1", "G68.2 X30. Y30. Z0. I30. J90. K0.\nG53.1" })
        {
            var path = Interpreter.Run($"""
                %
                O1 ({name})
                (CUTSIGHT T1 {tool} FL40 SO50)
                G21 G17 G90 G54 G80 G40 G49
                T1 M6
                S3000 M3
                {plane}
                G0 X-25. Y-20. Z60.
                G1 Z-3.3 F500
                X20. Y-8. Z-7.1
                X21.3 Y9.7 Z-2.2
                G2 X-3. Y12. R16. Z-6.4
                G3 X-14. Y1. I-4. J-9.
                G1 X-14. Y1. Z-9.
                G18 G2 X8. Z-9. R14.
                G17 G1 Z-9.8 Y4.
                G0 X-22. Y17. Z1.
                G0 Z60.
                M30
                %
                """);
            Assert.True(plane == "" == path.Moves.All(m => m.Frame is null), "no plane");
            Same(path, new StockBox(new Vec3(-10, -10, -40), new Vec3(60, 60, 0)), 330);
        }
    }

    /// <summary>One move cut in two halves, on coarse and fine grids: the edges of an arc fall on other cells each time.</summary>
    [Theory]
    [InlineData("G1 X50. Y20. Z-1.")]
    [InlineData("G1 X50. Y20. Z-7.02")]
    [InlineData("G1 X41.3 Y33.7 Z-7.02")]
    [InlineData("G3 X45. Y20. Z-1. I15. J0.")]
    [InlineData("G3 X45. Y20. Z-7.02 I15. J0.")]
    public void Two_halves_are_a_whole(string move)
    {
        foreach (string tool in new[] { "D6", "BALL D6", "D6 R1", "DRILL D6 A118" })
        {
            var path = Interpreter.Run($"%\nO1\n(CUTSIGHT T1 {tool} FL20 SO50)\nG21 G17 G90 G54\nT1 M6\nS3000 M3\nG0 X15. Y20. Z5.\nG1 Z-1. F300\n{move}\nM30\n%");
            var stock = new StockBox(new Vec3(0, 0, -40), new Vec3(60, 40, 0));
            int last = path.Moves.Count - 1;
            foreach (int cells in new[] { 240, 480, 800 })
            {
                var (whole, parts) = (new MaterialSimulation(path, stock, cells), new MaterialSimulation(path, stock, cells));
                whole.AdvanceTo(last, 1);
                parts.AdvanceTo(last, 0.5);
                parts.AdvanceTo(last, 1);
                Assert.True(Difference(whole.Current, parts.Current) is not { } bad, $"{tool}, {cells} cells: {Difference(whole.Current, parts.Current)}");
            }
        }
    }

    /// <summary>
    /// Rapids down onto a slope that was just cut: as far as the slope nothing is told, 0.1 mm farther it is a rapid into material. With too much
    /// taken off the slope, some of these would stay hidden.
    /// </summary>
    [Theory]
    [InlineData("D6")]
    [InlineData("BALL D6")]
    [InlineData("D6 R1")]
    public void A_rapid_just_into_a_slope_is_told(string tool)
    {
        foreach (string plane in new[] { "", "G68.2 X30. Y20. Z0. I0. J30. K0.\nG53.1" })
        {
            foreach (var (under, told) in new[] { (0.0, false), (0.1, true) })
            {
                foreach (double x in new[] { -10, -7.3, -4.6, -1.9, 0.8, 3.5, 6.2, 8.9 })
                {
                    var path = Interpreter.Run(FormattableString.Invariant($"""
                        %
                        O1
                        (CUTSIGHT T1 {tool} FL30 SO50)
                        G21 G17 G90 G54 G80 G40 G49
                        T1 M6
                        S3000 M3
                        {plane}
                        G0 X-12. Y0. Z60.
                        G1 Z-16. F300
                        X12. Z-18.4
                        Z60.
                        G0 X{x:0.0##}
                        Z{-17.2 - 0.1 * x - under:0.0###}
                        G0 Z60.
                        M30
                        %
                        """));
                    var run = MaterialSimulation.Run(path, new StockBox(new Vec3(-30, -30, -40), new Vec3(60, 60, 0)), 200);
                    Assert.True(told == run.Collisions.Any(c => c.Kind == CollisionKind.Rapid), $"X{x}, {under} mm under the slope{(plane == "" ? "" : ", leaning")}: {string.Join(", ", run.Collisions)}");
                }
            }
        }
    }

    [Theory]
    [InlineData("turn-shaft-fanuc.nc")]
    [InlineData("turn-two-spindles-fanuc.nc")]
    [InlineData("turn-driven-tools-fanuc.nc")]
    public void A_turned_part_is_the_same_too(string file)
    {
        var (dialect, machine) = ControlCatalog.All[ControlCatalog.Auto];
        var path = Interpreter.Run(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", file)), new InterpreterOptions { Dialect = dialect, Machine = machine });
        var bar = StockBox.Automatic(path, false)!;
        var (whole, parts) = (new TurnedSimulation(path, bar), new TurnedSimulation(path, bar));
        var random = new Random(3);
        for (int i = 0; i < path.Moves.Count; i++)
        {
            for (double at = random.NextDouble() / 2; at < 1; at += 0.02 + random.NextDouble() / 2)
                parts.AdvanceTo(i, at);
            parts.AdvanceTo(i, 1);
            whole.AdvanceTo(i, 1);
            for (int slice = 0; slice < whole.Current.Slices; slice++)
            {
                var (a, b) = (whole.Current.RingsOf(slice), parts.Current.RingsOf(slice));
                Assert.True(a.Count == b.Count && a.Zip(b).All(r => Math.Abs(r.First.Inner - r.Second.Inner) < 1e-5 && Math.Abs(r.First.Outer - r.Second.Outer) < 1e-5),
                    $"move {i}, line {path.Moves[i].Line + 1}, Z{whole.Current.ZOf(slice):0.###}: {string.Join(" ", a)} is {string.Join(" ", b)}");
            }
        }
        Assert.Equal(whole.Current.Volume, parts.Current.Volume, whole.Current.Volume * 1e-5);
    }
}
