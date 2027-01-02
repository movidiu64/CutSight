using CutSight.Core.Analysis;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.Core.Tests;

/// <summary>Wire: what is in force when a block runs - threaded or not, with power or not, the modes, the lean.</summary>
public class WireStateTests
{
    private static Toolpath Run(string program, string control = "sodick-wire")
    {
        var (dialect, machine) = ControlCatalog.All[control];
        return Interpreter.Run(program.Replace("; ", ";\n"), new InterpreterOptions { Dialect = dialect, Machine = machine, WireDiameter = 0.25 });
    }

    private static List<Diagnostic> Said(Toolpath path) => [.. path.Diagnostics.Where(d => d.Severity != DiagnosticSeverity.Info)];

    private static IReadOnlyList<Collision> Hits(Toolpath path) =>
        MaterialSimulation.Run(path, new StockBox(new Vec3(-40, -30, 0), new Vec3(40, 30, 20)), 800).Collisions;

    /// <summary>A clamp from X10 to X20 and Y-10 to Y10, on a part 20 mm high.</summary>
    private static StlMesh Clamp()
    {
        var corners = Enumerable.Range(0, 8).Select(k => new Vec3((k & 1) == 0 ? 10 : 20, (k & 2) == 0 ? -10 : 10, (k & 4) == 0 ? 20 : 30)).ToArray();
        int[][] sides = [[0, 2, 3, 1], [4, 5, 7, 6], [0, 1, 5, 4], [2, 6, 7, 3], [0, 4, 6, 2], [1, 3, 7, 5]];
        return new StlMesh([.. sides.SelectMany(f => new[] { (corners[f[0]], corners[f[1]], corners[f[2]]), (corners[f[0]], corners[f[2]], corners[f[3]]) })]);
    }

    private static List<(double X, double Y)> OtherEnds(Toolpath path) => [.. path.TaperPath!.Select(m => (Math.Round(m.End.X, 4), Math.Round(m.End.Y, 4)))];

    [Theory]
    [InlineData("M06 G01 X30.")]
    [InlineData("M06 G01 X15. Y0; M06 G02 X30. I7.5 J0")]
    [InlineData("M06 G51 A1. G01 X30.")]
    [InlineData("G00 X30.")]
    public void A_threaded_wire_without_power_is_held_against_the_stock_and_the_clamps(string move)
    {
        var path = Run($"TP 0.; TN 20.; H001 = 0.2; G90; G92 X0 Y0; T91; {move}; M02;");
        Assert.Contains(Hits(path), c => c.Kind == CollisionKind.Rapid && c.Depth > 10);
        var fixture = Clamp();
        Assert.NotEmpty(FixtureCheck.Run(path, fixture).Hits);
        Assert.Equal(0, FixtureClearance.Find(path, fixture).Min(p => p.Distance), 3);
    }

    [Fact]
    public void Without_power_the_wire_may_go_where_it_has_cut()
    {
        var path = Run("TP 0.; TN 20.; H001 = 0.2; G90; G92 X0 Y0; T91; G01 X30.; M06 G01 X0; M06 G01 X20.; M02;");
        Assert.Empty(Hits(path));
        Assert.Equal(30, WireGeometry.CutLength(path), 6); // the way without power cuts nothing
    }

    [Fact]
    public void Without_power_and_not_threaded_there_is_nothing_to_hit()
    {
        var path = Run("TP 0.; TN 20.; H001 = 0.2; G90; G92 X0 Y0; M06 G01 X30.; T91; G01 X32.; M02;");
        Assert.Empty(Hits(path));
    }

