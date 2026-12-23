using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>MAHO / Philips 432 G64: elements given as in the drawing, worked out by the control (manual chapter 10).</summary>
public class PhilipsGeometryTests
{
    private static Toolpath Run(string blocks, string start = "G0 X0 Y0 Z0")
    {
        var lines = new List<string> { "%PM", "N1 G17 G90 T1 M6", $"N2 {start} S1000 M3 F200" };
        lines.AddRange(blocks.Split('\n').Select(b => b.Trim()));
        lines.Add("G63");
        return Interpreter.Run(string.Join("\n", lines), new InterpreterOptions { Dialect = Dialect.Philips432 });
    }

    private static List<Move> Clean(string blocks, string start = "G0 X0 Y0 Z0")
    {
        var tp = Run(blocks, start);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
        return tp.Moves.Where(m => !m.IsRapid).ToList();
    }

    private static void At(double x, double y, Vec3 p)
    {
        Assert.Equal(x, p.X, 3);
        Assert.Equal(y, p.Y, 3);
    }

    private static (double X, double Y) Direction(Move m, bool end)
    {
        if (!m.IsArc)
            return ((m.End.X - m.Start.X) / m.Length, (m.End.Y - m.Start.Y) / m.Length);
        var p = end ? m.End : m.Start;
        double r = Math.Sqrt(Math.Pow(p.X - m.Center.X, 2) + Math.Pow(p.Y - m.Center.Y, 2)), s = m.Kind == MoveKind.ArcCounterClockwise ? 1 : -1;
        return (-s * (p.Y - m.Center.Y) / r, s * (p.X - m.Center.X) / r);
    }

    /// <summary>No gap and no corner between the moves, and every arc has one radius.</summary>
    private static void Smooth(IReadOnlyList<Move> moves)
    {
        for (int i = 0; i < moves.Count; i++)
        {
            if (moves[i].IsArc)
                Assert.Equal(ArcMath.Radii(moves[i]).Start, ArcMath.Radii(moves[i]).End, 3);
            if (i == 0)
                continue;
            At(moves[i - 1].End.X, moves[i - 1].End.Y, moves[i].Start);
            var (a, b) = (Direction(moves[i - 1], true), Direction(moves[i], false));
            Assert.True(a.X * b.X + a.Y * b.Y > 0.999, $"corner before line {moves[i].Line + 1}");
        }
    }

    [Fact]
    public void Lines_meet_from_their_angles_and_points_and_get_roundings_and_chamfers()
    {
        // A parallelogram: 30 high, its sides at 45°, from the datum.
        var m = Clean("""
            G64
            G1 B1=0
            X70 Y0 I1=0 B1=45
            G3 R5
            G1 X0 Y0 I1=30 B1=180
            I8
            X0 Y0 B1=-135
            """);
        Assert.Equal(6, m.Count);
        At(70, 0, m[0].End);
        At(100 - 5 * Math.Tan(67.5 * Math.PI / 180) * Math.Sqrt(0.5), 30 - 5 * Math.Tan(67.5 * Math.PI / 180) * Math.Sqrt(0.5), m[1].End);
        Assert.Equal(5, ArcMath.Radii(m[2]).Start, 6);
        Smooth(m[1..4]);
        Assert.Equal(8, m[4].Length, 6); // across the corner at X30 Y30, as far from it on both sides
        Assert.Equal(30 - m[4].Start.X, -Math.Sqrt(Math.Pow(30 - m[4].End.X, 2) + Math.Pow(30 - m[4].End.Y, 2)), 6);
        At(0, 0, m[5].End);
    }

    [Fact]
    public void I1_puts_the_line_to_the_right_of_a_known_one_and_X1_Y1_is_a_point_on_it()
    {
        var m = Clean("G64\nG1 B1=0\nX0 Y0 I1=20 B1=90\nX1=5 Y1=50 B1=180\nX0 Y0");
        At(20, 0, m[0].End);
        At(20, 50, m[1].End);
        At(0, 0, m[^1].End);
    }

    [Fact]
    public void Two_support_points_without_angles_are_corners()
    {
        var m = Clean("G64\nG1 X40 Y0 I1=0\nG3 R6\nG1 X40 Y30 I1=0\nI5\nX0 Y30", "G0 X0 Y0 Z0");
        At(34, 0, m[0].End);
        At(40, 6, m[1].End);
        Assert.Equal(5, m[3].Length, 6);
        At(0, 30, m[^1].End);
    }

