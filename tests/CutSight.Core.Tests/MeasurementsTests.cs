using System.Text.Json.Nodes;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Remote;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>What AI programs get as numbers about the program and the stock.</summary>
public class MeasurementsTests
{
    private static readonly StockBox Block = new(new Vec3(0, 0, -20), new Vec3(100, 60, 0));

    // A round pocket Ø30 5 deep at X30 Y30, a through hole Ø8 at X70 Y20 (spotted first), a slot open on the right at Y50.
    private static readonly Toolpath Plate = Interpreter.Run(string.Join("\n",
        "T1 M6 (D10 FLAT END MILL)", "G0 X30 Y30 Z5", "G1 Z-5 F100", "X34", "G3 I-4", "G1 X40", "G3 I-10", "G0 Z5",
        "X75 Y50", "G1 Z-3", "X110", "G0 Z5",
        "T2 M6 (D8 DRILL)", "G0 X70 Y20", "G81 Z-25 R2 F100", "G80",
        "T3 M6 (D12 SPOT DRILL)", "G0 X70 Y20", "G81 Z-1 R2 F100", "X90 Y20", "G80",
        "T4 M6 (D5 DRILL)", "G0 X90 Y35", "G81 Z-12 R2 F100", "G80"));

    private static JsonObject At(double x, double y, double? z = null)
    {
        var map = MaterialSimulation.RunAll(Plate, Block, 400).Result;
        return Measurements.Stock(StockProbe.ForAll(Plate, map), map, x, y, z);
    }

    private static double Value(JsonNode? node) => (double)node!;

    [Fact]
    public void A_round_pocket_has_its_diameter_and_centre_from_any_point_of_it()
    {
        var pocket = At(36, 27);
        Assert.Equal("cut", (string?)pocket["place"]);
        Assert.Equal(-5, Value(pocket["surfaceZ"]), 3);
        Assert.Equal(5, Value(pocket["depthBelowTop"]), 3);
        Assert.Equal(15, Value(pocket["materialAboveBottom"]), 3);
        var free = pocket["freeSpace"]!;
        Assert.Equal(-2.5, Value(free["z"]), 3);
        Assert.Equal(30, Value(free["round"]!["diameter"]), 2);
        Assert.Equal(30, Value(free["round"]!["centreX"]), 2);
        Assert.Equal(30, Value(free["round"]!["centreY"]), 2);
        Assert.Equal(100, Value(pocket["materialUnder"]!["alongX"]!["size"]), 2);
    }

    [Fact]
    public void A_hole_through_the_stock_has_no_floor()
    {
        var hole = At(70, 20);
        Assert.Equal("cut through", (string?)hole["place"]);
        Assert.Null(hole["surfaceZ"]);
        Assert.Equal(20, Value(hole["depthBelowTop"]), 3);
        Assert.Equal(8, Value(hole["freeSpace"]!["round"]!["diameter"]), 2);
        Assert.Null(hole["materialUnder"]);
    }

    [Theory]
    [InlineData(90, 35)]
    [InlineData(91, 35.5)] // on the cone the tip leaves
    public void A_blind_hole_is_measured_above_the_cone_of_the_drill(double x, double y)
    {
        var hole = At(x, y);
        if (y == 35)
            Assert.Equal(12, Value(hole["depthBelowTop"]), 3);
        Assert.Equal(5, Value(hole["freeSpace"]!["round"]!["diameter"]), 2);
        Assert.Equal(35, Value(hole["freeSpace"]!["round"]!["centreY"]), 2);
    }

    [Fact]
    public void An_open_side_has_no_size()
    {
        var slot = At(90, 50)["freeSpace"]!;
        Assert.Equal(70, Value(slot["alongX"]!["from"]), 2);
        Assert.Null(slot["alongX"]!["to"]);
        Assert.Null(slot["alongX"]!["size"]);
        Assert.Equal(10, Value(slot["alongY"]!["size"]), 2);
        Assert.Null(slot["round"]);
    }

    [Fact]
    public void At_a_height_it_says_what_is_there()
    {
        var wall = At(50, 30, -2)["atZ"]!;
        Assert.Equal("material", (string?)wall["is"]);
        Assert.Equal(45, Value(wall["alongX"]!["from"]), 2);
        Assert.Equal(100, Value(wall["alongX"]!["to"]), 2);
        Assert.Contains("Z-20", (string?)At(50, 30, 3)["atZ"]);
        Assert.Equal("untouched top", (string?)At(50, 30)["place"]);
        Assert.Equal("outside the stock", (string?)At(-5, 30)["place"]);
    }

    [Fact]
    public void Holes_name_every_tool_that_goes_there()
    {
        var holes = Measurements.Holes(Plate);
        var drilled = holes["holes"]!.AsArray().Single(h => Value(h!["x"]) == 70)!;
        Assert.Equal(-25, Value(drilled["bottomZ"]));
        Assert.Equal([2, 3], drilled["tools"]!.AsArray().Select(t => (int)t!["tool"]!));
        Assert.Equal([8, 12], drilled["tools"]!.AsArray().Select(t => Value(t!["diameter"])));
        Assert.Equal((int)holes["total"]! - 1, Measurements.Holes(Plate, skip: 1)["holes"]!.AsArray().Count);
    }

    [Fact]
    public void Lines_of_the_program_are_measured_alone_and_against_each_other()
    {
        var circle = Measurements.Program(Plate, 7)!["elements"]![0]!;
        Assert.Equal("Circle", (string?)circle["element"]);
        Assert.Equal(20, Value(circle["values"]!["Ø"]));

        var toolpath = Interpreter.Run("G0 X5 Y0\nG1 X50 F100\nY20\nX0\n(NOTE)");
        var parallel = Measurements.Program(toolpath, 2, 4)!;
        Assert.Contains(parallel["values"]!.AsObject(), v => v.Value is not null && Value(v.Value) == 20);
        Assert.Null(Measurements.Program(toolpath, 5));
        Assert.Null(Measurements.Program(toolpath, 2, 99));
        Assert.True((bool)Measurements.Program(toolpath, 1)!["elements"]![0]!["rapid"]!);
    }

    [Fact]
    public void A_comparison_names_the_worst_places()
    {
        var summary = new ComparisonSummary(90, 4, 6, 0.25, 1.5, (10, 20), (30, 40));
        var answer = Measurements.Comparison(summary, 0.05, 0.1);
        Assert.Equal(90, Value(answer["inTolerancePercent"]));
        Assert.Equal(0.25, Value(answer["deepestCut"]!["mm"]));
        Assert.Equal(40, Value(answer["mostLeft"]!["y"]));
        Assert.Null(Measurements.Comparison(new ComparisonSummary(5, 0, 0, 0, 0), 0.05, 0.1)["mostLeft"]);
    }
}
