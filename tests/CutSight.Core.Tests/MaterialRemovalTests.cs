using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

public class MaterialRemovalTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static readonly StockBox Block = new(new Vec3(0, 0, -20), new Vec3(100, 100, 0));

    [Fact]
    public void Flat_end_mill_cuts_a_slot_as_wide_as_the_tool()
    {
        var tp = Run("T1 M6 (D10 FLAT)", "G0 X20 Y50 Z5", "G1 Z-3 F100", "X80", "G0 Z5");
        var (map, collisions) = MaterialSimulation.RunAll(tp, Block, 500); // 0.2 mm cells

        Assert.Empty(collisions);
        Assert.Equal(-3, map.HeightAt(50, 50)!.Value, 3);
        Assert.Equal(-3, map.HeightAt(50, 54.7)!.Value, 3);   // inside the 5 mm radius
        Assert.Equal(0, map.HeightAt(50, 55.5)!.Value, 3);    // just outside
        Assert.Equal(-3, map.HeightAt(84.7, 50)!.Value, 3);   // round end of the slot
        Assert.Equal(0, map.HeightAt(10, 50)!.Value, 3);
    }

    [Fact]
    public void Ball_nose_leaves_a_round_groove()
    {
        var tp = Run("T2 M6 (D10 BALL)", "G0 X20 Y50 Z5", "G1 Z-5 F100", "X80", "G0 Z5");
        var (map, _) = MaterialSimulation.RunAll(tp, Block, 1000); // 0.1 mm cells

        Assert.Equal(-5, map.HeightAt(50, 50.05)!.Value, 1);
        // 3 mm off the axis the ball is 5 - sqrt(25 - 9) = 1 mm above its tip.
        Assert.Equal(-4, map.HeightAt(50, 53.05)!.Value, 1);
    }

    [Fact]
    public void Drill_point_leaves_a_cone()
    {
        var tp = Run("T3 M6 (D10 DRILL)", "G0 X50 Y50 Z5", "G1 Z-10 F100", "G0 Z5");
        var (map, _) = MaterialSimulation.RunAll(tp, Block, 1000);

        Assert.Equal(-10, map.HeightAt(50.05, 50.05)!.Value, 1);
        double expected = -10 + 4 / Math.Tan(59 * Math.PI / 180);
        Assert.Equal(expected, map.HeightAt(54.05, 50.05)!.Value, 1);
    }

    [Fact]
    public void Rapid_through_material_is_reported_on_its_line()
    {
        var tp = Run("T1 M6 (D10)", "G0 X20 Y50 Z5", "G0 Z-2", "G0 X80", "G0 Z5");
        var (_, collisions) = MaterialSimulation.RunAll(tp, Block, 400);

        Assert.Equal(new[] { 2, 3 }, collisions.Select(c => c.Line));
        Assert.All(collisions, c => Assert.Equal(2, c.Depth, 1));
    }

    [Fact]
    public void Simulation_forward_back_and_forward_matches_the_full_run()
    {
        var tp = Run(
            "T1 M6 (D6)", "G0 X10 Y10 Z5", "G1 Z-1 F200",
            "X90", "Y20", "X10", "Y30", "X90", "Y40", "X10",
            "G2 X30 Y40 I10 J0", "G0 Z5");
        var (full, _) = MaterialSimulation.RunAll(tp, Block, 300);

        var sim = new MaterialSimulation(tp, Block, 300);
        sim.AdvanceTo(tp.Moves.Count - 1, 1);
        sim.AdvanceTo(3, 0.5);
        Assert.Equal(0, sim.Current.HeightAt(50, 40)!.Value, 3); // not cut yet at that point
        sim.AdvanceTo(tp.Moves.Count - 1, 1);

        for (int j = 0; j < full.Ny; j += 7)
        {
            for (int i = 0; i < full.Nx; i += 7)
                Assert.Equal(full[i, j], sim.Current[i, j]);
        }
    }

    [Fact]
    public void Each_cell_remembers_the_operation_that_cut_it()
    {
        var tp = Run("T1 M6 (D10)", "G0 X20 Y50 Z5", "G1 Z-1 F100", "G0 Z5",
                     "T2 M6 (D4)", "G0 X60 Y50", "G1 Z-2 F100", "G0 Z5");
        var (map, _) = MaterialSimulation.RunAll(tp, Block, 500);
        int Cell(double v) => (int)Math.Floor(v / map.Cell);

        Assert.Equal(1, map.CutBy(Cell(20), Cell(50)));
        Assert.Equal(2, map.CutBy(Cell(60), Cell(50)));
        Assert.Equal(0, map.CutBy(Cell(40), Cell(50)));
    }

    [Fact]
    public void Auto_stock_has_its_top_at_zero_and_covers_the_tool_reach()
    {
        var tp = Run("T1 M6 (D10)", "G0 X0 Y0 Z5", "G1 Z-4 F100", "X40 Y30", "G0 Z5");
        var stock = StockBox.Auto(tp)!;

        Assert.Equal(0, stock.Max.Z, 9);
        Assert.True(stock.Min.Z < -4);
        Assert.Equal(-5 - StockBox.AutoMargin, stock.Min.X, 9);
        Assert.Equal(45 + StockBox.AutoMargin, stock.Max.X, 9);
    }

    [Fact]
    public void No_feed_moves_no_auto_stock() => Assert.Null(StockBox.Auto(Run("G0 X10 Y10")));
}

