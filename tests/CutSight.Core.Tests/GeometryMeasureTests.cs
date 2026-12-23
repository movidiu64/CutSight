using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Measure;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

public class GeometryMeasureTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    [Fact]
    public void Arc_centre_radius_and_angles_are_the_programmed_ones()
    {
        var tp = Run("G17 G90 G0 X12.345 Y0", "G3 X0 Y12.345 I-12.345 J0 F100", "G2 X12.345 Y0 I-12.345 J0 F100");
        var quarter = GeometryMeasure.Arc(tp.ProgrammedMoves[1])!;
        Assert.Equal(12.345, quarter.Radius, 12);
        Assert.Equal(24.69, quarter.Diameter, 12);
        Assert.Equal(0, quarter.StartAngle, 9);
        Assert.Equal(90, quarter.EndAngle, 9);
        Assert.Equal(90, quarter.Sweep, 9);
        Assert.False(quarter.FullCircle);
        Assert.Null(GeometryMeasure.Arc(tp.ProgrammedMoves[0]));
    }

    [Fact]
    public void A_full_circle_is_marked_as_such()
    {
        var tp = Run("G17 G90 G0 X10 Y0", "G2 X10 Y0 I-10 J0 F100");
        var circle = GeometryMeasure.Arc(tp.ProgrammedMoves[1])!;
        Assert.True(circle.FullCircle);
        Assert.Equal(-360, circle.Sweep, 6);
        Assert.Equal(new Vec3(0, 0, 0), circle.Centre);
    }

    [Fact]
    public void Holes_from_drilling_cycles_and_the_distance_between_their_axes()
    {
        var tp = Run("G90 G0 X0 Y0 Z10", "G98 G83 X10 Y10 Z-20 R2 Q5 F100", "X40.5 Y50.5", "G80");
        var holes = GeometryMeasure.Holes(tp);
        Assert.Equal(2, holes.Count);
        Assert.All(holes, h => Assert.Equal(-20, h.Position.Z, 9)); // the deepest point of each, not each peck
        var (_, plan) = GeometryMeasure.Distance(holes[0].Position, holes[1].Position);
        Assert.Equal(Math.Sqrt(30.5 * 30.5 + 40.5 * 40.5), plan, 9);
    }

    [Fact]
    public void Angle_between_two_straight_moves()
    {
        var tp = Run("G90 G1 X10 Y0 Z0 F100", "X20 Y10"); // a move to where the tool already is is not kept
        Assert.Equal(45, GeometryMeasure.AngleBetween(tp.ProgrammedMoves[0], tp.ProgrammedMoves[1])!.Value, 9);
    }

    [Fact]
    public void Snap_finds_centres_and_holes_before_ends_at_the_same_place()
    {
        var tp = Run("G90 G0 X10 Y0 Z0", "G2 X10 Y0 I-10 J0 F100", "G1 X20 Y0", "G0 Z10", "G81 X0 Y0 Z-5 R2 F100", "G80");
        var near = GeometryMeasure.SnapNear(tp, new Vec3(0.05, 0.02, 0), 0.5);
        Assert.Equal(SnapKind.Hole, near[0].Kind);
        Assert.Contains(near, s => s.Kind == SnapKind.Centre);

        var middle = GeometryMeasure.SnapNear(tp, new Vec3(15, 0.1, 0), 0.5);
        var first = Assert.Single(middle);
        Assert.Equal(SnapKind.Middle, first.Kind);
        Assert.Equal(15, first.Position.X, 9);
    }
}
