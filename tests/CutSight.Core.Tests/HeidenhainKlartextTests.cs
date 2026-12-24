using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Heidenhain Klartext (conversational) programs: read line by line as the ISO blocks they stand for.</summary>
public class HeidenhainKlartextTests
{
    private static Toolpath Run(params string[] lines) => RunIn("MM", lines);

    private static Toolpath RunIn(string unit, params string[] lines) => Interpreter.Run(
        $"0 BEGIN PGM TEST {unit}\n" + string.Join("\n", lines.Select((l, i) => $"{i + 1} {l}")) + $"\n{lines.Length + 1} END PGM TEST {unit}");

    private static void NoProblems(Toolpath tp) =>
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);

    private static void Near(double x, double y, double z, Vec3 p)
    {
        Assert.Equal(x, p.X, 5);
        Assert.Equal(y, p.Y, 5);
        Assert.Equal(z, p.Z, 5);
    }

    [Fact]
    public void Straight_moves_with_fmax_feed_and_single_incremental_axes()
    {
        var tp = Run("BLK FORM 0.1 Z X+0 Y+0 Z-20", "BLK FORM 0.2 X+100 Y+80 Z+0", "TOOL CALL 5 Z S2000 F300 ; D10 END MILL",
            "L X+10 Y+20 R0 FMAX M3", "L Z-2 F AUTO", "L IX+5 Y+30 F500", "L X+0", "L IZ+10 R0 FMAX M30");
        NoProblems(tp);
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("Klartext"));
        Assert.Equal(new[] { MoveKind.Rapid, MoveKind.Linear, MoveKind.Linear, MoveKind.Linear, MoveKind.Rapid }, tp.Moves.TakeLast(5).Select(m => m.Kind));
        var last = tp.Moves.TakeLast(5).ToList();
        Near(10, 20, -2, last[1].End);
        Assert.Equal(300, last[1].Feed);
        Near(15, 30, -2, last[2].End);
        Assert.Equal(500, last[2].Feed);
        Near(0, 30, 8, last[4].End);
        Assert.Equal(5, last[4].Tool);
        Assert.Equal(6, last[2].Line);
    }

    [Fact]
    public void Arcs_about_cc_with_a_radius_and_tangent()
    {
        var tp = Run("L X+0 Y+0 Z-1 R0 FMAX", "CC X+10 Y+0", "C X+20 Y+0 DR- F400", "CR X+40 Y+0 R+10 DR+", "L X+60", "CT X+70 Y+10",
            "CC X+80 Y+10", "C X+90 Y+10 DR-", "C X+70 Y+10");
        NoProblems(tp);
        var arcs = tp.Moves.Where(m => m.IsArc).ToList();
        Assert.Equal([MoveKind.ArcClockwise, MoveKind.ArcCounterClockwise, MoveKind.ArcCounterClockwise,
            MoveKind.ArcClockwise, MoveKind.ArcClockwise], arcs.Select(m => m.Kind));
        Near(10, 0, -1, arcs[0].Center);
        Near(30, 0, -1, arcs[1].Center);
        Near(60, 10, -1, arcs[2].Center);
    }

    [Fact]
    public void Polar_moves_and_a_helix_of_several_turns()
    {
        var tp = Run("CC X+50 Y+50", "LP PR+20 PA+0 Z+0 R0 FMAX", "CP IPA+720 IZ-6 DR+ F300", "LP PR+10 PA+90", "LP IPR+5", "CC", "LP PR+5 PA+0");
        NoProblems(tp);
        Assert.Equal(720, tp.Moves.Where(m => m.IsArc).Sum(m => ArcMath.Sweep(m)) * 180 / Math.PI, 3);
        Near(70, 50, -6, tp.Moves.Last(m => m.IsArc).End);
        var lines = tp.Moves.Where(m => m.Kind == MoveKind.Linear).ToList();
        Near(50, 60, -6, lines[0].End);
        Near(50, 65, -6, lines[1].End);
        Near(55, 65, -6, lines[2].End);
    }

    [Theory]
    [InlineData("CC X+0 Z+0", "CP IPA+90 DR+", -10, 0, MoveKind.ArcCounterClockwise)] // from X towards -Z
    [InlineData("CC X+0 Z+0", "CP IPA-90 DR-", 10, 0, MoveKind.ArcClockwise)]
    [InlineData("CC X+0 Z+0", "C X+0 Z+10 DR-", 10, 0, MoveKind.ArcClockwise)]
    [InlineData("CC IX-10 IZ+0", "CP PA+0 DR-", 10, 0, MoveKind.ArcClockwise)] // angles from +Z
    public void Arcs_at_right_angles_to_xy_run_in_zx(string centre, string arc, double z, double x, MoveKind kind)
    {
        var tp = Run("L X+10 Y+5 Z+0 R0 FMAX", centre, arc + " F200", "CC X+20 Y+5", "C X+40 Y+5 DR+");
        NoProblems(tp);
        var first = tp.Moves.First(m => m.IsArc);
        Assert.Equal((kind, Plane.ZX), (first.Kind, first.Plane));
        Near(0, 5, 0, first.Center);
        Near(x, 5, z, first.End);
        Assert.Equal(90, Math.Abs(ArcMath.Sweep(first)) * 180 / Math.PI, 4);
        Assert.Equal(Plane.XY, tp.Moves[^1].Plane); // the next CC in XY goes back to it
    }

    [Fact]
    public void Arcs_in_yz()
    {
        var tp = Run("L X+0 Y+10 Z+0 R0 FMAX", "CC Y+0 Z+0", "CP IPA+90 IX+3 DR+ F200", "L X+20");
        NoProblems(tp);
        var arc = tp.Moves.Single(m => m.IsArc);
        Assert.Equal(Plane.YZ, arc.Plane);
        Near(3, 0, 10, arc.End);
        Near(20, 0, 10, tp.Moves[^1].End);
    }

    [Fact]
    public void Rounding_chamfer_and_compensation()
    {
        var tp = Run("TOOL DEF 1 L+0 R+5", "TOOL CALL 1 Z S1000", "L X-20 Y+0 R0 FMAX", "L Z-1 F200", "L X+0 RR F500",
            "L X+50", "RND R6 F100", "L Y+40", "CHF 4", "L X+0", "L Y-20 R0");
        NoProblems(tp);
        var programmed = tp.ProgrammedMoves;
        Assert.Contains(programmed, m => m.IsArc && Math.Abs(ArcMath.Radii(m).Start - 6) < 1e-6 && m.Feed == 100);
        Assert.Contains(programmed, m => (m.Start - new Vec3(50, 36, -1)).Length < 1e-6 && (m.End - new Vec3(46, 40, -1)).Length < 1e-6);
        Assert.Contains(tp.Moves, m => m.Compensation == CutterCompensation.Right);
    }

    [Fact]
    public void Appr_and_dep_lct_join_the_contour_with_arcs()
    {
        var tp = Run("TOOL DEF 1 L+0 R+5", "TOOL CALL 1 Z S1000", "L X-40 Y+10 R0 FMAX", "L Z-1 F200", "APPR LCT X+0 Y+20 R8 RL F500",
            "L Y+60", "L X+50", "L Y+0", "L X+0", "L Y+20", "DEP LCT X-40 Y+30 R8 F700");
        NoProblems(tp);
        Assert.Equal(2, tp.Moves.Count(m => m.IsArc && Math.Abs(ArcMath.Radii(m).Start - 8) < 1e-6));
        Near(-40, 30, -1, tp.Moves[^1].End);
        Assert.Contains(tp.Moves, m => (m.End - new Vec3(-5, 20, -1)).Length < 1e-5);
    }

    // The contour point is (0, 20), the contour runs up; the tool (radius 5) is on its left with RL.
    [Theory]
    [InlineData("LT X+0 Y+20 LEN12", -5, 8)] // along the contour, 12 before the point
    [InlineData("LN X+0 Y+20 LEN12", -17, 20)] // at right angles: LEN and the tool radius
    [InlineData("CT X+0 Y+20 CCA90 R+8", -13, 12)] // a quarter of a circle of the tool centre round (-13, 20)
    public void Appr_with_a_line_or_an_arc(string appr, double x, double y)
    {
        var tp = Run("TOOL DEF 1 L+0 R+5", "TOOL CALL 1 Z S1000", "L X-40 Y+0 R0 FMAX", "L Z-1 F200", $"APPR {appr} RL F500", "L Y+60", "L X-60 R0");
        NoProblems(tp);
        int at = tp.Moves.ToList().FindIndex(m => (m.End - new Vec3(x, y, -1)).Length < 1e-6);
        Assert.True(at > 0, string.Join(" ", tp.Moves.Select(m => m.End)));
        Near(-5, 20, -1, tp.Moves[at + 1].End);
        Assert.Equal(5, tp.Moves[at + 1].Line);
    }

    [Theory]
    [InlineData("LT LEN12", -5, 72)]
    [InlineData("LN LEN12", -17, 60)]
    [InlineData("CT CCA90 R+8", -13, 68)]
    [InlineData("CT CCA180 R+8", -21, 60)]
    [InlineData("CT CCA90 R-8", 3, 68)] // off to the other side
    public void Dep_with_a_line_or_an_arc(string dep, double x, double y)
    {
        var tp = Run("TOOL DEF 1 L+0 R+5", "TOOL CALL 1 Z S1000", "L X-40 Y+0 R0 FMAX", "L Z-1 F200", "L X+0 Y+20 RL F500", "L Y+60", $"DEP {dep} F300", "L Z+50 FMAX");
        NoProblems(tp);
        var last = tp.Moves.Last(m => m.Line == 7);
        Near(-5, 60, -1, last.Start);
        Near(x, y, -1, last.End);
        Assert.Equal(300, last.Feed);
        Near(x, y, 50, tp.Moves[^1].End);
        Near(x, y, -1, tp.Moves[^1].Start);
    }

    [Fact]
    public void Appr_and_dep_follow_a_mirror_and_a_rotation()
    {
        string[] contour = ["L X-40 Y+0 R0 FMAX", "L Z-1 F200", "APPR LN X+0 Y+20 LEN12 RL F500", "L Y+60", "DEP CT CCA90 R+8", "L Z+50 FMAX"];
        var mirrored = Run(["TOOL DEF 1 L+0 R+5", "TOOL CALL 1 Z S1000", "CYCL DEF 8.0 MIRROR", "CYCL DEF 8.1 X", .. contour]);
        NoProblems(mirrored);
        Near(13, 68, 50, mirrored.Moves[^1].End);
        var turned = Run(["TOOL DEF 1 L+0 R+5", "TOOL CALL 1 Z S1000", "CYCL DEF 10.0 ROTATION", "CYCL DEF 10.1 ROT+90", .. contour]);
        NoProblems(turned);
        Near(-68, -13, 50, turned.Moves[^1].End);
    }

    [Fact]
    public void Labels_repeat_sections_and_call_subprograms_by_number_or_name()
    {
        var tp = Run("L X+0 Y+0 Z+0 R0 FMAX", "LBL 1", "L IX+10 F100", "CALL LBL 1 REP 2/2", "CALL LBL \"slot\"", "CALL LBL \"slot\"", "L Z+50 FMAX M30",
            "LBL \"slot\"", "L IY+5", "LBL 0");
        NoProblems(tp);
        Near(30, 10, 0, tp.Moves[^2].End);
        Near(30, 10, 50, tp.Moves[^1].End);
    }

    [Fact]
    public void A_label_above_without_rep_is_a_subprogram()
    {
        var tp = Run("L X+0 Y+0 Z+0 R0 FMAX", "FN 9: IF +0 EQU +0 GOTO LBL 99", "LBL 5", "L IX+10 F100", "LBL 0", "LBL 99", "CALL LBL 5", "L Y+7");
        NoProblems(tp);
        Near(10, 7, 0, tp.Moves[^1].End);
        Assert.Equal(1, tp.Moves.Count(m => m.Line == 4));
    }

    /// <summary>As the manuals write them (TNC 410, TNC 406: "Q parameters", if-then decisions), also without blanks.</summary>
    [Theory]
    [InlineData("FN 9: IF +Q1 EQU +3 GOTO LBL 5", true)]
    [InlineData("FN 10: IF +Q1 NE -Q1 GOTO LBL 5", true)]
    [InlineData("FN 10: IF +Q1 NE +3 GOTO LBL 5", false)]
    [InlineData("FN11: IF+Q1 GT+10 GOTO LBL 5", false)]
    [InlineData("FN12: IF+Q1 LT+10 GOTO LBL5", true)]
    public void If_then_decisions(string jump, bool jumps)
    {
        var tp = Run("Q1 = 3", "L X+0 Y+0 Z+0 R0 FMAX", jump, "L X+50 F100", "LBL 5", "L Y+7 F100");
        NoProblems(tp);
        Near(jumps ? 0 : 50, 7, 0, tp.Moves[^1].End);
    }

    [Fact]
    public void Q_parameters_functions_and_jumps()
    {
        var tp = Run("Q1 = 3 * ( 2 + 4 )", "FN 0: Q2 = +5", "FN 1: Q3 = +Q1 + +Q2", "FN 4: Q4 = +Q1 DIV +2", "FN 6: Q5 = SIN+30", "Q6 = 0",
            "L X+Q3 Y-Q4 Z+Q5 R0 FMAX", "LBL 10", "Q6 = Q6 + 1", "L X+Q6 F100", "FN 12: IF +Q6 LT +4 GOTO LBL 10");
        NoProblems(tp);
        Near(23, -9, 0.5, tp.Moves.First(m => m.Line == 7).End);
        Near(4, -9, 0.5, tp.Moves[^1].End);
        Assert.Equal(4, tp.Moves.Count(m => m.Line == 10));
    }

    [Fact]
    public void Cycles_are_defined_and_called_with_cycl_call_m99_and_pos()
    {
        var tp = Run("TOOL CALL 2 Z S1000", "L Z+50 R0 FMAX", "CYCL DEF 200 DRILLING ~", "Q200=+2 ;SET-UP CLEARANCE ~", "Q201=-10 ;DEPTH ~",
            "Q206=+150 ;FEED ~", "Q202=+5 ;PLUNGING DEPTH ~", "Q210=+0 ~", "Q203=+0 ;SURFACE ~", "Q204=+20 ~", "Q211=+0",
            "L X+10 Y+10 FMAX", "CYCL CALL M8", "L X+30 Y+10 FMAX M99", "CYCL CALL POS X+50 Y+10 Z+0 FMAX");
        NoProblems(tp);
        var bottoms = tp.Moves.Where(m => Math.Abs(m.End.Z + 10) < 1e-6).Select(m => m.End.X).Distinct();
        Assert.Equal(new[] { 10.0, 30, 50 }, bottoms);
    }

    [Fact]
    public void Datum_shift_mirror_rotation_and_scaling()
    {
        var tp = Run("CYCL DEF 7.0 DATUM SHIFT", "CYCL DEF 7.1 X+100", "CYCL DEF 7.2 Y+50", "CYCL DEF 10.0 ROTATION", "CYCL DEF 10.1 ROT+90",
            "L X+10 Y+0 Z+0 R0 FMAX", "CYCL DEF 10.0 ROTATION", "CYCL DEF 10.1 ROT+0", "CYCL DEF 8.0 MIRROR IMAGE", "CYCL DEF 8.1 X",
            "L X+10 Y+0 FMAX", "CYCL DEF 8.0 MIRROR IMAGE", "CYCL DEF 8.1", "CYCL DEF 11.0 SCALING", "CYCL DEF 11.1 SCL 0.5", "L X+20 Y+0 FMAX",
            "CYCL DEF 11.0 SCALING", "CYCL DEF 11.1 SCL 1", "CYCL DEF 7.0 DATUM SHIFT", "CYCL DEF 7.1 IX+5", "L X+0 Y+0 FMAX");
        NoProblems(tp);
        Vec3 EndOf(int line) => tp.Moves.Last(m => m.Line == line).End;
        Near(100, 60, 0, EndOf(6));
        Near(90, 50, 0, EndOf(11));
        Near(110, 50, 0, EndOf(16));
        Near(105, 50, 0, EndOf(21));
    }

    [Fact]
    public void Tools_by_name_keep_their_name_as_the_comment()
    {
        var tp = Run("TOOL CALL \"D8 BALL MILL\" Z S5000 F600", "L X+0 Y+0 Z-1 R0 FMAX", "L X+10 F AUTO", "TOOL CALL \"D6\" Z", "L X+20 Z-1 F100",
            "TOOL CALL \"D8 BALL MILL\" Z S5000", "L X+30 Z-1");
        NoProblems(tp);
        var tools = tp.Moves.Where(m => m.Kind == MoveKind.Linear).Select(m => m.Tool).ToList();
        Assert.Equal(tools[0], tools[2]);
        Assert.NotEqual(tools[0], tools[1]);
        Assert.Contains("BALL MILL", tp.Tools[tools[0]].ToString());
    }

    [Fact]
    public void Inch_programs_comments_headings_and_skipped_blocks()
    {
        var tp = RunIn("INCH", "* - Roughing", "; a comment", "L X+1 Y+0 Z+0 R0 FMAX ; X+99", "/ L X+2 FMAX", "STOP M5", "L M140 MB MAX", "PLANE RESET STAY");
        NoProblems(tp);
        Near(25.4, 0, 0, tp.Moves.First(m => m.Line == 3).End);
    }

    [Theory]
    [InlineData("LT", "PLT", "LEN15")]
    [InlineData("LN", "PLN", "LENQ7")]
    [InlineData("CT", "PCT", "CCA90 R+Q6")]
    [InlineData("LCT", "PLCT", "R+Q6")]
    public void Approaches_and_departures_take_polar_coordinates_and_Q_parameters(string plain, string polar, string size)
    {
        // The first contour point is (0, 20): 25 mm from the pole (0, -5) at 90°.
        Toolpath Path(string appr, string dep) => Run("TOOL DEF 1 L+0 R+5", "TOOL CALL 1 Z S1000", "Q5 = +25", "Q6 = +8", "Q7 = +12", "CC X+0 Y-5",
            "L X-40 Y+0 R0 FMAX", "L Z-1 F200", $"APPR {appr} RL F500", "L Y+60", $"DEP {dep}", "L Z+50 R0 FMAX");
        string numbers = size.Replace("Q7", "12").Replace("Q6", "8");
        var expected = Path($"{plain} X+0 Y+20 {numbers}", "LCT X-30 Y-5 R8");
        var actual = Path($"{polar} PR+Q5 PA+90 {size}", "PLCT PR+30 PA+180 R+Q6");
        Assert.DoesNotContain(actual.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
        Assert.Equal(expected.Moves.Count, actual.Moves.Count);
        Assert.All(expected.Moves.Zip(actual.Moves), m => Near(m.First.End.X, m.First.End.Y, m.First.End.Z, m.Second.End));
    }

    [Fact]
    public void An_approach_whose_Q_parameter_is_0_goes_straight()
    {
        var tp = Run("TOOL DEF 1 L+0 R+5", "TOOL CALL 1 Z S1000", "L X-40 Y+0 R0 FMAX", "L Z-1 F200", "APPR LT X+0 Y+20 LENQ9 RL F500", "L Y+60");
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Line == 5 && d.Message.Contains("APPR"));
        Near(0, 20, -1, tp.ProgrammedMoves[^2].End);
    }

    [Theory]
    [InlineData("CALL PGM TNC:\\SUB.H", "SUB is not in the folder")]
    [InlineData("FN 18: SYSREAD Q1 = ID20 NR1", "FN")]
    [InlineData("SEL TABLE \"ZERO.D\"", "not simulated")]
    [InlineData("TOOL CALL 3 Y S100", "axis Y")]
    public void What_is_left_out_is_said(string line, string expected)
    {
        var tp = Run("L X+0 Y+0 Z+0 R0 FMAX", line, "L X+10 R0 FMAX");
        var warning = Assert.Single(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning);
        Assert.Contains(expected, warning.Message);
        Assert.Equal(2, warning.Line);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(10, tp.Moves[^1].End.X, 6);
    }

    [Fact]
    public void The_chosen_control_does_not_matter_for_klartext()
    {
        const string program = "BEGIN PGM A MM\nL X+10 Y+0 Z+0 R0 FMAX\nCC X+0 Y+0\nC X-10 Y+0 DR+ F100\nEND PGM A MM";
        foreach (var dialect in new[] { Dialect.Generic, Dialect.Haas, Dialect.HeidenhainIso })
        {
            var tp = Interpreter.Run(program, new InterpreterOptions { Dialect = dialect });
            NoProblems(tp);
            Assert.Equal(1, tp.Moves.Count(m => m.IsArc));
        }
    }

    [Fact]
    public void The_analysis_knows_labels_after_the_program_end()
    {
        string[] lines = ["0 BEGIN PGM A MM", "1 L X+0 Y+0 Z+0 R0 FMAX", "2 CALL LBL 1", "3 L Z+50 FMAX M30", "4 LBL 1", "5 L X+10 F100", "6 LBL 0", "7 END PGM A MM"];
        var report = Analysis.ProgramAnalyzer.Analyze(Interpreter.Run(string.Join("\n", lines)), lines);
        Assert.DoesNotContain(report.Findings, d => d.Message.Contains("after the end of the program"));
        lines[6] = "6 L X+20\n";
        lines[4] = "4 L Y+3";
        report = Analysis.ProgramAnalyzer.Analyze(Interpreter.Run(string.Join("\n", lines)), lines);
        Assert.Contains(report.Findings, d => d.Message.Contains("after the end of the program"));
    }

    [Fact]
    public void An_endless_loop_with_corners_stops()
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var tp = Run("LBL 7", "L X+0 Y+0 R0 F200", "L Y+40", "RND R4", "L X+40", "CHF 3", "L Y+0", "FN 9: IF +1 EQU +1 GOTO LBL 7");
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("endless loop"));
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(60), $"took {timer.Elapsed}");
    }
}