public class RoundStockTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static readonly StockBox Bar = StockBox.Cylinder(0, 0, 50, -20, 0);

    [Fact]
    public void Cells_outside_the_circle_hold_no_material()
    {
        var map = new Heightmap(Bar, 250); // 0.2 mm cells
        Assert.NotNull(map.HeightAt(0, 0));
        Assert.NotNull(map.HeightAt(24.5, 0));
        Assert.Null(map.HeightAt(24, 24));   // corner of the box, outside the bar
        Assert.True(map.IsOutside(0, 0));
    }

    [Fact]
    public void Cutting_past_the_edge_only_reports_what_was_material()
    {
        // A rapid just outside the bar, below its top: no material there, nothing to report.
        var tp = Run("T1 M6 (D10)", "G0 X40 Y40 Z5", "G0 Z-5", "G0 X40 Y-40", "G0 Z5");
        var (_, collisions) = MaterialSimulation.RunAll(tp, Bar, 250);
        Assert.Empty(collisions);

        // Through the bar it is reported, at the depth of the material, not of the stock's box.
        var through = Run("T1 M6 (D10)", "G0 X40 Y0 Z5", "G0 Z-5", "G0 X-40", "G0 Z5");
        var (_, hits) = MaterialSimulation.RunAll(through, Bar, 250);
        Assert.Single(hits);
        Assert.Equal(5, hits[0].Depth, 1);
    }

    [Fact]
    public void Nothing_is_cut_below_the_bottom()
    {
        var tp = Run("T1 M6 (D10)", "G0 X0 Y0 Z5", "G1 Z-30 F100", "G0 Z5");
        var (map, _) = MaterialSimulation.RunAll(tp, Bar, 250);
        Assert.Equal(-20, map.HeightAt(0.1, 0.1)!.Value, 3);
    }

    [Fact]
    public void Round_bar_around_a_block_covers_its_corners()
    {
        var block = new StockBox(new Vec3(-30, -40, -10), new Vec3(30, 40, 0));
        var bar = block.AsCylinder();
        Assert.Equal(StockShape.Cylinder, bar.Shape);
        Assert.Equal(100, bar.Diameter, 9);
        Assert.True(bar.ContainsXY(29.9, 39.9));
        Assert.True(bar.IsValid);
    }
}

public class StockMeasureTests
{
    private static readonly StockBox Block = new(new Vec3(0, 0, -20), new Vec3(100, 100, 0));

    private static Heightmap Slotted()
    {
        // A slot 10 wide (Y 45..55), 3 deep, from X 20 to X 80.
        var tp = Interpreter.Run(string.Join("\n", "T1 M6 (D10)", "G0 X20 Y50 Z5", "G1 Z-3 F100", "X80", "G0 Z5"));
        return MaterialSimulation.RunAll(tp, Block, 500).Result; // 0.2 mm cells
    }

