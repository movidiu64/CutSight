using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Cutter compensation cases found in review.</summary>
public class CompensationReviewTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static void AssertPoint(double x, double y, Vec3 actual, string what) =>
        Assert.True(Math.Abs(actual.X - x) < 1e-6 && Math.Abs(actual.Y - y) < 1e-6, $"{what}: expected ({x}, {y}), got {actual}");

    [Fact]
    public void G40_on_a_z_move_ends_the_offset_on_the_move_before()
    {
        var tp = Run("G10 L12 P1 R5", "G0 X0 Y-10", "G41 D1 G1 X0 Y0 F100", "X20", "G40 G0 Z10",
            "G41 G0 X10 Y10", "G1 Y30", "G40 X0");
        AssertPoint(20, 5, tp.Moves.First(m => m.Line == 3).End, "the wall is cut to its end");
        Assert.DoesNotContain(tp.Moves, m => m.Line == 3 && m.Source == MoveSource.CornerArc);
    }

    [Fact]
    public void A_full_circle_after_a_near_tangent_join_stays_full()
    {
        var tp = Run("G10 L12 P1 R5", "G0 X30 Y-20", "G41 D1 G1 X20.001 Y-10 F100", "X20 Y0",
            "G3 X20 Y0 I-20 J0", "G40 G1 X10");
        var circle = tp.Moves.Single(m => m.Line == 4 && m.IsArc);
        Assert.True(Math.Abs(ArcMath.Sweep(circle)) > 2 * Math.PI - 0.01, $"sweep {ArcMath.Sweep(circle)}");
    }

    [Fact]
    public void A_new_d_straight_on_is_a_slanted_move_not_a_loop()
    {
        var tp = Run("G10 L12 P1 R5", "G10 L12 P2 R5.5", "G0 X0 Y-10", "G41 D1 G1 X0 Y0 F100", "X20", "D2 X40", "G40 X50");
        Assert.DoesNotContain(tp.Moves, m => m.IsArc);
        var slanted = tp.Moves.Single(m => m.Line == 5);
        AssertPoint(20, 5, slanted.Start, "from the old offset");
        AssertPoint(40, 5.5, slanted.End, "to the new one");
    }

    [Fact]
    public void Offsets_that_do_not_meet_at_an_inside_corner_are_an_error()
    {
        var tp = Run("G10 L12 P1 R1", "G0 X0 Y-5", "G41 D1 G1 X0 Y0 F100", "X10",
            "G3 X8.783 Y1.738 I-1.477 J0.26", "G40 G1 X3.783 Y6.738");
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("do not meet"));
    }

    [Fact]
    public void A_hair_of_a_kink_into_a_small_arc_still_meets()
    {
        // CAM rounding: the line ends 0.0002 outside the arc's radius with a 0.1° kink inwards;
        // the offsets (R6 outside an R2.1 arc) miss by 0.0002, which is not a real interference.
        var tp = Run("G10 L12 P1 R6", "G0 X-20 Y10", "G41 D1 G1 X-1 Y2.1022 F100", "X0 Y2.1002",
            "G2 X2.1 Y0 I0 J-2.1002", "G40 G1 X10 Y-10");
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Cancelling_on_an_arc_is_an_error()
    {
        var tp = Run("G10 L12 P1 R5", "G0 X0 Y-10", "G41 D1 G1 X0 Y0 F100", "X20 Y0", "G40 G2 X30 Y-10 I0 J-10");
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Line == 4 && d.Message.Contains("cancelled"));
    }

    [Fact]
    public void Straight_outside_corners_go_to_the_intersection()
    {
        var tp = Interpreter.Run(string.Join("\n",
            "G90 G17 G0 X-10 Y-10", "G10 L12 P1 R5.", "G41 D1 G1 X0 Y0 F500", "Y30", "X40", "Y0", "X0", "G40 X-10 Y-10"),
            new InterpreterOptions { OutsideCorners = OutsideCorners.Straight });
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(tp.Moves, m => m.IsArc);
        var corner = tp.Moves.Where(m => m.Line == 3 && m.Source == MoveSource.CornerArc).ToList();
        Assert.Equal(2, corner.Count);
        AssertPoint(-5, 35, corner[0].End, "the offsets meet");
        AssertPoint(0, 35, corner[1].End, "on along the top");
    }

    [Fact]
    public void Straight_outside_corners_turning_more_than_90_degrees_go_out_and_across()
    {
        // A spike: up and back down at 45°, R5 on the left (outside of the tip).
        var tp = Interpreter.Run(string.Join("\n",
            "G10 L12 P1 R5", "G0 X-20 Y0", "G41 D1 G1 X0 Y0 F100", "X10 Y20", "X20 Y0", "G40 X40"),
            new InterpreterOptions { OutsideCorners = OutsideCorners.Straight });
        var corner = tp.Moves.Where(m => m.Line == 3 && m.Source == MoveSource.CornerArc).ToList();
        Assert.Equal(3, corner.Count);
        // Each offset goes on by the radius past the tip before the move across.
        var along = Vec3.Distance(corner[0].Start, corner[0].End);
        Assert.Equal(5, along, 6);
    }
}
