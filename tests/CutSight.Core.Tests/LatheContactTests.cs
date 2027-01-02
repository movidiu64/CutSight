using CutSight.Core.Analysis;
using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>What the tools of a lathe run into, and what they do not: threads, bars in a bore, parts that were cut off. The geometry is invented.</summary>
public class LatheContactTests
{
    private static (Toolpath Path, TurnedRun Run) Cut(string program, Dialect? dialect = null)
    {
        var path = Interpreter.Run(program, new InterpreterOptions { Dialect = dialect ?? Dialect.FanucLathe });
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return (path, TurnedSimulation.Run(path, StockBox.Automatic(path) ?? throw new Xunit.Sdk.XunitException("no stock")));
    }

    private static IEnumerable<Collision> Errors((Toolpath Path, TurnedRun Run) cut) => cut.Run.Collisions.Where(c => c.SeverityIn(cut.Path) == DiagnosticSeverity.Error);

    // ---------------------------------------------------------------- the tip that nobody gives

    private const string Turned = "(CUTSIGHT STOCK D60 Z-80 Z0)\n{0}T0101 (CNMG120408)\nG97 S1000 M03 G99\n";

    [Theory]
    [InlineData("G00 X66. Z4.\nG42 G01 X62. Z2. F0.5\nG71 U3. R1.\nG71 P10 Q20 U0.4 W0.1 F0.25\nN10 G00 X20.\nG01 Z-10. F0.1\nX40. Z-20.\nZ-30.\nN20 X62.\nG40 G00 X100. Z50.\nM30\n")]
    [InlineData("G00 X64. Z4.\nG41 G01 Z0. F0.2\nX-2.\nG40 G00 Z3.\nM30\n")]
    [InlineData("G00 X44. Z4.\nG42 G01 X40. Z2. F0.2\nZ-20.\nX30. Z-30.\nZ-35.\nX62.\nG40 G00 X100. Z50.\nM30\n")]
    public void The_way_in_does_not_say_how_the_tip_points(string program)
    {
        var (guessed, given) = (Cut(string.Format(Turned, "") + program), Cut(string.Format(Turned, "(CUTSIGHT T1 CNMG120408 TIP3)\n") + program));
        Assert.Contains(guessed.Path.Diagnostics, d => d.Message.Contains("3 is assumed", StringComparison.Ordinal));
        Assert.Equal(given.Path.Moves.Select(m => m.End), guessed.Path.Moves.Select(m => m.End));
        Assert.Equal(given.Run.Result.Volume, guessed.Run.Result.Volume, 1e-6);
    }

