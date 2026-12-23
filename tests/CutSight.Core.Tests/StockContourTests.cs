using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>The stock as it is drawn: smooth walls out of the steps of the grid.</summary>
public class StockContourTests
{
    private static readonly StockBox Block = new(new Vec3(-30, -30, -10), new Vec3(30, 30, 0));

    private static Toolpath Run(params string[] lines) => Interpreter.Run("G21 G90 G17\n" + string.Join("\n", lines) + "\nG0 Z5\n");

    private static Heightmap Cut(StockBox stock, int cells, params string[] lines) => MaterialSimulation.RunAll(Run(lines), stock, cells).Result;

    private static List<SurfacePoint> Surface(Heightmap map)
    {
        var surface = StockSurface.Tile(map, -1, -1, map.Nx, map.Ny);
        return [.. surface.Triangles.Select(t => surface.Points[t])];
    }

    /// <summary>The corners of the upright walls a tool made.</summary>
    private static List<SurfacePoint> Walls(Heightmap map) => [.. Surface(map).Where(p => p.NormalZ == 0 && p.Operation > 0)];

    [Theory]
    [InlineData(200)] // 0.3 mm cells
    [InlineData(600)]
    public void A_round_pocket_has_a_round_wall(int cells)
    {
        var map = Cut(Block, cells, "T1 M6 (D6)", "G0 X7.13 Y0 Z5", "G1 Z-4 F100", "G3 I-7.13");
        var outer = Walls(map).Where(p => p.X * p.X + p.Y * p.Y > 49).ToList();
        Assert.True(outer.Count > 200);
        Assert.All(outer, p =>
        {
            double r = Math.Sqrt(p.X * p.X + p.Y * p.Y);
            Assert.Equal(10.13, r, 0.35 * map.Cell); // the cells themselves are up to 0.7 off
            Assert.True(-(p.X * p.NormalX + p.Y * p.NormalY) / r > 0.985); // within 10° of the middle
        });
        Assert.Equal(10.13, outer.Average(p => Math.Sqrt(p.X * p.X + p.Y * p.Y)), 0.12 * map.Cell);
    }

    [Theory]
    [InlineData("D6", 3)]
    [InlineData("D0.8", 0.4)] // two or three cells wide, as the kerf of a wire
    public void A_slot_aslant_has_straight_walls(string tool, double radius)
    {
        var map = Cut(Block, 200, $"T1 M6 ({tool})", "G0 X-15 Y-8 Z5", "G1 Z-4 F100", "G1 X16 Y9");
        double length = Math.Sqrt(31 * 31 + 17 * 17), ux = 31 / length, uy = 17 / length;
        var sides = Walls(map).Where(p => Math.Abs(p.X * ux + p.Y * uy) < 12).ToList();
        Assert.True(sides.Count > 200);
        double middle = -15 * -uy + -8 * ux;
        Assert.All(sides, p =>
        {
            double across = p.X * -uy + p.Y * ux - middle;
            Assert.Equal(radius, Math.Abs(across), 0.35 * map.Cell);
            Assert.True(-Math.Sign(across) * (p.NormalX * -uy + p.NormalY * ux) > 0.96);
        });
    }

    [Fact]
    public void Corners_stay_sharp()
    {
        // Four slots round an island from (-7, -7) to (7, 7).
        var map = Cut(Block, 200, "T1 M6 (D6)", "G0 X-10 Y-10 Z5", "G1 Z-4 F100", "G1 X10", "G1 Y10", "G1 X-10", "G1 Y-10");
        foreach (var (x, y) in new[] { (7, 7), (-7, 7), (7, -7), (-7, -7) })
            Assert.Contains(Walls(map), p => Math.Abs(p.X - x) < 0.6 * map.Cell && Math.Abs(p.Y - y) < 0.6 * map.Cell && p.Z == 0);
    }

    [Fact]
    public void The_stock_is_drawn_in_its_real_size()
    {
        var box = Surface(new Heightmap(Block, 50));
        Assert.Equal((-30, 30, -30, 30), (box.Min(p => p.X), box.Max(p => p.X), box.Min(p => p.Y), box.Max(p => p.Y)));
        var bar = Surface(new Heightmap(StockBox.Cylinder(5, 0, 40, -10, 0), 100)).Where(p => p.NormalZ == 0).ToList();
        Assert.NotEmpty(bar);
        Assert.All(bar, p => Assert.Equal(20, Math.Sqrt((p.X - 5) * (p.X - 5) + p.Y * p.Y), 1e-3));
    }

