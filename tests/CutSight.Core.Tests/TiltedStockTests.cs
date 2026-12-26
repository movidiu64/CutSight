using System.Globalization;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Stock cut by tilted tools (3+2 machining): Heidenhain PLANE and Fanuc G68.2.</summary>
public class TiltedStockTests
{
    /// <summary>A block of 100 × 100 × 40, its top at Z0 and its middle at X0 Y0.</summary>
    private static readonly StockBox Block = new(new Vec3(-50, -50, -40), new Vec3(50, 50, 0));

    private static Toolpath Program(string tool, params string[] lines) =>
        Interpreter.Run($"0 BEGIN PGM T MM\n1 TOOL CALL \"{tool}\" Z S2000 F300\n2 L Z+150 R0 FMAX M3\n"
            + string.Join("\n", lines.Select((l, i) => $"{i + 3} {l}")) + "\n99 END PGM T MM");

    private static double Volume(Heightmap map)
    {
        double sum = 0;
        for (int j = 0; j < map.Ny; j++)
        {
            for (int i = 0; i < map.Nx; i++)
            {
                int n = map.LayersOf(i, j, out var layer, out var all);
                for (int k = 0; k < n; k++)
                    sum += all.IsEmpty ? layer.High - layer.Low : all[k].High - all[k].Low;
            }
        }
        return sum * map.Cell * map.Cell;
    }

    [Theory]
    [InlineData("D10 END MILL", 0)]
    [InlineData("D10 BALL MILL", 5 - 10.0 / 3)]   // the ball leaves πr³/3 of the cylinder
    [InlineData("D10 DRILL", 3.0043 * 2 / 3)]     // the 118° point leaves two thirds of its cylinder
    public void A_hole_from_the_side_takes_its_volume(string tool, double less)
    {
        // The tool lies along X, coming from the side X+50; the hole ends 20 mm deep.
        var tp = Program(tool, "CYCL DEF 7.0 DATUM SHIFT", "CYCL DEF 7.1 X+50", "CYCL DEF 7.2 Z-20", "PLANE SPATIAL SPA+0 SPB+90 SPC+0 STAY",
            "L X+0 Y+3 R0 FMAX", "L Z+2 FMAX", "L Z-20 F100", "L Z+50 FMAX");
        var (map, collisions) = MaterialSimulation.RunAll(tp, Block, 500);
        Assert.DoesNotContain(collisions, c => c.Kind == CollisionKind.Rapid);
        Assert.Equal(100 * 100 * 40 - Math.PI * 25 * (20 - less), Volume(map), 12.0);

        Assert.True(map.HasLayers);
        var (i, j) = map.CellAt(40, 3)!.Value;
        Assert.Equal(2, map.LayersOf(i, j, out _, out var layers));
        Assert.Equal((-40f, 0f), (layers[0].Low, layers[1].High));
        Assert.Equal(-25, layers[0].High, 0.05);
        Assert.Equal(-15, layers[1].Low, 0.05);
        Assert.Equal((1, 1), (layers[0].HighBy, layers[1].LowBy)); // the hole has the colour of its operation
        Assert.Equal((0, 0), (layers[0].LowBy, layers[1].HighBy)); // the faces of the block were not cut
        Assert.True(map.SolidAt(i, j, -10) && !map.SolidAt(i, j, -20) && map.SolidAt(i, j, -30));
    }

    [Fact]
    public void An_edge_milled_at_45_degrees_is_flat()
    {
        // X along the slope: the edge X50 Z0 loses a corner with legs of 10 mm.
        var tp = Program("D20 END MILL", "CYCL DEF 7.0 DATUM SHIFT", "CYCL DEF 7.1 X+40", "PLANE SPATIAL SPA+0 SPB+45 SPC+0 STAY",
            "L X+7 Y-70 R0 FMAX", "L Z+0 FMAX", "L Y+70 F300", "L Z+50 FMAX");
        var (map, collisions) = MaterialSimulation.RunAll(tp, Block, 400);
        Assert.Empty(collisions);
        Assert.Equal(100 * 100 * 40 - 100 * 10 * 10 / 2, Volume(map), 60.0);
        for (double x = 41; x < 50; x += 0.7)
        {
            var (i, j) = map.CellAt(x, 12)!.Value;
            Assert.Equal(-(map.CellX(i) - 40), map[i, j], 3);
        }
        // Measured exactly: the slope is where the path puts it, not the grid.
        var probe = StockProbe.ForAll(tp, map);
        Assert.Equal(-3.21, probe.SurfaceAt(43.21, 12)!.Value, 0.0003);
        Assert.False(probe.IsMaterial(new Vec3(45, 0, -4.9)));
        Assert.True(probe.IsMaterial(new Vec3(45, 0, -5.1)));
    }