    [Theory]
    [InlineData("G00 X44. Z-32.\nG41 G01 X30. Z-30. F0.2\nZ-10.\nX44.\nG40 G00 X60.\n", 4)] // from the chuck outwards, up a shoulder behind
    [InlineData("G00 X18. Z4.\nG41 G01 X30. Z2. F0.2\nZ-20.\nX18.\nG40 G00 Z50.\n", 2)]
    public void The_cut_says_how_the_tip_points(string program, int tip)
    {
        var path = Interpreter.Run("T0101 (CNMG120408)\nG97 S1000 M03 G99\n" + program, new InterpreterOptions { Dialect = Dialect.FanucLathe });
        Assert.Contains(path.Diagnostics, d => d.Message.Contains($"{tip} is assumed", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("(CUTSIGHT T1 INSERT 80DEG R0.8 TIP2)\nT0101\n")]
    [InlineData("G10 P10001 R0.8 Q2\nT0101 (CNMG120408)\n")]
    [InlineData("T0101 (CNMG120408)\n")]
    public void A_tool_with_an_inside_tip_is_held_by_a_bar(string tool)
    {
        var cut = Cut("(CUTSIGHT STOCK D60 B30 Z-60 Z0)\n" + tool + "G97 S1000 M03 G99\nG00 X28. Z4.\nG41 G01 X36. F.2\nZ-20.\nX28.\nG40 G00 Z50.\nM30\n");
        Assert.Empty(cut.Run.Collisions);
        Assert.Equal(2, cut.Path.Tools[1].Turning!.Tip);
        Assert.True(TurningOutline.IsBar(cut.Path.Tools[1].Turning!));
        // A square holder that is named stays one.
        Assert.False(TurningOutline.IsBar(TurningTool.FromComment("CNMG120408 PCLNR2525M12 TIP2")!));
    }

    // ---------------------------------------------------------------- threads

    private const string Thread = "(CUTSIGHT STOCK D30 Z-60 Z0)\n(CUTSIGHT T3 THREAD 60DEG)\nT0303\nG97 S1000 M03 G99\nG00 X34. Z4.\n";

    [Theory]
    [InlineData("G01 X29. F1.\nG32 Z-18. F2.\nG00 X34.\n")]
    [InlineData("G01 X29. F1.\nG32 Z-17. F2.\nG00 X34.\n")]
    [InlineData("G01 X29. F1.\nG32 Z-17.3 F2.\nG00 X34.\n")]
    [InlineData("G76 P010060 Q50 R0.03\nG76 X27.55 Z-25. P1227 Q300 F2.\nG00 X50.\n")]
    public void The_way_out_of_a_thread_is_clear_wherever_it_ends(string program) => Assert.Empty(Cut(Thread + program + "M30\n").Run.Collisions);

    [Fact]
    public void A_way_out_of_a_thread_through_the_part_is_told() =>
        Assert.NotEmpty(Errors(Cut(Thread + "G01 X29. F1.\nG32 Z-17. F2.\nG00 X34. Z-30.\nM30\n")));

    private const string Shoulder = "(CUTSIGHT STOCK D50 Z-60 Z0)\n(CUTSIGHT T1 CNMG120408 TIP3)\n(CUTSIGHT T2 GROOVE W3 R0.2)\n(CUTSIGHT T3 THREAD {0}60DEG)\nT101\nG97 S1000 M03 G99\nG00 X52. Z2.\n" +
        "G90 X44. Z-30. F0.2\nX38.\nX34.\nX30.\nG00 X100. Z50.\nT202\nG00 X54. Z-30.\nG01 X26.6 F0.1\nG00 X54.\nG00 X54. Z-28.\nG01 X26.6 F0.1\nG00 X54.\nG00 X100. Z50.\nT303\nG00 X33. Z6. M24\n" +
        "G76 X27.55 Z{1} K1.227 D0.3 A60 F2.\nG00 X100. Z50.\nM30\n";

    [Fact]
    public void A_threading_insert_is_as_wide_as_the_usual_ones()
    {
        // 2.5 mm from the shoulder: clear, and the shoulder keeps its corner.
        var cut = Cut(string.Format(Shoulder, "", "-27.5"), Dialect.HaasLathe);
        Assert.DoesNotContain(cut.Run.Collisions, c => c.Tool == 3);
        Assert.Equal(25, cut.Run.Result.RingsOf(cut.Run.Result.SliceAt(-30.1))[^1].Outer, 0.001);
        // 1.2 mm from it only an assumed width says that it touches, and an insert of size 11 is narrower.
        var near = Cut(string.Format(Shoulder, "", "-28.8"), Dialect.HaasLathe);
        Assert.Contains(near.Run.Collisions, c => c.Tool == 3 && c.Assumed);
        Assert.DoesNotContain(Errors(near), c => c.Tool == 3);
        Assert.DoesNotContain(Cut(string.Format(Shoulder, "11ER ", "-28.8"), Dialect.HaasLathe).Run.Collisions, c => c.Tool == 3);
    }

    [Theory]
    [InlineData("THREAD 60DEG", 2, 1.7)]
    [InlineData("THREAD 60DEG", 4, 2.5)]
    [InlineData("THREAD 60DEG", 6, 3.1)]
    [InlineData("THREAD 60DEG", 8, 4)]
    [InlineData("11IR AG60", 1, 0.9)]
    [InlineData("22ER N60", 1, 2.5)]
    public void The_size_of_a_threading_insert_is_read_or_follows_the_lead(string text, double lead, double reach)
    {
        var tool = TurningTool.FromComment(text)! with { ThreadLead = lead };
        var insert = TurningOutline.Insert(tool);
        Assert.Equal((-reach, reach), (insert.Min(p => p.Z), insert.Max(p => p.Z)));
        Assert.Equal(tool.Edge, TurningTool.FromComment(tool.ToComment(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture)))!.Edge);
    }

    private const string InBore = "(CUTSIGHT STOCK D60 B23 Z-60 Z0)\n(CUTSIGHT T3 ID THREAD 60DEG {0} SO50)\nT0303\nG97 S1000 M03 G99\nG00 X21. Z4.\nG92 X24. Z-20. F1.5\nG00 Z50.\nM30\n";

    [Theory]
    [InlineData("SH16")]
    [InlineData("SH16 WF10")]
    public void The_bar_of_a_threading_tool_goes_into_a_bore_that_is_wider(string size) => Assert.Empty(Cut(string.Format(InBore, size)).Run.Collisions);

    [Fact]
    public void A_bar_that_is_thicker_than_the_bore_is_told() => Assert.NotEmpty(Errors(Cut(string.Format(InBore, "SH25"))));

    [Theory]
    [InlineData("ID THREAD 60DEG SH16 SO50", 3.2, 19.2)]
    [InlineData("ID THREAD 60DEG SH16 SO50 WF10", 2, 18)]
    [InlineData("ID GROOVE W2 TIP2 SH16 SO50 WF10", 2, 18)]
    public void A_bar_stands_where_WF_says_and_not_ahead_of_the_insert(string text, double near, double far)
    {
        var tool = TurningTool.FromComment(text)!;
        var (bar, insert) = (TurningOutline.Shank(tool), TurningOutline.Insert(tool));
        Assert.Equal((-far, -near), (Math.Round(bar.Min(p => p.R), 6), Math.Round(bar.Max(p => p.R), 6)));
        Assert.True(bar.Min(p => p.Z) >= insert.Min(p => p.Z) - 1e-9);
        Assert.Equal(50, bar.Max(p => p.Z), 1e-9);
    }

    [Fact]
    public void An_insert_that_does_not_fit_into_the_bore_is_told()
    {
        string Program(string insert) => $"(CUTSIGHT STOCK D40 B8 Z-40 Z0)\n(CUTSIGHT T1 ID {insert})\nT0101\nG97 S1000 M03 G99\nG00 X8.4 Z2.\nG01 Z-10. F0.1\nX7.\nG00 Z50.\nM30\n";
        Assert.Contains(Cut(Program("CCMT09T304")).Run.Collisions, c => c is { Kind: CollisionKind.Shank, Assumed: true, Tool: 1 });
        Assert.Empty(Cut(Program("CCMT060204")).Run.Collisions);
    }

    // ---------------------------------------------------------------- a part that was cut off

    private const string TwoParts = "(CUTSIGHT STOCK D40 Z-200 Z0)\n(CUTSIGHT T1 CNMG120408 TIP3)\n(CUTSIGHT T3 GROOVE W3)\n#1=0\nWHILE[#1LT2]DO1\nG52 Z[-#1*35.]\nT0101\nG97 S1000 M03 G99\n" +
        "G00 X44. Z2.\nG01 Z0. F0.2\nG01 X-1.6\nG00 X44. Z1.\nG01 X36.\nZ-32.\nX44.\nG00 X100. Z50.\nT0303\nG00 X44. Z-33.\nG01 X-1. F0.1\nG00 X44.\nG00 X100. Z50.\n#1=#1+1\nEND1\nM30\n";

    [Fact]
    public void The_part_that_was_cut_off_is_gone_for_the_next_tool()
    {
        var cut = Cut(TwoParts);
        Assert.Empty(cut.Run.Collisions);
        Assert.Contains(TurningCheck.Find(cut.Run), d => d.Severity == DiagnosticSeverity.Info && d.Message.Contains("cut off", StringComparison.Ordinal));
        // The second one is still there when the program ends, the first is not.
        Assert.NotEmpty(cut.Run.Result.RingsOf(cut.Run.Result.SliceAt(-50)));
        Assert.Empty(cut.Run.Result.RingsOf(cut.Run.Result.SliceAt(-15)));
        // The same at any place of the run, also when it is gone back to.
        var simulation = new TurnedSimulation(cut.Path, cut.Run.Bar);
        simulation.AdvanceTo(cut.Path.Moves.Count, 0);
        int second = Enumerable.Range(1, cut.Path.Moves.Count - 1).First(i => cut.Path.Moves[i] is { Tool: 1 } && cut.Path.Moves[i - 1].Tool == 3);
        simulation.AdvanceTo(second, 0);
        Assert.NotEmpty(simulation.Current.RingsOf(simulation.Current.SliceAt(-15)));
        simulation.AdvanceTo(second, 0.5);
        Assert.Empty(simulation.Current.RingsOf(simulation.Current.SliceAt(-15)));
        Assert.NotEmpty(simulation.Current.RingsOf(simulation.Current.SliceAt(-50)));
    }

    [Fact]
    public void A_stop_may_come_to_the_middle_after_the_part_is_cut_off()
    {
        var cut = Cut("(CUTSIGHT STOCK D40 Z-100 Z0)\n(CUTSIGHT T3 GROOVE W3)\n(CUTSIGHT T9 INSERT 80DEG R0.8)\nT303\nG97 S1000 M03 G99\nG00 X44. Z-33.\nG01 X-1. F0.1\nG00 X44.\nG53 X0.\nG53 Z0.\n" +
            "T909\nG00 X0. Z-28.\nG01 G98 Z-29.9 F500.\nM05\nG04 P1.\nG00 Z2.\nG53 X0.\nM30\n", Dialect.HaasLathe);
        Assert.Empty(cut.Run.Collisions);
    }
}
