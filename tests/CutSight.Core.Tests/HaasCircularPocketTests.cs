using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Haas G12 / G13 circular pocket milling.</summary>
public class HaasCircularPocketTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static void NoErrors(Toolpath tp) =>
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

    private static bool IsArc(Move m) => m.Kind is MoveKind.ArcClockwise or MoveKind.ArcCounterClockwise;

    /// <summary>Radii of the full circles, in the order they are cut.</summary>
    private static double[] Circles(Toolpath tp) => tp.Moves
        .Where(m => IsArc(m) && m.Start.ApproximatelyEquals(m.End))
        .Select(m => Math.Round((m.Start - m.Center).Length, 6)).ToArray();

    [Fact]
    public void One_circle_of_radius_i_less_the_tool_radius()
    {
        var tp = Run("T1 M6 (D10 END MILL)", "G90 G0 X30. Y20. Z2.", "G13 I15. Z-5. D1 F200", "G0 Z50.");
        NoErrors(tp);
        Assert.Equal(new[] { 10.0 }, Circles(tp));
        Assert.All(tp.Moves.Where(IsArc), m => Assert.Equal(MoveKind.ArcCounterClockwise, m.Kind));
        Assert.All(tp.Moves.Where(IsArc), m => Assert.Equal(-5, m.End.Z, 9));
        var circle = tp.Moves.Single(m => IsArc(m) && m.Start.ApproximatelyEquals(m.End));
        Assert.Equal((30.0, 20.0), (circle.Center.X, circle.Center.Y));
        // Back at the centre: the retract goes straight up.
        Assert.Equal((30.0, 20.0, 50.0), (tp.Moves[^1].Start.X, tp.Moves[^1].Start.Y, tp.Moves[^1].End.Z));
        Assert.All(tp.Moves, m => Assert.Equal(CutterCompensation.Off, m.Compensation));
    }

    [Fact]
    public void Circles_grow_by_q_up_to_k()
    {
        var tp = Run("T1 M6 (D10 END MILL)", "G90 G0 X0 Y0 Z2.", "G12 I8. K25. Q6. Z-3. D1 F200");
        NoErrors(tp);
        Assert.Equal(new[] { 3.0, 9.0, 15.0, 20.0 }, Circles(tp));
        Assert.All(tp.Moves.Where(IsArc), m => Assert.Equal(MoveKind.ArcClockwise, m.Kind));
    }

    [Theory]
    [InlineData("G12")]
    [InlineData("G13")]
    public void The_path_is_joined_and_stays_in_the_pocket(string code)
    {
        var tp = Run("T1 M6 (D10 END MILL)", "G90 G0 X0 Y0 Z2.", $"{code} I8. K25. Q6. Z-3. D1 F200");
        NoErrors(tp);
        for (int i = 1; i < tp.Moves.Count; i++)
            Assert.True(tp.Moves[i].Start.ApproximatelyEquals(tp.Moves[i - 1].End));
        var arcs = tp.Moves.Where(IsArc).ToList();
        for (int i = 0; i < arcs.Count; i++)
        {
            var m = arcs[i];
            Assert.Equal((m.Start - m.Center).Length, (m.End - m.Center).Length, 9);
            // Tangent from one arc to the next: the same side of the centre, in line with X.
            if (i > 0)
                Assert.Equal(Math.Sign(m.Start.X - m.Center.X), Math.Sign(arcs[i - 1].End.X - arcs[i - 1].Center.X));
        }
        Assert.All(arcs, m => Assert.Equal(code == "G13" ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise, m.Kind));
        Assert.All(arcs, m => Assert.True(m.Center.X + (m.Start - m.Center).Length <= 20 + 1e-9));
    }

    [Fact]
    public void L_with_g91_goes_one_step_deeper_each_time()
    {
        var tp = Run("G20", "T1 M6 (D0.5 END MILL)", "G90 G0 X0 Y0 Z0", "G13 G91 Z-.5 I.4 K2. Q.4 L4 D1 F20.", "G90 G0 Z1.");
        NoErrors(tp);
        var depths = tp.Moves.Where(m => IsArc(m) && m.Start.ApproximatelyEquals(m.End))
            .Select(m => Math.Round(m.End.Z / 25.4, 6)).Distinct();
        Assert.Equal(new[] { -0.5, -1.0, -1.5, -2.0 }, depths);
        Assert.Equal(20, Circles(tp).Length);
        Assert.Equal(1.75 * 25.4, Circles(tp).Max(), 6);
        Assert.Equal(25.4, tp.Moves[^1].End.Z, 6);
    }

    [Fact]
    public void L_with_g90_is_warned()
    {
        var tp = Run("T1 M6 (D10 END MILL)", "G90 G0 X0 Y0 Z2.", "G13 I15. Z-5. L3 D1 F200");
        NoErrors(tp);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("G91"));
    }

    [Fact]
    public void D0_puts_the_tool_centre_on_the_radius()
    {
        var tp = Run("T1 M6 (D10 END MILL)", "G90 G0 X0 Y0 Z2.", "G13 I15. Z-5. D0 F200");
        NoErrors(tp);
        Assert.Equal(new[] { 15.0 }, Circles(tp));
    }

    [Fact]
    public void X_and_y_in_the_block_are_the_centre()
    {
        var tp = Run("T1 M6 (D10 END MILL)", "G90 G0 X0 Y0 Z2.", "G13 X40. Y10. I15. Z-5. D1 F200");
        NoErrors(tp);
        var down = tp.Moves.First(m => m.Kind == MoveKind.Linear);
        Assert.Equal((40.0, 10.0, 2.0), (down.Start.X, down.Start.Y, down.Start.Z));
        Assert.Equal((40.0, 10.0, -5.0), (down.End.X, down.End.Y, down.End.Z));
    }

    [Fact]
    public void It_is_not_modal_and_keeps_the_motion_in_force()
    {
        var tp = Run("T1 M6 (D10 END MILL)", "G90 G1 X0 Y0 Z2. F200", "G13 I15. Z-5. D1", "X1.");
        NoErrors(tp);
        Assert.Single(Circles(tp));
        Assert.Equal((MoveKind.Linear, 1.0), (tp.Moves[^1].Kind, tp.Moves[^1].End.X));
    }

    [Theory]
    [InlineData("G13 Z-5. D1 F200", "needs I")]
    [InlineData("G13 I5. Z-5. D1 F200", "larger than the tool radius")]
    [InlineData("G13 I15. K12. Q2. Z-5. D1 F200", "larger than I")]
    [InlineData("G13 I15. K20. Q.00001 Z-5. D1 F200", "more than")]
    [InlineData("G18 G13 I15. Z-5. D1 F200", "G17")]
    public void What_the_control_cannot_cut_is_left_out_with_an_error(string block, string message)
    {
        var tp = Run("T1 M6 (D10 END MILL)", "G90 G0 X0 Y0 Z2.", block);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains(message));
        Assert.DoesNotContain(tp.Moves, m => m.End.Z < 0);
    }

    [Fact]
    public void K_without_q_is_warned()
    {
        var tp = Run("T1 M6 (D10 END MILL)", "G90 G0 X0 Y0 Z2.", "G13 I8. K20. Z-5. D1 F200");
        NoErrors(tp);
        Assert.Equal(new[] { 3.0, 15.0 }, Circles(tp));
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("needs Q"));
    }

    [Fact]
    public void Scaling_makes_the_pocket_bigger_and_not_the_tool()
    {
        var tp = Run("T1 M6 (D10 END MILL)", "G90 G0 X0 Y0 Z2.", "G51 X0 Y0 Z0 P2.", "G13 I10. Z-1. D1 F200", "G50");
        NoErrors(tp);
        Assert.Equal(new[] { 15.0 }, Circles(tp));
    }

    [Fact]
    public void The_pocket_in_the_stock_has_the_finished_radius_and_depth()
    {
        var tp = Run("T1 M6 (D10 FLAT)", "G90 G0 X50. Y50. Z5.", "G13 I8. K30. Q7. Z-6. D1 F200", "G0 Z20.");
        NoErrors(tp);
        var (map, collisions) = MaterialSimulation.RunAll(
            tp, new StockBox(new Vec3(0, 0, -20), new Vec3(100, 100, 0)), 500); // 0.2 mm cells
        Assert.Empty(collisions);
        for (int degrees = 0; degrees < 360; degrees += 15)
        {
            double a = degrees * Math.PI / 180;
            double At(double r) => map.HeightAt(50 + r * Math.Cos(a), 50 + r * Math.Sin(a))!.Value;
            for (double r = 0; r < 29.6; r += 0.5)
                Assert.Equal(-6, At(r), 3);
            Assert.Equal(0, At(30.4), 3);
        }
    }
}
