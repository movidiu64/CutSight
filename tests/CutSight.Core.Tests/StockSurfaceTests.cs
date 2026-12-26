using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using Xunit;

namespace CutSight.Core.Tests;

/// <summary>What keeps the simulation in motion at a high speed: little to draw, little to make again, and nothing cut twice. The geometry is invented.</summary>
public class StockSurfaceTests
{
    private static readonly StockBox Block = new(new Vec3(-30, -30, -10), new Vec3(30, 30, 0));

    private const string Pockets = """
        G21 G90 G17
        T1 M6 (D6)
        G0 X-20 Y-20 Z5
        G1 Z-3 F500
        G1 X10 Y-12
        G0 Z5
        G0 X15.13 Y5
        G1 Z-4
        G3 I-7.13
        G0 Z5
        T2 M6 (D8 BALL)
        G0 X-24 Y0
        G1 Z-1
        G1 X-10 Y22 Z-6
        G0 Z5
        T3 M6 (D3)
        G0 X20 Y-20
        G1 Z-11
        G2 X26 Y-26 I6 J0
        G0 Z5
        """;

    private static Toolpath Path(string program) => Interpreter.Run(program);

    private static List<(Vec3 A, Vec3 B, Vec3 C)> Triangles(Heightmap map, int tile, bool everyCell)
    {
        var all = new List<(Vec3, Vec3, Vec3)>();
        for (int j = -1; j < map.Ny; j += tile)
        {
            for (int i = -1; i < map.Nx; i += tile)
            {
                var surface = StockSurface.Tile(map, i, j, Math.Min(i + tile, map.Nx), Math.Min(j + tile, map.Ny), everyCell);
                Vec3 At(int k) => surface.Points[surface.Triangles[k]] is var p ? new Vec3(p.X, p.Y, p.Z) : default;
                for (int k = 0; k < surface.Triangles.Count; k += 3)
                    all.Add((At(k), At(k + 1), At(k + 2)));
                surface.Release();
            }
        }
        return all;
    }

    private static double VolumeIn(List<(Vec3 A, Vec3 B, Vec3 C)> triangles) => triangles.Sum(t =>
        (t.A.X * (t.B.Y * t.C.Z - t.B.Z * t.C.Y) + t.A.Y * (t.B.Z * t.C.X - t.B.X * t.C.Z) + t.A.Z * (t.B.X * t.C.Y - t.B.Y * t.C.X)) / 6);

    /// <summary>
    /// The edges that are not gone along as often one way as the other: a gap in the surface. Not those down on the bottom, which is drawn in
    /// long strips with nothing but corners of walls between their ends.
    /// </summary>
    private static int Gaps(List<(Vec3 A, Vec3 B, Vec3 C)> triangles)
    {
        var edges = new Dictionary<(Vec3, Vec3), int>();
        foreach (var (a, b, c) in triangles)
        {
            foreach (var (from, to) in new[] { (a, b), (b, c), (c, a) })
            {
                edges[(from, to)] = edges.GetValueOrDefault((from, to)) + 1;
                edges[(to, from)] = edges.GetValueOrDefault((to, from)) - 1;
            }
        }
        return edges.Count(e => e.Value != 0 && (e.Key.Item1.Z > Block.Min.Z || e.Key.Item2.Z > Block.Min.Z));
    }

    [Theory]
    [InlineData(1000)] // all in one
    [InlineData(64)]
    [InlineData(48)]   // squares that do not fit the tiles
    public void Level_ground_takes_few_triangles_and_leaves_no_gap(int tile)
    {
        var map = MaterialSimulation.RunAll(Path(Pockets), Block, 300).Result;
        var cells = Triangles(map, tile, everyCell: true);
        var planes = Triangles(map, tile, everyCell: false);
        Assert.True(planes.Count < cells.Count / 2, $"{planes.Count} of {cells.Count}");
        Assert.Equal(VolumeIn(cells), VolumeIn(planes), 1e-2);
        Assert.Equal(0, Gaps(planes));
    }

