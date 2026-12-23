using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

public class InterpreterTests
{
    private const double Tol = 1e-9;

    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static void AssertPoint(Vec3 expected, Vec3 actual, double tol = Tol)
    {
        Assert.True(expected.ApproximatelyEquals(actual, tol), $"expected {expected}, got {actual}");
    }

    [Fact]
    public void Absolute_moves_keep_line_numbers_and_modal_feed()
    {
        var tp = Run("G21 G90 G17", "G0 X10 Y20 Z5", "G1 Z-1 F100", "X30");

        Assert.Empty(tp.Diagnostics);
        Assert.Equal(3, tp.Moves.Count);
        Assert.Equal(MoveKind.Rapid, tp.Moves[0].Kind);
        Assert.Equal(1, tp.Moves[0].Line);
        AssertPoint(new Vec3(10, 20, 5), tp.Moves[0].End);
        Assert.Equal(MoveKind.Linear, tp.Moves[2].Kind);
        Assert.Equal(3, tp.Moves[2].Line);
        Assert.Equal(100, tp.Moves[2].Feed);
        AssertPoint(new Vec3(30, 20, -1), tp.Moves[2].End);
    }

    [Fact]
    public void Incremental_moves_add_to_the_position()
    {
        var tp = Run("G91 G1 X10 F100", "X10", "Y-5");
        AssertPoint(new Vec3(20, -5, 0), tp.Moves[^1].End);
    }

    [Fact]
    public void Inch_values_are_converted_to_millimetres()
    {
        var tp = Run("G20 G90 G1 X1 F10");
        AssertPoint(new Vec3(25.4, 0, 0), tp.Moves[0].End);
        Assert.Equal(254, tp.Moves[0].Feed, 9);
    }

    [Fact]
    public void Fanuc_numbers_without_a_point_are_increments()
    {
        var options = new InterpreterOptions { Dialect = Dialect.FanucIncrementNumbers };
        var tp = Interpreter.Run("G21 G90 G1 X1000 Y2.5 F100", options);
        AssertPoint(new Vec3(1, 2.5, 0), tp.Moves[0].End);
    }

    [Fact]
    public void Quarter_arc_from_ijk()
    {
        var tp = Run("G17 G90 G0 X10 Y0", "G3 X0 Y10 I-10 J0 F100");
        var arc = tp.Moves[1];

        Assert.Empty(tp.Diagnostics);
        Assert.Equal(MoveKind.ArcCounterClockwise, arc.Kind);
        AssertPoint(Vec3.Zero, arc.Center);
        Assert.Equal(Math.PI / 2, ArcMath.Sweep(arc), 9);
        AssertPoint(new Vec3(Math.Sqrt(50), Math.Sqrt(50), 0), ArcMath.PointAt(arc, 0.5), 1e-9);
        Assert.Equal(Math.PI * 5, arc.Length, 9);
    }

    [Fact]
    public void Positive_r_gives_the_short_arc()
    {
        var tp = Run("G0 X0 Y10", "G2 X10 Y0 R10 F100");
        var arc = tp.Moves[1];
        AssertPoint(Vec3.Zero, arc.Center, 1e-9);
        Assert.Equal(-Math.PI / 2, ArcMath.Sweep(arc), 9);
    }

    [Fact]
    public void Negative_r_gives_the_long_arc()
    {
        var tp = Run("G0 X0 Y10", "G2 X10 Y0 R-10 F100");
        var arc = tp.Moves[1];
        AssertPoint(new Vec3(10, 10, 0), arc.Center, 1e-9);
        Assert.Equal(-3 * Math.PI / 2, ArcMath.Sweep(arc), 9);
    }

    [Fact]
    public void Full_circle_has_exact_bounds_and_length()
    {
        var tp = Run("G0 X35 Y0", "G2 X35 Y0 I-35 J0 F500");
        var circle = tp.Moves[1];

        Assert.Equal(-2 * Math.PI, ArcMath.Sweep(circle), 9);
        Assert.Equal(2 * Math.PI * 35, circle.Length, 9);
        AssertPoint(new Vec3(-35, -35, 0), tp.Bounds.Min, 1e-9);
        AssertPoint(new Vec3(35, 35, 0), tp.Bounds.Max, 1e-9);
    }

