using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Heidenhain ISO and MAHO / Philips 432 cases found in review.</summary>
public class ControlReviewTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static void NoErrors(Toolpath tp) =>
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

    private static void Near(Vec3 expected, Vec3 actual) =>
        Assert.True(expected.ApproximatelyEquals(actual, 1e-6), $"expected {expected}, got {actual}");

    private static List<Move> Plunges(Toolpath tp) => tp.Moves
        .Where(m => m.Kind == MoveKind.Linear && m.End.Z < m.Start.Z - 1e-9
            && Math.Abs(m.End.X - m.Start.X) < 1e-9 && Math.Abs(m.End.Y - m.Start.Y) < 1e-9)
        .ToList();

    [Fact]
    public void Heidenhain_file_saved_on_the_control_with_g79()
    {
        var tp = Run(
            "%T1 G71 *",
            "N10 G99 T1 L+0 R+2.5 *",
            "N20 T1 G17 S2000 *",
            "N30 G00 G90 Z+100 *",
            "N40 G200 DRILLING",
            "  Q200=2 ;SET-UP CLEARANCE",
            "  Q201=-15 ;DEPTH",
            "  Q206=150 ;FEED",
            "  Q202=5 ;PLUNGING DEPTH",
            "  Q210=0 ;DWELL TOP",
            "  Q203=+0 ;SURFACE",
            "  Q204=50 ;2ND SET-UP CLEARANCE",
            "  Q211=0 ;DWELL DEPTH *",
            "N50 X+30 Y+20 M3 *",
            "N60 G79 *",
            "N70 X+70 *",
            "N80 G79 *",
            "N90 M30 *",
            "N99999999 %T1 G71 *");
        NoErrors(tp);
        var plunges = Plunges(tp);
        Assert.Equal(6, plunges.Count);
        Assert.Equal(new[] { -5.0, -10, -15, -5, -10, -15 }, plunges.Select(m => Math.Round(m.End.Z, 6)));
        Assert.Equal(150, plunges[0].Feed, 6);
        Assert.Equal(50, tp.Moves[^1].End.Z, 6);
    }

    [Fact]
    public void Heidenhain_circle_centre_stays_and_follows_g91()
    {
        var tp = Run("%T2 G71", "N10 G99 T1 L+0 R+5", "N20 T1 G17 S3000", "N30 G00 G90 X+60 Y+50 Z+2", "N40 G01 Z-2 F200",
            "N50 I+50 J+50", "N60 G03 X+40 Y+50", "N70 G03 X+60 Y+50", "N80 G91 G02 X-20 Y+0 I-10 J+0", "N90 M30");
        NoErrors(tp);
        var arcs = tp.Moves.Where(m => m.IsArc).ToList();
        Assert.Equal(3, arcs.Count);
        Assert.All(arcs, a => Near(new Vec3(50, 50, a.Center.Z), a.Center with { Z = a.Center.Z }));
        Assert.All(arcs, a => Assert.Equal(50, a.Center.X, 6));
    }

    [Fact]
    public void Heidenhain_codes_do_not_take_their_fanuc_meaning()
    {
        var tp = Run("%T3 G71", "N10 T1 G17 S3000", "N20 G00 G90 X+0 Y+0 Z+50", "N30 G01 Z+10 F500",
            "N40 G54 X+100 Y+0 Z+0", "N50 G73 G90 H+0", "N60 X+10 Y+10", "N70 G04 F2", "N80 X+20", "N90 M30");
        NoErrors(tp);
        Assert.DoesNotContain(tp.Moves, m => m.End.Z < 10 - 1e-9);
        var last = tp.Moves[^1];
        Assert.Equal(120, last.End.X, 6);
        Assert.Equal(500, last.Feed, 6);
    }

    [Fact]
    public void Heidenhain_fn_q_in_coordinates_and_label_subprogram()
    {
        var tp = Run("%T4 G71", "N10 G99 T1 L+0 R+5", "N20 T1 G17 S3000", "N30 D00 Q1 P01 -2",
            "N40 G00 G90 X-20 Y+0 Z+2", "N50 G01 Z+Q1 F200", "N60 G41 X+0 Y+0", "N70 X+50", "N80 G40 X+60 Y-20",
            "N90 G00 Z+50", "N100 L1,0", "N110 M30", "N120 G98 L1", "N130 G00 X+0 Y+0", "N140 G01 Z-1 F100",
            "N150 G00 Z+50", "N160 G98 L0");
        NoErrors(tp);
        Assert.Contains(tp.Moves, m => m.Line == 5 && Math.Abs(m.End.Z + 2) < 1e-9);
        Assert.Equal(5, tp.ProgrammedMoves.Single(m => m.Line == 7).CompensationRadius, 6);
        Assert.Contains(Plunges(tp), m => m.Line == 14 && Math.Abs(m.End.Z + 1) < 1e-9);
    }

    [Fact]
    public void Heidenhain_label_above_repeats_the_section()
    {
        var tp = Run("%T6 G71", "N10 G00 G90 X+0 Y+0 Z+5", "N20 G98 L1", "N30 G91 G00 X+10", "N40 G90", "N50 L1,2", "N60 M30");
        NoErrors(tp);
        Assert.Equal(new[] { 10.0, 20, 30 }, tp.Moves.Skip(1).Select(m => Math.Round(m.End.X, 6)));
    }

    [Fact]
    public void Heidenhain_cycle_parameters()
    {
        var tp = Run("%T5 G71", "N10 T1 G17 S1000", "N20 G00 G90 Z+100",
            "N30 G200 Q200=2 Q201=-10 Q206=100 Q202=10 Q210=0 Q203=+0 Q204=20 Q211=0",
            "N40 G207 Q200=2 Q201=-12 Q239=+1.5 Q203=+0 Q204=20",
            "N50 X+10 Y+0 M99",
            "N60 G240 Q200=2 Q343=1 Q201=+0 Q344=-9 Q206=100 Q211=0 Q203=+0 Q204=20",
            "N70 X+20 M99",
            "N80 G200 Q200=2 Q201=+5 Q206=100 Q202=5 Q210=0 Q203=+0 Q204=20 Q211=0",
            "N90 X+30 M99",
            "N100 M30");
        var plunges = Plunges(tp);
        var tap = plunges.Single(m => m.Line == 5);
        Assert.Equal(1500, tap.Feed, 6);
        Assert.Equal(-12, tap.End.Z, 6);
        Assert.Equal(-4.5, plunges.Single(m => m.Line == 7).End.Z, 6);
        Assert.DoesNotContain(plunges, m => m.Line == 9);
        Assert.Contains(tp.Diagnostics, d => d.Line == 9 && d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Heidenhain_program_name_with_a_dash()
    {
        Assert.Same(Dialect.HeidenhainIso, Dialect.Detect(["%FB-1 G71", "N10 G00 X+0", "N99999999 %FB-1 G71"]));
        var tp = Run("%FB-1 G71", "N10 G00 G90 X+5 Y+0 Z+5", "N99999999 %FB-1 G71");
        NoErrors(tp);
    }

    private static readonly string[] PhilipsHead = ["%PM", "N9001", "N1( T1 MILL D:10.0 )", "N2 T1 M6", "N3 S1000 M3"];

    private static Toolpath RunPhilips(params string[] lines) => Run([.. PhilipsHead, .. lines, "M30"]);

    [Fact]
    public void Philips_g83_first_peck_k_then_smaller_by_i()
    {
        var tp = RunPhilips("G0 X0 Y0 Z50.", "G83 Y2. Z-20. K5. I1. B10. F100", "G79 X0 Y0 Z0.");
        NoErrors(tp);
        Assert.Equal(new[] { -5.0, -9, -12, -14, -15, -16, -17, -18, -19, -20 },
            Plunges(tp).Select(m => Math.Round(m.End.Z, 6)));
        Assert.Equal(12, tp.Moves[^1].End.Z, 6); // surface + Y + B
    }

    [Fact]
    public void Philips_arc_centre_is_from_the_start_with_g91()
    {
        var tp = RunPhilips("G0 X0 Y0 Z5.", "G1 Z-1. F200", "G91 G1 X10.", "G3 X10. Y10. I0 J10.");
        NoErrors(tp);
        var arc = Assert.Single(tp.Moves, m => m.IsArc);
        Assert.Equal(10, arc.Center.X, 6);
        Assert.Equal(10, arc.Center.Y, 6);
        Near(new Vec3(20, 10, -1), arc.End);
    }

    [Fact]
    public void Philips_g43_stops_before_and_g44_beyond_the_point()
    {
        var tp = RunPhilips("G0 X-50. Y0 Z-5.", "G1 G43 X0 F300", "G0 Z50.", "X-50.", "Z-5.", "G1 G44 X0");
        NoErrors(tp);
        Assert.Equal(-5, tp.Moves.Single(m => m.Line == 6).End.X, 6);
        Assert.Equal(5, tp.Moves.Single(m => m.Line == 10).End.X, 6);
    }

    [Fact]
    public void Philips_g41_with_an_arc_after_the_approach()
    {
        var tp = RunPhilips("G0 X-30. Y0 Z-1.", "G43 X-20. Y0", "G41 G2 X20. Y0 I0 J0 F300", "G40", "G1 X-30.");
        NoErrors(tp);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Message.Contains("must start on a straight move"));
    }

    [Fact]
    public void Philips_blank_and_zero_shift()
    {
        var tp = RunPhilips("G99 X-50. Y-30. Z0 I100. J20. K60.", "G0 X0 Y0 Z50.", "G92 X10.", "G0 X0");
        NoErrors(tp);
        Assert.DoesNotContain(tp.Moves, m => Math.Abs(m.End.X + 50) < 1e-9);
        Assert.Equal(10, tp.Moves[^1].End.X, 6);
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("Blank (G99)"));
    }

    [Fact]
    public void Num_style_g79_is_not_read_as_philips()
    {
        Assert.Same(Dialect.Generic, Dialect.Detect(["G81 X10 Y10 Z-5 ER2 F100", "G79 N20", "G2 X20 Y0 I5 J0"]));
    }

    // Philips Programming Manual CNC 3460/700 (432 M700), 891025.

    [Fact]
    public void Philips_g43_g44_are_modal_per_axis_as_in_the_manual_example()
    {
        // Example 6.2.1.-1 (p. 6-8), with a mill of D10: the tool tip 5 before / past each edge.
        var tp = RunPhilips("G0 X200. Y-20. Z-5.", "G43 X150.", "G1 F200", "G44 Y80.", "X0", "Y0", "X150.", "G40 Y-20.", "G0 X200.");
        NoErrors(tp);
        Vec3 EndOf(int line) => tp.Moves.Last(m => m.Line == line).End;
        Near(new Vec3(155, -20, -5), EndOf(6));
        Near(new Vec3(155, 85, -5), EndOf(8));
        Near(new Vec3(-5, 85, -5), EndOf(9));
        Near(new Vec3(-5, -5, -5), EndOf(10));
        Near(new Vec3(155, -5, -5), EndOf(11));
        Near(new Vec3(150, -20, -5), EndOf(12)); // G40: onto the programmed X150 too
        Near(new Vec3(200, -20, -5), EndOf(13));
    }

    [Fact]
    public void Philips_g0_uses_the_positioning_logic()
    {
        // p. 5-1: towards the part the plane first, then the tool axis; away from it the other way round.
        var tp = RunPhilips("G0 X0 Y0 Z50.", "G0 X20. Y10. Z5.", "G0 X0 Y0 Z60.");
        var down = tp.Moves.Where(m => m.Line == 6).ToList();
        Assert.Equal(2, down.Count);
        Near(new Vec3(20, 10, 50), down[0].End);
        Near(new Vec3(20, 10, 5), down[1].End);
        var up = tp.Moves.Where(m => m.Line == 7).ToList();
        Assert.Equal(2, up.Count);
        Near(new Vec3(20, 10, 60), up[0].End);
        Near(new Vec3(0, 0, 60), up[1].End);
    }

    [Fact]
    public void Philips_after_g79_a_move_in_the_plane_goes_onto_the_surface()
    {
        // p. 8-7, remark 1: the Z of the G79 block is the programmed position of the tool axis.
        var tp = RunPhilips("G0 X0 Y0 Z50.", "G81 Y2. Z-5. F100", "G79 X0 Y0 Z0.", "G0 X20.");
        NoErrors(tp);
        Near(new Vec3(20, 0, 0), tp.Moves.Last(m => m.Line == 8).End);
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("stands on the surface"));
    }

    [Fact]
    public void Philips_g51_to_g59_cancel_the_g92_shift()
    {
        // p. 4-7: the datum point shifts are cancelled when one of G51 to G59 is executed.
        var tp = RunPhilips("G0 X0 Y0 Z50.", "G92 X10.", "G0 X0", "G52", "G0 X0", "G92 X10.", "G0 X0", "G54", "G0 X0");
        Assert.Equal(10, tp.Moves.Last(m => m.Line == 7).End.X, 6);
        Assert.Equal(0, tp.Moves.Last(m => m.Line == 9).End.X, 6);
        Assert.Equal(10, tp.Moves.Last(m => m.Line == 11).End.X, 6);
        Assert.Equal(0, tp.Moves.Last(m => m.Line == 13).End.X, 6);
    }

    [Fact]
    public void Philips_codes_are_not_read_as_fanuc()
    {
        // Table 2.-1: G74 is a rapid related to the reference point, G66 / G67 the direction of the
        // tool length, G25 / G26 the feed override: no tapping cycle, macro call or unknown code.
        var tp = RunPhilips("G0 X0 Y0 Z50.", "G25", "G66", "G74 X0 Y0 Z0", "G0 X10.", "G67");
        Assert.DoesNotContain(tp.Diagnostics, d => d.Message.Contains("Unknown"));
        Assert.Contains(tp.Diagnostics, d => d.Line == 8 && d.Message.Contains("G74"));
        // Z related to the reference point: up and clear of the part, not to Z0 of the program.
        var home = Assert.Single(tp.Moves, m => m.Line == 8);
        Assert.True(home.IsRapid && home.End.Z > 50 && home.End.X == home.Start.X);
        Assert.Equal(10, tp.Moves.Last(m => m.Line == 9).End.X, 6);
    }

    [Fact]
    public void Heidenhain_g80_is_the_tilted_plane_not_a_cycle_cancel()
    {
        // TNC 640 ISO Programming User's Manual 9/2016, p. 757: G80 A+10 B+10 C+15 tilts, G80 resets.
        var tp = Run("%T3 G71 *", "N10 G99 T1 L+0 R+5 *", "N20 T1 G17 S3000 *", "N30 G00 G90 X+0 Y+0 Z+50 *",
            "N40 G80 A+10 B+0 C+0 *", "N50 G00 X+20 *", "N60 G80 *", "N70 M30 *", "N99999999 %T3 G71 *");
        Assert.Contains(tp.Diagnostics, d => d.Line == 4 && d.Message.Contains("Tilted working plane"));
        Assert.DoesNotContain(tp.Diagnostics, d => d.Message.Contains("Axis A"));
        Assert.DoesNotContain(tp.Diagnostics, d => d.Line == 6 && d.Severity != DiagnosticSeverity.Info);
        Assert.Equal(20, tp.Moves.Last(m => m.Line == 5).End.X, 6);
    }
}
