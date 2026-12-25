using CutSight.Core.Analysis;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Found in the general review of December 2026.</summary>
public class GeneralReviewTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static Toolpath Run(Dialect dialect, params string[] lines) =>
        Interpreter.Run(string.Join("\n", lines), new InterpreterOptions { Dialect = dialect });

    private static void Near(Vec3 expected, Vec3 actual) =>
        Assert.True(actual.ApproximatelyEquals(expected, 1e-6), $"expected {expected}, got {actual}");

    private static bool HasErrors(Toolpath tp) => tp.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

    // ---------------------------------------------------------------- numbers in increments

    [Fact]
    public void Home_height_counts_Z_without_a_point_in_increments()
    {
        var tp = Run(Dialect.FanucIncrementNumbers, "G90 G0 X0 Y0", "Z50000", "G1 Z-1000 F100", "G91 G28 Z0", "M30");
        Assert.Equal(75, tp.Moves.Max(m => Math.Max(m.Start.Z, m.End.Z)), 6); // 25 above Z50, not above Z50000
    }

    [Fact]
    public void Dwell_X_without_a_point_is_in_thousandths_of_a_second()
    {
        static double Seconds(Dialect dialect) => Run(dialect, "G04 X1000").Statistics.EstimatedTime.TotalSeconds;
        Assert.Equal(1, Seconds(Dialect.FanucIncrementNumbers), 6);
        Assert.Equal(1000, Seconds(Dialect.Fanuc), 6);
    }

    // ---------------------------------------------------------------- work offsets

    [Fact]
    public void External_offset_moves_all_work_offsets_alike()
    {
        // G54 is not set anywhere; the external offset must not push G55 away from it.
        var tp = Run("G10 L2 P2 X100 Y0 Z0", "G10 L2 P0 X50 Y0 Z0", "G90 G54 G0 X0 Y0 Z5", "G1 X10 F100", "G55 G0 X0");
        Near(new Vec3(100, 0, 5), tp.Moves[^1].End);
    }

    [Fact]
    public void External_offset_changed_between_two_parts_puts_the_second_beside_the_first()
    {
        var tp = Run("G90 G54 G0 X0 Y0 Z5", "G1 X10 F100", "G10 L2 P0 X30 Y0 Z0", "G0 X0", "G1 X10");
        Near(new Vec3(40, 0, 5), tp.Moves[^1].End);
    }

    [Fact]
    public void Work_offset_changed_between_two_parts_puts_the_second_beside_the_first()
    {
        var tp = Run("G90 G10 L2 P1 X-300 Y-100 Z-200", "G54 G0 X0 Y0 Z5", "G1 X10 F100",
            "G10 L2 P1 X-250 Y-100 Z-200", "G0 X0", "G1 X10");
        Near(new Vec3(10, 0, 5), tp.Moves[1].End);
        Near(new Vec3(60, 0, 5), tp.Moves[^1].End);
    }

    [Theory]
    [InlineData("G91 G10 L2 P1 X50", "G90")]
    [InlineData("#5221 = #5221 + 50", "")]
    public void Work_offset_stepped_from_an_unknown_value_moves_the_next_part(string step, string after)
    {
        var tp = Run("G90 G54 G0 X0 Y0 Z5", "G1 X10 F100", step, after, "G0 X0", "G1 X10");
        Near(new Vec3(60, 0, 5), tp.Moves[^1].End);
    }

    [Fact]
    public void Work_offset_first_set_after_a_move_says_where_the_drawing_is()
    {
        var tp = Run("G90 G0 X0 Y0 Z50", "G10 L2 P1 X-300 Y-100 Z-200", "G54 G0 X10 Y0");
        Near(new Vec3(10, 0, 50), tp.Moves[^1].End);
    }

    // ---------------------------------------------------------------- arcs, mirror, GOTO

    [Fact]
    public void Polar_helix_of_more_than_a_turn_keeps_all_its_turns()
    {
        var tp = Run("%HELIX G71 *", "N10 G90 G00 X+10 Y+0 Z+0 *", "N20 I+0 J+0 *", "N30 G91 G13 H+1080 Z-9 F200 *",
            "N40 G12 H-450 Z-5 *", "N99999999 %HELIX G71 *");
        var arcs = tp.Moves.Where(m => m.IsArc).ToList();
        Assert.Equal(5, arcs.Count); // three turns down, then one and a quarter the other way
        Assert.Equal(1080, arcs.Take(3).Sum(m => ArcMath.Sweep(m)) * 180 / Math.PI, 6);
        Assert.Equal(-450, arcs.Skip(3).Sum(m => ArcMath.Sweep(m)) * 180 / Math.PI, 6);
        Assert.Equal([-3, -6, -9, -13, -14], arcs.Select(m => Math.Round(m.End.Z, 6)));
        Near(new Vec3(0, -10, -14), arcs[^1].End);
    }

    [Fact]
    public void After_an_arc_of_zero_radius_the_path_goes_on_from_its_programmed_end()
    {
        var tp = Run("G90 G0 X0 Y0 Z0", "G1 X10 F100", "G2 X20 Y0 I0 J0", "G1 X30");
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("zero radius"));
        Near(new Vec3(20, 0, 0), tp.Moves[^1].Start);
    }

    [Fact]
    public void Mirror_swaps_the_compensation_side_in_the_plane_that_is_cut()
    {
        // G18 with X mirrored: the ZX plane is turned over. With Y mirrored it is not.
        static CutterCompensation Side(string mirror) =>
            Run("(T1 D10)", "T1 M6", "G18 G90 G0 X50 Y0 Z50", mirror, "G1 G41 D1 Z0 F100", "X100", "Z-50")
                .ProgrammedMoves[^1].Compensation;
        Assert.Equal(CutterCompensation.Right, Side("G51.1 X0"));
        Assert.Equal(CutterCompensation.Left, Side("G51.1 Y0"));
    }

    [Fact]
    public void Goto_takes_the_next_block_with_its_number_first()
    {
        // N10 is there twice: from below the first one the control finds the second.
        var tp = Run("G90 G0 X0 Y0 Z0", "N10 G1 X10 F100", "GOTO 10", "X99", "N10 X20", "M30");
        Assert.False(HasErrors(tp));
        Assert.Equal([10, 20], tp.Moves.Skip(1).Select(m => m.End.X));
    }

    [Fact]
    public void Goto_back_still_finds_a_block_above()
    {
        var tp = Run("#1 = 0", "G90 G0 X0 Y0 Z0", "N10 #1 = #1 + 1", "G1 X[#1] F100", "IF [#1 LT 3] GOTO 10", "M30");
        Assert.Equal([1, 2, 3], tp.Moves.Skip(1).Select(m => m.End.X));
    }

    // ---------------------------------------------------------------- ,C and ,R

    [Fact]
    public void Comma_R_rounds_the_corner_between_two_lines()
    {
        var tp = Run(Dialect.Fanuc, "G90 G0 X0 Y0 Z-1", "G1 X20 ,R5 F100", "Y20");
        Assert.False(HasErrors(tp));
        Assert.Equal([MoveKind.Rapid, MoveKind.Linear, MoveKind.ArcCounterClockwise, MoveKind.Linear], tp.Moves.Select(m => m.Kind));
        Near(new Vec3(15, 0, -1), tp.Moves[1].End);
        Near(new Vec3(15, 5, -1), tp.Moves[2].Center);
        Near(new Vec3(20, 5, -1), tp.Moves[2].End);
    }

    [Fact]
    public void Comma_C_cuts_the_corner_off()
    {
        var tp = Run(Dialect.Haas, "G90 G0 X0 Y0 Z-1", "G1 X20 ,C3 F100", "Y20 , c 2.", "X0");
        Assert.False(HasErrors(tp));
        Assert.All(tp.Moves.Skip(1), m => Assert.Equal(MoveKind.Linear, m.Kind));
        Near(new Vec3(17, 0, -1), tp.Moves[1].End);
        Near(new Vec3(20, 3, -1), tp.Moves[2].End);
        Near(new Vec3(20, 18, -1), tp.Moves[3].End);
        Near(new Vec3(18, 20, -1), tp.Moves[4].End);
    }

    [Fact]
    public void Comma_corners_follow_the_compensation_and_the_scaling()
    {
        var tp = Run("(T1 D10)", "T1 M6", "G90 G0 X0 Y-20 Z-1", "G51 X0 Y0 P2.", "G1 G42 D1 Y0 F100", "X20 ,R5", "Y20", "G40 X40");
        var arc = Assert.Single(tp.ProgrammedMoves, m => m.IsArc);
        Assert.Equal(10, ArcMath.Radii(arc).Start, 6); // R5 scaled ×2
    }

    [Theory]
    [InlineData("G1 X20 ,R50 F100", "Y20", "does not fit")]
    [InlineData("G1 X20 ,C5 F100", "G2 X30 Y-10 I0 J-10", "two straight cutting moves")]
    [InlineData("G0 X20 ,R5", "Y20", "needs a cutting move")]
    public void Comma_corners_that_cannot_be_cut_stay_sharp_with_a_warning(string first, string second, string message)
    {
        var tp = Run("G90 G0 X0 Y0 Z-1", first, second);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains(message));
        Near(new Vec3(20, 0, -1), tp.Moves[1].End);
    }

    // ---------------------------------------------------------------- text that is not G-code

    [Fact]
    public void A_line_of_text_gives_one_message_and_is_left_out()
    {
        var tp = Run("G90 G0 X0 Y0 Z0", "!!! BLOCKS SKIPPED HERE X50 !!!", "G1 X10 F100");
        var error = Assert.Single(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(1, error.Line);
        Assert.Contains("not G-code", error.Message);
        Assert.Equal(2, tp.Moves.Count);
        Assert.Equal(10, tp.Moves[^1].End.X);
    }

    [Fact]
    public void A_decimal_comma_is_named()
    {
        var tp = Run("G90 G0 X10,5 Y20");
        var error = Assert.Single(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("decimal comma", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- tools

    [Theory]
    [InlineData("D10 CHAMFER MILL", 90)]
    [InlineData("D=10. CR=0. TAPER=45deg - ZMIN=-1. - chamfer mill", 90)]
    [InlineData("D=10. TAPER=30deg - countersink", 60)]
    [InlineData("D12 TESITOR 45°", 90)]
    [InlineData("Ø16 ZENCUITOR 120GRD", 120)]
    public void Chamfer_mills_and_countersinks_have_a_cone(string comment, double angle)
    {
        var tool = ToolDefinition.FromComment(1, comment)!;
        Assert.Equal(ToolShape.Drill, tool.Shape);
        Assert.Equal(angle, tool.EffectivePointAngle, 6);
    }

    [Fact]
    public void An_end_mill_with_a_corner_chamfer_note_is_not_a_drill()
    {
        Assert.Equal(ToolShape.Flat, ToolDefinition.FromComment(1, "D10 FLAT END MILL")!.Shape);
        Assert.Equal(118, ToolDefinition.FromComment(1, "D8.5 DRILL FOR CHAMFER TAPER=118deg")!.EffectivePointAngle);
    }

    // ---------------------------------------------------------------- wire

    private static readonly string[] WireHeader = ["H000 = +000000.100000;", "H001 = +000000.050000;", "TP 0.;", "TN 20.;", "G92 X0 Y0;"];

    [Fact]
    public void Mirror_turns_the_lean_of_the_wire_over_with_the_contour()
    {
        static Move Last(params string[] codes) =>
            Run([.. WireHeader, .. codes, "G41 H000;", "G51 A0.;", "G01 X10.;", "A5.;", "Y10.;", "M02;"]).Moves[^1];
        var plain = Last();
        var mirrored = Last("G05;");
        Assert.Equal(CutterCompensation.Left, plain.Compensation);
        Assert.Equal(CutterCompensation.Right, mirrored.Compensation);
        Assert.Equal(-plain.Taper, mirrored.Taper, 9);
        Assert.NotEqual(0, plain.Taper);
    }

    [Fact]
    public void A_scaled_wire_program_scales_its_corner_rounds()
    {
        var tp = Run("H000 = +000000.000000;", "FLAG3D 2000;", "G92 X0 Y0;", "G01 X10. R2.;", "Y10.;", "M02;");
        var arc = Assert.Single(tp.ProgrammedMoves, m => m.IsArc);
        Assert.Equal(4, ArcMath.Radii(arc).Start, 6);
    }

    [Fact]
    public void A_state_restored_at_a_corner_cuts_the_same_kerf()
    {
        var tp = Run([.. WireHeader, "G41 H000;", "G51 A0.;", "G01 X10.;", "A10.;", "Y10.;", "X-10.;", "Y-10.;", "M02;"]);
        var stock = new StockBox(new Vec3(-20, -20, 0), new Vec3(20, 20, 20));
        var straight = new Heightmap(stock, 200);
        var saved = new Heightmap(stock, 200);
        for (int i = 0; i < tp.Moves.Count; i++)
        {
            WireTaperCut.Cut(straight, tp, i, 1);
            var restored = saved.Clone(); // as when the simulation goes on from a saved state
            if (i % 2 == 0)
                restored.CopyFrom(saved);
            WireTaperCut.Cut(restored, tp, i, 1);
            saved = restored;
        }
        for (int j = 0; j < straight.Ny; j++)
        {
            for (int i = 0; i < straight.Nx; i++)
                Assert.Equal(straight.Gap(i, j), saved.Gap(i, j));
        }
    }

    [Fact]
    public void Trim_cuts_back_along_the_contour_are_no_findings()
    {
        // Rough cut one way with G41, trim cut back the other way with G42.
        string[] lines = [.. WireHeader, "G41 H000;", "G01 X10.;", "Y10.;", "X20.;", "Y20.;", "G40 H000;", "X25.;",
            "G42 H001;", "X20.;", "Y10.;", "X10.;", "Y0.;", "G40 H000;", "X0.;", "M02;"];
        var report = ProgramAnalyzer.Analyze(Run(lines), lines);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void The_check_reads_the_program_as_the_control_chosen()
    {
        // Nothing marks this program as Heidenhain: chosen as one, G71 is its metric, not a bolt pattern.
        string[] lines = ["G71", "G90 G00 X+0 Y+0 Z+5", "G01 X+10 F200", "G70", "G01 X+20"];
        var report = ProgramAnalyzer.Analyze(Run(Dialect.HeidenhainIso, lines), lines);
        Assert.Contains(report.Findings, f => f.Message.Contains("The units change (G70 / G71)"));
    }

    [Fact]
    public void A_binary_stl_with_bytes_after_its_triangles_is_read()
    {
        var data = new byte[84 + 50 + 6];
        data[80] = 1;
        BitConverter.GetBytes(5f).CopyTo(data, 84 + 24); // X of the second corner
        Assert.Equal(5, StlMesh.Read(data).Bounds.Max.X, 6);
        Assert.Single(StlMesh.Read(data).Triangles);
    }

    [Fact]
    public void Fanuc_tips_no_longer_say_the_manual_is_unread()
    {
        // Its M codes are the machine builder's: no Fanuc manual has them.
        Assert.All(CodeReference.For(Dialect.Fanuc, wire: false).Where(row => row.Key[0] == 'G'),
            row => Assert.DoesNotContain("not yet checked", row.Value.English));
    }
}