    /// <summary>The grid against the exact sweeps, which are worked out another way, for tools, tilts and moves at random.</summary>
    [Fact]
    public void The_grid_agrees_with_the_exact_sweeps()
    {
        var random = new Random(5);
        string N(double v) => v.ToString("+0.###;-0.###;+0", CultureInfo.InvariantCulture);
        double Any(double min, double max) => Math.Round(min + random.NextDouble() * (max - min), 1);
        int inside = 0, outside = 0;
        foreach (string tool in new[] { "D12 END MILL", "D10 BALL MILL", "D16 CR3 BULL NOSE", "D9 DRILL", "D14 END MILL" })
        {
            for (int run = 0; run < 6; run++)
            {
                var lines = new List<string>();
                for (int k = 0; k < 3; k++)
                {
                    lines.Add($"PLANE SPATIAL SPA{N(Any(-100, 100))} SPB{N(Any(-100, 100))} SPC{N(Any(-180, 180))} STAY");
                    lines.Add($"L X{N(Any(-30, 30))} Y{N(Any(-30, 30))} Z{N(Any(-10, 30))} R0 F300");
                    lines.Add($"L IX{N(Any(-30, 30))} IY{N(Any(-30, 30))}");
                    lines.Add($"L IX{N(Any(-20, 20))} IY{N(Any(-20, 20))} IZ{N(Any(-10, 10))}");
                    lines.Add($"CC IX{N(Any(3, 12))} IY+0");
                    lines.Add($"CP IPA{N(Any(90, 270))} DR+");
                    lines.Add("PLANE RESET STAY");
                    if (k == 1)
                        lines.AddRange(["L Z+20 F300", "L X-20 Y-45", "L Z-12", "L X+10 Y+45"]); // an upright cut between them
                }
                var tp = Program(tool, [.. lines]);
                Assert.Contains(tp.Moves, m => m.IsArc && m.Frame is not null);
                var (map, _) = MaterialSimulation.RunAll(tp, Block, 80);
                var probe = StockProbe.ForAll(tp, map);
                for (int n = 0; n < 1500; n++)
                {
                    int i = random.Next(map.Nx), j = random.Next(map.Ny);
                    double x = map.CellX(i), y = map.CellY(j), z = Any(-39.9, -0.1);
                    bool solid = probe.IsMaterial(new Vec3(x, y, z));
                    // Sloped moves go in steps of half a cell on the grid: only points clear of a surface count.
                    if (probe.IsMaterial(new Vec3(x, y, z + 1.5)) != solid || probe.IsMaterial(new Vec3(x, y, z - 1.5)) != solid
                        || probe.IsMaterial(new Vec3(x + 1.5, y, z)) != solid || probe.IsMaterial(new Vec3(x - 1.5, y, z)) != solid
                        || probe.IsMaterial(new Vec3(x, y + 1.5, z)) != solid || probe.IsMaterial(new Vec3(x, y - 1.5, z)) != solid)
                        continue;
                    if (solid) inside++;
                    else outside++;
                    Assert.True(solid == map.SolidAt(i, j, z), FormattableString.Invariant($"{tool} run {run} at {x:0.###} {y:0.###} {z:0.###}: {solid}\n{string.Join("\n", lines)}"));
                }
            }
        }
        Assert.True(inside > 1000 && outside > 1000, $"{inside} {outside}");
    }

    [Fact]
    public void Several_holes_one_over_the_other_stay_apart_and_an_upright_cut_opens_them()
    {
        var tp = Program("D4 END MILL", "PLANE SPATIAL SPA+0 SPB+90 SPC+0 STAY", // X down the part, Z out of its side
            "L X+5 Y+0 Z+60 R0 FMAX", "L Z+30 F100", "L Z+60 FMAX", "L X+15 FMAX", "L Z+30 F100", "L Z+60 FMAX", "L X+25 FMAX", "L Z+30 F100", "L Z+60 FMAX",
            "PLANE RESET STAY", "L Z+50 FMAX", "L X+40 Y+0 FMAX", "L Z-15 F100", "L Z+50 FMAX");
        int upright = tp.Moves.ToList().FindIndex(m => m.Frame is null && !m.IsRapid);
        var simulation = new MaterialSimulation(tp, Block, 400);
        simulation.AdvanceTo(upright - 1, 1);
        var (i, j) = simulation.Current.CellAt(40, 0)!.Value;
        Assert.Equal(4, simulation.Current.LayersOf(i, j, out _, out var before));
        Assert.Equal([-27f, -17f, -7f, 0f], before.ToArray().Select(l => MathF.Round(l.High, 1)));

        simulation.AdvanceTo(tp.Moves.Count, 1);
        Assert.Equal(2, simulation.Current.LayersOf(i, j, out _, out var after)); // down to Z-15, into the middle hole
        Assert.Equal(-17, after[1].High, 0.05);
        Assert.Equal(simulation.Current[i, j], after[1].High);

        // Back and forward again gives the same as the whole run at once.
        simulation.AdvanceTo(3, 0.4);
        simulation.AdvanceTo(tp.Moves.Count, 1);
        var (whole, _) = MaterialSimulation.RunAll(tp, Block, 400);
        Assert.Equal(Volume(whole), Volume(simulation.Current), 6);
    }