    [Theory]
    [InlineData("sodick-wire", "H001 = 0.2; G92 X0 Y0; G90; M98 P0100; T90; G90 G00 X30. Y0; T91; M98 P0100; T90; M02; N0100 G91; G41 H001; G01 X5.; Y5.; X-10.; Y-10.; X10.; Y5.; G40 X-5.; M99;", "T91")]
    [InlineData("fanuc-wire", "G92 X0 Y0; G90 G41 D1 G01 X5.; Y5.; X-5.; Y-5.; X5.; Y0; G40 X0; M50; G00 X30.; M60; G41 D1 G01 X35.; Y5.; X25.; Y-5.; X35.; Y0; G40 X30.; M50; M02;", "M60")]
    [InlineData("charmilles-wire", "G92X0.0Y0.0; G41D1G01X5.0; Y5.0; X-5.0; Y-5.0; X5.0; Y0.0; G40X0.0; M12; G00X30.0; M06; G41D1G01X35.0; Y5.0; X25.0; Y-5.0; X35.0; Y0.0; G40X30.0; M12; M02;", "M06")]
    public void A_contour_before_the_first_threading_is_cut_too(string control, string program, string thread)
    {
        var path = Run(program, control);
        Assert.Equal(2, WireGeometry.Contours(path).Count);
        var said = Assert.Single(Said(path));
        Assert.Contains($"before the wire is threaded in the program ({thread})", said.Message);
    }

    [Theory]
    [InlineData("H001 = 0.2; G92 X0 Y0; G90; G01 X20.; T91; G41 H001 G01 X25.; Y5.; G40 X20.; T90; G01 X0; M02;")] // positioned without G41
    [InlineData("H001 = 0.2; G92 X0 Y0; G90; T90; G41 H001 G01 X20.; T91; X25.; Y5.; G40 X20.; M02;")] // the wire was cut before
    [InlineData("H001 = 0.2; G92 X0 Y0; G90; G41 H001; G00 X20.; T91; G01 X25.; Y5.; G40 X20.; T90; M02;")]
    public void Positioning_before_the_threading_still_does_not_cut(string program)
    {
        var path = Run(program);
        Assert.True(path.ProgrammedMoves[0].NotCutting);
        Assert.Empty(Said(path));
    }

    [Fact]
    public void U_and_V_follow_the_G90_and_G91_of_their_own_block()
    {
        var path = Run("G92X0.0Y0.0W0.0H20.0R20.0; G01X10.0U2.0; G91X0.0Y10.0U1.0; G90X0.0U0.0; M02;", "charmilles-wire");
        Assert.Equal([(12, 0), (13, 10), (0, 10)], OtherEnds(path));
    }

    [Theory]
    [InlineData("G10 P1 R0.2; G91 G10 P1 R0.05; G90;", 0.25)]
    [InlineData("G10 P1 R0.2; G91; G10 P1 R0.05; G90;", 0.25)]
    [InlineData("G91 G10 P1 R0.2; G90 G10 P1 R0.05;", 0.05)]
    [InlineData("G20; G21 G10 P1 R0.2;", 0.2)]
    [InlineData("G21; G20 G10 P1 R0.01; G21;", 0.254)]
    public void A_Fanuc_offset_is_read_in_the_modes_of_its_own_block(string set, double offset)
    {
        var path = Run($"G92 X0 Y0; {set} M60; G41 D1 G01 X10.; Y10.; X0; M02;", "fanuc-wire");
        Assert.Equal(offset, path.Wire!.Offsets[1].Value, 6);
        Assert.Empty(Said(path));
    }

    [Fact]
    public void Other_units_in_the_middle_are_told_once()
    {
        var path = Run("G92 X0 Y0; G21 M60; G01 X10.; G20 G10 P1 R0.01; M02;", "fanuc-wire");
        Assert.Single(Said(path), d => d.Message.StartsWith("G20 / G21 switch the units"));
    }

    [Theory]
    [InlineData("fanuc-wire", "G92 X0 Y0 U0 V0 I20. J0; M60; G01 X10. U1.; Y10.; G51 T2.; X0; G50; Y0; M02;")]
    [InlineData("fanuc-wire", "G92 X0 Y0 U0 V0 I20. J0; M60; G01 X10. U1.; Y10.; G51 T2.; X0 U1.; G50; Y0; M02;")]
    [InlineData("sodick-wire", "H001 = 0.; TP 0.; TN 20.; G92 X0 Y0; G74; G01 X10. U1. V0; Y10.; G75; X0; G51 A2.; Y-10.; G50; X10.; M02;")]
    [InlineData("fanuc-wire", "G92 X0 Y0 U0 V0 I20. J0; M60; G01 X10. U1.; Y10. U0; G51 T2.; X0; Y0; M02;")]
    [InlineData("sodick-wire", "H001 = 0.; TP 0.; TN 20.; G92 X0 Y0; G74; G01 X10. U1. V0; Y10. U0; G75; G51 A2.; X0; Y0; M02;")]
    public void A_taper_angle_in_one_cut_with_U_and_V_is_told(string control, string program)
    {
        var path = Run(program, control);
        Assert.Contains("The angle is left out of this cut", Assert.Single(Said(path)).Message);
    }

