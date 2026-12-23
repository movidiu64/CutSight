using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Haas G150 general purpose pocket milling: an outline in a subprogram.</summary>
public class HaasGeneralPocketTests
{
    private const string Rectangle = "O100\nG1 Y10.\nX90.\nY70.\nX10.\nY10.\nX50.\nM99";

    private static Toolpath Pocket(string g150, string outline = Rectangle, string before = "", string start = "X50. Y40.") => Interpreter.Run(
        $"T1 M6 (D10 END MILL)\nG90 G17 G40 G0 {start} Z20.\n{before}\n{g150}\nG40 G1 {start}\nG0 Z20.\nM30\n{outline}");

    private static void NoErrors(Toolpath tp) =>
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

    private static Func<double, double, double> Cut(Toolpath tp)
    {
        var (map, collisions) = MaterialSimulation.RunAll(tp, new StockBox(new Vec3(0, 0, -30), new Vec3(120, 100, 0)), 600); // 0.2 mm cells
        Assert.Empty(collisions);
        return (x, y) => Math.Round(map.HeightAt(x, y)!.Value, 3);
    }

    [Theory]
    [InlineData("I6.")]
    [InlineData("J6.")]
    public void A_rectangle_is_cleared_to_its_walls_and_depth(string step)
    {
        var tp = Pocket($"G150 P100 Z-8. Q3. R2. {step} K.3 G41 D1 F500");
        NoErrors(tp);
        var at = Cut(tp);
        for (double x = 12; x <= 88; x += 4)
        {
            for (double y = 12; y <= 68; y += 4)
                Assert.Equal(-8, at(x, y));
        }
        Assert.Equal((-8, -8, -8, -8), (at(10.4, 40), at(89.6, 40), at(50, 10.4), at(50, 69.6)));
        Assert.Equal((0, 0, 0, 0), (at(9.6, 40), at(90.4, 40), at(50, 9.6), at(50, 70.4)));
        Assert.Equal(0, at(10.4, 10.4)); // the tool's round is left in the corner
    }

    [Fact]
    public void Q_steps_down_from_r_and_only_the_last_pass_is_finished()
    {
        var tp = Pocket("G150 P100 Z-8. Q3. R2. J6. K.3 G41 D1 F500");
        NoErrors(tp);
        Assert.Equal(new[] { -1.0, -4.0, -7.0, -8.0 },
            tp.Moves.Where(m => m.Kind == MoveKind.Linear && m.End.Z < 0).Select(m => Math.Round(m.End.Z, 6)).Distinct());
        // The wall X90 is passed at 5.3 mm on each depth and at 5 mm once, at the bottom.
        double[] Depths(double x) => tp.Moves.Where(m => Math.Abs(m.Start.X - x) < 1e-6 && Math.Abs(m.End.X - x) < 1e-6 && m.End.Y - m.Start.Y > 40)
            .Select(m => Math.Round(m.End.Z, 6)).ToArray();
        Assert.Equal(new[] { -1.0, -4.0, -7.0, -8.0 }, Depths(84.7));
        Assert.Equal(new[] { -8.0 }, Depths(85));
    }

    [Theory]
    [InlineData("", 5.0)]
    [InlineData("K.3", 5.3)]
    public void Each_depth_goes_round_the_outline_before_the_strokes(string finish, double wall)
    {
        var tp = Pocket($"G150 P100 Z-8. Q5. R2. J6. {finish} G41 D1 F500"); // -3, -8
        NoErrors(tp);
        foreach (double z in new[] { -3.0, -8.0 })
        {
            var level = tp.Moves.Where(m => Math.Abs(m.Start.Z - z) < 1e-9 && Math.Abs(m.End.Z - z) < 1e-9).ToList();
            Assert.Equal((50.0, 40.0), (level[0].Start.X, level[0].Start.Y));
            Assert.Equal((50.0, 10 + wall), (level[0].End.X, Math.Round(level[0].End.Y, 6)));
            Assert.Equal((90 - wall, 10 + wall), (Math.Round(level[1].End.X, 6), Math.Round(level[1].End.Y, 6)));
        }
        for (int i = 1; i < tp.Moves.Count; i++)
            Assert.True(tp.Moves[i].Start.ApproximatelyEquals(tp.Moves[i - 1].End));
    }