    [Fact]
    public void A_tilted_tool_that_runs_into_the_stock_is_said()
    {
        string[] at = ["CYCL DEF 7.0 DATUM SHIFT", "CYCL DEF 7.1 X+50", "CYCL DEF 7.2 Z-20", "PLANE SPATIAL SPA+0 SPB+90 SPC+0 STAY", "L X+0 Y+0 R0 FMAX"];
        IReadOnlyList<Collision> Of(string tool, params string[] lines) =>
            MaterialSimulation.RunAll(Program(tool, [.. at, .. lines]), Block, 300).Collisions;
        var rapid = Assert.Single(Of("D10 FL40 SO60 END MILL", "L Z-7 FMAX"));
        Assert.Equal(CollisionKind.Rapid, rapid.Kind);
        Assert.Equal(7, rapid.Depth, 0.2); // to half a cell
        Assert.Empty(Of("D10 FL40 SO60 END MILL", "L Z+0 FMAX", "L Y+20 FMAX", "L Z-30 F100", "L Z+20 FMAX"));
        Assert.Contains(Of("D10 FL12 SO60 END MILL", "L Z-30 F100"), c => c.Kind == CollisionKind.Shank && Math.Abs(c.Depth - 18) < 0.2);
        Assert.Contains(Of("D10 FL12 SO25 END MILL", "L Z-30 F100"), c => c.Kind == CollisionKind.Holder && Math.Abs(c.Depth - 5) < 0.2);
    }

    [Fact]
    public void A_click_in_a_hole_from_the_side_finds_its_wall_and_what_is_behind()
    {
        var tp = Program("D10 END MILL", "CYCL DEF 7.0 DATUM SHIFT", "CYCL DEF 7.1 X+50", "CYCL DEF 7.2 Z-20", "PLANE SPATIAL SPA+0 SPB+90 SPC+0 STAY",
            "L X+0 Y+0 R0 FMAX", "L Z+2 FMAX", "L Z-20 F100", "L Z+50 FMAX");
        var (map, _) = MaterialSimulation.RunAll(tp, Block, 400);
        var end = map.Raycast(new Vec3(100, 0.1, -20), new Vec3(-1, 0, 0))!.Value; // along the hole to its end
        Assert.True(end.OnSide);
        Assert.Equal(30, end.Point.X, 0.3);
        var under = map.Raycast(new Vec3(100, 0.1, 10), new Vec3(-60, 0, -35))!.Value; // through its mouth, down on the lower wall
        Assert.False(under.OnSide);
        Assert.InRange(under.Point.X, 30, 50);
        Assert.Equal(-25, under.Point.Z, 0.1);
        Assert.Equal(0, map.Raycast(new Vec3(40, 0, 50), new Vec3(0, 0, -1))!.Value.Point.Z, 6);
        Assert.Equal(30, StockProbe.ForAll(tp, map).ExactWall(end.Point, 1, 0)!.Value.X, 0.0002);
    }

    /// <summary>All triangles of the stock's surface, made in tiles as the viewer does.</summary>
    private static List<(SurfacePoint A, SurfacePoint B, SurfacePoint C)> Surface(Heightmap map, int tile)
    {
        var all = new List<(SurfacePoint, SurfacePoint, SurfacePoint)>();
        for (int j = -1; j < map.Ny; j += tile)
        {
            for (int i = -1; i < map.Nx; i += tile)
            {
                var surface = StockSurface.Tile(map, i, j, Math.Min(i + tile, map.Nx), Math.Min(j + tile, map.Ny));
                for (int k = 0; k < surface.Triangles.Count; k += 3)
                    all.Add((surface.Points[surface.Triangles[k]], surface.Points[surface.Triangles[k + 1]], surface.Points[surface.Triangles[k + 2]]));
            }
        }
        return all;
    }

