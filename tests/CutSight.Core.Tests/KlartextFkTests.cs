using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Heidenhain Klartext FK free contour programming: FL, FLT, FC, FCT, FPOL, FSELECT.</summary>
public class KlartextFkTests
{
    /// <summary>Blocks 0–3 bring the tool to X0 Y0; the first of the given ones is block 4.</summary>
    private static Toolpath Run(params string[] blocks) => Interpreter.Run(string.Join("\n",
        new[] { "BEGIN PGM FK MM", "TOOL CALL \"D4 END MILL\" Z S2000 F400", "L X-10 Y+0 Z+5 R0 FMAX", "L X+0 Y+0 Z-2 R0 F200" }
            .Concat(blocks).Append("END PGM FK MM").Select((b, i) => $"{i} {b}")));

    private static void NoProblems(Toolpath tp) =>
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);

    /// <summary>The end points of the blocks from number 4 on.</summary>
    private static List<(double X, double Y)> Ends(Toolpath tp) => tp.Moves.Where(m => m.Line >= 4)
        .Select(m => (Math.Round(m.End.X, 3) + 0.0, Math.Round(m.End.Y, 3) + 0.0)).ToList();

    [Theory]
    [InlineData("FL X+30 Y+40", 30, 40)]
    [InlineData("FL LEN 50 AN+90", 0, 50)]
    [InlineData("FL IX+12 AN+45", 12, 12)]
    [InlineData("FLT LEN 25", 25, 0)] // on in the direction of the L before it
    [InlineData("FL LEN 10 IAN-90", 0, -10)]
    [InlineData("FL AN+45 Y+7", 7, 7)]
    public void A_line_from_its_end_length_or_angle(string block, double x, double y)
    {
        var tp = Run(block + " F150");
        NoProblems(tp);
        Assert.Equal([(x, y)], Ends(tp));
        Assert.Equal(150, tp.Moves[^1].Feed);
    }

    [Theory]
    [InlineData("FCT DR+ R10 CCA90", 10, 10, 0, 10)]
    [InlineData("FCT DR- X+20 Y-20", 20, -20, 0, -20)]
    [InlineData("FC DR+ CCX+0 CCY+15 CCA180", 0, 30, 0, 15)]
    [InlineData("FC DR- R10 AN+90 CCA90", 10, 10, 10, 0)]
    [InlineData("FC DR+ R10 LEN 20 AN+0", 0, 20, 0, 10)]
    [InlineData("FC DR+ ICCX+0 ICCY+15 X+15 Y+15", 15, 15, 0, 15)]
    public void An_arc_from_its_centre_radius_or_angle(string block, double x, double y, double cx, double cy)
    {
        var tp = Run(block);
        NoProblems(tp);
        Assert.Equal([(x, y)], Ends(tp));
        var m = tp.Moves[^1];
        Assert.Equal((cx, cy), (Math.Round(m.Center.X, 3) + 0.0, Math.Round(m.Center.Y, 3) + 0.0));
        Assert.Equal(block.Contains("DR+") ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise, m.Kind);
    }

    [Fact]
    public void Tangents_between_circles_are_found_from_the_blocks_after_them()
    {
        // A belt round two pulleys: R10 about (0, 10) and R10 about (50, 10).
        var belt = Run("FLT", "FCT DR+ R10 CCX+50 CCY+10", "FLT", "FCT DR+ R10 CCX+0 CCY+10 X+0 Y+0");
        NoProblems(belt);
        Assert.Equal([(50.0, 0.0), (50, 20), (0, 20), (0, 0)], Ends(belt));

        var closed = Run("FL CLSD+ AN+0", "FCT DR+ R10 CCX+50 CCY+10", "FLT", "FCT DR+ R10 CLSD- CCX+0 CCY+10");
        NoProblems(closed);
        Assert.Equal(Ends(belt), Ends(closed));
    }

    [Fact]
    public void A_radius_between_two_lines_finds_its_place()
    {
        var tp = Run("FL AN+0", "FCT DR+ R5", "FLT X+30 Y+40 AN+90");
        NoProblems(tp);
        Assert.Equal([(25.0, 0.0), (30, 5), (30, 40)], Ends(tp));
    }

    [Fact]
    public void Points_beside_the_contour_and_the_pole_count()
    {
        // A line through P1 at 45°, and one 5 mm from (20, 10).
        Assert.Equal([(30.0, 0.0), (40, 10)], Ends(Run("FL AN+0", "FL P1X+35 P1Y+5 AN+45 X+40")));
        Assert.Contains((15.0, 0.0), Ends(Run("FL AN+0", "FL AN+90 PDX+20 PDY+10 D5 Y+30")));
        var polar = Run("FPOL X+20 Y+0", "FL PR+20 PA+90", "FC DR- R20 CCPR+0 CCPA+0 PA+0", "FL IPR+10 PA+0");
        NoProblems(polar);
        Assert.Equal([(20.0, 20.0), (40, 0), (50, 0)], Ends(polar));
    }

    [Fact]
    public void Relative_values_count_from_the_block_they_name()
    {
        // 4: to (20, 0); 5: to (20, 15); 6: 30 mm in X from the end of block 4; 7: at 90° to block 4; 8: parallel to block 4.
        var tp = Run("FL X+20 AN+0", "FL LEN 15 AN+90", "FL IX+30 RX 4 Y+15", "FL LEN 10 IAN+90 RAN 4", "FL X+10 PAR 4 DP 25");
        NoProblems(tp);
        Assert.Equal([(20.0, 0.0), (20, 15), (50, 15), (50, 25), (10, 25)], Ends(tp));
        // The centre from the ends of blocks 3 and 4.
        var arc = Run("FL X+20 Y+10", "FC DR+ R10 ICCX+20 RCCX 3 ICCY+10 RCCY 4 CCA90");
        NoProblems(arc);
        Assert.Equal([(20.0, 10.0), (30, 20)], Ends(arc));
    }

    [Fact]
    public void Between_several_contours_the_simple_one_is_drawn_with_a_warning()
    {
        // A round head on a neck 20 mm wide, over a disc: the neck meets each circle twice.
        var tp = Run("L X-30 Y+0", "FC DR- R30 CCX+0 CCY+0", "FL AN+90 PDX+0 PDY+0 D10", "FSELECT 1", "FC DR- R20 CCX+0 CCY+60", "FL AN-90 PDX+0 PDY+0 D10", "FC X-30 DR- R30 CCX+0 CCY+0");
        double low = Math.Round(Math.Sqrt(800), 3), high = Math.Round(60 - Math.Sqrt(300), 3);
        Assert.Equal([(-30.0, 0.0), (-10, low), (-10, high), (10, high), (10, low), (-30, 0)], Ends(tp));
        var warning = Assert.Single(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning);
        Assert.Contains("FSELECT", warning.Message);
        Assert.Equal(5, warning.Line);
    }

    [Fact]
    public void Compensation_corners_and_leads_work_with_fk_blocks()
    {
        var tp = Run("APPR LCT X+20 Y+0 R3 RL F100", "FL X+60 AN+0", "RND R5", "FL LEN 30 AN+90", "FL AN+180 X+20", "FL X+20 Y+0", "DEP LT LEN10", "L Z+50 R0 FMAX M30");
        NoProblems(tp);
        // The tool (radius 2) runs inside the contour, with 3 mm round the corner of 5 mm.
        Assert.Contains(tp.Moves, m => m.IsArc && Math.Abs(ArcMath.Radii(m).Start - 3) < 1e-6);
        Assert.Contains((58.0, 28.0), Ends(tp));
        Assert.Contains((22.0, -10.0), Ends(tp));
    }

    [Fact]
    public void Q_parameters_have_the_value_they_have_when_the_contour_runs()
    {
        // The same subprogram twice, from where the tool is each time.
        var tp = Run("Q1 = 10", "CALL LBL 1", "FN 1: Q1 = +Q1 + +5", "Q2 = 40", "L X+Q2 Y+0", "CALL LBL 1", "L Z+5 M30",
            "LBL 1", "FLT LEN+Q1", "FCT DR+ R+Q1 CCA90", "FL AN+90 LEN-Q3", "FL AN+90 LEN 2", "LBL 0");
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("Q3 has no value"));
        Assert.Equal((10.0, 0.0), Ends(tp)[0]);
        Assert.Equal((20.0, 10.0), Ends(tp)[1]);
        Assert.Contains((40.0, 0.0), Ends(tp));

        var loop = Run("Q1 = 0", "LBL 1", "Q1 = Q1 + 10", "FL X+Q1 AN+0", "FPOL X+0 Y+0", "FL PR+Q1 PA+90", "FL IX+0 IY-Q1", "CALL LBL 1 REP 2");
        NoProblems(loop);
        Assert.Equal([(10.0, 0.0), (0, 10), (0, 0), (20, 0), (0, 20), (0, 0), (30, 0), (0, 30), (0, 0)], Ends(loop));
    }

    [Fact]
    public void A_block_that_was_not_worked_out_has_no_move_the_next_time()
    {
        var tp = Run("Q1 = 10", "CALL LBL 1", "L X+0 Y+0", "Q1 = 0", "CALL LBL 1", "L Z+5 M30", "LBL 1", "FC DR+ R+Q1 CCA90 AN+0", "LBL 0");
        Assert.Single(tp.Moves, m => m.IsArc);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("FK contour"));
    }

    [Theory]
    [InlineData("not enough", "FL AN+30", "L X+0 Y+0")]
    [InlineData("not enough", "FL LEN 10 X+50 Y+0")]
    [InlineData("no value", "FL X+Q1 Y+3")]
    [InlineData("block 99", "FL IX+3 RX 99 Y+3")]
    [InlineData("not read", "FL X+3 Y+3 WOBBLE")]
    [InlineData("no value", "FL X+3 LEN+Q1 Y+9")]
    public void A_contour_that_cannot_be_worked_out_says_why(string message, params string[] blocks)
    {
        var tp = Run(blocks);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains(message) && d.Message.Contains("FK"));
        Assert.DoesNotContain(tp.Moves, m => m.End.X is 3 or 50);
    }

    [Fact]
    public void The_usual_path_blocks_give_the_start_point_and_direction()
    {
        // The arc ends in (10, 10) upwards, the chord of the polar line at 90°, and CT turns on.
        Assert.Equal((10.0, 30.0), Ends(Run("CR X+10 Y+10 R+10 DR+", "FLT LEN 20"))[^1]);
        Assert.Equal((0.0, 25.0), Ends(Run("CC X+0 Y+0", "LP PR+15 PA+90", "FLT LEN 10"))[^1]);
        Assert.Equal((10.0, 15.0), Ends(Run("CC X+0 Y+10", "C X+10 Y+10 DR+", "FLT LEN 5"))[^1]);
        Assert.Equal((10.0, 15.0), Ends(Run("CT X+10 Y+10", "FLT LEN 5"))[^1]);
        Assert.Equal((5.0, 20.0), Ends(Run("L IX+5 IY+10", "FL IY+10 AN+90"))[^1]);
    }

    [Theory]
    [InlineData("FC DR+ R20 CCX-15 PR40", "FCT DR- CCA196", "FLT", "FL X-40 Y+10")] // the second arc of any size: not one of nearly none
    [InlineData("FL IY-32", "FC DR- Y-64 PA-93 CCY-54", "FCT DR- X-11 IY-2.5")] // the first line may end anywhere: not where the arc is nearly straight
    public void Data_that_leave_the_contour_open_are_told(params string[] blocks)
    {
        var tp = Run(["FPOL X+0 Y+0", .. blocks]);
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("not enough"));
        Assert.All(tp.Moves, m => Assert.True(m.Length is 0 or > 0.02 and < 1000, $"a move of {m.Length} mm"));
    }
}
