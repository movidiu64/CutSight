using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// Codes of a lathe beside each other: calls inside the figure of G70–G73, offsets and relief as Haas writes them, and what stays in force after a
/// cycle (Fanuc B-64604EN-1/01, Haas Lathe 2025). The geometry is invented; points are (Z, X as a radius).
/// </summary>
public class LatheCodesTests
{
    private static Toolpath Run(string program, Dialect? dialect = null) => Interpreter.Run(program, new InterpreterOptions { Dialect = dialect ?? Dialect.FanucLathe });

    private static (double Z, double R) At(Vec3 p) => (Math.Round(p.Z, 4) + 0.0, Math.Round(p.X, 4) + 0.0);

    private static List<(MoveKind, double, double)> Moves(Toolpath path, int from = 0) => [.. path.Moves.Skip(from).Select(m => (m.Kind, At(m.End).Z, At(m.End).R))];

    private static IEnumerable<Diagnostic> Troubles(Toolpath path) => path.Diagnostics.Where(d => d.Severity != DiagnosticSeverity.Info);

    private const string HaasStart = "T101 (CNMG120408)\nG97 S1000 M03 G99\nG00 X62. Z2.\n";
    private const string HaasFigure = "G71 P10 Q20 U0.4 W0.1 D4. F0.25\nN10 G00 X20.\n{0}N20 X62.\nG70 P10 Q20\nG00 X100. Z50.\nM30\n{1}";

    [Fact]
    public void A_subprogram_in_the_figure_of_a_Haas_is_a_part_of_it()
    {
        const string steps = "G01 Z-10. F0.1\nX30.\nZ-20.\nX40.\nZ-30.\n";
        var plain = Run(HaasStart + string.Format(HaasFigure, steps, ""), Dialect.HaasLathe);
        var called = Run(HaasStart + string.Format(HaasFigure, "M97 P500\n", "N500 " + steps + "M99\n"), Dialect.HaasLathe);
        var outside = Run(HaasStart + string.Format(HaasFigure, "M98 P700\n", "O700\n" + steps + "M99\n"), Dialect.HaasLathe);
        var twice = Run(HaasStart + string.Format(HaasFigure, "G01 Z-10. F0.1\nM97 P500 L2\n", "N500 G01 U10.\nW-10.\nM99\n"), Dialect.HaasLathe);
        Assert.Empty(Troubles(plain));
        Assert.Contains(Moves(plain), m => m is (MoveKind.Linear, -30, 20));
        foreach (var path in new[] { called, outside, twice })
        {
            Assert.Empty(Troubles(path));
            Assert.Equal(Moves(plain), Moves(path));
        }
    }