    [Fact]
    public void Ray_from_above_lands_on_the_floor_of_the_slot()
    {
        var hit = Slotted().Raycast(new Vec3(50.1, 50.1, 100), new Vec3(0, 0, -1))!.Value;
        Assert.Equal(-3, hit.Point.Z, 3);
        Assert.False(hit.OnSide);
    }

    [Fact]
    public void Ray_from_above_outside_the_slot_lands_on_the_top()
    {
        var hit = Slotted().Raycast(new Vec3(50.1, 70.1, 100), new Vec3(0, 0, -1))!.Value;
        Assert.Equal(0, hit.Point.Z, 3);
    }

    [Fact]
    public void Level_ray_across_the_slot_finds_its_far_wall()
    {
        // From inside the slot, 1 mm below the top, towards +Y: the wall is at Y 55 (within a cell).
        var hit = Slotted().Raycast(new Vec3(50.1, 50.1, -1), new Vec3(0, 1, 0))!.Value;
        Assert.True(hit.OnSide);
        Assert.InRange(hit.Point.Y, 54.8, 55.2);
        Assert.Equal(-1, hit.Point.Z, 6);
    }

    [Fact]
    public void Slanted_ray_from_outside_hits_the_side_of_the_block()
    {
        var hit = Slotted().Raycast(new Vec3(-50, 30, -10), new Vec3(1, 0, 0))!.Value;
        Assert.Equal(0, hit.Point.X, 6);
        Assert.True(hit.OnSide);
    }

    [Fact]
    public void Ray_that_misses_returns_null()
    {
        Assert.Null(Slotted().Raycast(new Vec3(-50, 30, 10), new Vec3(1, 0, 0)));   // above the block
        Assert.Null(Slotted().Raycast(new Vec3(150, 150, 10), new Vec3(0, 0, -1)));  // beside it
    }
}

public class ExactMeasureTests
{
    private static readonly StockBox Block = new(new Vec3(0, 0, -20), new Vec3(100, 60, 0));

    // A pocket 40 x 20 (X 30..70, Y 20..40), 5 deep, cut with a D10 flat end mill on its contour,
    // and the middle cleared.
    private static (Toolpath, Heightmap, StockProbe) Pocket()
    {
        var tp = Interpreter.Run(string.Join("\n",
            "T1 M6 (D10)", "G0 X35 Y25 Z5", "G1 Z-5 F100",
            "X65", "Y35", "X35", "Y25",
            "G0 Z5"));
        var map = MaterialSimulation.RunAll(tp, Block, 400).Result; // 0.25 mm cells
        return (tp, map, StockProbe.ForAll(tp, map));
    }

    [Fact]
    public void Floor_click_gives_the_pocket_size_exactly()
    {
        var (_, map, probe) = Pocket();
        var hit = map.Raycast(new Vec3(50.1, 30.1, 50), new Vec3(0, 0, -1))!.Value;
        var result = StockMeasure.Probe(probe, map, hit);

        Assert.Equal(ProbeKind.Floor, result.Kind);
        Assert.Equal(-5, result.Point.Z, 6);
        var x = result.Dimensions.Single(d => d.Axis == "X");
        var y = result.Dimensions.Single(d => d.Axis == "Y");
        Assert.Equal(40, x.Span.Length, 3);   // grid is 0.25 mm; exact to 0.001
        Assert.Equal(20, y.Span.Length, 3);
    }

    [Fact]
    public void Wall_click_gives_the_gap_and_the_wall_behind_it()
    {
        var (_, map, probe) = Pocket();
        // Looking at the wall at X 70 from inside the pocket, 2 mm below the top.
        var hit = map.Raycast(new Vec3(50.1, 30.1, -2), new Vec3(1, 0, 0))!.Value;
        Assert.True(hit.OnSide);
        var result = StockMeasure.Probe(probe, map, hit);

        Assert.Equal(ProbeKind.Wall, result.Kind);
        Assert.Equal(70, result.Point.X, 3);
        Assert.Equal((-1.0, 0.0), result.Normal);
        Assert.Equal(40, result.Dimensions.Single(d => d.Label == "Gap").Span.Length, 3);
        Assert.Equal(30, result.Dimensions.Single(d => d.Label == "Wall").Span.Length, 3); // 70 to the block's side at 100
    }

