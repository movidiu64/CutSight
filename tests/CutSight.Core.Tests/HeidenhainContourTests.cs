using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Heidenhain ISO contour elements: G24 chamfer, G25 rounding, G26 / G27 approach and departure, G06 / G16 tangent arcs.</summary>
public class HeidenhainContourTests
{
    private static Toolpath Run(params string[] blocks) => Interpreter.Run(
        "%TEST G71 *\n" + string.Join("\n", blocks.Select((b, i) => $"N{(i + 1) * 10} {b}*")) + "\nN99999999 %TEST G71 *",
        new InterpreterOptions { Dialect = Dialect.HeidenhainIso });

    private static void NoProblems(Toolpath tp) =>
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);

    private static void Near(double x, double y, Vec3 p)
    {
        Assert.Equal(x, p.X, 5);
        Assert.Equal(y, p.Y, 5);
    }

    [Fact]
    public void G25_rounds_and_g24_chamfers_with_their_own_feed()
    {
        var tp = Run("G00 G40 G90 X+0 Y+0 Z-1", "G01 X+40 F500", "G25 R10 F200", "G01 Y+30", "G24 R5", "G01 X+0");
        NoProblems(tp);
        Assert.Equal([MoveKind.Rapid, MoveKind.Linear, MoveKind.ArcCounterClockwise, MoveKind.Linear, MoveKind.Linear, MoveKind.Linear],
            tp.Moves.Select(m => m.Kind));
        Near(30, 0, tp.Moves[1].End);
        Near(30, 10, tp.Moves[2].Center);
        Near(40, 10, tp.Moves[2].End);
        Near(40, 25, tp.Moves[3].End);
        Near(35, 30, tp.Moves[4].End);
        Assert.Equal(new[] { 500.0, 200, 500, 500, 500 }, tp.Moves.Skip(1).Select(m => m.Feed));
    }

    [Fact]
    public void G25_rounds_the_corner_between_a_line_and_an_arc()
    {
        // The arc bulges up from (40, 0) to (0, 0) round (20, 0); the corner with the line X40 is square on.
        var tp = Run("G00 G40 G90 X+0 Y-30 Z-1", "G01 X+0 Y+0 F500", "G25 R5", "G02 X+40 Y+0 I+20 J+0", "G25 R5", "G01 X+80");
        NoProblems(tp);
        var last = tp.Moves[^2];
        Assert.Equal(MoveKind.ArcCounterClockwise, last.Kind);
        // Its centre is 5 above the line and 25 from the arc's centre.
        Near(20 + Math.Sqrt(25 * 25 - 5 * 5), 5, last.Center);
        Near(20 + Math.Sqrt(600), 0, last.End);
        Assert.Equal(20, Math.Sqrt(Math.Pow(last.Start.X - 20, 2) + Math.Pow(last.Start.Y, 2)), 6);
        // Line and arc are tangent at (0, 0): nothing to round there.
        Assert.Equal(5, tp.Moves.Count);
    }

    [Fact]
    public void G26_and_g27_touch_the_contour_with_arcs_of_the_tool_centre()
    {
        var tp = Run("G99 T1 L+0 R+5", "T1 G17 S1000", "G00 G40 G90 X-30 Y+0 Z-1", "G01 G41 X+0 Y+20 F500", "G26 R8",
            "G01 X+0 Y+80", "G01 X+60", "G01 Y+0", "G01 X+0", "G01 X+0 Y+20", "G27 R8", "G00 G40 X-30 Y+40");
        NoProblems(tp);
        var arcs = tp.Moves.Where(m => m.IsArc && Math.Abs(ArcMath.Radii(m).Start - 8) < 1e-6).ToList();
        Assert.Equal(2, arcs.Count);
        // Tool left of the wall X0: its centre at X-5; both arcs turn round (-13, 20).
        Assert.All(arcs, m => Near(-13, 20, m.Center));
        Assert.All(arcs, m => Assert.Equal(MoveKind.ArcCounterClockwise, m.Kind));
        Near(-5, 20, arcs[0].End);
        Near(-5, 20, arcs[1].Start);
        // The straight moves run into and out of them without a corner.
        int i = arcs[0].Index, k = arcs[1].Index;
        Near(-30, 0, tp.Moves[i - 1].Start);
        Tangent(tp.Moves[i - 1], arcs[0].Start, arcs[0].Center);
        Tangent(tp.Moves[k + 1], arcs[1].End, arcs[1].Center);
        Near(-30, 40, tp.Moves[k + 1].End);

        static void Tangent(Move line, Vec3 at, Vec3 centre)
        {
            double dx = line.End.X - line.Start.X, dy = line.End.Y - line.Start.Y;
            Assert.Equal(0, (dx * (at.X - centre.X) + dy * (at.Y - centre.Y)) / Math.Sqrt(dx * dx + dy * dy), 5);
        }
    }

    [Fact]
    public void G26_that_does_not_fit_is_drawn_straight_with_a_warning()
    {
        var tp = Run("G00 G40 G90 X-3 Y+20 Z-1", "G01 X+0 Y+20 F500", "G26 R8", "G01 X+0 Y+80");
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("G26"));
        Assert.DoesNotContain(tp.Moves, m => m.IsArc);
    }

    [Theory]
    [InlineData("G06 X+20 Y+20")]
    [InlineData("G91 G06 X+20 Y+10")]
    public void G06_goes_on_in_the_direction_of_the_move_before(string arc)
    {
        // From (0, 10) going +X to (20, 20): centre straight above, 25 up.
        var tp = Run("G00 G40 G90 X-20 Y+10 Z-1", "G01 X+0 F500", arc);
        NoProblems(tp);
        var m = tp.Moves[^1];
        Assert.Equal(MoveKind.ArcCounterClockwise, m.Kind);
        Near(0, 35, m.Center);
        Near(20, 20, m.End);
    }

    [Fact]
    public void G06_stays_in_force_and_straight_ahead_is_a_line()
    {
        var tp = Run("G00 G40 G90 X-20 Y+0 Z-1", "G01 X+0 F500", "G06 X+20 Y+20", "X+0 Y+40", "G01 X-20", "G06 X-40");
        NoProblems(tp);
        Assert.Equal([MoveKind.ArcCounterClockwise, MoveKind.ArcCounterClockwise, MoveKind.Linear, MoveKind.Linear], tp.Moves.Skip(2).Select(m => m.Kind));
        Near(0, 20, tp.Moves[2].Center);
        Near(0, 20, tp.Moves[3].Center);
    }

    [Fact]
    public void An_outline_that_begins_in_the_middle_of_a_side_gets_no_circle_there()
    {
        // The two halves of the side differ by a hair in direction, as rounded points do: an outside corner, but no full circle round it.
        var tp = Interpreter.Run("""
            %T G71*
            G99 T1 L+0 R+4*
            T1 G17 S2000*
            G00 G40 G90 Z+50 M3*
            G37 P01 1*
            G120 Q1=-5 Q2=1 Q3=+0 Q4=+0 Q5=+0 Q6=2 Q7=+30 Q8=0 Q9=+1*
            G122 Q10=-5 Q11=100 Q12=500 Q18=0 Q19=0 Q208=0*
            G79*
            G00 G40 G90 Z+50 M30*
            G98 L1*
            G01 G41 X+30 Y+0.0001*
            G01 X+60 Y+0*
            G01 X+60 Y+40*
            G01 X+0 Y+40*
            G01 X+0 Y+0*
            G01 X+30 Y+0.0001*
            G98 L0*
            N99 %T G71*
            """, new InterpreterOptions { Dialect = Dialect.HeidenhainIso });
        NoProblems(tp);
        Assert.NotEmpty(tp.Moves.Where(m => m.End.Z < 0));
        Assert.DoesNotContain(tp.Moves, m => m.IsArc && Math.Abs(ArcMath.Sweep(m)) > 6);
    }

    [Fact]
    public void Blocks_without_blanks()
    {
        const string program = "%TEST G71*\nN2Q2 = 5*\nN3Q3 = 7*\nN4G00G40G90X+0Y+0Z+0*\nN10G01X+Q2Y+Q3F200*\nN20G54X+100Y+0*\nN30G28XY*\nN40G01X+10Y+20*\n"
            + "N50L1,1*\nN60G00G40G90M30*\nN70G98L1*\nN80G01G91X-Q2*\nN90G98L0*\nN99%TEST G71*";
        var tp = Interpreter.Run(program, new InterpreterOptions { Dialect = Dialect.HeidenhainIso });
        NoProblems(tp);
        Assert.Equal([(5.0, 7.0), (90, -20), (95, -20)], tp.Moves.Where(m => !m.IsRapid).Take(3).Select(m => (Math.Round(m.End.X, 6), Math.Round(m.End.Y, 6))));
    }

    [Fact]
    public void G06_follows_a_rotated_and_mirrored_program()
    {
        var tp = Run("G00 G40 G90 X-20 Y+0 Z-1", "G73 G90 H+30", "G28 X", "G01 X-10 Y+0 F500", "G01 X+0", "G06 X+20 Y+20");
        NoProblems(tp);
        var line = tp.Moves[^2];
        var arc = tp.Moves[^1];
        Assert.Equal(20, ArcMath.Radii(arc).Start, 6);
        double dot = (line.End.X - line.Start.X) * (arc.Start.X - arc.Center.X) + (line.End.Y - line.Start.Y) * (arc.Start.Y - arc.Center.Y);
        Assert.Equal(0, dot, 6);
    }

    [Fact]
    public void G16_ends_at_the_polar_point()
    {
        // The example of the control's quick guide: pole X40 Y35.
        var tp = Run("G00 G40 G90 X-10 Y+35 Z-1", "I+40 J+35", "G01 X+0 Y+35 F250", "G11 R+25 H+120", "G16 R+30 H+30", "G01 Y+0");
        NoProblems(tp);
        var arc = tp.Moves[^2];
        Assert.True(arc.IsArc);
        Near(40 + 25 * Math.Cos(2 * Math.PI / 3), 35 + 25 * Math.Sin(2 * Math.PI / 3), arc.Start);
        Near(40 + 30 * Math.Cos(Math.PI / 6), 35 + 30 * Math.Sin(Math.PI / 6), arc.End);
        var before = tp.Moves[^3];
        double dot = (before.End.X - before.Start.X) * (arc.Start.X - arc.Center.X) + (before.End.Y - before.Start.Y) * (arc.Start.Y - arc.Center.Y);
        Assert.Equal(0, dot, 5);
    }

    [Theory]
    [InlineData("G25")]
    [InlineData("G26")]
    public void R_is_needed(string code)
    {
        var tp = Run("G00 G40 G90 X+0 Y+0 Z-1", "G01 X+40 F500", code, "G01 Y+30");
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("needs R"));
        Assert.Equal(3, tp.Moves.Count);
    }

    [Fact]
    public void Fanuc_corner_rounds_work_next_to_an_arc_too()
    {
        var tp = Interpreter.Run("G90 G0 X0 Y0 Z-1\nG2 X40 Y0 I20 J0 F500 ,R5\nG1 X80", new InterpreterOptions { Dialect = Dialect.Fanuc });
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal([MoveKind.Rapid, MoveKind.ArcClockwise, MoveKind.ArcCounterClockwise, MoveKind.Linear], tp.Moves.Select(m => m.Kind));
        Near(20 + Math.Sqrt(600), 5, tp.Moves[2].Center);
    }

    [Theory]
    [InlineData("SQ 5 + 1", 26)]
    [InlineData("2 + 3 * 4", 14)]
    [InlineData("(2 + 3) * 4", 20)]
    [InlineData("2 ^ 3 * 2", 16)]
    [InlineData("- 2 ^ 2", -4)]
    [InlineData("400 % 360", 40)]
    [InlineData("SQRT (SQ 3 + SQ (2 * 2))", 5)]
    [InlineData("10 * SIN 30", 5)]
    [InlineData("SIN -30 * 10", -5)]
    [InlineData("ATAN 1 / 9", 5)]
    [InlineData("LOG 100", 2)]
    [InlineData("LN EXP 3", 3)]
    [InlineData("NEG 4 + 1", -3)]
    [InlineData("INT 42.9", 42)]
    [InlineData("FRAC 5.25 * 4", 1)]
    [InlineData("SGN -7", -1)]
    [InlineData("ABS (3 - 9)", 6)]
    [InlineData("COS (60 + (Q2 - Q2)) * 8", 4)]
    [InlineData("Q2 * PI / PI", 7)]
    public void Formulas_follow_the_controls_functions_and_order(string formula, double value)
    {
        var tp = Run("Q2 = 7", $"Q1 = {formula}", "G00 G40 G90 X+Q1 Y+0 Z+1");
        NoProblems(tp);
        Assert.Equal(value, tp.Moves[^1].End.X, 6);
    }

    [Fact]
    public void A_formula_that_is_not_known_is_named()
    {
        var tp = Run("Q1 = TDATA 5", "G00 G40 G90 X+1 Y+0 Z+1");
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("formula of Q1"));
    }
}
