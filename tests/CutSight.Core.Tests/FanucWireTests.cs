using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using Xunit;

namespace CutSight.Core.Tests;

/// <summary>Fanuc wire EDM programs (docs/controls/fanuc-wire.md): invented parts in the control's layout.</summary>
public class FanucWireTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static void NoProblems(Toolpath tp) =>
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);

    private static void At(double x, double y, Vec3 point) =>
        Assert.True(Math.Abs(point.X - x) < 1e-6 && Math.Abs(point.Y - y) < 1e-6, $"expected {x}, {y}; got {point}");

    /// <summary>A square die opening, 25 thick, cut in two passes.</summary>
    private static readonly string[] Die =
    [
        "%", "O0100 (DIE)", "G21 G90 G40 G50", "M15 P0", "G92 X0. Y0. I25. J0.", "D1 S1", "M60", "M86",
        "G41 G01 X0. Y10.", "X-10.", "Y-10.", "X10.", "Y10.", "X0.", "G40 G01 X0. Y0.",
        "D2 S2", "G41 G01 X0. Y10.", "X-10.", "Y-10.", "X10.", "Y10.", "X0.", "G40 G01 X0. Y0.",
        "M46", "M50", "M30", "%",
    ];

    [Fact]
    public void A_program_is_found_from_the_planes_on_its_G92_line()
    {
        Assert.Same(Dialect.FanucWireEdm, Dialect.Detect(Die));
        var tp = Run(Die);
        NoProblems(tp);
        Assert.True(tp.IsWireEdm);
        Assert.Equal(0, tp.Wire!.TableToProgram!.Value, 9);
        Assert.Equal(25, tp.Wire.TableToNext!.Value, 9);
        Assert.Equal([1, 2], tp.Moves.Select(m => m.Tool).Distinct());
        Assert.Equal("D2", tp.WireRegister(2));
        // Ø0.25 wire unless set: 0.125 inside the opening.
        Assert.Equal(9.875, tp.Moves.Max(m => m.End.X), 6);
    }

    [Theory]
    [InlineData("O1\nT1 M6\nG92 X0 Y0 Z50.\nS500 M3\nG43 H1 Z5.\nG1 Z-2. F100\nX10.\nM60\nM30")] // a mill with a pallet change
    [InlineData("H000 = +000000.150000;\nTP 0.;\nTN 20.;\nG92 X0. Y0.;\nG51 A1.;\nG01 X10.;\nM02;")] // Sodick
    [InlineData("G92X0.Y0.W0.H20.\nG29\nG01X10.Y0.A1.\nM02")] // Charmilles
    public void Other_programs_are_not_read_as_Fanuc_wire(string program) =>
        Assert.False(Dialect.Detect(program.Split('\n')).FanucWire);

    [Fact]
    public void Another_control_chosen_for_the_file_is_kept()
    {
        string text = string.Join("\n", Die);
        Assert.False(Interpreter.Run(text, new InterpreterOptions { Machine = MachineKind.Mill }).IsWireEdm);
        var sodick = Interpreter.Run(text, new InterpreterOptions { Machine = MachineKind.WireEdm });
        Assert.True(sodick.IsWireEdm);
        Assert.False(sodick.Dialect.FanucWire);
    }

    [Fact]
    public void G10_sets_a_register_for_the_passes_with_its_D()
    {
        var tp = Run([.. Die.Take(3), "G10 P1 R0.2", .. Die.Skip(3)]);
        NoProblems(tp);
        Assert.Equal(9.8, tp.Moves.Where(m => m.Tool == 1).Max(m => m.End.X), 6);
        Assert.Equal(9.875, tp.Moves.Where(m => m.Tool == 2).Max(m => m.End.X), 6);
        Assert.Equal(0.2, tp.Tools[1].WireOffset!.Value, 9);
    }

    [Fact]
    public void M60_threads_and_M50_cuts_the_wire()
    {
        var tp = Run("G92 X0. Y0. I20. J0.", "G01 X5.", "M60", "X10.", "M50", "X15.", "M30");
        NoProblems(tp);
        Assert.Equal([true, false, true], tp.ProgrammedMoves.Select(m => m.NotCutting));
        Assert.All(Run("G92 X0. Y0. I20. J0.", "G01 X5.", "M30").ProgrammedMoves, m => Assert.False(m.NotCutting));
    }

    [Fact]
    public void The_program_plane_can_be_the_upper_face()
    {
        var tp = Run("G92 X0. Y0. I-30. J30.", "G01 X5.", "M30");
        Assert.Equal(30, tp.Wire!.TableToProgram!.Value, 9);
        Assert.Equal(0, tp.Wire.TableToNext!.Value, 9);
        var stock = StockBox.Auto(tp)!;
        Assert.Equal(0, stock.Min.Z, 9);
        Assert.Equal(30, stock.Max.Z, 9);
    }

    [Theory]
    [InlineData("G51", "I20. J0.", -1)] // along +Y the upper wire goes left (-X)
    [InlineData("G52", "I20. J0.", 1)]
    [InlineData("G51", "I-20. J20.", 1)] // held on the upper face, the lower one goes the other way
    public void T_is_the_taper_angle(string side, string planes, int sign)
    {
        var tp = Run($"G92 X0. Y0. {planes}", $"{side} G01 Y10. T2.", "Y20.", "G50 G01 Y30. T0.", "Y40.", "M30");
        NoProblems(tp);
        double shift = 20 * Math.Tan(2 * Math.PI / 180);
        Assert.Contains(tp.TaperPath!, m => Math.Abs(m.End.X - sign * shift) < 1e-6 && Math.Abs(m.End.Y - 20) < 1e-6);
        Assert.Equal(0, tp.ProgrammedMoves[^1].Taper);
    }

    [Fact]
    public void U_and_V_are_the_distance_between_the_planes_and_stay()
    {
        var tp = Run("G92 X0. Y0. U0. V0. I25. J0.", "G01 X10. U2.", "X20.", "Y10. V-1.", "X0. Y0. U0. V0.", "X-5.", "M30");
        NoProblems(tp);
        var moves = tp.ProgrammedMoves;
        At(12, 0, moves[0].Other!.End);
        At(22, 0, moves[1].Other!.End);
        At(22, 9, moves[2].Other!.End);
        At(0, 0, moves[3].Other!.End);
        Assert.Null(moves[4].Other);
    }

    [Fact]
    public void U_and_V_alone_bring_the_wire_upright()
    {
        var tp = Run("G92 X0. Y0. I25. J0.", "G01 X10. U2.", "G00 U0. V0.", "M30");
        NoProblems(tp);
        At(10, 0, tp.ProgrammedMoves[1].End);
        At(10, 0, tp.ProgrammedMoves[1].Other!.End);
    }

    [Theory]
    [InlineData("G02 X20. Y0. I10. J0. U1. V0. K1. L0.", 11, 0, 21)] // the same radius, moved: the centre 1 further
    [InlineData("G02 X20. Y0. I10. J0. U1. V0.", 11, 0, 21)] // left out: it moves with the wire
    [InlineData("G02 X20. Y0. I10. J0. U-1. V0.", 10, 0, 19)] // a cone about the same axis
    [InlineData("G02 X20. Y0. I10. J0. U-3. V0. K-1.", 9, 0, 17)] // a smaller arc about its own centre
    public void An_arc_has_its_own_arc_on_the_auxiliary_plane(string arc, double x, double y, double endX)
    {
        var tp = Run("G92 X0. Y-10. I25. J0.", "G01 X0. Y0. U1. V0.", arc, "M30");
        NoProblems(tp);
        var other = tp.ProgrammedMoves[1].Other!;
        Assert.Equal(MoveKind.ArcClockwise, other.Kind);
        At(1, 10, other.Start); // shown from the start hole
        At(x, y + 10, other.Center);
        At(endX, 10, other.End);
    }

    [Fact]
    public void Subprograms_are_O_programs()
    {
        var tp = Run("O0001", "G92 X0. Y0. I20. J0.", "G91", "M98 P0002 L3", "M30", "O0002", "G01 X1.", "Y1.", "M99");
        NoProblems(tp);
        Assert.Equal(6, tp.ProgrammedMoves.Count);
        At(3, 3, tp.ProgrammedMoves[^1].End);
    }

    [Fact]
    public void Settings_do_not_move_the_wire_and_positioning_cycles_are_named()
    {
        var tp = Run("O0001", "M21 B7 H80 W0", "S0 D0 G04 X2.", "G92 X0. Y0. I80. J0.", "G76 X5. Y5.", "G01 X10.", "M30");
        var move = Assert.Single(tp.ProgrammedMoves);
        At(10, 0, move.End);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.StartsWith("G76", StringComparison.Ordinal));
    }

    [Fact]
    public void Inches()
    {
        var tp = Run("G20 G90", "G92 X0. Y0. I1. J0.", "G01 X1. U.1", "M30");
        Assert.Equal(25.4, tp.Wire!.TableToNext!.Value, 9);
        At(27.94, 0, tp.ProgrammedMoves[0].Other!.End);
    }

    [Fact]
    public void The_tips_come_from_the_Fanuc_wire_page()
    {
        var table = CodeReference.For(Dialect.FanucWireEdm, wire: true);
        Assert.Contains("thread", table["M60"].English, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("taper", table["G51"].English, StringComparison.OrdinalIgnoreCase);
    }
}
