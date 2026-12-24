using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Heidenhain ISO cycles G208, G251 and G252 and the patterns G220 / G221.</summary>
public class HeidenhainMillingTests
{
    private const string Rectangular = "G251 Q215=0 Q218=60 Q219=40 Q220=8 Q368=0.3 Q224=+0 Q367=0 Q207=500 Q351=+1 Q201=-12 Q202=5 Q369=0.2 Q206=150 Q338=0 Q200=2 Q203=+0 Q204=50 Q370=1 Q366=1 Q385=400";
    private const string Circular = "G252 Q215=0 Q223=50 Q368=0.3 Q207=500 Q351=+1 Q201=-12 Q202=5 Q369=0.2 Q206=150 Q338=5 Q200=2 Q203=+0 Q204=50 Q370=1 Q366=1 Q385=400";
    private const string Drilling = "G200 Q200=2 Q201=-10 Q206=150 Q202=10 Q210=0 Q203=+0 Q204=20 Q211=0";

    private static Toolpath Run(params string[] blocks) => Interpreter.Run(
        "%TEST G71 *\nG99 T1 L+0 R+5*\nT1 G17 S2000*\nG00 G40 G90 Z+100*\n" + string.Join("\n", blocks.Select(b => b + "*")) + "\nN99999999 %TEST G71 *",
        new InterpreterOptions { Dialect = Dialect.HeidenhainIso });

