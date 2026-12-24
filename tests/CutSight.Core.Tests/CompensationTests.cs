using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

public class CompensationTests
{
    private const double Tol = 1e-6;

    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static void AssertPoint(double x, double y, Vec3 actual, string what)
    {
        Assert.True(Math.Abs(actual.X - x) < Tol && Math.Abs(actual.Y - y) < Tol,
            $"{what}: expected ({x}, {y}), got {actual}");
    }

    private static void AssertNoErrors(Toolpath tp) =>
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

    [Fact]
    public void Outside_square_gets_offset_sides_and_corner_arcs()
    {
        // Square 40 × 30, climb milling outside: clockwise with G41, R5.
        var tp = Run(
            "G90 G17 G0 X-10 Y-10",
            "G10 L12 P1 R5.",
            "G41 D1 G1 X0 Y0 F500",
            "Y30",
            "X40",
            "Y0",
            "X0",
            "G40 X-10 Y-10");

        AssertNoErrors(tp);
        Assert.True(tp.HasCompensation);
        var c = tp.Moves.Where(m => m.Line >= 2).ToList();
        Assert.Equal(9, c.Count);

        AssertPoint(-5, 0, c[0].End, "start-up: perpendicular to the next move");
        AssertPoint(-5, 30, c[1].End, "left side");
        Assert.Equal(MoveSource.CornerArc, c[2].Source);
        Assert.Equal(MoveKind.ArcClockwise, c[2].Kind);
        AssertPoint(0, 30, c[2].Center, "corner arc centre");
        AssertPoint(0, 35, c[2].End, "after the first corner");
        AssertPoint(40, 35, c[3].End, "top side");
        AssertPoint(45, 30, c[4].End, "second corner");
        AssertPoint(45, 0, c[5].End, "right side");
        AssertPoint(40, -5, c[6].End, "third corner");
        AssertPoint(0, -5, c[7].End, "bottom side, ends perpendicular before G40");
        AssertPoint(-10, -10, c[8].End, "cancel");
        Assert.Equal(MoveSource.Program, c[8].Source);

        // The programmed contour is kept as written.
        AssertPoint(0, 30, tp.ProgrammedMoves.First(m => m.Line == 3).End, "programmed");
    }

    [Fact]
    public void Inside_corner_is_trimmed_at_the_intersection()
    {
        var tp = Run(
            "G10 L12 P1 R5",
            "G0 X-10 Y0",
            "G41 D1 G1 X0 Y0 F100",
            "X20",
            "Y20",
            "G40 X30 Y30");

        AssertNoErrors(tp);
        var c = tp.Moves.Where(m => m.Line >= 2).ToList();
        Assert.Equal(4, c.Count);
        AssertPoint(0, 5, c[0].End, "start-up");
        AssertPoint(15, 5, c[1].End, "trimmed at the inside corner");
        AssertPoint(15, 20, c[2].End, "end perpendicular before G40");
        AssertPoint(30, 30, c[3].End, "cancel");
    }

    [Fact]
    public void G42_puts_the_tool_on_the_right()
    {
        var tp = Run(
            "G10 L12 P1 R5",
            "G0 X-10 Y0",
            "G42 D1 G1 X0 Y0 F100",
            "X20",
            "Y20",
            "G40 X30 Y30");

        AssertNoErrors(tp);
        var c = tp.Moves.Where(m => m.Line >= 2).ToList();
        AssertPoint(0, -5, c[0].End, "start-up on the right");
        AssertPoint(20, -5, c[1].End, "right side of X+");
        Assert.Equal(MoveKind.ArcCounterClockwise, c[2].Kind);
        AssertPoint(25, 0, c[2].End, "outside corner when turning left");
        AssertPoint(25, 20, c[3].End, "right side of Y+");
    }

