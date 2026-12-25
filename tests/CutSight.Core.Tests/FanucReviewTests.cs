using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Fanuc / Haas milling cases found in review.</summary>
public class FanucReviewTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static void NoErrors(Toolpath tp) =>
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

    [Fact]
    public void G87_back_bores_upwards_from_r_under_the_part()
    {
        var tp = Run("G90 G0 X0 Y0 Z50.", "G98 G87 X20. Z-10. R-35. Q1. F80", "G80");
        NoErrors(tp);
        var ends = tp.Moves.Skip(1).Select(m => (m.Kind, m.End.X, m.End.Z)).ToList();
        Assert.Equal((MoveKind.Rapid, 20, 50), ends[0]);
        Assert.Equal((MoveKind.Rapid, 20, -35), ends[1]);
        Assert.Equal((MoveKind.Linear, 20, -10), ends[2]);
        Assert.Equal((MoveKind.Rapid, 20, 50), ends[3]);
    }

    [Fact]
    public void Haas_peck_k_is_the_minimum_peck()
    {
        var tp = Run("G20 G90 G0 X0 Y0 Z1.", "G98 G83 X1. Y1. Z-1. R.1 I.3 J.05 K.1 F10.", "G80");
        NoErrors(tp);
        var depths = tp.Moves.Where(m => m.Kind == MoveKind.Linear).Select(m => Math.Round(m.End.Z / 25.4, 4)).ToList();
        Assert.Equal(new[] { -0.2, -0.45, -0.65, -0.8, -0.9, -1.0 }, depths);
        Assert.Equal(25.4, tp.Moves[^1].End.Z, 6);
    }

    [Fact]
    public void While_loops_belong_to_each_program()
    {
        var tp = Run("O1000", "#100=0", "WHILE[#100 LT 2]DO1", "M98 P2000", "#100=#100+1", "END1", "M30",
            "O2000", "#1=0", "WHILE[#1 LT 2]DO1", "G91 G1 X10. F100", "#1=#1+1", "END1", "G90 M99");
        NoErrors(tp);
        Assert.Equal(4, tp.Moves.Count);
        Assert.Equal(40, tp.Moves[^1].End.X, 6);
    }

    [Fact]
    public void G65_arguments_do_not_change_the_feed_and_m_is_an_argument()
    {
        var tp = Run("G0 X0 Y0 Z5.", "G1 Z0 F200.", "G65 P9000 F1000. M3.", "G1 X#100", "M30",
            "O9000", "#100=#13*10", "M99");
        NoErrors(tp);
        var last = tp.Moves[^1];
        Assert.Equal(30, last.End.X, 6);
        Assert.Equal(200, last.Feed, 6);
    }

    [Fact]
    public void Unknown_system_variables_are_vacant_with_a_warning()
    {
        var tp = Run("#3901=#3901+1", "#1=#4014", "G0 X#1 Y10.", "#2=#9999", "G0 X20.");
        NoErrors(tp);
        Assert.Equal(2, tp.Moves.Count);
        Assert.Equal(54, tp.Moves[0].End.X, 6);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("#9999"));
    }

    [Fact]
    public void Work_offset_variables_are_read_and_set()
    {
        var tp = Run("G10 L2 P1 X100. Y0 Z0", "#5241=50.", "G55 G0 X#5221 Y0");
        NoErrors(tp);
        // G55 is 50 from the machine zero, G54 100: X100 in G55 is X50 in G54.
        Assert.Equal(50, Assert.Single(tp.Moves).End.X, 6);
    }

    [Fact]
    public void M97_calls_a_block_of_this_program()
    {
        var tp = Run("G0 G90 X0 Y0 Z.1", "M97 P100 L2", "M30", "N100 G91 G0 X1.", "G90 M99");
        NoErrors(tp);
        Assert.Equal(new[] { 1.0, 2.0 }, tp.Moves.Skip(1).Select(m => m.End.X).ToArray());
    }

    [Fact]
    public void M99_p_returns_to_a_block_of_the_caller()
    {
        var tp = Run("G0 X0", "M98 P10", "G0 X50.", "N20 G0 X5.", "M30", "O10", "G0 Y1.", "M99 P20");
        NoErrors(tp);
        Assert.DoesNotContain(tp.Moves, m => Math.Abs(m.End.X - 50) < 1e-9);
        Assert.Equal(5, tp.Moves[^1].End.X, 6);
    }

    [Fact]
    public void Five_digit_program_numbers_are_called_when_they_exist()
    {
        var tp = Run("G0 X10. Y10.", "M98 P10001", "M30", "O10001", "G0 X20.", "M99");
        NoErrors(tp);
        Assert.Equal(2, tp.Moves.Count);
        Assert.Equal(20, tp.Moves[^1].End.X, 6);
    }

    [Fact]
    public void Haas_bolt_circle_drills_each_hole()
    {
        var tp = Run("G90 G0 X0 Y0 Z10.", "G81 Z-5. R2. F100 L0", "G70 I20. J0 L4", "G80");
        NoErrors(tp);
        var holes = tp.Moves.Where(m => m.Kind == MoveKind.Linear).Select(m => (Math.Round(m.End.X, 6), Math.Round(m.End.Y, 6))).ToList();
        Assert.Equal(new[] { (20.0, 0.0), (0.0, 20.0), (-20.0, 0.0), (0.0, -20.0) }, holes);
    }

    [Fact]
    public void Haas_holes_along_a_line_begin_at_the_current_position()
    {
        var tp = Run("G90 G0 X10. Y5. Z10.", "G81 Z-5. R2. F100 L0", "G72 I20. J90. L3", "G80");
        NoErrors(tp);
        var holes = tp.Moves.Where(m => m.Kind == MoveKind.Linear).Select(m => (Math.Round(m.End.X, 6), Math.Round(m.End.Y, 6))).ToList();
        Assert.Equal(new[] { (10.0, 5.0), (10.0, 25.0), (10.0, 45.0) }, holes);
    }

    [Fact]
    public void Haas_g154_selects_an_additional_work_offset()
    {
        var tp = Run("G10 L20 P3 X10. Y0 Z0", "G154 P3 G0 X0 Y0");
        NoErrors(tp);
        Assert.Equal(10, Assert.Single(tp.Moves).End.X, 6);
    }

    [Fact]
    public void Common_cam_codes_are_accepted_quietly()
    {
        var haas = Run("G187 P1 E0.01", "G103 P1", "G0 X1. Y1.");
        Assert.DoesNotContain(haas.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
        var fanuc = Run("G05.1 Q1", "G8 P1", "G0 X1. Y1.");
        Assert.DoesNotContain(fanuc.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
    }

    [Fact]
    public void G95_feed_is_per_revolution()
    {
        var tp = Run("G90 G0 X0 Y0 Z0", "S2000 M3", "G95 G1 X10. F.1", "S1000 X20.", "G94 X30. F150.");
        NoErrors(tp);
        Assert.Equal(new[] { 200.0, 100, 150 }, tp.Moves.Skip(1).Select(m => Math.Round(m.Feed, 9)));
    }

    [Fact]
    public void G95_in_inches_and_without_a_speed()
    {
        var inch = Run("G20 G90 G0 X0 Y0 Z0", "S1000 M3", "G95 G1 X1. F.01");
        Assert.Equal(254, inch.Moves[^1].Feed, 6);
        var stopped = Run("G90 G0 X0 Y0 Z0", "G95 G1 X10. F.1");
        Assert.Contains(stopped.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("spindle speed"));
    }

    [Fact]
    public void G93_feed_is_one_over_the_time_of_the_move()
    {
        // F2 = half a minute for each move, in inches too.
        var tp = Run("G20 G90 G0 X0 Y0 Z0", "G93 G1 X1. F2.", "G1 X4. F2.");
        NoErrors(tp);
        Assert.Equal(new[] { 0.5, 0.5 }, tp.Moves.Skip(1).Select(m => Math.Round(m.Length / m.Feed, 9)));
    }
}