    [Fact]
    public void Top_click_gives_the_material_under_it()
    {
        var (_, map, probe) = Pocket();
        var hit = map.Raycast(new Vec3(85.1, 30.1, 50), new Vec3(0, 0, -1))!.Value;
        var result = StockMeasure.Probe(probe, map, hit);

        Assert.Equal(ProbeKind.Top, result.Kind);
        Assert.Equal(30, result.Dimensions.Single(d => d.Axis == "X").Span.Length, 3); // X 70..100
    }

    [Fact]
    public void Two_opposite_walls_measure_along_the_normal()
    {
        var (_, map, probe) = Pocket();
        var left = StockMeasure.Probe(probe, map, map.Raycast(new Vec3(50.1, 30.1, -2), new Vec3(-1, 0, 0))!.Value);
        var right = StockMeasure.Probe(probe, map, map.Raycast(new Vec3(50.1, 33.1, -3), new Vec3(1, 0, 0))!.Value);
        var (label, value) = StockMeasure.Between(left, right);
        Assert.StartsWith("Wall to wall along X", label.English);
        Assert.Equal(40, value, 3);
    }

    [Fact]
    public void Exact_surface_follows_a_ball_groove()
    {
        var tp = Interpreter.Run(string.Join("\n", "T2 M6 (D10 BALL)", "G0 X20 Y30 Z5", "G1 Z-5 F100", "X80", "G0 Z5"));
        var map = MaterialSimulation.RunAll(tp, Block, 200).Result;
        var probe = StockProbe.ForAll(tp, map);
        Assert.Equal(-5, probe.SurfaceAt(50, 30)!.Value, 9);
        Assert.Equal(-5 + (5 - Math.Sqrt(25 - 9)), probe.SurfaceAt(50, 33)!.Value, 9);
    }
}

public class ShankAndHolderTests
{
    private static readonly StockBox Deep = new(new Vec3(0, 0, -50), new Vec3(100, 100, 0));

    private static IReadOnlyList<Collision> Collisions(params string[] lines) =>
        MaterialSimulation.RunAll(Interpreter.Run(string.Join("\n", lines)), Deep, 400).Collisions;

    [Fact]
    public void Plunging_deeper_than_the_flutes_rubs_the_shank()
    {
        var c = Collisions("T1 M6 (D6 FL10 SO60)", "G0 X50 Y50 Z5", "G1 Z-20 F100", "G0 Z5");
        var shank = Assert.Single(c, x => x.Kind == CollisionKind.Shank);
        Assert.Equal(2, shank.Line);
        Assert.Equal(10, shank.Depth, 1);
        Assert.DoesNotContain(c, x => x.Kind == CollisionKind.Holder);
    }

    [Fact]
    public void Going_deeper_than_the_stick_out_hits_the_holder()
    {
        var c = Collisions("T1 M6 (D10 SO30)", "G0 X50 Y50 Z5", "G1 Z-35 F100", "G0 Z5");
        // On the way down, and again on the way back up while the holder is still below the top.
        var holders = c.Where(x => x.Kind == CollisionKind.Holder).ToList();
        Assert.Equal(new[] { 2, 3 }, holders.Select(x => x.Line));
        var holder = holders[0];
        Assert.Equal(5, holder.Depth, 1);
        Assert.Equal(1, holder.Tool);
    }

    [Fact]
    public void Cutting_within_the_flutes_is_clear()
    {
        var c = Collisions("T1 M6 (D10 FL25 SO40)", "G0 X50 Y50 Z5", "G1 Z-20 F100", "X70", "G0 Z5");
        Assert.Empty(c);
    }
}
