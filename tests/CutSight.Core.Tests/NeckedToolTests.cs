using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>A neck that is thinner than the cutter: it has room beside what the flutes have cut, and none in what they never reach.</summary>
public class NeckedToolTests
{
    private const string Necked = "D10 FL10 SH8 SO55 HOLDER D30 L50";

    private static StockRun Cut(string tool, string moves, int cells = 400)
    {
        var (dialect, machine) = ControlCatalog.All["linuxcnc"];
        var path = Interpreter.Run($"(CUTSIGHT STOCK X0 Y0 Z-40 X100 Y80 Z0)\n(CUTSIGHT T1 {tool})\nG21 G90 G17\nT1 M6\n{moves}\nG0 Z50\nM30\n", new InterpreterOptions { Dialect = dialect, Machine = machine });
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return MaterialSimulation.Run(path, StockBox.Automatic(path)!, cells);
    }

    private static string InLines(double from, double to, double step, Func<double, string> line) =>
        string.Join("\n", Enumerable.Range(1, (int)Math.Round((to - from) / step)).Select(k => line(from + k * step)));

    public static TheoryData<string, double> TooDeep => new()
    {
        { "G0 X-10 Y20 Z50\nG0 Z-30\nG1 X50 F200", 20 },
        { "G0 X-10 Y40 Z50\nG0 Z-30\nG1 X0 F200\n" + InLines(0, 12, 1, x => $"X{x}"), 20 },
        { "G0 X-10 Y40 Z50\nG0 Z-30\nG1 X0 F200\n" + InLines(0, 12, 0.25, x => FormattableString.Invariant($"X{x}")), 20 },
        { "G0 X-20 Y60 Z50\nG0 Z-30\nG2 X20 Y60 I20 J0 F200", 20 },
        { "G0 X10 Y40 Z50\nG0 Z2\nG1 X60 Z-30 F300", 20 },
        { "G0 X50 Y40 Z50\nG0 Z2\nG2 X50 Y40 Z-8 I10 J0 F300\nG2 X50 Y40 Z-18 I10 J0\nG2 X50 Y40 Z-28 I10 J0", 0 },
    };

    [Theory]
    [MemberData(nameof(TooDeep))]
    public void A_neck_in_what_the_flutes_never_reach_is_told(string moves, double depth)
    {
        foreach (int cells in new[] { 200, 400, 730 })
        {
            var hits = Cut(Necked, moves, cells).Collisions;
            if (depth == 0)
                Assert.Empty(hits);
            else
                Assert.True(hits.Count > 0 && hits.All(h => h.Kind == CollisionKind.Shank) && Math.Abs(hits.Max(h => h.Depth) - depth) < 0.5, $"{cells}: {string.Join("; ", hits)}");
        }
    }

    [Theory]
    [InlineData("G0 X50 Y40 Z50\nG0 Z2\nG1 Z-30 F200")]
    [InlineData("G0 X50 Y40 Z50\nG0 Z2\nG1 Z-9.5 F200\nZ-18\nZ-30")]
    public void In_the_hole_that_its_own_flutes_have_cut_a_neck_is_clear(string moves)
    {
        Assert.Empty(Cut("D20 FL10 SH12 SO60 HOLDER D30 L50", moves).Collisions);
        // One as thick as the cutter rubs all along.
        Assert.Contains(Cut("D20 FL10 SO60 HOLDER D30 L50", moves).Collisions, c => c.Kind == CollisionKind.Shank);
    }

    [Fact]
    public void A_neck_that_plunges_out_of_a_cut_deeper_than_the_flutes_is_told()
    {
        // The plunge ends 15 deep with a head of 5: clear. The neck then goes sideways in the 10 over it.
        var hit = Assert.Single(Cut("D10 FL5 SH8 SO55", "G0 X50 Y40 Z50\nG0 Z2\nG1 Z-15 F200\nX52").Collisions);
        Assert.Equal((CollisionKind.Shank, 7), (hit.Kind, hit.Line));
        Assert.Equal(10, hit.Depth, 0.1);
    }

    /// <summary>A finishing pass takes less from the side than the neck is thinner, up and down a wall: nothing stands where the neck goes.</summary>
    [Fact]
    public void Up_and_down_a_wall_with_a_neck_is_clear()
    {
        string pass = string.Join("\n", Enumerable.Range(0, 8).Select(k => FormattableString.Invariant($"G1 Y{20 + 4 * k}\nG1 Z{(k % 2 == 0 ? 1 : -30)}")));
        Assert.Empty(Cut("D10 BALL FL10 SH8 SO55", $"G0 X-4.5 Y-10 Z50\nG0 Z-30\nG1 Y16 F500\n{pass}").Collisions);
        // Once more beside it, before the flutes have been there.
        Assert.Contains(Cut("D10 BALL FL10 SH8 SO55", "G0 X-4.5 Y-10 Z50\nG0 Z-30\nG1 Y60 F500\nX-3.8\nY20").Collisions, c => c is { Kind: CollisionKind.Shank, Depth: > 15 });
    }

    /// <summary>What was seen before an edit counts for the run that goes on from there.</summary>
    [Fact]
    public void A_run_that_goes_on_after_an_edit_tells_the_same()
    {
        string start = "G0 X-10 Y40 Z50\nG0 Z-30\nG1 X0 F200\n" + InLines(0, 1, 0.05, x => FormattableString.Invariant($"X{x}"));
        foreach (string end in new[] { "G1 X1.5", "G1 X0.8\nX1.5" })
        {
            var before = Cut(Necked, start + "\nG1 Y40.1");
            var path = before.Toolpath;
            var whole = Cut(Necked, start + "\n" + end);
            var after = MaterialSimulation.Run(whole.Toolpath, before.Stock, 400, default, before);
            Assert.True(after.ReusedMoves > 0);
            Assert.Equal(whole.Collisions, after.Collisions);
            Assert.NotEmpty(whole.Collisions);
        }
    }

    [Theory]
    [InlineData("G0 X0 Y0 Z2\nG1 Z-30 F200", false)]
    [InlineData("G0 X-70 Y0 Z2\nG0 Z-30\nG1 X0 F200", true)]
    public void A_tool_that_leans_is_held_to_the_same(string moves, bool told)
    {
        var (dialect, machine) = ControlCatalog.All["fanuc"];
        var path = Interpreter.Run($"(CUTSIGHT STOCK X-50 Y-40 Z-50 X50 Y40 Z0)\n(CUTSIGHT T1 D20 FL10 SH12 SO60)\nG21 G90 G17\nT1 M6\nG0 Z80.\nG68.2 X0 Y0 Z0 I0 J20. K0\nG53.1\n{moves}\nG0 Z80.\nG69\nM30\n",
            new InterpreterOptions { Dialect = dialect, Machine = machine });
        var hits = MaterialSimulation.Run(path, StockBox.Automatic(path)!, 300).Collisions;
        Assert.Equal(told, hits.Any(h => h.Kind == CollisionKind.Shank));
    }
}