    [Fact]
    public void The_tool_leaves_the_wall_with_the_g40_move_at_depth()
    {
        var tp = Pocket("G150 P100 Z-8. Q10. R2. J6. K.3 G41 D1 F500");
        NoErrors(tp);
        var back = tp.Moves[^2];
        Assert.Equal((50.0, 15.0, -8.0), (Math.Round(back.Start.X, 6), Math.Round(back.Start.Y, 6), back.Start.Z));
        Assert.Equal((50.0, 40.0, -8.0), (back.End.X, back.End.Y, back.End.Z));
        for (int i = 1; i < tp.Moves.Count; i++)
            Assert.True(tp.Moves[i].Start.ApproximatelyEquals(tp.Moves[i - 1].End));
    }

    [Fact]
    public void An_island_stands_and_the_way_in_to_it_is_cut()
    {
        var tp = Pocket("G150 P100 Z-5. Q5. R1. I5. K.2 G41 D1 F500",
            "O100\nG1 Y10.\nX90.\nY90.\nX10.\nY44.\nX40.\nY60.\nX60.\nY40.\nX40.\nY56.\nX10.\nY10.\nX20.\nM99", start: "X20. Y20.");
        NoErrors(tp);
        var at = Cut(tp);
        Assert.Equal(0, at(50, 50));
        Assert.Equal((0, 0), (at(40.4, 50), at(59.6, 50)));
        Assert.Equal((0, 0), (at(50, 40.4), at(50, 59.6)));
        foreach (var (x, y) in new[] { (20.0, 50.0), (39.6, 50), (60.4, 50), (50, 39.6), (50, 60.4), (80, 80), (20, 80), (80, 20), (20, 47) })
            Assert.Equal(-5, at(x, y));
    }

    [Fact]
    public void A_round_island_traced_by_a_full_circle_stands()
    {
        var tp = Pocket("G150 P100 Z-5. Q5. R1. J5. K.2 G41 D1 F500",
            "O100\nG1 Y10.\nX90.\nY90.\nX10.\nY50.\nX35.\nG2 I15.\nG2 X50. Y65. R15.\nG1 Y90.\nX10.\nY10.\nX20.\nM99", start: "X20. Y20.");
        NoErrors(tp);
        var at = Cut(tp);
        for (int degrees = 0; degrees < 360; degrees += 15)
        {
            double a = degrees * Math.PI / 180;
            Assert.Equal(0, at(50 + 14.6 * Math.Cos(a), 50 + 14.6 * Math.Sin(a)));
            Assert.Equal(-5, at(50 + 15.4 * Math.Cos(a), 50 + 15.4 * Math.Sin(a)));
        }
        Assert.Equal((-5, -5), (at(20, 80), at(80, 80)));
    }

    [Fact]
    public void Strokes_never_cross_a_wall()
    {
        // A U: the strokes along X reach each leg on its own, so the tool lifts between them.
        var tp = Pocket("G150 P100 Z-5. Q5. R1. J5. G41 D1 F500",
            "O100\nG1 Y10.\nX90.\nY90.\nX65.\nY35.\nX35.\nY90.\nX10.\nY10.\nX50.\nM99", start: "X50. Y20.");
        NoErrors(tp);
        var at = Cut(tp);
        for (double y = 35.6; y < 84; y += 2)
            Assert.Equal((-5, 0, 0, 0, -5), (at(34.6, y), at(35.4, y), at(50, y), at(64.6, y), at(65.4, y)));
    }

    [Fact]
    public void G42_goes_round_clockwise_and_an_incremental_outline_is_the_same_pocket()
    {
        const string incremental = "O100\nG91 G1 Y-30.\nX-40.\nY60.\nX80.\nY-60.\nX-40.\nG90\nM99";
        var tp = Pocket("G150 P100 Z-5. Q5. R1. J5. G42 D1 F500", incremental);
        NoErrors(tp);
        var at = Cut(tp);
        Assert.Equal((-5, 0, -5, 0), (at(10.4, 40), at(9.6, 40), at(50, 69.6), at(50, 70.4)));
    }