    [Theory]
    [InlineData("fanuc-wire", "G92 X0 Y0 U0 V0 I20. J0; M60; G01 X10. U1.; X0 U0; M50; G00 Y5.; M60; G51 T2. G01 X10.; Y10.; X0; G50 Y5.; M02;")]
    [InlineData("fanuc-wire", "G92 X0 Y0 U0 V0 I20. J0; M60; G01 X10. U1.; M50; G00 X0 Y5. U0 V0; M60; G51 T2. G01 X10.; Y10.; X0 U0 V0; G50 Y5.; M02;")]
    [InlineData("sodick-wire", "H001 = 0.; TP 0.; TN 20.; G92 X0 Y0; T91; G74; G01 X10. U1. V0; X0 U0; G75; T90; G00 Y5.; T91; G51 A2. G01 X10.; Y10.; X0; G50 Y5.; M02;")]
    public void A_taper_angle_in_a_cut_after_one_with_U_and_V_leans_the_wire(string control, string program)
    {
        var path = Run(program, control);
        Assert.Empty(Said(path));
        double lean = 20 * Math.Tan(2 * Math.PI / 180);
        // The side on Y10 goes to X0: on the other face it is offset to the left of the travel.
        Assert.Contains(path.TaperPath!, m => Math.Abs(m.End.Y - (10 - lean)) < 1e-4 && m.End.X < 1);
    }

    [Fact]
    public void FLAG7D_also_adds_to_a_register_that_G83_has_set()
    {
        var path = Run("H001 = 0.2; H002 = 0.1; G92 X0.3 Y0; G83 X001; FLAG7D 0.1; G41 H001; G01 X10.; Y10.; G41 H002; X0; M02;");
        Assert.Contains(path.ProgrammedMoves, m => m.Tool == 1 && Math.Abs(m.CompensationRadius - 0.4) < 1e-9);
        Assert.Contains(path.ProgrammedMoves, m => m.Tool == 2 && Math.Abs(m.CompensationRadius - 0.2) < 1e-9);
    }

    [Theory]
    [InlineData("G05;", 1)]
    [InlineData("G08;", 1)]
    [InlineData("G05; G06;", 0)]
    [InlineData("G05; G09;", 0)]
    public void A_taper_with_a_mirror_is_told_once(string mirror, int times)
    {
        var path = Run($"H001 = 0.1; TP 0.; TN 20.; G92 X0 Y0; {mirror} G41 H001; G51 A1.; G01 X10.; Y10.; X-10.; Y-10.; X10.; Y0; G40 G50 X0; M02;");
        Assert.Equal(times, Said(path).Count);
        Assert.All(Said(path), d => Assert.Contains("the machine may not turn the taper over by itself", d.Message));
    }

    [Fact]
    public void Calls_and_returns_of_a_Sodick_program_need_no_message()
    {
        var path = Run("H001 = 0.2; TP 0.; TN 20.; G92 X0 Y0; G41 H001; M98 P0100 L2; M02; N0100 G01 X10.; Y10.; M99;");
        Assert.DoesNotContain(path.Diagnostics, d => d.Message.Contains("M98") || d.Message.Contains("M99"));
        Assert.NotNull(CodeReference.For(path.Dialect, true).GetValueOrDefault("M199"));
    }

    [Theory]
    [InlineData("charmilles-wire", "G92X0.0Y0.0W0.0H20.0R40.0; G27; G01X10.0U2.0; U0.0V0.0; X0.0Y0.0; M02;")]
    [InlineData("sodick-wire", "H001 = 0.; TP 0.; TN 20.; G92 X0 Y0; G74; G01 X10. U2.; U0 V0; X0 Y0; M02;")]
    public void A_block_that_only_leans_the_wire_is_no_short_cut(string control, string program)
    {
        var path = Run(program, control);
        Assert.DoesNotContain(ProgramAnalyzer.Analyze(path, program.Split("; ")).All, d => d.Message.Contains("shorter than"));
    }
}
