using System.Text;
using CutSight.Core.Export;
using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Solids;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Where the faces of a solid run out through a side, pass over into each other or come back to where they began: each is one face, with its real edges.</summary>
public class StockExportEdgeTests
{
    private static StockProbe Part(string tool, params string[] moves) => Part(800, tool, moves);

    private static StockProbe Part(int cells, string tool, params string[] moves)
    {
        var path = Interpreter.Run($"(CUTSIGHT STOCK X0 Y0 Z-15 X80 Y40 Z0)\n(CUTSIGHT T1 {tool} FL60)\nG21 G90 G17 G40\nT1 M6\nS3000 M3\n{string.Join('\n', moves)}\nG0 Z50\nM30");
        return StockProbe.ForAll(path, MaterialSimulation.RunAll(path, path.Settings!.Stock!, cells).Result);
    }

    private static SolidShape Solid(StockProbe part)
    {
        var stock = new StockFaces(part);
        var shape = SolidBuilder.Build(new SolidFaces(stock, null, default), stock, default);
        Assert.True(SolidCheck.IsClosed(shape));
        return shape;
    }

    [Theory]
    [InlineData("D10", "X20 Y-10", "X20 Y20", -2)] // straight through the side
    [InlineData("D8", "X24.127 Y-10", "X24.127 Y23.961", -5)]
    [InlineData("D8", "X-10 Y-6.5", "X21 Y24.5", -1)] // at 45 degrees
    [InlineData("D10", "X-5 Y-16", "X22.5 Y11.5", -4)]
    [InlineData("D12", "X50 Y21", "X-3.696 Y-10", -10)] // at 30 degrees
    public void A_slot_that_runs_out_through_a_side_has_its_floor_two_walls_and_a_round_end(string tool, string from, string to, double depth)
    {
        var shape = Solid(Part(tool, $"G0 {from} Z5", $"G1 Z{depth} F400", to));
        Assert.Equal(0, shape.Facets);
        Assert.Equal(10, shape.Faces.Count());
    }

    [Theory]
    [InlineData("D12 R2", 3, 13)] // walls, rounds, floor, and the same round the end
    [InlineData("D12 R1", 8, 13)]
    public void The_rounds_at_the_foot_of_a_slot_pass_over_into_that_of_its_end(string tool, double depth, int faces)
    {
        var shape = Solid(Part(tool, "G0 X23 Y-10 Z5", $"G1 Z{-depth} F400", "Y20"));
        Assert.Equal(0, shape.Facets);
        Assert.Equal(faces, shape.Faces.Count());
    }

    [Fact]
    public void An_arc_of_more_than_half_a_circle_stays_a_circle()
    {
        // A round groove leaves a pin in its middle, and a slot takes a side off it, not as deep.
        var shape = Solid(Part("D10", "G0 X51.5 Y20 Z5", "G1 Z-8 F400", "G3 X51.5 Y20 I-11.5 J0", "G1 Z5", "G0 X49 Y-10", "G1 Z-3 F400", "Y50"));
        Assert.Equal(0, shape.Facets);
        var round = shape.Faces.Where(f => f.Model.Shape == FaceShape.Cylinder).SelectMany(f => f.Loops).SelectMany(l => l).Select(e => e.Edge).Distinct().ToList();
        Assert.DoesNotContain(round, e => e.Curve is SolidSpline);
        Assert.Contains(round, e => e.Curve is SolidCircle { Radius: > 6.49 and < 6.51 } && !ReferenceEquals(e.A, e.B));
    }

    [Fact]
    public void A_round_that_comes_to_a_point_on_its_axis_is_written_up_to_there()
    {
        // A ball of R4 round a circle of R3: what it leaves in the middle ends in a point.
        var part = Part("D8 BALL", "G0 X43 Y20 Z5", "G1 Z-8 F400", "G3 X43 Y20 I-3 J0");
        var tip = Assert.Single(Solid(part).Faces, f => f.Model.Shape == FaceShape.Torus).Tip;
        Assert.NotNull(tip);
        Assert.Equal(40, tip.At.X, 2);
        Assert.Equal(20, tip.At.Y, 2);
        Assert.Equal(-4 - Math.Sqrt(16 - 9), tip.At.Z, 2);
        var file = new MemoryStream();
        StockExport.Write(file, StockFormat.Step, part, "Part", null, default);
        string step = Encoding.ASCII.GetString(file.ToArray());
        Assert.Contains("SURFACE_OF_REVOLUTION(", step);
        Assert.DoesNotContain("TOROIDAL_SURFACE(", step);
    }

    [Fact]
    public void The_end_of_a_bar_is_one_face_with_a_round_edge()
    {
        // Small triangles along that edge have all three corners on the cylinder too.
        var path = Interpreter.Run("(CUTSIGHT STOCK D50 X-60 X0)\n(CUTSIGHT ROTARY Y0 Z0)\n(CUTSIGHT T1 D10 FL40)\nG21\nG90 G17 G40\nT1 M6\nS3000 M3\nG0 G54 A0\nG0 X-30 Y-40 Z40\nG1 Z20 F400\nY40\nG0 Z60\nA90.\nY-40\nG1 Z20\nY40\nG0 Z60\nM30");
        var part = StockProbe.ForAll(path, MaterialSimulation.RunAll(path, path.Settings!.Stock!, 600).Result);
        var ends = Solid(part).Faces.Where(f => f.Model.Shape == FaceShape.Plane && Math.Abs(f.Model.Axis.X) > 0.999 && Math.Abs(f.Model.Centre.X) is < 0.01 or > 59.99).ToList();
        Assert.Equal(2, ends.Count);
        Assert.All(ends, f => Assert.IsType<SolidCircle>(Assert.Single(Assert.Single(f.Loops)).Edge.Curve));
    }

    /// <summary>The faces are those of the part, not of the grid: where a face was given up at some size before it was known, patches of it stayed small flat ones.</summary>
    [Theory]
    [InlineData(300)]
    [InlineData(480)]
    [InlineData(800)]
    [InlineData(1200)]
    [InlineData(1700)]
    public void The_faces_do_not_hang_on_how_fine_the_grid_is(int cells)
    {
        var hole = Solid(Part(cells, "D8 BALL", "G0 X43 Y20 Z5", "G1 Z-9 F400", "G3 X43 Y20 I-3 J0"));
        Assert.Equal((0, 8), (hole.Facets, hole.Faces.Count()));
        var slot = Solid(Part(cells, "D10 R2", "G0 X40 Y-10 Z5", "G1 Z-6 F400", "Y25"));
        Assert.Equal((0, 13), (slot.Facets, slot.Faces.Count()));
    }
}
