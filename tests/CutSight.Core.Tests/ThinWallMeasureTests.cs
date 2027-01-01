using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Measure;

namespace CutSight.Core.Tests;

/// <summary>Measuring beside walls and ribs that are thinner than a cell of the simulation, and right at the edge of a face.</summary>
public class ThinWallMeasureTests
{
    private static StockProbe Part(int cells, params string[] program)
    {
        var path = Interpreter.Run(string.Join('\n', ["(CUTSIGHT T1 D10 FL40)", "(CUTSIGHT T3 D16 FL40)", "G21", "G90 G17 G40 G49 G80", .. program, "M30"]));
        return StockProbe.ForAll(path, MaterialSimulation.RunAll(path, path.Settings!.Stock!, cells).Result);
    }

    private static PathMeasureResult Down(StockProbe part, double x, double y)
    {
        var faces = new StockFaces(part);
        var face = faces.Refined(faces.At(new Vec3(x, y, 50), new Vec3(0, 0, -1))!);
        return StockFaceMeasure.Of(new StockPick(face.Point, face), part);
    }

    private static double ValueOf(PathMeasureResult measured, string label) => measured.Values.Single(v => v.Label.English == label).Value;

    private static string Number(double value) => value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A pocket 30 x 30 and 10 deep round a middle.</summary>
    private static string[] Pocket(double x) =>
        [$"G0 X{Number(x - 10)} Y20 Z5", "G1 Z-10 F100", $"X{Number(x + 10)}", "Y40", $"X{Number(x - 10)}", "Y20", $"X{Number(x - 10)} Y30", $"X{Number(x + 10)}", "G0 Z5"];

    [Theory]
    [InlineData(0.1)]
    [InlineData(0.03)]
    [InlineData(1)]
    public void A_pocket_ends_at_a_wall_however_thin_it_is(double wall)
    {
        var part = Part(300, ["(CUTSIGHT STOCK X0 Y0 Z-30 X100 Y60 Z0)", "T1 M6", "S1000 M3", .. Pocket(35 - wall / 2), .. Pocket(65 + wall / 2)]);
        var floor = Down(part, 35, 27.1);
        Assert.Equal(30, floor.Values.First(v => v.Label.English is "Along X" or "Pocket along X").Value, 0.002);
        Assert.Equal(30, floor.Values.First(v => v.Label.English is "Along Y" or "Pocket along Y").Value, 0.002);
        Assert.DoesNotContain(floor.Values, v => v.Value is > 59 and < 61.5);
        var (a, b, material) = part.Extent(new Vec3(35, 27.1, -5), 1, 0);
        Assert.False(material);
        Assert.Equal((20 - wall / 2, 50 - wall / 2), (a!.Value.X, b!.Value.X), (p, q) => Math.Abs(p.Item1 - q.Item1) < 1e-3 && Math.Abs(p.Item2 - q.Item2) < 1e-3);
        Assert.Equal(50 - wall / 2, part.Next(new Vec3(35, 27.1, -5), new Vec3(1, 0, 0))!.Value.X, 0.001);
    }

    [Fact]
    public void A_floor_with_a_boss_on_it_still_has_its_own_size()
    {
        var part = Part(300, "(CUTSIGHT STOCK X0 Y0 Z-30 X100 Y60 Z0)", "T1 M6", "S1000 M3", "G0 X25 Y15 Z5", "G1 Z-5 F100", "X75", "Y45", "X25", "Y15", "G0 X35 Y20", "Y40", "X65", "Y20", "X35", "G0 Z5");
        var floor = Down(part, 25, 30);
        Assert.Equal((60, 40), (ValueOf(floor, "Along X"), ValueOf(floor, "Along Y")), (p, q) => Math.Abs(p.Item1 - q.Item1) < 1e-3 && Math.Abs(p.Item2 - q.Item2) < 1e-3);
    }

    [Fact]
    public void A_gap_of_rounded_numbers_is_no_wall()
    {
        var part = Part(300, "(CUTSIGHT STOCK X0 Y0 Z-30 X100 Y60 Z0)", "T1 M6", "S1000 M3", "G0 X20 Y30 Z5", "G1 Z-10 F100", "G0 Z5", "X30.002", "G1 Z-10", "G0 Z5");
        Assert.Equal(20.002, Vec3.Distance(part.Extent(new Vec3(20, 30, -5), 1, 0).A!.Value, part.Extent(new Vec3(20, 30, -5), 1, 0).B!.Value), 0.001);
    }

    [Theory]
    [InlineData(0.1, 0)]
    [InlineData(0.1, 0.07)]
    [InlineData(0.04, 0.03)]
    public void The_top_of_the_part_is_that_of_a_thin_rib_too(double rib, double at)
    {
        string[] rows = [.. new[] { 4, 12, 16, 22 + at - rib / 2, 38 + at + rib / 2, 44, 52, 58 }.SelectMany(y => new[] { "G0 X-10 Z5", $"Y{Number(y)}", "G1 Z-2 F100", "X110" })];
        var part = Part(300, ["(CUTSIGHT STOCK X0 Y0 Z-30 X100 Y60 Z0)", "T3 M6", "S1000 M3", .. rows, "G0 Z5", "T1 M6", "S1000 M3", "X50 Y12", "G1 Z-10", "X60", "G0 Z5"]);
        Assert.Equal(0, part.Highest, 1e-4);
        Assert.Equal(10, ValueOf(Down(part, 55, 12), "Depth from the top"), 1e-4);
    }

    [Fact]
    public void Without_a_rib_the_top_is_the_milled_one()
    {
        string[] rows = [.. new[] { 4, 18, 32, 46, 58 }.SelectMany(y => new[] { "G0 X-10 Z5", $"Y{y}", "G1 Z-2 F100", "X110" })];
        Assert.Equal(-2, Part(300, ["(CUTSIGHT STOCK X0 Y0 Z-30 X100 Y60 Z0)", "T3 M6", "S1000 M3", .. rows, "G0 Z5"]).Highest, 1e-4);
    }

    [Fact]
    public void A_place_a_hair_beside_its_face_still_measures_the_face()
    {
        var part = Part(300, "(CUTSIGHT STOCK X0 Y0 Z-20 X100 Y60 Z0)", "T1 M6", "S1000 M3", "G0 X-10 Y30 Z5", "G1 Z-19.8 F100", "X40", "G0 Z5");
        var faces = new StockFaces(part);
        var top = faces.At(new Vec3(30, 40, 50), new Vec3(0, 0, -1))!;
        Assert.Equal(20, ValueOf(StockFaceMeasure.Of(new StockPick(new Vec3(30, 34.998, 0), top), part), "Material under it"), 1e-3);
        // Far from it nothing is said about what would be behind.
        Assert.DoesNotContain(StockFaceMeasure.Of(new StockPick(new Vec3(30, 30, 0), top), part).Values, v => v.Label.English == "Material under it");
    }
}