    [Fact]
    public void G18_clockwise_arc_follows_the_iso_direction()
    {
        // Seen from +Y, Z points right and X up: X10 Z0 → X0 Z10 clockwise is the quarter arc.
        var tp = Run("G18 G0 X10 Z0", "G2 X0 Z10 I-10 K0 F100");
        var arc = tp.Moves[1];

        Assert.Equal(Plane.ZX, arc.Plane);
        Assert.Equal(-Math.PI / 2, ArcMath.Sweep(arc), 9);
        AssertPoint(new Vec3(Math.Sqrt(50), 0, Math.Sqrt(50)), ArcMath.PointAt(arc, 0.5), 1e-9);
    }

    [Fact]
    public void G19_arc_uses_j_and_k()
    {
        var tp = Run("G19 G0 Y10 Z0", "G3 Y0 Z10 J-10 K0 F100");
        var arc = tp.Moves[1];
        Assert.Empty(tp.Diagnostics);
        AssertPoint(Vec3.Zero, arc.Center, 1e-9);
        Assert.Equal(Math.PI / 2, ArcMath.Sweep(arc), 9);
    }

    [Fact]
    public void Helix_interpolates_the_axis_along_the_arc()
    {
        var tp = Run("G17 G0 X10 Y0 Z0", "G3 X10 Y0 Z-2 I-10 J0 F100");
        var helix = tp.Moves[1];

        AssertPoint(new Vec3(-10, 0, -1), ArcMath.PointAt(helix, 0.5), 1e-9);
        double planar = 2 * Math.PI * 10;
        Assert.Equal(Math.Sqrt(planar * planar + 4), helix.Length, 9);
    }

    [Fact]
    public void Absolute_arc_centre_with_g90_1()
    {
        var tp = Run("G90.1 G0 X20 Y10", "G3 X10 Y20 I10 J10 F100");
        AssertPoint(new Vec3(10, 10, 0), tp.Moves[1].Center, 1e-9);
        Assert.Equal(Math.PI / 2, ArcMath.Sweep(tp.Moves[1]), 9);
    }

    [Fact]
    public void Arc_with_mismatched_radius_is_an_error_but_is_still_drawn()
    {
        var tp = Run("G0 X10 Y0", "G3 X0 Y11 I-10 J0 F100");
        Assert.Equal(2, tp.Moves.Count);
        Assert.Single(tp.Diagnostics, d => d.Line == 1 && d.Severity == DiagnosticSeverity.Error && d.Message.Contains("circle"));
    }

