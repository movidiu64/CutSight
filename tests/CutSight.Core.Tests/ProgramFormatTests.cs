using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// Whole programs as they are written for each control (Fanuc, Haas, Heidenhain ISO, MAHO Philips 432): their headers,
/// retracts, cycles and arcs, with invented geometry.
/// </summary>
public class ProgramFormatTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static void Near(Vec3 expected, Vec3 actual) =>
        Assert.True(expected.ApproximatelyEquals(actual, 1e-6), $"expected {expected}, got {actual}");

    private static void NoErrors(Toolpath tp) =>
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

    private static void NoWarnings(Toolpath tp) =>
        Assert.True(tp.Diagnostics.All(d => d.Severity == DiagnosticSeverity.Info),
            string.Join("\n", tp.Diagnostics.Where(d => d.Severity != DiagnosticSeverity.Info).Select(d => $"line {d.Line + 1}: {d.Message}")));

    private static int LineOf(string[] program, string start) => Array.FindIndex(program, l => l.StartsWith(start, StringComparison.Ordinal));

    /// <summary>Feed moves straight down at X / Y, by where they end.</summary>
    private static List<Vec3> Plunges(Toolpath tp, double x, double y) => tp.Moves
        .Where(m => m.Kind == MoveKind.Linear && m.End.Z < m.Start.Z - 1e-9
            && Math.Abs(m.Start.X - x) < 1e-9 && Math.Abs(m.Start.Y - y) < 1e-9
            && Math.Abs(m.End.X - x) < 1e-9 && Math.Abs(m.End.Y - y) < 1e-9)
        .Select(m => m.End).ToList();

    private static readonly string[] Fanuc =
    [
        "%",
        "O0001 (SAMPLE PART)",
        "(T1 D=10. CR=0. - FLAT END MILL)",
        "(T2 D=8. CR=0. - RIGHT HAND TAP)",
        "N10 G90 G94 G17 G49 G40 G80",
        "N15 G21",
        "N20 G28 G91 Z0.",
        "N25 G90",
        "(CONTOUR)",
        "N30 T1 M06",
        "N35 T2",
        "N40 S8000 M03",
        "N45 G17 G90 G94",
        "N50 G54",
        "N55 G68.2 X0. Y0. Z0. I0. J0. K0.",
        "N60 G53.1",
        "N65 M08",
        "N70 G05.1 Q1 R5",
        "#500=600. (CUTTING)",
        "N75 G00 X-30. Y-30.",
        "N80 G43 Z50. H01",
        "N85 G00 Z5.",
        "N90 G01 Z-2. F300.",
        "N95 G01 G41 X-20. Y-20. D01 F#500",
        "N100 Y20.",
        "N105 X20.",
        "N110 G02 X20. Y-20. I0. J-20.",
        "N115 G01 X-20.",
        "N120 G40 X-30. Y-30.",
        "N125 G00 Z50.",
        "N130 G05.1 Q0",
        "N135 M09",
        "N140 M05",
        "N145 G28 G91 Z0.",
        "N150 G90",
        "N155 G49",
        "N160 G69",
        "(TAP)",
        "N165 M01",
        "N170 T2 M06",
        "N175 T1",
        "N180 S500 M03",
        "N185 G17 G90 G94",
        "N190 G54",
        "N195 G00 X0. Y0.",
        "N200 G43 Z50. H02",
        "N205 G00 Z5.",
        "N210 G94",
        "N215 M29 S500",
        "N220 G98 G84 X0. Y0. Z-10. R2. P0 F625.",
        "N225 G80",
        "N230 G94 G04 P500",
        "N235 G94",
        "N240 M98 P1001",
        "N245 M05",
        "N250 G28 G91 Z0.",
        "N255 G90",
        "N260 G49",
        "N265 G28 G91 X0. Y0.",
        "N270 G90",
        "N275 M30",
        "",
        "O1001 (SUBPROGRAM)",
        "G00 X40. Y0.",
        "M99",
        "%",
    ];

    [Fact]
    public void Fanuc_program_runs_without_messages_and_G68_2_with_zeros_is_no_move()
    {
        var tp = Run(Fanuc);
        NoWarnings(tp);
        Assert.DoesNotContain(tp.Moves, m => m.Line == LineOf(Fanuc, "N55"));

        // The contour at the parametric feed, compensated by the radius from the tool comment.
        var side = tp.Moves.First(m => m.Line == LineOf(Fanuc, "N100"));
        Assert.Equal(600, side.Feed, 6);
        Assert.Equal(-25, side.End.X, 6);

        // Rigid tap: F625 at S500 is a pitch of 1.25.
        Assert.Equal(-10, Plunges(tp, 0, 0).Single().Z, 6);

        // The embedded subprogram after M30 runs from M98.
        Assert.Contains(tp.Moves, m => m.Line == LineOf(Fanuc, "G00 X40.") && Math.Abs(m.End.X - 40) < 1e-9);
    }

    [Fact]
    public void Fanuc_G68_2_with_angles_puts_the_moves_in_the_tilted_plane()
    {
        // Euler angles 90, 45, -90: about Y by 45°, from X20 of the work zero.
        var tp = Run("%", "O0002", "G90 G17 G21", "G54", "G68.2 X20. Y0. Z0. I90. J45. K-90.", "G53.1", "G00 X10. Y7.", "G43 Z0. H01", "G69", "G00 X1. Y2. Z30.", "M30", "%");
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Info && d.Message.Contains("Tilted working plane"));
        Assert.DoesNotContain(tp.Moves, m => m.Line == 4);
        double half = 10 * Math.Sqrt(0.5);
        var tilted = tp.Moves.Last(m => m.Line == 7).End;
        Assert.True((tilted - new Vec3(20 + half, 7, -half)).Length < 1e-6, $"{tilted}");
        Assert.Equal(new Vec3(1, 2, 30), tp.Moves[^1].End);
    }

    private static readonly string[] Haas =
    [
        "%",
        "O00001 (SAMPLE PART)",
        "(T1 D=10. CR=0. - ZMIN=-2. - FLAT END MILL)",
        "(T2 D=6.8 CR=0. TAPER=118DEG - ZMIN=-12. - DRILL)",
        "N10 G90 G17",
        "N15 G21",
        "N20 G53 G0 Z0.",
        "(FACE1)",
        "N25 T1 M6",
        "N30 S5000 M3",
        "N35 G17 G90",
        "N40 G54",
        "N45 M8",
        "N50 G1 X-30. Y0. F5000.",
        "N55 G0 G43 Z15. H1",
        "N60 T2",
        "N65 G187 P3 E0.05",
        "N70 G0 Z5.",
        "N75 G18 G2 X-25. Z0. I5. K0. F1000.",
        "N80 G1 X25.",
        "N85 G3 X30. Z5. I0. K5.",
        "N90 G0 Z15.",
        "N95 G17",
        "N100 G187",
        "N105 M9",
        "N110 M5",
        "N115 G53 G0 Z0.",
        "(DRILL1)",
        "N120 M1",
        "N125 T2 M6",
        "N130 S2000 M3",
        "N135 G17 G90",
        "N140 G54",
        "N145 M8",
        "N150 G0 X0. Y0.",
        "N155 G0 G43 Z15. H2",
        "N160 T1",
        "N165 G0 Z5.",
        "N170 G98 G73 X0. Y0. Z-12. R2. Q2. K6. F200.",
        "N175 X10.",
        "N180 G80",
        "N185 G4 P500",
        "N190 M97 P90001",
        "N195 M9",
        "N200 M5",
        "N205 G53 G0 Z0.",
        "N210 X0.",
        "N215 G53 G0 Y0.",
        "N220 M30",
        "",
        "N90001 G0 X20. Y20.",
        "M99",
        "%",
    ];

    [Fact]
    public void Haas_program_faces_in_G18_and_pecks_with_Q_and_K()
    {
        var tp = Run(Haas);
        NoErrors(tp);

        // The lead-in arc in G18 lands on the face at Z0.
        var lead = tp.Moves.First(m => m.Line == LineOf(Haas, "N75"));
        Assert.Equal(Plane.ZX, lead.Plane);
        Near(new Vec3(-25, 0, 0), lead.End);

        // G73 Q2 K6: one hole per line (K is not a repeat count here), pecks of 2 from R2, and all
        // the way back to R each time 6 more are drilled (at Z-4 and Z-10).
        var pecks = Plunges(tp, 0, 0);
        Assert.Equal(7, pecks.Count);
        Assert.Equal(-12, pecks[^1].Z, 6);
        int line = LineOf(Haas, "N170");
        var backToR = tp.Moves.Where(m => m.Line == line && m.Kind == MoveKind.Rapid && m.End.Z > m.Start.Z && Math.Abs(m.End.Z - 2) < 1e-9).ToList();
        Assert.Equal(new[] { -4.0, -10.0 }, backToR.Select(m => Math.Round(m.Start.Z, 6)));
        Assert.Equal(7, Plunges(tp, 10, 0).Count);

        // M97: the local subprogram after M30.
        Assert.Contains(tp.Moves, m => m.Line == LineOf(Haas, "N90001") && Math.Abs(m.End.X - 20) < 1e-9);
    }

    private static readonly string[] HeidenhainOld =
    [
        "%PART G71",
        ";SAMPLE PART",
        "N10 G30 G17 X-50. Y-50. Z-20.",
        "N15 G31 G90 X+50. Y+50. Z+0.",
        ";T1  D=6.8 CR=0. - ZMIN=-10. - DRILL",
        ";T2  D=8. CR=0. - ZMIN=-8. - RIGHT HAND TAP",
        "N20 G00 G40 Z+0. M91",
        ";DRILL1",
        "N25 T1 G17 S2000",
        "N30 G51 T2",
        "N35 S2000 M03",
        "N40 M08",
        "N45 G17",
        "N50 G90 G00 X+10. Y+0.",
        "N55 G00 Z+50.",
        "N60 G00 Z+5.",
        "N65 G90 G83 P01 -5. P02 -10. P03 -4. P04 0 P05 F200.",
        "N70 X+10. Y+0. M99",
        "N75 X-10. Y+0. M99",
        "N80 G17",
        "N85 G00 G40 Z+0. M91",
        ";TAP1",
        "N90 M09",
        "N95 T2 G17 S400",
        "N100 S400 M03",
        "N105 G17",
        "N110 G90 G00 X+10. Y+0.",
        "N115 G00 Z+5.",
        "N120 G90 G85 P01 -5. P02 -8. P03 +1.25",
        "N125 X+10. Y+0. M99",
        "N130 G17",
        "N135 G00 G40 Z+0. M91",
        "N140 M30",
        "N99999999 %PART G71",
    ];

    [Fact]
    public void Heidenhain_older_cycles_G83_and_G85_drill_from_where_the_tool_is()
    {
        var tp = Run(HeidenhainOld);
        NoErrors(tp);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Message.Contains("older Heidenhain cycle) is not simulated"));

        // G83: 5 above the surface (Z0), 10 deep in pecks of 4, out to the start after each.
        var first = Plunges(tp, 10, 0).Where(p => p.Z < -1e-9).ToList();
        Assert.Equal(new[] { -4.0, -8.0, -10.0, -8.0 }, first.Select(p => Math.Round(p.Z, 6)));
        Assert.Equal(new[] { -4.0, -8.0, -10.0 }, Plunges(tp, -10, 0).Select(p => Math.Round(p.Z, 6)));
        int line = LineOf(HeidenhainOld, "N70");
        Assert.Equal(5, tp.Moves.Last(m => m.Line == line).End.Z, 6);
        Assert.Equal(200, tp.Moves.First(m => m.Line == line && m.Kind == MoveKind.Linear).Feed, 6);

        // G85: rigid tapping 8 deep at S400 × 1.25 = 500 mm/min, out at the same feed.
        int tap = LineOf(HeidenhainOld, "N125");
        var down = tp.Moves.First(m => m.Line == tap && m.Kind == MoveKind.Linear);
        Assert.Equal(-8, down.End.Z, 6);
        Assert.Equal(500, down.Feed, 6);
    }

    private static readonly string[] HeidenhainNew =
    [
        "%PART G71",
        "N10 G30 G17 X-50. Y-50. Z-20.",
        "N15 G31 G90 X+50. Y+50. Z+0.",
        ";T1  D=6.8 CR=0. - DRILL",
        "N20 T1 G17 S2000",
        "N25 S2000 M03",
        "N30 G90 G00 X+10. Y+0.",
        "N35 G00 Z+5.",
        "N40 G200 ~",
        "  Q200=+2. ;SET-UP CLEARANCE ~",
        "  Q201=-10. ;DEPTH ~",
        "  Q206=200. ;FEED RATE FOR PLUNGING ~",
        "  Q202=+10. ;INFEED DEPTH ~",
        "  Q210=0 ;DWELL AT TOP ~",
        "  Q203=+0. ;SURFACE COORDINATE ~",
        "  Q204=+3. ;2ND SET-UP CLEARANCE ~",
        "  Q211=0 ;DWELL AT BOTTOM",
        "N45 X+10. Y+0. M99",
        "N50 G00 X+20. Y+0.",
        "N55 G01 Z-1. F300.",
        "N60 G90 I+0. J+0. G90 G17 G02 F600.",
        "N65 G00 Z+5.",
        "N70 M30",
        "N99999999 %PART G71",
    ];

    [Fact]
    public void Heidenhain_new_cycles_over_several_lines_and_a_full_circle_about_the_centre()
    {
        var tp = Run(HeidenhainNew);
        NoErrors(tp);
        Assert.Equal(-10, Plunges(tp, 10, 0).Single().Z, 6);

        var circle = tp.Moves.Where(m => m.Line == LineOf(HeidenhainNew, "N60")).ToList();
        Assert.NotEmpty(circle);
        Assert.All(circle, m => Assert.Equal(MoveKind.ArcClockwise, m.Kind));
        Assert.All(circle, m => Near(new Vec3(0, 0, -1), m.Center));
        Near(circle[0].Start, circle[^1].End);
        Assert.Equal(2 * Math.PI * 20, circle.Sum(m => m.Length), 3);
    }

    private static readonly string[] PhilipsVertical =
    [
        "%PM",
        "N9001",
        "(T1 D=10. CR=0. - FLAT END MILL)",
        "G54",
        "G90",
        "G18",
        "G71",
        "T1 M6",
        "S2000 M3",
        "G90",
        "G18",
        "G54",
        "G0 X10. Z0.",
        "G0 Y50.",
        "G0 Y5.",
        "G81 Y2. Z-10. F200.",
        "G79 X10. Y0. Z0.",
        "G79 X-10. Y0. Z-20.",
        "G0 Y50.",
        "G0 X-30. Z0.",
        "G0 Y5.",
        "G1 Y-2. F300.",
        "G1 F600.",
        "G43 X-20. Z0.",
        "G41",
        "G2 X20. Z0. I0. K0. F600.",
        "G1 F600.",
        "G40 X-30. Z0. F600.",
        "G0 Y50.",
        "M30",
    ];

    [Fact]
    public void Philips_vertical_head_is_drawn_with_the_tool_along_Z()
    {
        var tp = Run(PhilipsVertical);
        NoErrors(tp);
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("Vertical head"));

        // G79 Y is the surface (the tool axis), Z the other coordinate in the plane (shown as −Y).
        Assert.Equal(-10, Plunges(tp, 10, 0).Single().Z, 6);
        Assert.Equal(-10, Plunges(tp, -10, 20).Single().Z, 6);

        // The arc keeps its direction in the turned frame: from X-20 over Y+20 to X20.
        var arc = tp.ProgrammedMoves.Single(m => m.Line == LineOf(PhilipsVertical, "G2 X20."));
        Assert.Equal(MoveKind.ArcClockwise, arc.Kind);
        Assert.Equal(Plane.XY, arc.Plane);
        Near(new Vec3(0, 0, -2), arc.Center);
        Near(new Vec3(20, 0, -2), arc.End);
        // G43 / G41: the tool on the outside of the arc (left of the clockwise path), 5 from it.
        var centre = tp.Moves.Where(m => m.Line == arc.Line && m.Kind == MoveKind.ArcClockwise).ToList();
        Assert.NotEmpty(centre);
        Assert.All(centre, m => Assert.Equal(25, Math.Sqrt(m.End.X * m.End.X + m.End.Y * m.End.Y), 6));
    }

    [Fact]
    public void Philips_G51_in_the_header_is_not_scaling()
    {
        var tp = Run("%PM", "N9001 (PART)", "N10 G18", "N20 G90", "N30 G51", "N40 G52", "N50 G0 X0 Y50 Z0", "N60 G1 Y-1 F200", "N70 G1 X20", "N80 M30");
        NoWarnings(tp);
        Assert.Contains(tp.Moves, m => Math.Abs(m.End.X - 20) < 1e-9 && Math.Abs(m.End.Z + 1) < 1e-9);
    }

    [Fact]
    public void Philips_G83_with_J_breaks_the_chip_instead_of_leaving_the_hole()
    {
        var tp = Run("%PM", "N9001", "G17", "G71", "T1 M6", "S1000 M3", "G0 X0 Y0 Z50.", "G0 Z5.",
            "G83 Y2. Z-6. I0. J0.5 K2. F100.", "G79 X0. Y0. Z0.", "G0 Z50.", "M30");
        NoErrors(tp);
        Assert.Equal(new[] { -2.0, -4.0, -6.0 }, Plunges(tp, 0, 0).Select(p => Math.Round(p.Z, 6)));
        // Between pecks back by J only, not up to the set-up clearance.
        var hole = tp.Moves.Where(m => m.Line == 9).ToList();
        Assert.DoesNotContain(hole.SkipLast(1), m => m.Kind == MoveKind.Rapid && m.End.Z > 0.5 + 1e-9 && m.Start.Z < 0);
    }
}