    [Fact]
    public void Tangents_join_circles_the_way_they_turn()
    {
        // A strap round two circles, then crossed over to a third one that turns the other way.
        var m = Clean("""
            G64 G1 R1=0
            G3 I60 J20 R20 R1=0
            G1 R1=0
            G3 I10 J45 R8 R1=0
            G1 R1=0
            G2 I50 J75 R10 R1=0
            G1 X90 Y60
            """);
        Assert.Equal(7, m.Count);
        Smooth(m);
        At(60, 0, m[0].End);
        At(60, 20, m[1].Center);
        At(50, 75, m[5].Center);
        At(90, 60, m[^1].End);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData(" K1=12", true)] // left of the line from the first centre to the second: above
    [InlineData(" K1=22", false)]
    public void Of_two_matching_circles_the_shorter_arc_is_taken_unless_K1_names_one(string k1, bool above)
    {
        var m = Clean($"G64 G1 R1=0\nG3 I40 J10 R10\nG2 R15{k1}\nG3 I75 J10 R10 R1=0\nG1 X110 Y0");
        var arc = m.Single(a => a.Kind == MoveKind.ArcClockwise);
        double high = Math.Sqrt(25 * 25 - 17.5 * 17.5);
        // Counter-clockwise from below, the way over the top is the long one for the circle in between.
        At(57.5, 10 + (above ? high : -high), arc.Center);
        Smooth(m);
    }

    [Fact]
    public void A_matching_circle_goes_round_both_circles_or_one_of_them()
    {
        // K1=13: round both; 14: outside the first, round the second.
        var both = Clean("G64 G1 R1=0\nG3 I40 J10 R10\nG3 R60 K1=13\nG3 I75 J10 R10\nG3 R40\nG3 X40 Y0 I40 J10");
        Assert.Equal(50, Distance(both[2].Center, 40, 10), 6);
        Assert.Equal(50, Distance(both[2].Center, 75, 10), 6);
        Smooth(both);
        var one = Clean("G64 G1 R1=0\nG3 I40 J10 R10\nG2 R60 K1=24\nG2 I75 J10 R10 R1=0\nG1 X120 Y60");
        Assert.Equal(70, Distance(one[2].Center, 40, 10), 6);
        Assert.Equal(50, Distance(one[2].Center, 75, 10), 6);
    }