    [Fact]
    public void R_arc_shorter_than_the_chord_is_an_error()
    {
        var tp = Run("G0 X0 Y0", "G2 X30 Y0 R10 F100");
        Assert.Empty(tp.Moves);
        Assert.Single(tp.Diagnostics, d => d.Line == 1 && d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Arc_without_centre_or_radius_is_an_error()
    {
        var tp = Run("G2 X10 Y0 F100");
        Assert.Empty(tp.Moves);
        Assert.Single(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Feed_move_without_feed_is_an_error()
    {
        var tp = Run("G1 X10");
        Assert.Single(tp.Moves);
        Assert.Single(tp.Diagnostics, d => d.Line == 0 && d.Severity == DiagnosticSeverity.Error && d.Message.Contains("feed"));
    }

    [Fact]
    public void Conflicting_motion_codes_warn_and_the_last_one_is_used()
    {
        var tp = Run("G0 G1 X10 F100");
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("same block"));
        Assert.Equal(MoveKind.Linear, Assert.Single(tp.Moves).Kind);
    }

    [Fact]
    public void G10_and_dwell_do_not_move()
    {
        var tp = Run("G10 L2 P1 X-100 Y-50 Z0", "G4 X2.5", "G4 P500");
        Assert.Empty(tp.Moves);
        Assert.Empty(tp.Diagnostics);
    }

    [Fact]
    public void M30_ends_the_program()
    {
        var tp = Run("G1 X5 F100", "M30", "G1 X50");
        Assert.Single(tp.Moves);
    }

    [Fact]
    public void Unknown_g_code_is_reported_and_the_move_kept()
    {
        var tp = Run("G1 X5 F100", "G133 X6");
        Assert.Equal(2, tp.Moves.Count);
        Assert.Single(tp.Diagnostics, d => d.Line == 1 && d.Message.Contains("G133"));
    }

    [Fact]
    public void Macro_lines_are_run()
    {
        var tp = Run("#100=5", "G1 X#100 F100");
        Assert.Equal(5, Assert.Single(tp.Moves).End.X, 9);
        Assert.Empty(tp.Diagnostics);
    }

    [Fact]
    public void Tool_changes_on_m6_and_spindle_is_recorded()
    {
        var tp = Run("T3", "G0 X1", "M6", "S8000 M3", "G1 X2 F100");
        Assert.Equal(0, tp.Moves[0].Tool);
        Assert.Equal(3, tp.Moves[1].Tool);
        Assert.Equal(8000, tp.Moves[1].SpindleSpeed);
    }

    [Fact]
    public void Compensation_is_recorded_and_reported_once()
    {
        var tp = Run("G41 D1 G1 X10 F100", "Y10", "G40 X0");
        Assert.Equal(CutterCompensation.Left, tp.Moves[0].Compensation);
        Assert.Equal(CutterCompensation.Left, tp.Moves[1].Compensation);
        Assert.Equal(CutterCompensation.Off, tp.Moves[2].Compensation);
        // No radius anywhere: the programmed path stays, with one warning.
        Assert.Single(tp.Diagnostics, d => d.Message.Contains("radius"));
    }

    [Fact]
    public void Moves_on_line_maps_source_lines_to_moves()
    {
        var tp = Run("G0 X1", "(comment only)", "G1 X2 F100");
        Assert.Equal(new[] { 0 }, tp.MovesOnLine(0));
        Assert.Empty(tp.MovesOnLine(1));
        Assert.Equal(new[] { 1 }, tp.MovesOnLine(2));
        Assert.Equal(3, tp.LineCount);
    }

    [Fact]
    public void Statistics_sum_lengths_and_time()
    {
        var tp = Interpreter.Run("G0 X10\nG1 X20 F100", new InterpreterOptions { RapidFeedRate = 10_000 });

        Assert.Equal(10, tp.Statistics.RapidLength, 9);
        Assert.Equal(10, tp.Statistics.FeedLength, 9);
        // 10 mm at 100 mm/min = 6 s; 10 mm rapid at 10 000 mm/min = 0.06 s.
        Assert.Equal(6.06, tp.Statistics.EstimatedTime.TotalSeconds, 6);
    }

    [Fact]
    public void Crlf_and_cr_line_endings_count_the_same()
    {
        var tp = Interpreter.Run("G0 X1\r\nG0 X2\rG0 X3\n");
        Assert.Equal(new[] { 0, 1, 2 }, tp.Moves.Select(m => m.Line));
    }
}

public class InchUnitTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    [Fact]
    public void Tool_list_above_G20_is_read_in_inches()
    {
        var tp = Run("(T1 D0.5 FLAT)", "(T2 D.25 BALL)", "G20 G90", "T1 M6", "G0 X1 Y1", "T2 M6", "G0 X2", "M30");
        Assert.True(tp.InchUnits);
        Assert.Equal(12.7, tp.Tools[1].Diameter, 9);
        Assert.Equal(6.35, tp.Tools[2].Diameter, 9);
        Assert.Equal(25.4, tp.Moves[0].End.X, 9);
    }

    [Fact]
    public void Tool_comment_on_the_T_line_follows_G20()
    {
        var tp = Run("G20", "T1 M6 (D0.5 FLAT END MILL FL1.0)", "G0 X1", "M30");
        Assert.Equal(12.7, tp.Tools[1].Diameter, 9);
        Assert.Equal(25.4, tp.Tools[1].FluteLength, 9);
    }

    [Fact]
    public void Compensation_radius_and_feed_are_in_inches()
    {
        var tp = Run("G20 G90 G10 L12 P1 R0.25", "T1 M6", "G0 X0 Y-1", "G41 D1 G1 X0 Y0 F10", "X1", "G40 G0 X2 Y-1", "M30");
        Assert.Contains(tp.Moves, m => m.CompensationRadius > 0 && Math.Abs(m.CompensationRadius - 6.35) < 1e-9);
        Assert.Equal(254, tp.ProgrammedMoves.First(m => m.Kind == MoveKind.Linear).Feed, 9);
    }

    [Fact]
    public void Metric_stays_metric()
    {
        var tp = Run("(T1 D10)", "G21", "T1 M6", "G0 X10", "M30");
        Assert.False(tp.InchUnits);
        Assert.Equal(10, tp.Tools[1].Diameter, 9);
    }

    [Fact]
    public void G20_in_a_comment_does_not_count()
    {
        var tp = Run("(NOTE: NO G20 HERE)", "(T1 D10)", "T1 M6", "G0 X10", "M30");
        Assert.False(tp.InchUnits);
    }

    [Fact]
    public void Wire_header_is_scaled_in_an_inch_program()
    {
        var tp = Run("H001 = + 00000.00863 (1ST);", "TN 0.5;", "G20", "G92 X0 Y0", "G41 H001", "G01 X1", "G40 X2", "M02");
        Assert.Equal(0.00863 * 25.4, tp.Wire!.Offsets[1].Value, 9);
        Assert.Equal(12.7, tp.Wire.TableToNext!.Value, 9);
    }
}

public class MachineHomeTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    [Fact]
    public void G53_Z_goes_up_above_the_part_before_the_first_XY_move()
    {
        // A common start: home in Z first, then XY, then G43 down.
        var tp = Run("(T1 D=0.5 CR=0. - flat end mill)", "G90 G94 G17", "G20", "G53 G0 Z0.",
            "T1 M6", "G54", "G0 X3.25 Y2.5", "G43 Z1.5 H1", "G1 Z0.5 F92.", "M30");

        // Home before any move only says where the tool is: no move drawn up from (0,0,0).
        var xy = tp.Moves[0];
        Assert.True(xy.IsRapid);
        Assert.Equal(1.5 * 25.4 + 25, xy.Start.Z, 6);             // above the highest Z of the program
        Assert.Equal(xy.Start.Z, xy.End.Z, 9);                     // XY travel stays up there
        Assert.Equal(3.25 * 25.4, xy.End.X, 6);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
    }

    [Fact]
    public void G91_G28_Z0_goes_home_in_Z()
    {
        var tp = Run("G90 G0 X10 Y10 Z5", "G1 Z-2 F100", "G91 G28 Z0", "G90", "G0 X50");
        Assert.True(tp.Moves[^2].End.ApproximatelyEquals(new Vec3(10, 10, 5 + 25)));
        Assert.Equal(30, tp.Moves[^1].End.Z, 9);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning);
    }