    [Fact]
    public void Arc_offset_changes_the_radius()
    {
        // CCW half circle R10 with the tool on the left (inside): offset radius 5.
        var tp = Run(
            "G10 L12 P1 R5",
            "G0 X20 Y0",
            "G41 D1 G1 X10 Y0 F100",
            "G3 X-10 Y0 I-10 J0",
            "G40 G1 X-20 Y0");

        AssertNoErrors(tp);
        var arc = tp.Moves.Single(m => m.Line == 3);
        Assert.Equal(MoveSource.Compensated, arc.Source);
        AssertPoint(5, 0, arc.Start, "arc start");
        AssertPoint(-5, 0, arc.End, "arc end");
        var (r0, r1) = ArcMath.Radii(arc);
        Assert.Equal(5, r0, 9);
        Assert.Equal(5, r1, 9);
        Assert.Equal(Math.PI, ArcMath.Sweep(arc), 9);
    }

    [Fact]
    public void Full_circle_profile_starts_and_ends_perpendicular()
    {
        var tp = Run(
            "T1 M6 (D10 FLAT END MILL)",
            "G0 X45 Y0",
            "G41 D1 G1 X35 Y0 F800",
            "G2 X35 Y0 I-35 J0",
            "G40 G1 X45 Y0");

        AssertNoErrors(tp);
        var circle = tp.Moves.Single(m => m.Line == 3);
        AssertPoint(40, 0, circle.Start, "start");
        AssertPoint(40, 0, circle.End, "end");
        Assert.Equal(-2 * Math.PI, ArcMath.Sweep(circle), 9);
        Assert.Equal(40, ArcMath.Radii(circle).Start, 9);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Info && d.Message.Contains("tool comment"));
    }

    [Fact]
    public void Tool_that_does_not_fit_is_an_interference_error()
    {
        // A 4 mm step with an R5 tool: the compensated move would run backwards.
        var tp = Run(
            "G10 L12 P1 R5",
            "G0 X-10 Y0",
            "G41 D1 G1 X0 Y0 F100",
            "X20",
            "Y4",
            "X40",
            "G40 X50 Y10");

        Assert.Contains(tp.Diagnostics, d => d.Line == 4 && d.Severity == DiagnosticSeverity.Error && d.Message.Contains("interference"));
    }

    [Fact]
    public void Tool_larger_than_an_inside_arc_is_an_error()
    {
        var tp = Run(
            "G10 L12 P1 R12",
            "G0 X20 Y0",
            "G41 D1 G1 X10 Y0 F100",
            "G3 X-10 Y0 I-10 J0",
            "G40 G1 X-20 Y0");

        Assert.Contains(tp.Diagnostics, d => d.Line == 3 && d.Severity == DiagnosticSeverity.Error && d.Message.Contains("arc radius"));
    }

    [Fact]
    public void Z_moves_keep_the_offset()
    {
        var tp = Run(
            "G10 L12 P1 R5",
            "G0 X-10 Y0",
            "G41 D1 G1 X0 Y0 F100",
            "Z-1",
            "X20",
            "G40 X30");

        AssertNoErrors(tp);
        var c = tp.Moves.Where(m => m.Line >= 2).ToList();
        AssertPoint(0, 5, c[0].End, "start-up looks past the Z move");
        AssertPoint(0, 5, c[1].End, "Z move stays at the offset");
        Assert.Equal(-1, c[1].End.Z, 9);
        AssertPoint(20, 5, c[2].End, "offset line");
        AssertPoint(30, 0, c[3].End, "cancel");
    }

    [Fact]
    public void Wear_adds_to_the_geometry()
    {
        var tp = Run(
            "G10 L12 P1 R5",
            "G10 L13 P1 R-0.1",
            "G0 X-10 Y0",
            "G41 D1 G1 X0 Y0 F100",
            "X20",
            "G40 X30");

        AssertPoint(0, 4.9, tp.Moves.Single(m => m.Line == 3).End, "radius 4.9");
    }

    [Fact]
    public void Configured_radius_is_used_when_the_program_sets_none()
    {
        var options = new InterpreterOptions { CutterRadii = new Dictionary<int, double> { [3] = 2 } };
        var tp = Interpreter.Run("G0 X-10 Y0\nG41 D3 G1 X0 Y0 F100\nX20\nG40 X30", options);
        AssertPoint(0, 2, tp.Moves.Single(m => m.Line == 1).End, "radius 2 from the options");
    }

    [Fact]
    public void Tool_list_in_the_header_gives_the_diameter()
    {
        var tp = Run(
            "(T2 D=6. CR=0. - ZMIN=-5. - flat end mill)",
            "T2 M6",
            "G0 X-10 Y0",
            "G41 D2 G1 X0 Y0 F100",
            "X20",
            "G40 X30");

        AssertPoint(0, 3, tp.Moves.Single(m => m.Line == 3).End, "radius 3 from the header");
    }

    [Fact]
    public void Unknown_radius_keeps_the_programmed_path_with_a_warning()
    {
        var tp = Run("G0 X-10 Y0", "G41 D1 G1 X0 Y0 F100", "X20", "G40 X30");

        Assert.False(tp.HasCompensation);
        AssertPoint(0, 0, tp.Moves[1].End, "programmed");
        Assert.Single(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("radius"));
    }

    [Fact]
    public void Negative_radius_swaps_the_side()
    {
        var tp = Run(
            "G10 L12 P1 R-5",
            "G0 X-10 Y0",
            "G41 D1 G1 X0 Y0 F100",
            "X20",
            "G40 X30");

        AssertPoint(0, -5, tp.Moves.Single(m => m.Line == 2).End, "G41 with R-5 acts as G42");
    }

    [Fact]
    public void Wear_from_the_program_is_added_to_a_radius_from_elsewhere()
    {
        var tp = Run("(T1 D10.)", "T1 M6", "G10 L13 P1 R0.2", "G0 X-10 Y0", "G41 D1 G1 X0 Y0 F100", "X20", "G40 X30");

        AssertPoint(0, 5.2, tp.Moves.Single(m => m.Line == 4).End, "5 from the comment and 0.2 of wear");
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("wear 0.2"));
    }

    [Fact]
    public void Move_indexes_follow_the_tool_centre_path()
    {
        var tp = Run(
            "G90 G17 G0 X-10 Y-10",
            "G10 L12 P1 R5.",
            "G41 D1 G1 X0 Y0 F500",
            "Y30",
            "X40",
            "G40 X50 Y50");

        for (int i = 0; i < tp.Moves.Count; i++)
            Assert.Equal(i, tp.Moves[i].Index);
        Assert.Equal(2, tp.MovesOnLine(3).Count); // the side and its corner arc
    }

    [Fact]
    public void Tool_centre_moves_point_back_to_the_programmed_move()
    {
        var tp = Run(
            "G90 G17 G0 X-10 Y-10",
            "G10 L12 P1 R5.",
            "G41 D1 G1 X0 Y0 F500",
            "Y30",
            "X40",
            "G40 X50 Y50");

        foreach (var move in tp.Moves)
            Assert.Equal(move.Line, tp.ProgrammedMoves[move.ProgramIndex].Line);

        // The side Y30 and its corner arc both come from programmed move 2; the arc is the last one.
        int programmed = tp.ProgrammedMovesOnLine(3).Single();
        int last = tp.LastMoveFor(programmed);
        Assert.Equal(MoveSource.CornerArc, tp.Moves[last].Source);
    }

    [Fact]
    public void Without_compensation_both_paths_are_the_same()
    {
        var tp = Run("G0 X10", "G1 Y10 F100");
        Assert.False(tp.HasCompensation);
        Assert.Equal(1, tp.LastMoveFor(1));
        Assert.Equal(new[] { 1 }, tp.ProgrammedMovesOnLine(1));
    }

    [Fact]
    public void Rounded_tangent_arcs_join_without_warnings()
    {
        // An S-curve of a small G2 (R2.1) and a large G3 (R14.9), written with 3
        // decimals: the offsets (R8.1 and R8.9) only touch, and must not be reported as missing.
        var tp = Interpreter.Run(string.Join("\n",
            "G10 L12 P1 R6.",
            "G0 X-11.819 Y-4.95 Z5.",
            "G1 Z-1. F500",
            "G1 G41 D1 X-1.819 Y1.05",
            "G2 X-0.365 Y2.068 I1.819 J-1.05",
            "G3 X4.498 Y3.838 I-2.587 J14.674",
            "G1 X8.828 Y6.338",
            "G1 G40 X13.828 Y-1.662"));
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
    }

    [Fact]
    public void Rounded_fillet_inside_a_large_arc_is_not_interference()
    {
        // A wire die's tooth tip: an R0.23 fillet tangent inside an R27.51 arc, 4 decimals, offset 0.252.
        var tp = Interpreter.Run(string.Join("\n",
            "G10 L12 P1 R0.252",
            "G0 X1.6761 Y-24.4608 Z5.",
            "G1 Z-1. F100",
            "G1 G41 D1 X-1.3239 Y-25.4608",
            "G1 X-2.1692 Y-27.2734",
            "G2 X-2.3977 Y-27.4053 I-0.2085 J0.0972",
            "G2 X-11.6262 Y-24.9325 I2.3977 J27.4053",
            "G1 G40 X-13.6262 Y-21.9325"));
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
        var arcs = tp.Moves.Where(m => m.IsArc).ToList();
        Assert.All(arcs, a => Assert.True(Math.Abs(ArcMath.Sweep(a)) < Math.PI, $"arc on line {a.Line} sweeps {ArcMath.Sweep(a)}"));
    }

    [Fact]
    public void A_short_move_nearly_tangent_to_the_next_arc_is_no_interference()
    {
        // CAM output rounded to 0.001: a 0.088 mm move meets a R2 arc at 0.086° (an inside corner
        // with the tool on the outside), so the offset line and circle cross a hair before the move
        // starts. The control runs it; it is rounding, not a tool that does not fit.
        var tp = Run(
            "G90 G17",
            "G10 L12 P1 R6.",
            "G0 X12. Y0",
            "G1 G41 D1 X7.532 Y-5.177 F500",
            "X7.481 Y-6.611",
            "X7.475 Y-6.699",
            "G2 X6.252 Y-8.411 I-1.995 J.133",
            "G1 X4.407 Y-9.183",
            "G40 X0 Y-20.",
            "M30");
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var arc = Assert.Single(tp.Moves, m => m.IsArc && m.Source == MoveSource.Compensated);
        Assert.Equal(8, Math.Sqrt(Math.Pow(arc.End.X - arc.Center.X, 2) + Math.Pow(arc.End.Y - arc.Center.Y, 2)), 2);
        // Fanuc's direction check (B-64604EN-2 §6.7.6) stops even without real overcutting: a warning.
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Line == 5 && d.Message.Contains("PS0041", StringComparison.Ordinal));

        // A Heidenhain TNC computes the inside corner (TNC 640 ISO manual, radius compensation): no message.
        var tnc = Interpreter.Run(string.Join("\n",
            "%T G71",
            "N10 G99 T1 L0 R6",
            "N20 T1 G17",
            "N30 G0 X12 Y0",
            "N40 G1 G41 X7.532 Y-5.177 F500",
            "N50 X7.481 Y-6.611",
            "N60 X7.475 Y-6.699",
            "N70 G2 X6.252 Y-8.411 I5.48 J-6.566",
            "N80 G1 X4.407 Y-9.183",
            "N90 G40 X0 Y-20",
            "N99999999 %T G71"), new InterpreterOptions { Dialect = Dialect.HeidenhainIso });
        Assert.DoesNotContain(tnc.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning && d.Message.Contains("PS0041", StringComparison.Ordinal));
        Assert.Single(tnc.Moves, m => m.IsArc && m.Source == MoveSource.Compensated);
    }

    [Fact]
    public void A_real_interference_on_a_short_move_is_still_an_error()
    {
        // A 1 mm step inward between two parallel moves: an R6 tool does not fit.
        var tp = Run(
            "G90 G17",
            "G10 L12 P1 R6.",
            "G0 X-10. Y10.",
            "G1 G41 D1 X0 Y0 F500",
            "X20.",
            "Y1.",
            "X40.",
            "G40 X50. Y10.",
            "M30");
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("PS0041", StringComparison.Ordinal));
    }
}