    [Fact]
    public void A_round_groove_keeps_its_shape()
    {
        var map = Cut(Block, 300, "T1 M6 (D10 BALL)", "G0 X-40 Y1.07 Z5", "G1 Z-4 F100", "G1 X40");
        // From the side the groove is a circle of radius 5 round Z1.
        var groove = Surface(map).Where(p => p.Operation > 0 && p.Z < -0.01 && Math.Abs(p.X) < 25).ToList();
        Assert.True(groove.Count > 1000);
        Assert.All(groove, p => Assert.Equal(5, Math.Sqrt((p.Y - 1.07) * (p.Y - 1.07) + (p.Z - 1) * (p.Z - 1)), 0.35 * map.Cell));
    }

    [Fact]
    public void The_drawn_surface_has_no_holes()
    {
        var map = Cut(Block, 150, "T1 M6 (D6)", "G0 X7 Y0 Z5", "G1 Z-4 F100", "G3 I-7", "G1 X40 Y13 Z-12", "T2 M6 (D8 BALL)", "G0 X-20 Y-20 Z5", "G1 Z-3", "G1 X20 Y-25");
        var edges = new Dictionary<((float, float, float), (float, float, float)), int>();
        var corners = Surface(map);
        for (int t = 0; t < corners.Count; t += 3)
        {
            for (int k = 0; k < 3; k++)
            {
                var (p, q) = (corners[t + k], corners[t + (k + 1) % 3]);
                if (p.Z <= map.Bottom && q.Z <= map.Bottom)
                    continue; // the bottom is made of long runs
                var (a, b) = ((p.X, p.Y, p.Z), (q.X, q.Y, q.Z));
                if (edges.GetValueOrDefault((b, a)) > 0) edges[(b, a)]--;
                else edges[(a, b)] = edges.GetValueOrDefault((a, b)) + 1;
            }
        }
        Assert.DoesNotContain(edges, e => e.Value != 0 && e.Key.Item1 != e.Key.Item2);
    }

    [Fact]
    public void Sections_end_at_the_contour()
    {
        var map = Cut(Block, 200, "T1 M6 (D6)", "G0 X7.13 Y0 Z5", "G1 Z-4 F100", "G3 I-7.13");
        double Area(int axis, double level)
        {
            var corners = StockSection.Cut(map, axis, level);
            double area = 0;
            for (int t = 0; t < corners.Count; t += 3)
            {
                var (u, v) = (corners[t + 1] - corners[t], corners[t + 2] - corners[t]);
                area += new Vec3(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X).Length / 2;
            }
            return area;
        }
        double ring = Math.PI * (10.13 * 10.13 - 4.13 * 4.13);
        Assert.Equal(3600 - ring, Area(2, -2), 0.02 * ring);
        Assert.Equal(3600, Area(2, -6), 1e-3);
        Assert.Equal(600 - 4 * 2 * (10.13 - 4.13), Area(0, 0.1), 4 * 0.3 * map.Cell);
        // Aslant through the wall, 8 from the middle: the chord of the outer circle.
        Assert.Equal(600 - 4 * 2 * Math.Sqrt(10.13 * 10.13 - 64), Area(1, 8), 4 * 0.6 * map.Cell);
        Assert.Empty(StockSection.Cut(map, 2, 1));
    }

    [Fact]
    public void Going_back_marks_only_what_changes()
    {
        var before = Cut(Block, 200, "T1 M6 (D6)", "G0 X-20 Y-20 Z5", "G1 Z-4 F100", "G1 X20");
        var after = Cut(Block, 200, "T1 M6 (D6)", "G0 X-20 Y-20 Z5", "G1 Z-4 F100", "G1 X20", "G0 Z5", "G0 X10 Y10", "G1 Z-2");
        after.ClearDirty();
        after.CopyFrom(before);
        var dirty = Assert.NotNull(after.Dirty);
        Assert.InRange(after.CellX(dirty.I0), 7, 7.4);
        Assert.InRange(after.CellY(dirty.J1), 12.6, 13);
        after.ClearDirty();
        after.CopyFrom(before);
        Assert.Null(after.Dirty);
    }

    [Theory]
    [InlineData(800, "T1 M6 (D10)", "G1 X20 F100")]
    [InlineData(1600, "T1 M6 (D0.2)", "G1 X20 F100")]                              // engraving: as fine as it gets
    [InlineData(1000, "T1 M6 (D10)", "G1 X20 F100", "T2 M6 (D0.5)", "G1 X10")] // 60 mm in cells of an eighth of 0.5 mm
    [InlineData(800, "T1 M6 (D10)", "G1 X20 F100", "T2 M6 (D0.5)", "G0 X10")]  // the thin one does not cut
    public void The_automatic_grid_follows_the_thinnest_tool_that_cuts(int cells, params string[] lines) =>
        Assert.Equal(cells, StockGrid.Automatic(Run(lines), Block));
}