    [Fact]
    public void G53_X_Y_are_left_out_with_a_note()
    {
        var tp = Run("G0 X5 Y5 Z5", "G53 G0 Y0.", "G0 X6");
        Assert.True(tp.Moves[^1].End.ApproximatelyEquals(new Vec3(6, 5, 5)));
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Info && d.Message.Contains("G53"));
    }

    [Theory]
    [InlineData("G1 X40", true)]
    [InlineData("G0 X30\nG1 X40", true)]
    [InlineData("G0 X30 Z5\nG1 X40", false)]
    [InlineData("G43 H2 Z5\nG1 X40", false)]
    [InlineData("G0 X30\nG81 X30 Y5 Z-5 R2\nG80", false)]
    [InlineData("G0 X30", false)]
    public void A_feed_move_after_a_tool_change_without_Z_is_named(string after, bool named)
    {
        var tp = Run("G21 G90", "T1 M6", "S1000 M3", "G0 X0 Y0 Z5", "G1 Z-5 F100", "X20", "T2 M6", "S1000 M3", after, "M30");
        Assert.Equal(named ? 1 : 0, tp.Diagnostics.Count(d => d.Message.Contains("no Z before it")));
    }

    [Fact]
    public void A_contour_that_a_cycle_reads_after_the_tool_change_is_no_feed_move()
    {
        var tp = Interpreter.Run(string.Join("\n", "0 BEGIN PGM POCKET MM", "1 TOOL CALL 1 Z S3000 ; D10 FLAT", "2 L X+0 Y+0 R0 FMAX M3",
            "3 CYCL DEF 14.0 CONTOUR", "4 CYCL DEF 14.1 CONTOUR LABEL1",
            "5 CYCL DEF 20 CONTOUR DATA ~", "  Q1=-4 ~", "  Q2=+1 ~", "  Q3=+0 ~", "  Q4=+0 ~", "  Q5=+0 ~", "  Q6=+2 ~", "  Q7=+50 ~", "  Q8=+0 ~", "  Q9=+1",
            "6 CYCL DEF 22 ROUGH-OUT ~", "  Q10=-4 ~", "  Q11=100 ~", "  Q12=300 ~", "  Q18=0 ~", "  Q19=0 ~", "  Q208=9999", "7 CYCL CALL", "8 L Z+50 R0 FMAX M30",
            "9 LBL 1", "10 L X-20 Y-20 RL", "11 L X+20", "12 L Y+20", "13 L X-20", "14 L Y-20", "15 LBL 0", "16 END PGM POCKET MM"),
            new InterpreterOptions { Dialect = Dialect.HeidenhainIso });
        Assert.Contains(tp.Moves, m => m.End.Z == -4);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Message.Contains("no Z before it"));
    }
}