    private static void NoProblems(Toolpath tp) =>
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);

    private static Func<double, double, double> Cut(Toolpath tp)
    {
        var (map, collisions) = MaterialSimulation.RunAll(tp, new StockBox(new Vec3(0, 0, -30), new Vec3(120, 100, 0)), 600); // 0.2 mm cells
        Assert.Empty(collisions);
        return (x, y) => Math.Round(map.HeightAt(x, y)!.Value, 3);
    }

    private static List<(double X, double Y)> Holes(Toolpath tp) => tp.Moves
        .Where(m => m.Kind == MoveKind.Linear && m.End.Z < 0).Select(m => (Math.Round(m.End.X, 4), Math.Round(m.End.Y, 4))).Distinct().ToList();

    [Fact]
    public void G251_mills_a_rectangle_with_round_corners()
    {
        var tp = Run(Rectangular, "G00 X+60 Y+50 M3", "G79");
        NoProblems(tp);
        var at = Cut(tp);
        for (double x = 32; x <= 88; x += 4)
        {
            for (double y = 38; y <= 62; y += 4)
                Assert.Equal(-12, at(x, y));
        }
        Assert.Equal((-12, -12, -12, -12), (at(30.4, 50), at(89.6, 50), at(60, 30.4), at(60, 69.6)));
        Assert.Equal((0, 0, 0, 0), (at(29.6, 50), at(90.4, 50), at(60, 29.6), at(60, 70.4)));
        // Corner radius 8: the corner's centre is at (82, 62).
        double d = 7.6 / Math.Sqrt(2), o = 8.4 / Math.Sqrt(2);
        Assert.Equal((-12, 0), (at(82 + d, 62 + d), at(82 + o, 62 + o)));
        // Back over the start, at the second set-up clearance.
        Assert.Equal((60.0, 50.0, 50.0), (tp.Moves[^1].End.X, tp.Moves[^1].End.Y, tp.Moves[^1].End.Z));
    }

    [Theory]
    [InlineData(1, 30, 30)]
    [InlineData(2, 90, 30)]
    [InlineData(3, 90, 70)]
    [InlineData(4, 30, 70)]
    public void Q367_says_which_corner_the_tool_is_at(int position, double x, double y)
    {
        var tp = Run(Rectangular.Replace("Q367=0", $"Q367={position}"), $"G00 X+{x} Y+{y} M3", "G79");
        NoProblems(tp);
        var at = Cut(tp);
        Assert.Equal((-12, -12, 0, 0), (at(30.4, 50), at(60, 69.6), at(29.6, 50), at(60, 70.4)));
    }

    [Fact]
    public void Q224_turns_the_pocket_about_the_tool_position()
    {
        var tp = Run(Rectangular.Replace("Q224=+0", "Q224=+90"), "G00 X+60 Y+50 M3", "G79");
        var at = Cut(tp);
        Assert.Equal((-12, 0, -12, 0), (at(79.6, 50), at(80.4, 50), at(60, 79.6), at(60, 80.4)));
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(1, 35)]
    [InlineData(2, 42)]
    [InlineData(3, 78)]
    [InlineData(4, 85)]
    public void G253_mills_a_slot(int position, double x)
    {
        var tp = Run($"G253 Q215=0 Q218=50 Q219=14 Q368=0.2 Q224=+0 Q367={position} Q207=500 Q351=+1 Q201=-6 Q202=4 Q369=0.1 Q206=150 Q338=0 Q200=2 Q203=+0 Q204=50 Q366=1 Q385=400",
            $"G00 X+{x} Y+50 M3", "G79");
        NoProblems(tp);
        var at = Cut(tp);
        for (double u = 36; u < 85; u += 2)
            Assert.Equal(-6, at(u, 50));
        Assert.Equal((-6, -6, -6, -6), (at(35.4, 50), at(84.6, 50), at(60, 43.4), at(60, 56.6)));
        Assert.Equal((0, 0, 0, 0, 0), (at(34.6, 50), at(85.4, 50), at(60, 42.6), at(60, 57.4), at(35.4, 56)));
    }

    [Fact]
    public void G253_as_wide_as_the_tool_is_one_line_per_depth()
    {
        var tp = Run("G253 Q215=0 Q218=50 Q219=10 Q368=0.2 Q224=+0 Q367=0 Q207=500 Q351=+1 Q201=-6 Q202=3 Q369=0 Q206=150 Q338=0 Q200=2 Q203=+0 Q204=50", "G00 X+60 Y+50 M3", "G79");
        NoProblems(tp);
        Assert.DoesNotContain(tp.Moves, m => m.IsArc);
        var at = Cut(tp);
        Assert.Equal((-6, -6, 0), (at(35.4, 50), at(60, 54.6), at(60, 55.4)));
    }

    [Fact]
    public void G252_mills_a_circle_from_the_inside_out()
    {
        var tp = Run(Circular, "G00 X+60 Y+50 M3", "G79");
        NoProblems(tp);
        var at = Cut(tp);
        for (int degrees = 0; degrees < 360; degrees += 15)
        {
            double a = degrees * Math.PI / 180;
            for (double r = 0; r <= 24.5; r += 1.5)
                Assert.Equal(-12, at(60 + r * Math.Cos(a), 50 + r * Math.Sin(a)));
            Assert.Equal(0, at(60 + 25.4 * Math.Cos(a), 50 + 25.4 * Math.Sin(a)));
        }
        var circles = tp.Moves.Where(m => m.IsArc && m.Start.ApproximatelyEquals(m.End)).ToList();
        Assert.All(circles, m => Assert.Equal(MoveKind.ArcCounterClockwise, m.Kind)); // climb milling
        var radii = circles.Where(m => m.End.Z == -5).Select(m => Math.Round(ArcMath.Radii(m).Start, 6)).ToList();
        Assert.Equal(new[] { 4.7, 9.7, 14.7, 19.7, 20 }, radii); // Q370 = 1: the tool radius apart; then the finished wall
        Assert.Equal(new[] { -5.0, -10, -12 }, circles.Where(m => m.Feed == 400 && Math.Abs(ArcMath.Radii(m).Start - 20) < 1e-6).Select(m => m.End.Z).Distinct());
    }

    [Fact]
    public void Roughing_only_leaves_the_allowances()
    {
        var tp = Run(Circular.Replace("Q215=0", "Q215=1").Replace("Q368=0.3", "Q368=1").Replace("Q351=+1", "Q351=-1"), "G00 X+60 Y+50 M3", "G79");
        NoProblems(tp);
        var at = Cut(tp);
        Assert.Equal((-11.8, -11.8, 0), (at(60, 50), at(83.6, 50), at(84.4, 50)));
        Assert.All(tp.Moves.Where(m => m.IsArc), m => Assert.Equal(MoveKind.ArcClockwise, m.Kind)); // up-cut
    }

    [Fact]
    public void Finishing_only_cuts_the_wall_and_the_floor()
    {
        var tp = Run(Circular.Replace("Q215=0", "Q215=2"), "G00 X+60 Y+50 M3", "G79");
        Assert.All(tp.Moves.Where(m => m.IsArc), m => Assert.Equal(400, m.Feed));
        Assert.Equal(20, tp.Moves.Where(m => m.IsArc).Max(m => ArcMath.Radii(m).Start), 6);
    }

    [Theory]
    [InlineData("Q223=50", "Q223=9", "does not fit")]
    [InlineData("Q202=5", "Q202=0", "Q202")]
    [InlineData("Q201=-12", "Q201=+12", "positive")]
    [InlineData("Q202=5", "Q202=0.00001", "too many passes")]
    public void A_pocket_that_cannot_be_milled_is_an_error(string given, string changed, string message)
    {
        var tp = Run(Circular.Replace(given, changed), "G00 X+60 Y+50 M3", "G79");
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains(message));
        Assert.DoesNotContain(tp.Moves, m => m.End.Z < 0);
    }

    [Fact]
    public void G208_mills_a_hole_with_a_helix()
    {
        var tp = Run("G208 Q200=2 Q201=-10 Q206=200 Q334=3 Q203=+0 Q204=20 Q335=18 Q342=0 Q351=+1", "G00 X+60 Y+50 M3", "G79");
        NoProblems(tp);
        var turns = tp.Moves.Where(m => m.IsArc && Math.Abs(ArcMath.Radii(m).Start - 4) < 1e-6 && Math.Abs(ArcMath.Sweep(m)) > 6).Select(m => m.End.Z).ToList();
        Assert.Equal(new[] { -1.0, -4, -7, -10, -10 }, turns);
        var at = Cut(tp);
        Assert.Equal((-10, -10, 0), (at(60, 50), at(68.6, 50), at(69.4, 50)));
    }

    [Fact]
    public void G220_repeats_the_cycle_before_it_on_a_circle()
    {
        var tp = Run(Drilling, "G220 Q216=+50 Q217=+50 Q244=80 Q245=+0 Q246=+360 Q247=+0 Q241=4 Q200=2 Q203=+0 Q204=50", "G00 Z+100 M2");
        NoProblems(tp);
        Assert.Equal([(90.0, 50.0), (50, 90), (10, 50), (50, 10)], Holes(tp));
        Assert.Equal(-10, tp.Moves.Min(m => m.End.Z));
    }

    [Fact]
    public void G220_shares_an_arc_between_its_first_and_last_point_or_takes_the_step()
    {
        var arc = Run(Drilling, "G220 Q216=+50 Q217=+50 Q244=80 Q245=+0 Q246=+90 Q247=+0 Q241=2 Q200=2 Q203=+0 Q204=50", "G00 Z+100 M2");
        Assert.Equal([(90.0, 50.0), (50, 90)], Holes(arc));
        var step = Run(Drilling, "G220 Q216=+50 Q217=+50 Q244=80 Q245=+0 Q246=+360 Q247=-90 Q241=2 Q200=2 Q203=+0 Q204=50", "G00 Z+100 M2");
        Assert.Equal([(90.0, 50.0), (50, 10)], Holes(step));
    }

    [Fact]
    public void G221_goes_forth_and_back_and_its_q_lines_may_follow()
    {
        var tp = Run(Drilling, "G221 CARTESIAN PATTRN", "Q225=+15 ;STARTNG PNT 1ST AXIS", "Q226=+15", "Q237=+10", "Q238=+8", "Q242=3", "Q243=2",
            "Q224=+0", "Q200=2", "Q203=-1 ;SURFACE", "Q204=50", "G00 Z+100 M2");
        NoProblems(tp);
        Assert.Equal([(15.0, 15.0), (25, 15), (35, 15), (35, 23), (25, 23), (15, 23)], Holes(tp));
        Assert.Equal(-11, tp.Moves.Min(m => m.End.Z)); // the pattern's surface Q203 counts
    }

    [Fact]
    public void A_pattern_also_repeats_a_pocket()
    {
        var tp = Run(Circular.Replace("Q223=50", "Q223=20"), "G221 Q225=+30 Q226=+50 Q237=+60 Q238=+0 Q242=2 Q243=1 Q224=+0 Q200=2 Q203=+0 Q204=50", "G00 Z+100 M2");
        NoProblems(tp);
        var at = Cut(tp);
        Assert.Equal((-12, -12, 0), (at(39.6, 50), at(99.6, 50), at(60, 50)));
    }

    [Fact]
    public void A_cycle_call_with_a_move_in_one_block_is_read()
    {
        var tp = Run(Drilling, "G79:G01 X+50 Y+40 F15000 M3", "G00 Z+100 M2");
        NoProblems(tp);
        Assert.Equal([(50.0, 40.0)], Holes(tp));
    }

    [Fact]
    public void A_pattern_without_a_cycle_is_an_error()
    {
        var tp = Run("G220 Q216=+50 Q217=+50 Q244=80 Q245=+0 Q246=+360 Q247=+0 Q241=4 Q200=2 Q203=+0 Q204=50", "G00 Z+100 M2");
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("without a cycle"));
    }

    /// <summary>Cycle 10 turns in the working plane, from its reference axis: Z in Z/X, Y in Y/Z.</summary>
    [Theory]
    [InlineData("G18", "Z+10 X+0 Y+0", 10, 0, 0)]
    [InlineData("G19", "Y+10 Z+0 X+0", 0, 0, 10)]
    public void G73_turns_in_the_working_plane(string plane, string point, double x, double y, double z)
    {
        var end = Run(plane, "G73 G90 H+90", "G01 " + point + " F500").Moves[^1].End;
        Assert.Equal((x, y, z), (Math.Round(end.X, 6), Math.Round(end.Y, 6), Math.Round(end.Z, 6)));
    }

    /// <summary>The coordinates of the pole say the plane; G91 in the block makes only the angle a distance.</summary>
    [Theory]
    [InlineData("G01 Z+10 X+0 Y+0 F500", "I+0 K+0", "G11 G91 H+90", 10, 0, 0)]
    [InlineData("G01 Z+10 X+0 Y+0 F500", "I+0 K+0", "G13 G91 H+90", 10, 0, 0)]
    [InlineData("G01 Y+10 Z+0 X+0 F500", "J+0 K+0", "G11 G91 H+90", 0, 0, 10)]
    [InlineData("G01 Y+10 Z+0 X+0 F500", "J+0 K+0", "G13 G91 H+90", 0, 0, 10)]
    public void Polar_moves_about_a_pole_in_another_plane_take_G91(string start, string pole, string move, double x, double y, double z)
    {
        var tp = Run(start, pole, move);
        NoProblems(tp);
        var end = tp.Moves[^1].End;
        Assert.Equal((x, y, z), (Math.Round(end.X, 6), Math.Round(end.Y, 6), Math.Round(end.Z, 6)));
    }
}
