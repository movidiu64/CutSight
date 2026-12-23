using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

public class ArcMathTests
{
    private static Move Arc(MoveKind kind, Vec3 start, Vec3 end, Vec3 center, Plane plane = Plane.XY) =>
        new(0, 0, kind, start, end, center, plane, 100, 1, 0, CutterCompensation.Off);

    [Theory]
    [InlineData(0.1)]
    [InlineData(0.01)]
    [InlineData(0.001)]
    public void Tessellation_stays_within_the_chord_tolerance(double tolerance)
    {
        var arc = Arc(MoveKind.ArcCounterClockwise, new Vec3(25, 0, 0), new Vec3(-25, 0, 0), Vec3.Zero);
        var points = ArcMath.Tessellate(arc, tolerance);

        Assert.Equal(arc.Start, points[0]);
        Assert.Equal(arc.End, points[^1]);
        for (int i = 1; i < points.Count; i++)
        {
            var mid = (points[i - 1] + points[i]) * 0.5;
            double sagitta = 25 - mid.Length;
            Assert.InRange(sagitta, -1e-9, tolerance + 1e-9);
            Assert.Equal(25, points[i].Length, 9);
        }
    }

    [Fact]
    public void Clockwise_arc_goes_through_the_expected_side()
    {
        // CW from (0, 10) to (10, 0) around the origin passes through the first quadrant.
        var arc = Arc(MoveKind.ArcClockwise, new Vec3(0, 10, 0), new Vec3(10, 0, 0), Vec3.Zero);
        var mid = ArcMath.PointAt(arc, 0.5);
        Assert.True(mid.X > 7 && mid.Y > 7, $"midpoint {mid}");
    }

    [Fact]
    public void Bounds_of_a_half_circle_include_the_top()
    {
        var arc = Arc(MoveKind.ArcCounterClockwise, new Vec3(10, 0, 0), new Vec3(-10, 0, 0), Vec3.Zero);
        var b = ArcMath.Bounds(arc);
        Assert.Equal(10, b.Max.Y, 9);
        Assert.Equal(0, b.Min.Y, 9);
        Assert.Equal(-10, b.Min.X, 9);
        Assert.Equal(10, b.Max.X, 9);
    }

    [Fact]
    public void Straight_moves_tessellate_to_their_end_points()
    {
        var line = new Move(0, 0, MoveKind.Linear, Vec3.Zero, new Vec3(1, 2, 3), Vec3.Zero, Plane.XY, 100, 1, 0, CutterCompensation.Off);
        Assert.Equal(2, ArcMath.Tessellate(line).Count);
        Assert.Equal(Math.Sqrt(14), line.Length, 12);
    }
}