public class AutoStockTopTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    [Fact]
    public void Z0_at_the_bottom_with_high_feed_linking_puts_the_top_at_the_highest_cut_level()
    {
        // Z0 at the bottom of the part and "high feed" (G1 F500 instead of G0): links at Z1.0 / Z1.5 and
        // plunges from the retract height must not raise the stock up to the clearance plane.
        var tp = Run("G20", "G53 G0 Z0.", "T1 M6 (D=0.5)", "G0 X0 Y0", "G43 Z1.5 H1",
            "G0 Z0.85", "G1 Z0.75 F92.", "X3.", "Y2.", "X0", "Y0",
            "G1 Z1. F500.", "X1. Y1.", "G1 Z0.70 F92.", "X2.", "Y1.5", "X1.", "Y1.",
            "G1 Z1.5 F500.", "X0 Y0", "G0 Z1.5", "M30");

        var stock = StockBox.Auto(tp)!;
        Assert.Equal(0.75 * 25.4, stock.Max.Z, 6);

        var (_, collisions) = MaterialSimulation.RunAll(tp, stock, 400);
        Assert.DoesNotContain(collisions, c => c.Kind == CollisionKind.Rapid);
    }

    [Fact]
    public void Linking_feed_is_four_times_the_usual_feed()
    {
        var tp = Run("G0 Z5", "G1 Z-1 F100", "X50", "G1 Z5 F2000", "X0", "G1 Z-1 F100", "Y50");
        Assert.Equal(400, StockBox.LinkingFeed(tp), 9);
    }
}

public class ControlCharacterTests
{
    [Fact]
    public void Tape_control_characters_and_a_bom_are_ignored()
    {
        var tp = Interpreter.Run("\uFEFF%\nO1\n\u0012G0 X10.\nG1 X20. F100\n\u0014\n\u001A");
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
        Assert.Equal(20, tp.Moves[^1].End.X, 9);
    }
}