    private static double Distance(Vec3 p, double x, double y) => Math.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y));

    [Fact]
    public void A_matching_circle_joins_a_line_to_a_circle_and_concentric_circles_need_its_angle()
    {
        var m = Clean("G64\nG1 X0 Y0 I1=0 B1=0\nG3 R30\nG3 I80 J25 R12 R1=0\nG1 X0 Y60");
        Assert.Equal(30, m[1].Center.Y, 6);
        Assert.Equal(18, Distance(m[1].Center, 80, 25), 6);
        Smooth(m);
        var c = Clean("G64\nG3 I0 J0 R20\nG3 R15 B1=90\nG3 X-50 Y0 I0 J0 R50", "G0 X20 Y0 Z0");
        At(0, 20, c[0].End);
        At(0, 35, c[1].Center);
        At(0, 50, c[1].End);
    }

    [Theory]
    [InlineData(1, 30)] // seen from the centre up to the line the left point is the near one
    [InlineData(2, 60)]
    public void J1_chooses_the_left_or_the_right_intersection(int j1, double x)
    {
        // The line Y20 through a circle of radius 25 about X45 Y0.
        var m = Clean($"G64\nG1 B1=0 J1={j1}\nG2 X45 Y-25 I45 J0", "G0 X0 Y20 Z0");
        At(x, 20, m[0].End);
        // From a circle to a circle, with a rounding in the corner.
        var c = Clean($"G64\nG3 I0 J0 R25 J1={j1}\nG2 R2\nG3 X65 Y0 I40 J0 R25", "G0 X0 Y-25 Z0");
        Assert.Equal(j1 == 1, c[1].Center.Y > 0);
        Smooth(c);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void R1_1_and_2_are_the_left_and_right_tangents(int r1, bool above)
    {
        var m = Clean($"G64\nG1 R1={r1}\nG2 X60 Y0 I50 J0 R10");
        Assert.Equal(above, m[0].End.Y > 0);
        Assert.Equal(Math.Sqrt(50 * 50 - 100), m[0].Length, 6);
    }

    [Fact]
    public void Circles_come_from_an_end_point_and_a_radius()
    {
        var m = Clean("G64\nG1 X0 Y0 I1=0 B1=0 R1=0\nG3 X60 Y35 R20");
        At(60 - Math.Sqrt(400 - 225), 0, m[0].End); // of the two the arc begins on the line
        Smooth(m);
        // The radius from the start point, the next one from the end point; they touch.
        var two = Clean("G64\nG3 I0 J20\nG2 X50 Y50 I50 J20", "G0 X0 Y40 Z0");
        Assert.Equal(20, ArcMath.Radii(two[0]).Start, 6);
        Assert.Equal(30, ArcMath.Radii(two[1]).Start, 6);
    }

    [Fact]
    public void The_way_off_a_contour_may_be_a_rounding_to_a_point()
    {
        var m = Clean("G64\nG1 X100 Y0 I1=0\nG3 R20\nG1 X60 Y20", "G0 X0 Y0 Z0");
        At(40, 0, m[0].End);
        At(60, 20, m[^1].End);
        Smooth(m);
    }

    [Fact]
    public void Feed_and_compensation_of_each_block_stay_with_it()
    {
        var tp = Run("G43 Y10\nG41\nG64 G1 B1=0 F100\nX50 Y0 I1=0 B1=-90 F300\nX0 Y-20 B1=180 F500\nG63\nG40", "G0 X-20 Y-20 Z0");
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var m = tp.Moves.Where(a => !a.IsRapid && a.Line > 4).ToList();
        Assert.Equal([100, 300, 500], m.Select(a => a.Feed));
        Assert.All(m, a => Assert.Equal(CutterCompensation.Left, a.Compensation));
    }

    [Fact]
    public void The_other_planes_measure_the_angle_as_the_manual_draws_it()
    {
        var tp = Run("G64\nG1 B1=0\nX40 Z0 I1=0 B1=90\nG3 R5\nG1 X0 Z-30 B1=180\nG63", "G18 G0 X0 Y0 Z0");
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var m = tp.Moves.Where(a => !a.IsRapid).ToList();
        Assert.Equal(new Vec3(40, 0, 0), m[0].End);
        Assert.Equal(-25, m[1].End.Z, 6); // 90° is towards −Z
        Assert.Equal(new Vec3(35, 0, -30), new Vec3(Math.Round(m[2].End.X, 6), 0, Math.Round(m[2].End.Z, 6)));
    }

    [Theory]
    [InlineData("G64\nG1 B1=0\nG3 X50 Y40 I50 J30 R10", "does not meet")]
    [InlineData("G64\nG1 B1=0\nG3 X50 Y15 I50 J5 R10", "J1=")]
    [InlineData("G64\nG1 B1=0\nX0 Y10 I1=0 B1=180\nX0 Y0", "parallel")]
    [InlineData("G64\nG1 X50 Y0 I1=0 B1=0\nG3 R5\nG1 X50 Y0 I1=0 B1=90", "absolute position")]
    [InlineData("G64\nG91 G1 X10 R1=0\nG90", "G91")]
    [InlineData("G64\nG1 B1=0\nG92 X10\nG1 X0 Y0", "G92")]
    [InlineData("G64\nG1 X0 Y0 I1=5\nX0 Y0", "B1=")]
    [InlineData("G64\nG1 B1=0 R1=0\nG3 I50 J10 R10\nG2 R3 K1=39\nG1 X0 Y0", "K1=")]
    public void What_does_not_fit_is_said(string blocks, string says) =>
        Assert.Contains(Run(blocks).Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains(says));

    [Fact]
    public void An_angle_written_from_the_other_end_of_the_line_is_turned_with_a_warning()
    {
        var tp = Run("G64\nG1 B1=180\nX50 Y0 I1=0 B1=90\nX0 Y40 B1=180");
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("against its angle"));
        At(50, 0, tp.Moves[^3].End);
        At(0, 40, tp.Moves[^1].End);
    }

    [Fact]
    public void Plain_blocks_stay_plain_and_G63_ends_it()
    {
        var m = Clean("G64\nG1 X30\nG3 X40 Y10 R10\nG1 Y20\nX0 B1=135\nG63\nG1 X0 Y0");
        At(30, 0, m[0].End);
        At(0, 60, m[3].End);
        At(0, 0, m[^1].End);
    }
}
