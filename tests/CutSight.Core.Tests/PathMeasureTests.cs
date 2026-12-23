using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Measure;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

public class PathMeasureTests
{
    // The cutting moves only (a rapid to where the tool already is would not be kept).
    private static IReadOnlyList<Move> Moves(params string[] lines) =>
        Interpreter.Run(string.Join("\n", lines)).ProgrammedMoves.Where(m => !m.IsRapid).ToList();

    private static double Value(PathMeasureResult r, string label) =>
        Assert.Single(r.Values, v => v.Label == label).Value;

    [Fact]
    public void A_line_gives_its_length_and_direction()
    {
        var m = Moves("G90 G0 X0 Y0 Z0", "G1 X30 Y40 F100")[^1];
        var r = PathMeasure.Of(PathPick.Element(m, m.End));
        Assert.Equal(50, Value(r, "Length"), 9);
        Assert.Equal(Math.Atan2(40, 30) * 180 / Math.PI, Value(r, "Angle to +X"), 9);
        Assert.Equal(DimensionKind.Linear, Assert.Single(r.Dimensions).Kind);
    }

    [Fact]
    public void An_arc_gives_radius_centre_and_a_radius_dimension()
    {
        var m = Moves("G90 G0 X10 Y0 Z0", "G3 X0 Y10 I-10 J0 F100")[^1];
        var r = PathMeasure.Of(PathPick.Element(m, m.End));
        Assert.Equal(10, Value(r, "R"), 9);
        Assert.Equal(0, Value(r, "Centre X"), 9);
        Assert.Equal(90, Value(r, "Sweep"), 9);
        var d = Assert.Single(r.Dimensions);
        Assert.Equal(DimensionKind.Radius, d.Kind);
        Assert.Equal(10, Vec3.Distance(d.A, d.B), 9);
    }

    [Fact]
    public void Lines_cross_lines_and_arcs()
    {
        var moves = Moves("G90 G0 X0 Y0 Z0", "G1 X10 Y10 F100", "G0 X0 Y10", "G1 X10 Y0", "G0 X-5 Y0", "G1 X15 Y0",
            "G0 X10 Y0", "G3 X-10 Y0 I-10 J0");
        var cross = PathMeasure.Intersections(moves[0], moves[1]);
        Assert.True(Assert.Single(cross).ApproximatelyEquals(new Vec3(5, 5, 0), 1e-9));

        // The half circle about (0,0) R10 meets the diagonal X=Y at (7.071, 7.071).
        var onArc = PathMeasure.Intersections(moves[0], moves[3]);
        Assert.True(Assert.Single(onArc).ApproximatelyEquals(new Vec3(Math.Sqrt(50), Math.Sqrt(50), 0), 1e-9));
    }

    [Fact]
    public void Two_arcs_cross_where_both_run()
    {
        var moves = Moves("G90 G0 X10 Y0 Z0", "G3 X-10 Y0 I-10 J0 F100", "G0 X20 Y0", "G3 X0 Y0 I-10 J0");
        // R10 about (0,0) (upper half) and R10 about (10,0) (upper half) meet at (5, 8.660).
        var p = Assert.Single(PathMeasure.Intersections(moves[0], moves[1]));
        Assert.Equal(5, p.X, 9);
        Assert.Equal(Math.Sqrt(75), p.Y, 9);
    }

    [Fact]
    public void Parallel_lines_give_their_distance()
    {
        var moves = Moves("G90 G0 X0 Y0 Z0", "G1 X20 Y0 F100", "G0 X0 Y7.5", "G1 X20 Y7.5");
        var r = PathMeasure.Between(PathPick.Element(moves[0], moves[0].End), PathPick.Element(moves[1], moves[1].End));
        Assert.Equal("Parallel lines", r.Title);
        Assert.Equal(7.5, Value(r, "Distance XY"), 9);
    }

    [Fact]
    public void Two_lines_give_the_angle_between_them()
    {
        var moves = Moves("G90 G0 X0 Y0 Z0", "G1 X10 Y0 F100", "G1 X20 Y10");
        var r = PathMeasure.Between(PathPick.Element(moves[0], moves[0].End), PathPick.Element(moves[1], moves[1].End));
        Assert.Equal(135, Value(r, "Angle"), 9); // the corner as drawn: 180 - 45
        Assert.Equal(10, Value(r, "Meet at X"), 9);
        Assert.True(Assert.Single(r.Dimensions).IsAngle);
    }

    [Fact]
    public void A_point_to_a_line_and_to_a_circle()
    {
        var moves = Moves("G90 G0 X0 Y0 Z0", "G1 X20 Y0 F100", "G0 X30 Y0", "G2 X10 Y0 I-10 J0");
        var point = PathPick.Point(SnapKind.End, new Vec3(5, 12, 0), moves[0]);
        Assert.Equal(12, Value(PathMeasure.Between(point, PathPick.Element(moves[0], moves[0].End)), "Perpendicular XY"), 9);

        // The arc runs about (20, 0) with R10: from (20, 13), 13 to the centre and 3 to the circle.
        var above = PathPick.Point(SnapKind.End, new Vec3(20, 13, 0), moves[0]);
        var toCircle = PathMeasure.Between(PathPick.Element(moves[1], moves[1].End), above);
        Assert.Equal(13, Value(toCircle, "To the centre XY"), 9);
        Assert.Equal(3, Value(toCircle, "To the circle XY"), 9);
    }

    [Fact]
    public void Two_circles_give_centre_distance_and_gap()
    {
        var moves = Moves("G90 G0 X5 Y0 Z0", "G2 X5 Y0 I-5 J0 F100", "G0 X28 Y0", "G2 X28 Y0 I-3 J0");
        var r = PathMeasure.Between(PathPick.Element(moves[0], moves[0].End), PathPick.Element(moves[1], moves[1].End));
        Assert.Equal(25, Value(r, "Centre to centre XY"), 9);
        Assert.Equal(17, Value(r, "Gap between the circles"), 9);
    }

    [Fact]
    public void The_nearest_point_of_an_arc()
    {
        var m = Moves("G90 G0 X10 Y0 Z0", "G3 X-10 Y0 I-10 J0 F100")[^1];
        Assert.True(PathMeasure.ClosestOnElement(m, new Vec3(0, 30, 0)).ApproximatelyEquals(new Vec3(0, 10, 0), 1e-9));
        // Below the half circle: the nearer end.
        Assert.True(PathMeasure.ClosestOnElement(m, new Vec3(12, -5, 0)).ApproximatelyEquals(new Vec3(10, 0, 0), 1e-9));
    }
}

public class ModalStateTests
{
    [Fact]
    public void Each_programmed_move_knows_its_modal_state()
    {
        var tp = Interpreter.Run("G90 G55 G0 X0 Y0 Z5\nG91 G1 X10 F100 D1\nG90 G81 X20 Y0 Z-5 R2\nG80");
        Assert.Equal(tp.ProgrammedMoves.Count, tp.Modes.Count);
        var feed = tp.ProgrammedMoves.First(m => m.Kind == MoveKind.Linear);
        var mode = tp.ModeOf(feed)!;
        Assert.True(mode.Incremental);
        Assert.Equal("G55", mode.WorkName);
        Assert.Equal(1, mode.Offset);
        Assert.Contains(tp.Modes, m => m.CycleName == "G81");
    }
}
