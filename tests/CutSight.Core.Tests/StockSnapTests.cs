using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Core.Tests;

public class StockSnapTests
{
    private static readonly StockBox Block = new(new Vec3(0, 0, -20), new Vec3(100, 100, 0));

    private static (Heightmap Map, StockProbe Probe) Slot()
    {
        // A D10 slot along X at Y50, 3 deep: its walls at Y45 and Y55.
        var tp = Interpreter.Run("T1 M6 (D10 FLAT)\nG0 X20 Y50 Z5\nG1 Z-3 F100\nX80\nG0 Z5");
        var (map, _) = MaterialSimulation.RunAll(tp, Block, 500);
        return (map, StockProbe.ForAll(tp, map));
    }

    private static (int I, int J) Cell(Heightmap map, double x, double y) =>
        ((int)((x - map.Stock.Min.X) / map.Cell), (int)((y - map.Stock.Min.Y) / map.Cell));

    [Fact]
    public void The_edges_of_a_slot_wall_are_found_and_made_exact()
    {
        var (map, probe) = Slot();
        var (i, j) = Cell(map, 50, 55);
        var snaps = StockSnaps.Near(map, i, j, 3, 0.05);
        var top = snaps.First(s => s.Kind == StockSnapKind.TopEdge && s.NormalY != 0);
        var bottom = snaps.First(s => s.Kind == StockSnapKind.BottomEdge && s.NormalY != 0);
        Assert.Equal(-1, top.NormalY); // out of the material above Y55, into the slot

        var exactTop = StockSnaps.Refine(probe, map, top);
        Assert.Equal(55, exactTop.Y, 3);
        Assert.Equal(0, exactTop.Z, 3);
        var exactBottom = StockSnaps.Refine(probe, map, bottom);
        Assert.Equal(55, exactBottom.Y, 3);
        Assert.Equal(-3, exactBottom.Z, 3);
        // The edge runs along X for the straight part of the slot.
        var run = StockSnaps.Extend(map, top, 0.05);
        Assert.True(Math.Abs(run.RunB.X - run.RunA.X) > 50);
    }

    [Fact]
    public void A_corner_of_the_stock_is_a_corner()
    {
        var (map, probe) = Slot();
        var corner = Assert.Single(StockSnaps.Near(map, 0, 0, 2, 0.05), s => s.Kind == StockSnapKind.TopCorner);
        var exact = StockSnaps.Refine(probe, map, corner);
        Assert.True(exact.ApproximatelyEquals(new Vec3(0, 0, 0), 1e-3), exact.ToString());
    }

    [Fact]
    public void The_round_end_of_a_slot_has_no_corners()
    {
        var (map, _) = Slot();
        var (i, j) = Cell(map, 84, 52); // on the round end, 5 mm radius
        Assert.DoesNotContain(StockSnaps.Near(map, i, j, 6, 0.05), s => s.IsCorner);
    }
}