    [Fact]
    public void Corner_rounds_in_the_outline_are_kept()
    {
        var tp = Pocket("G150 P100 Z-5. Q5. R1. J5. G41 D1 F500", Rectangle.Replace("X90.", "X90. ,R20."));
        NoErrors(tp);
        var at = Cut(tp);
        double inside = 70 + 19.6 / Math.Sqrt(2), y = 30 - 19.6 / Math.Sqrt(2), outside = 70 + 20.4 / Math.Sqrt(2), yo = 30 - 20.4 / Math.Sqrt(2);
        Assert.Equal((-5, 0), (at(inside, y), at(outside, yo)));
    }

    [Fact]
    public void Rotation_turns_the_pocket()
    {
        var tp = Pocket("G150 P100 Z-5. Q5. R1. J5. G41 D1 F500", "O100\nG1 Y25.\nX80.\nY55.\nX20.\nY25.\nX50.\nM99", before: "G68 X50. Y40. R90.");
        NoErrors(tp);
        var at = Cut(tp);
        Assert.Equal((-5, 0, -5, 0), (at(50, 69.6), at(50, 70.4), at(64.6, 40), at(65.4, 40)));
    }

    [Fact]
    public void The_program_goes_on_after_the_pocket()
    {
        var tp = Pocket("G150 P100 Z-5. Q5. R1. J5. G41 D1 F500");
        Assert.Equal((50.0, 40.0, 20.0), (tp.Moves[^1].End.X, tp.Moves[^1].End.Y, tp.Moves[^1].End.Z));
        Assert.Contains(tp.Moves, m => m.Line == 9); // the outline keeps the subprogram's lines
    }

    [Theory]
    [InlineData("G150 Z-5. Q5. R1. J5. G41 D1 F500", "needs P")]
    [InlineData("G150 P100 Q5. R1. J5. G41 D1 F500", "needs Z")]
    [InlineData("G150 P100 Z-5. R1. J5. G41 D1 F500", "needs Q")]
    [InlineData("G150 P100 Z-5. Q5. R1. G41 D1 F500", "needs I or J")]
    [InlineData("G150 P100 Z-5. Q5. R1. I5. J5. G41 D1 F500", "not both")]
    [InlineData("G150 P100 Z5. Q5. R1. J5. G41 D1 F500", "above the R plane")]
    [InlineData("G150 P200 Z-5. Q5. R1. J5. G41 D1 F500", "O200")]
    [InlineData("G150 P100 Z-5. Q5. R1. J5. G42 D1 F500", "clockwise")]
    [InlineData("G150 P100 Z-5. Q5. R1. J.00001 G41 D1 F500", "too many strokes")]
    [InlineData("G150 P100 Z-5. Q.00001 R1. J5. G41 D1 F500", "too many passes")]
    public void A_block_the_control_does_not_take_is_an_error(string g150, string message)
    {
        var tp = Pocket(g150);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains(message));
        Assert.DoesNotContain(tp.Moves, m => m.End.Z < 0);
    }

    [Theory]
    [InlineData("O100\nG1 Y10.\nX90.\nY70.\nX10.\nM99", "not closed")]
    [InlineData("O100\nG1 Y10.\nX90.\nY70.\nX10.\nY10.\nX50.\nY40.\nM99", "leave that move out")]
    [InlineData("O100\nG1 Y90.\nX90.\nY70.\nX10.\nY90.\nX50.\nM99", "start point is not inside")]
    [InlineData("O100\nG1 Y10.\nX90.\nY70.\nX10.\nY10.\nX50.\n", "M99")]
    [InlineData("O100\nM99", "no closed outline")]
    public void An_outline_the_control_does_not_take_is_an_error(string outline, string message)
    {
        var tp = Pocket("G150 P100 Z-5. Q5. R1. J5. G41 D1 F500", outline);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains(message));
        Assert.DoesNotContain(tp.Moves, m => m.End.Z < 0);
    }

    [Fact]
    public void More_than_40_outline_moves_are_warned()
    {
        var steps = string.Join("\n", Enumerable.Range(1, 40).Select(i => FormattableString.Invariant($"X{50 + i * 0.5:0.0}")));
        var tp = Pocket("G150 P100 Z-5. Q5. R1. J5. G41 D1 F500", $"O100\nG1 Y10.\n{steps}\nX90.\nY70.\nX10.\nY10.\nX50.\nM99");
        NoErrors(tp);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("40"));
    }
}