    [Fact]
    public void The_last_block_of_the_figure_with_a_call_is_told()
    {
        var path = Run(HaasStart + "G71 P10 Q20 U0. W0. D4. F0.25\nN10 G00 X20.\nG01 Z-10. F0.1\nX62.\nN20 M97 P500\nM30\nN500 Z-30.\nM99\n", Dialect.HaasLathe);
        Assert.Contains(Troubles(path), d => d.Line == 7 && d.Message.Contains("M97", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("M98 P100", "M98")]
    [InlineData("G65 P100 A5.", "G65")]
    public void A_call_in_the_figure_stops_a_Fanuc(string call, string code)
    {
        const string start = "T0101 (CNMG120408)\nG97 S1000 M03 G99\nG00 X62. Z2.\nG71 U4. R1.\n";
        string program = start + "G71 P10 Q20 U0.4 W0.1 F0.25\nN10 G00 X20.\nG01 Z-10. F0.1\n" + call + "\nN20 X62.\nG70 P10 Q20\nG00 X100. Z50.\nM30\nO100\nG01 X40.\nZ-35.\nM99\n";
        var path = Run(program);
        var errors = path.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Equal(2, errors.Count); // one of G71, one of G70
        Assert.All(errors, e => Assert.True(e.Line == 7 && e.Message.StartsWith(code, StringComparison.Ordinal)));
        // Neither the roughing nor the finishing is drawn with a figure that is not the one of the program.
        Assert.DoesNotContain(path.Moves, m => !m.IsRapid);
        Assert.Equal((50, 50), At(path.Moves[^1].End));
    }

    [Fact]
    public void The_offsets_of_a_Haas_take_the_radius_and_the_tip_of_G10()
    {
        string Program(string offsets) => offsets + "T101 (CNMG120408)\nG97 S1000 M03 G99\nG00 X44. Z2.\nG42 G01 X40. F0.2\nZ-20.\nX50.\nG40 G00 X60.\nM30\n";
        var path = Run(Program("G10 L10 P1 R0.4 Q3\nG10 L11 P1 R0.05\n"), Dialect.HaasLathe);
        Assert.Empty(Troubles(path));
        Assert.DoesNotContain(path.Diagnostics, d => d.Message.Contains("assumed", StringComparison.Ordinal));
        Assert.Equal(0.45, path.Moves.Max(m => m.CompensationRadius), 6);
        Assert.Equal(3, path.Moves[^2].Turning!.Tip);
        // L1 is the wear too, also of a radius that only the comment says.
        Assert.Equal(0.85, Run(Program("G10 L1 P1 R0.05 Q3\n"), Dialect.HaasLathe).Moves.Max(m => m.CompensationRadius), 6);
    }

    [Theory]
    [InlineData("G75 X40. Z-30. I30. K5. {0} F0.1", "X62. Z-20.")]
    [InlineData("G74 X40. Z-20. I5. K30. {0} F0.1", "X50. Z2.")]
    public void D_of_a_Haas_is_the_relief_of_G74_and_G75(string cycle, string start)
    {
        string Program(string relief) => $"T101 (GROOVE W3)\nG97 S1000 M03 G99\nG00 {start}\n{string.Format(cycle, relief)}\nM30\n";
        var (with, without) = (Run(Program("D0.5"), Dialect.HaasLathe), Run(Program(""), Dialect.HaasLathe));
        Assert.Equal(Moves(Run(Program("R0.5"), Dialect.HaasLathe)), Moves(with));
        Assert.NotEqual(Moves(without), Moves(with));
    }

    [Fact]
    public void The_roughing_has_the_kind_of_feed_it_was_called_with()
    {
        var path = Run("T0101 (CNMG120408)\nG97 S1000 M03 G99\nG00 X62. Z2.\nG71 U5. R1.\nG71 P10 Q20 U0. W0. F0.25\nN10 G00 X20.\nG01 Z-10. F0.1\nN20 G98 G01 X62. F100.\nG00 X100.\nM30\n");
        Assert.Empty(Troubles(path));
        Assert.All(path.Moves.Where(m => !m.IsRapid), m => Assert.Equal(250, m.Feed, 6));
    }

    [Theory]
    [InlineData("G50 S1800")]
    [InlineData("G28 U0 W0\nG00 X62. Z2.")]
    public void The_cone_of_a_cycle_goes_with_its_other_values(string between)
    {
        var path = Run($"T0101 (CNMG120408)\nG97 S1000 M03 G99\nG00 X62. Z2.\nG90 X50. Z-30. R-5. F0.2\n{between}\nG90 X46. Z-30.\nG00 X62.\nM30\n");
        var cut = path.Moves.Last(m => !m.IsRapid && Math.Abs(m.End.Z + 30) < 1e-6 && Math.Abs(m.End.X - 23) < 1e-6);
        Assert.Equal(23, cut.Start.X, 6);
    }

    [Fact]
    public void The_limit_of_G96_may_come_before_the_cut()
    {
        const string limit = "G96 without a limit";
        Assert.DoesNotContain(Run("T0101 (CNMG120408)\nG96 S200 M03 G99\nG50 S1500\nG00 X62. Z2.\nG01 X20. F0.2\nM30\n").Diagnostics, d => d.Message.Contains(limit, StringComparison.Ordinal));
        Assert.Contains(Run("T0101 (CNMG120408)\nG96 S200 M03 G99\nG00 X62. Z2.\nG01 X20. F0.2\nG50 S1500\nM30\n").Diagnostics, d => d.Line == 1 && d.Message.Contains(limit, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("(CUTSIGHT STOCK D100 Z-80 Z0)\n", "#1=90.\n")]
    [InlineData("", "#1=100.\n")]
    public void Home_is_outside_a_part_that_is_written_with_variables(string stock, string variable)
    {
        var path = Run(stock + variable + "T0101 (CNMG120408)\nG97 S1000 M03 G99\nG00 X[#1+4.] Z2.\nG01 X[#1] F0.2\nZ-30.\nU20.\nG28 U0\nG28 W0\nM30\n");
        var home = path.Moves[^1];
        Assert.True(home.Start.X >= 75, $"home at X{2 * home.Start.X}");
        var bar = StockBox.Cylinder(0, 0, 100, -80, 0);
        Assert.Empty(TurnedSimulation.Run(path, bar).Collisions);
    }
}
