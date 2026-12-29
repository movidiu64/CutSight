using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Measure;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Measuring the stock with pieces taken out, upright and with a leaning wire.</summary>
public class PiecesOutMeasureTests
{
    private static readonly StockBox Stock = new(new Vec3(-20, -20, 0), new Vec3(20, 20, 20));

    /// <summary>A 20 × 20 opening (the wire inside it, H 0.1), leaning A5 when tapered: wider by 20·tan 5° a side at Z0.</summary>
    private static Toolpath Square(bool tapered) => Interpreter.Run(string.Join("\n",
        "H000 = +000000.100000;", "TP 20.;", "TN 0.;", "G92 X0 Y0;", "G41 H000;", "G51 A0.;", "G01 X10.;", tapered ? "A5.;" : ";",
        "Y10.;", "X-10.;", "Y-10.;", "X10.;", "Y0.;", "G50 A0.;", "G40 H000;", "G01 X0.;", "M02;"));

    private static (Heightmap Map, StockProbe Probe) Cut(Toolpath tp, int cells, double outX, double outY)
    {
        var (map, _) = MaterialSimulation.RunAll(tp, Stock, cells);
        var at = map.CellAt(outX, outY)!.Value;
        Assert.True(map.RemovePiece(at.I, at.J) > 0);
        WireTaperCut.Apply(map, tp);
        return (map, StockProbe.ForAll(tp, map));
    }

    [Theory]
    [InlineData(300)] // cells narrower than the kerf
    [InlineData(210)] // nearly as wide as the kerf
    public void The_opening_is_measured_from_wall_to_wall_once_the_slug_is_out(int cells)
    {
        var tp = Square(tapered: false);
        double wall = 9.9 + tp.ToolFor(tp.Moves[^2]).CuttingRadius;
        var (map, probe) = Cut(tp, cells, 2, 2);
        foreach (double y in new[] { 3.0, 3.07, 3.31, -6.2 })
        {
            Assert.False(probe.IsMaterial(new Vec3(1.3, y, 10)));
            var across = probe.Extent(new Vec3(1.3, y, 10), 1, 0);
            Assert.False(across.Material);
            Assert.Equal(-wall, across.A!.Value.X, 3);
            Assert.Equal(wall, across.B!.Value.X, 3);
        }
        Assert.Equal(0, probe.SurfaceAt(2, 2)!.Value, 6);
        Assert.Equal(20, probe.SurfaceAt(-15, 2)!.Value, 6);
        // As a click on the wall from inside.
        var face = new StockFaces(probe).At(new Vec3(0, 3, 10), new Vec3(-1, 0, 0))!;
        Assert.Equal(FaceShape.Plane, face.Shape);
        Assert.Equal(-wall, face.Point.X, 3);
        Assert.Equal(2 * wall, StockFaceMeasure.Of(new StockPick(face.Point, face), probe).Values.Single(v => v.Label == "Gap in front").Value, 3);
    }

    [Theory]
    [InlineData(300)]
    [InlineData(210)]
    public void A_punch_is_measured_once_the_frame_is_out(int cells)
    {
        var tp = Square(tapered: false);
        double r = tp.ToolFor(tp.Moves[^2]).CuttingRadius;
        var (_, probe) = Cut(tp, cells, -19, -19);
        var across = probe.Extent(new Vec3(1.3, 3, 10), 1, 0);
        Assert.True(across.Material);
        Assert.Equal(-9.9 + r, across.A!.Value.X, 3);
        Assert.Equal(9.9 - r, across.B!.Value.X, 3);
        Assert.False(probe.IsMaterial(new Vec3(-15, 3, 10)));
    }

    [Fact]
    public void With_the_slug_in_the_kerf_is_measured()
    {
        var tp = Square(tapered: false);
        var (map, _) = MaterialSimulation.RunAll(tp, Stock, 300);
        var probe = StockProbe.ForAll(tp, map);
        Assert.True(probe.IsMaterial(new Vec3(1.3, 3, 10)));
        double r = tp.ToolFor(tp.Moves[^2]).CuttingRadius;
        Assert.Equal(-9.9 + r, probe.Extent(new Vec3(1.3, 3, 10), 1, 0).A!.Value.X, 3);
    }

    [Theory]
    [InlineData(300)]
    [InlineData(100)]
    public void A_leaning_wall_is_measured_where_it_is_at_each_height(int cells)
    {
        var tp = Square(tapered: true);
        double wall = 9.9 + tp.ToolFor(tp.Moves[^2]).CuttingRadius, tan = Math.Tan(5 * Math.PI / 180);
        var (map, probe) = Cut(tp, cells, 2, 2);
        foreach (double z in new[] { 1.0, 10, 19 })
        {
            var across = probe.Extent(new Vec3(1.3, 3, z), 1, 0);
            Assert.False(across.Material);
            Assert.Equal(-wall - (20 - z) * tan, across.A!.Value.X, 3);
        }
        // Over the leaning wall the top is whole; the opening is empty to the bottom.
        Assert.Equal(20, probe.SurfaceAt(-wall - 0.5, 3)!.Value, 6);
        Assert.Equal(0, probe.SurfaceAt(-wall + 0.5, 3)!.Value, 6);
        var face = new StockFaces(probe).At(new Vec3(0, 3, 10), new Vec3(-1, 0, 0))!;
        Assert.Equal(FaceShape.Plane, face.Shape);
        Assert.Equal(-wall - 10 * tan, face.Point.X, 3);
        Assert.Equal(5, Math.Asin(Math.Abs(face.Normal.Z)) * 180 / Math.PI, 3); // it leans as the wire
    }
}