    [Fact]
    public void A_block_that_nothing_has_cut_is_closed()
    {
        var planes = Triangles(new Heightmap(Block, 300), 64, everyCell: false);
        Assert.Equal(0, Gaps(planes));
        Assert.Equal(60 * 60 * 10, VolumeIn(planes), 1);
    }

    [Fact]
    public void Only_where_something_was_cut_is_the_surface_made_again()
    {
        var path = Path("G21 G90 G17\nT1 M6 (D4)\nG0 X20 Y0 Z5\nG1 Z-2 F500\nG3 I-20\n");
        var map = new Heightmap(Block, 600);
        var before = map.Clone();
        map.ClearDirty();
        var run = new MaterialSimulation(path, Block, 600);
        run.Current.ClearDirty();
        run.AdvanceTo(path.Moves.Count, 0);
        map = run.Current;

        const int tile = 32;
        int made = 0, all = 0;
        for (int j0 = 0; j0 < map.Ny; j0 += tile)
        {
            for (int i0 = 0; i0 < map.Nx; i0 += tile)
            {
                int i1 = Math.Min(i0 + tile, map.Nx) - 1, j1 = Math.Min(j0 + tile, map.Ny) - 1;
                bool dirty = map.IsDirty(i0, j0, i1, j1);
                (made, all) = (made + (dirty ? 1 : 0), all + 1);
                for (int j = j0; j <= j1 && !dirty; j++)
                {
                    for (int i = i0; i <= i1; i++)
                        Assert.Equal(before[i, j], map[i, j]);
                }
            }
        }
        Assert.InRange(made, 1, all / 2);
        Assert.False(map.IsDirty(map.Nx / 2 - 20, map.Ny / 2 - 20, map.Nx / 2 + 20, map.Ny / 2 + 20)); // the middle of the circle
        map.ClearDirty();
        Assert.False(map.IsDirty(0, 0, map.Nx - 1, map.Ny - 1));
        map.MarkAllDirty();
        Assert.True(map.IsDirty(map.Nx - 1, map.Ny - 1, map.Nx - 1, map.Ny - 1));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(40)]
    public void A_move_cut_little_by_little_leaves_what_it_leaves_at_once(int steps)
    {
        var path = Path(Pockets);
        var whole = MaterialSimulation.RunAll(path, Block, 300).Result;
        var run = new MaterialSimulation(path, Block, 300);
        for (int i = 0; i < path.Moves.Count; i++)
        {
            for (int k = 1; k <= steps; k++)
                run.AdvanceTo(i, (double)k / steps);
        }
        // The chords of the arcs end at other places: a cell at the edge may be on the other side of it.
        int other = 0;
        for (int j = 0; j < whole.Ny; j++)
        {
            for (int i = 0; i < whole.Nx; i++)
                other += Math.Abs(whole[i, j] - run.Current[i, j]) > whole.Cell / 2 ? 1 : 0;
        }
        Assert.InRange(other, 0, steps == 1 ? 0 : 30);
    }

    [Theory]
    [InlineData("D8 DRILL")]
    [InlineData("D8 BALL")]
    [InlineData("D8")]
    public void A_hole_drilled_little_by_little_is_the_hole_drilled_at_once(string tool)
    {
        var path = Interpreter.Run($"(CUTSIGHT T5 {tool})\nT0505\nG98 G97 S1500 M3\nG0 X30. Z5. C0\nG83 Z-12. R-3. F120\nC120.\nG80\nG0 Z50.\nX70.\n(CUTSIGHT T7 {tool} RADIAL)\nT0707\nG0 X70. Z-25. C45.\nG87 X20. F100\nG80\n",
            new InterpreterOptions { Dialect = Dialect.FanucLathe });
        var bar = StockBox.Cylinder(0, 0, 50, -40, 0);
        var whole = TurnedSimulation.Run(path, bar).Result;
        var run = new TurnedSimulation(path, bar);
        for (int i = 0; i < path.Moves.Count; i++)
        {
            for (int k = 1; k <= 25; k++)
                run.AdvanceTo(i, k / 25.0);
        }
        Assert.True(new TurnedStock(bar).Volume - whole.Volume > 1200);
        Assert.Equal(whole.Volume, run.Current.Volume, 0.05);
    }
}