    [Theory]
    [InlineData(StockShape.Box)]
    [InlineData(StockShape.Cylinder)]
    public void The_drawn_surface_is_closed_and_encloses_the_material(StockShape shape)
    {
        var stock = shape == StockShape.Box ? Block : StockBox.Cylinder(0, 0, 100, -40, 0);
        var tp = Program("D12 BALL MILL", "PLANE SPATIAL SPA+0 SPB+90 SPC+0 STAY", "L X+12 Y+0 Z+60 R0 FMAX", "L Z-60 F100", "L Z+60 FMAX", // through from side to side
            "L X+28 Y+20 FMAX", "L Z+10 F100", "L Y+30", "L Z+60 FMAX", "PLANE SPATIAL SPA+40 SPB+0 SPC+10 STAY", "L X+0 Y+0 FMAX", "L Z-10 F100", "L X+20", "L Z+90 FMAX",
            "PLANE RESET STAY", "L X-30 Y-30 FMAX", "L Z-45 F100", "L Y+10", "L Z+50 FMAX");
        var (map, _) = MaterialSimulation.RunAll(tp, stock, 120);
        var triangles = Surface(map, 32);
        Assert.Equal(triangles.Count, Surface(map, 1000).Count, map.Nx * 8.0); // the runs of the bottom end at the tiles

        // Every edge is walked once each way: no holes, and all triangles face out. (The bottom is made of long runs.)
        var edges = new Dictionary<((float, float, float), (float, float, float)), int>();
        double volume = 0;
        foreach (var (a, b, c) in triangles)
        {
            foreach (var (p, q) in new[] { (a, b), (b, c), (c, a) })
            {
                if (p.Z <= map.Bottom && q.Z <= map.Bottom)
                    continue;
                var key = ((p.X, p.Y, p.Z), (q.X, q.Y, q.Z));
                var back = (key.Item2, key.Item1);
                if (edges.TryGetValue(back, out int open))
                {
                    if (open == 1) edges.Remove(back);
                    else edges[back] = open - 1;
                }
                else
                {
                    edges[key] = edges.GetValueOrDefault(key) + 1;
                }
            }
            volume += ((double)a.X * ((double)b.Y * c.Z - (double)b.Z * c.Y) + (double)a.Y * ((double)b.Z * c.X - (double)b.X * c.Z)
                + (double)a.Z * ((double)b.X * c.Y - (double)b.Y * c.X)) / 6;
        }
        Assert.Empty(edges);
        Assert.Equal(Volume(map), volume, Volume(map) * 0.01);
        Assert.Contains(triangles, t => t.A is { NormalZ: < 0, Operation: 1, IsTop: false }); // the upper side of a hole
        Assert.All(triangles, t => Assert.InRange(t.A.NormalX * t.A.NormalX + t.A.NormalY * t.A.NormalY + t.A.NormalZ * t.A.NormalZ, 0.99, 1.01));
    }

    [Fact]
    public void A_clamp_beside_the_part_stops_a_tilted_tool()
    {
        static StlMesh Box(Vec3 a, Vec3 b)
        {
            var stl = new System.Text.StringBuilder("solid a\n");
            void Facet(Vec3 p, Vec3 q, Vec3 r) => stl.Append(CultureInfo.InvariantCulture,
                $"facet normal 0 0 0\nouter loop\nvertex {p.X} {p.Y} {p.Z}\nvertex {q.X} {q.Y} {q.Z}\nvertex {r.X} {r.Y} {r.Z}\nendloop\nendfacet\n");
            foreach (double z in new[] { a.Z, b.Z })
            {
                Facet(new(a.X, a.Y, z), new(b.X, a.Y, z), new(b.X, b.Y, z));
                Facet(new(a.X, a.Y, z), new(b.X, b.Y, z), new(a.X, b.Y, z));
            }
            string path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, stl.Append("endsolid a\n").ToString());
                return StlMesh.Load(path);
            }
            finally
            {
                File.Delete(path);
            }
        }
        var clamp = Box(new(60, -10, -40), new(80, 10, -10));
        Toolpath At(string y) => Program("D10 END MILL", "CYCL DEF 7.0 DATUM SHIFT", "CYCL DEF 7.1 X+50", "CYCL DEF 7.2 Z-20",
            "PLANE SPATIAL SPA+0 SPB+90 SPC+0 STAY", $"L X+0 Y{y} Z+200 R0 FMAX", "L Z+2 FMAX");
        var hit = Assert.Single(FixtureCheck.Check(At("+0"), clamp));
        Assert.Equal(28, hit.Depth, 0.6); // the tool's end at X52, the clamp's far side at X80
        Assert.Empty(FixtureCheck.Check(At("+45"), clamp));
    }
}
