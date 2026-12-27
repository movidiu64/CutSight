using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>A leaning wire cuts a slanted kerf while it runs, not only once a piece is out.</summary>
public class WireLeanTests
{
    // 20 × 20 square, TP 20 on top, TN 0 below, A5 with G41: 20 mm lower the wire is
    // 20·tan 5° = 1.75 to the right of its travel, into the frame (die relief).
    private static readonly string[] Die =
    [
        "H000 = +000000.100000;", "TP 20.;", "TN 0.;", "G92 X0 Y0;", "G41 H000;", "G51 A0.;", "G01 X10.;", "A5.;",
        "Y10.;", "X-10.;", "Y-10.;", "X10.;", "Y0.;", "G50 A0.;", "G40 H000;", "G01 X0.;", "M02;",
    ];

    private static readonly StockBox Stock = new(new Vec3(-20, -20, 0), new Vec3(20, 20, 20));
    private static readonly double Lean = 20 * Math.Tan(5 * Math.PI / 180);

    private static (Toolpath Path, double WallTop) Setup()
    {
        var tp = Interpreter.Run(string.Join("\n", Die));
        double r = tp.ToolFor(tp.Moves[^2]).Diameter / 2;
        return (tp, -9.9 - r); // the kerf's outer edge at the top, on the left side (X −10)
    }

    [Fact]
    public void The_kerf_leans_through_the_columns_while_the_slug_is_in()
    {
        var (tp, wallTop) = Setup();
        var (map, _) = MaterialSimulation.RunAll(tp, Stock, 400);
        Assert.True(map.HasGaps);

        // Halfway across the lean, the wire went through the column about halfway down: material
        // above and below the kerf, none in it.
        var probe = map.CellAt(wallTop - Lean / 2, 0)!.Value;
        var gap = map.Gap(probe.I, probe.J);
        Assert.NotNull(gap);
        Assert.InRange((gap.Value.Low + gap.Value.High) / 2, 7, 13);
        Assert.True(map.SolidAt(probe.I, probe.J, 19));
        Assert.True(map.SolidAt(probe.I, probe.J, 1));
        Assert.False(map.SolidAt(probe.I, probe.J, (gap.Value.Low + gap.Value.High) / 2));

        // On the top face the kerf is where the program puts the wire; on the bottom face it is
        // shifted by the lean, so the column under the top kerf is whole at the bottom.
        var top = map.CellAt(-9.9, 0)!.Value;
        Assert.True(map[top.I, top.J] < 19);
        Assert.True(map.SolidAt(top.I, top.J, 0.5));
        var bottom = map.CellAt(-9.9 - Lean, 0)!.Value;
        Assert.True(map.Floor(bottom.I, bottom.J) > 0.5 || map.Gap(bottom.I, bottom.J) is not null);
        Assert.True(map.SolidAt(bottom.I, bottom.J, 19.5));
    }

    [Theory]
    [InlineData(51)]
    [InlineData(52)]
    public void Two_leaning_kerfs_through_one_column_both_stay_open(int side)
    {
        // Two cuts along X, 2 mm apart, each 30·tan 8° = 4.2 mm over from the top of the part to its bottom.
        int way = side == 51 ? -1 : 1;
        double slope = way * Math.Tan(8 * Math.PI / 180);
        string[] cuts =
        [
            "(CUTSIGHT CONTROL sodick-wire)", "(CUTSIGHT WIRE D0.25 G0)", "H000 = +000000.000000;", "TP 30.;", "TN 0.;", "G92 X0 Y0;",
            $"G{side} A0.;", "G01 X5.;", "A8.;", "G01 X55.;", "G50 A0.;", "G01 X58.;", $"Y{-way * 9}.;", "X5.;", $"Y{-way * 2}.;",
            $"G{side} A8.;", "G01 X55.;", "G50 A0.;", "G01 X58.;", "M02;",
        ];
        var path = Interpreter.Run(string.Join("\n", cuts), new InterpreterOptions { Dialect = ControlCatalog.All[ControlCatalog.Auto].Dialect });
        var stock = new StockBox(new Vec3(0, -12, 0), new Vec3(60, 12, 30));
        foreach (int cells in new[] { 200, 600 })
        {
            var simulation = new MaterialSimulation(path, stock, cells);
            simulation.AdvanceTo(path.Moves.Count - 1, 1);
            var map = simulation.Current;
            int both = 0;
            for (int j = 0; j < map.Ny; j++)
            {
                int i = map.CellAt(30, 0)!.Value.I;
                double y = map.CellY(j), first = 30 - y / slope, second = 30 - (y + way * 2) / slope;
                // The wire lies at an angle to the column: its kerf is that much higher than wide.
                foreach (double at in new[] { first, second })
                {
                    if (at is > 1 and < 29)
                        Assert.False(map.SolidAt(i, j, at), $"Y{y:0.###} is not open at Z{at:0.###}, {cells} cells");
                }
                if (first is > 1 and < 29 && second is > 1 and < 29)
                {
                    both++;
                    Assert.True(map.SolidAt(i, j, (first + second) / 2));
                    Assert.True(map.SolidAt(i, j, 0.01) && map.SolidAt(i, j, 29.99));
                    Assert.Equal(3, map.LayersOf(i, j, out _, out var layers));
                    Assert.Equal(0.25 / Math.Abs(slope), layers[1].Low - layers[0].High, 0.01);
                }
            }
            Assert.True(both > 5);
            // The same stock when it is played in steps, and when it goes back to a state that was kept.
            var played = new MaterialSimulation(path, stock, cells);
            for (int k = 0; k < path.Moves.Count; k++)
                played.AdvanceTo(k, 1);
            played.AdvanceTo(2, 1);
            played.AdvanceTo(path.Moves.Count - 1, 1);
            for (int j = 0; j < map.Ny; j++)
                Assert.True(map.Solid(map.Nx / 2, j, new Layer[2]).SequenceEqual(played.Current.Solid(map.Nx / 2, j, new Layer[2])));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("A3.;")]
    public void A_wall_has_the_colour_of_the_last_pass_along_it(string taper)
    {
        // No wire diameter: each kerf is as wide as its H, so all three passes end on the same wall, X 10.
        string Pass(string h, string side, int way) => string.Join("\n",
            $"{side} H00{h};", "G51 A0.;", "G01 Y-10.;", taper, $"X{10 * way}.;", "Y10.;", $"X{-10 * way}.;", "Y-10.;", "X0.;", "G50 A0.;", "G40 H000;", "Y0.;");
        var tp = Interpreter.Run(string.Join("\n", "H001 = +000000.250000;", "H002 = +000000.160000;", "H003 = +000000.140000;",
            "TP 20.;", "TN 0.;", "G92 X0 Y0;", Pass("1", "G41", 1), Pass("2", "G42", -1), Pass("3", "G41", 1), "M02;"));
        var (map, _) = MaterialSimulation.RunAll(tp, Stock, 1200);

        var operations = MaterialSimulation.OperationOfMoves(tp);
        var last = Enumerable.Range(0, tp.Moves.Count).Where(m => tp.Moves[m].Tool == 3).Select(m => operations[m]).ToHashSet();
        if (taper.Length > 0)
        {
            // Halfway down the lean, over the kerf: the frame's face looks down on the wire.
            var leaning = map.CellAt(10.5, 5)!.Value;
            Assert.Contains(map.Solid(leaning.I, leaning.J, new Layer[2])[^1].LowBy, last);
            return;
        }
        int j = map.CellAt(0, 5)!.Value.J, i = map.CellAt(9.7, 0)!.Value.I;
        while (!map.SolidAt(i, j, 10))
            i++;
        Assert.InRange(map.CellX(i), 9.9, 10.1);
        Assert.Contains(map.CutBy(i - 1, j), last);
    }

    [Fact]
    public void A_corner_that_keeps_its_radius_leans_as_a_whole()
    {
        var square = (string[])Die.Clone();
        square[8] = "Y10. R4.;";
        var tp = Interpreter.Run(string.Join("\n", square));
        var arc = tp.Moves.Single(m => m.IsArc);
        Assert.True(arc.SameRadius);
        // The straight sides lean out by Lean each, so the arc moves by that much in X and in Y, all along.
        foreach (double at in new[] { 0, 0.5, 0.999 })
        {
            var shift = tp.OtherEnd(arc.Index, at)!.Value - ToolpathTimeline.PointAt(arc, at);
            Assert.Equal(Lean, shift.X, 6);
            Assert.Equal(Lean, shift.Y, 6);
        }
    }

    [Fact]
    public void Round_a_corner_the_wire_swings_and_the_top_keeps_its_colour()
    {
        var (tp, _) = Setup();
        var (map, _) = MaterialSimulation.RunAll(tp, Stock, 400);

        // Diagonally out from the corner X−10 Y−10, halfway across the lean: the wire swung
        // through there halfway down (the two sides alone never reach it).
        double k = Lean / 2 / Math.Sqrt(2);
        var corner = map.CellAt(-9.9 - k, -9.9 - k)!.Value;
        var gap = map.Gap(corner.I, corner.J);
        Assert.NotNull(gap);
        Assert.InRange((gap.Value.Low + gap.Value.High) / 2, 6, 14);

        // A kerf deep in a column leaves its top face uncut, so it keeps the stock's colour.
        var deep = map.CellAt(-9.9 - Lean / 2, 0)!.Value;
        Assert.Equal(0, map.CutBy(deep.I, deep.J));
        var top = map.CellAt(-9.9, 0)!.Value;
        Assert.NotEqual(0, map.CutBy(top.I, top.J));
    }

    [Theory]
    [InlineData("TP 20.;", "TN 0.;")] // the other face larger than the programmed one
    [InlineData("TP 0.;", "TN 20.;")] // and smaller
    public void The_kerf_stops_at_the_corners_on_every_height(string programPlane, string otherPlane)
    {
        string[] lines = [Die[0], programPlane, otherPlane, .. Die.Skip(3)];
        var tp = Interpreter.Run(string.Join("\n", lines));
        var (map, _) = MaterialSimulation.RunAll(tp, Stock, 400);
        bool larger = programPlane.Contains("20", StringComparison.Ordinal);
        double r = tp.ToolFor(tp.Moves[^2]).Diameter / 2;
        int beyond = 0, onKerf = 0;
        foreach (double z in new[] { 1.0, 10, 19 })
        {
            double t = larger ? (20 - z) / 20 : z / 20, side = 9.9 + (larger ? Lean : -Lean) * t; // half the square at this height
            for (int j = 0; j < map.Ny; j++)
            {
                for (int i = 0; i < map.Nx; i++)
                {
                    double x = map.CellX(i), y = map.CellY(j);
                    if (x > 0 && Math.Abs(y) < 5)
                        continue; // the lead-in and out
                    if (Math.Max(Math.Abs(x), Math.Abs(y)) > side + r + 1.5 * map.Cell && !map.SolidAt(i, j, z))
                        beyond++;
                    if (Math.Max(Math.Abs(x), Math.Abs(y)) is double d && Math.Abs(d - side) < r - 0.05 && Math.Min(Math.Abs(x), Math.Abs(y)) < 9.9 - Lean - 0.3)
                        onKerf += map.SolidAt(i, j, z) ? 1 : 0;
                }
            }
        }
        Assert.Equal(0, beyond);
        Assert.Equal(0, onKerf);
    }

    [Theory]
    [InlineData(0, 0.5)]  // the lead-in, on which the taper sets in
    [InlineData(2, 0.25)] // along a side
    public void While_playing_the_wire_stands_at_the_front_of_the_cut_on_both_faces(int move, double fraction)
    {
        var (tp, _) = Setup();
        double r = tp.ToolFor(tp.Moves[move]).Diameter / 2;
        var playback = new MaterialSimulation(tp, Stock, 800);
        if (move > 0)
            playback.AdvanceTo(move - 1, 1);
        var uncut = playback.Current.Clone();
        playback.AdvanceTo(move, fraction);
        var map = playback.Current;
        var programmed = tp.Moves[move];
        double ux = Math.Sign(programmed.End.X - programmed.Start.X);
        foreach (var (wire, z) in new[] { (ToolpathTimeline.PointAt(programmed, fraction), 19.99), (tp.OtherEnd(move, fraction)!.Value, 0.01) })
        {
            // Newly cut cells reach up to the wire, and not past it.
            double front = double.MinValue;
            for (int j = 0; j < map.Ny; j++)
            {
                for (int i = 0; i < map.Nx; i++)
                {
                    if (uncut.SolidAt(i, j, z) && !map.SolidAt(i, j, z))
                        front = Math.Max(front, map.CellX(i) * ux);
                }
            }
            Assert.InRange(front, wire.X * ux + r - 2 * map.Cell, wire.X * ux + r + map.Cell);
        }
    }

    [Fact]
    public void Playing_the_program_cuts_the_same_kerf_as_the_stock_run()
    {
        var (tp, wallTop) = Setup();
        var (map, _) = MaterialSimulation.RunAll(tp, Stock, 300);
        var playback = new MaterialSimulation(tp, Stock, 300);
        playback.AdvanceTo(tp.Moves.Count - 1, 1);
        foreach (double x in new[] { wallTop - Lean / 2, wallTop - Lean / 4, -9.9 })
        {
            var c = map.CellAt(x, 0)!.Value;
            foreach (double z in new[] { 0.5, 5, 10, 15, 19.5 })
                Assert.Equal(map.SolidAt(c.I, c.J, z), playback.Current.SolidAt(c.I, c.J, z));
        }
    }

    [Fact]
    public void The_slug_still_comes_out_and_the_wall_is_then_whole()
    {
        var (tp, wallTop) = Setup();
        var (map, _) = MaterialSimulation.RunAll(tp, Stock, 400);
        // The kerf parts the slug from the frame at the program plane, though the columns along
        // it still hold material above or below the cut.
        var corner = map.CellAt(-19, -19)!.Value;
        var centre = map.CellAt(2, 2)!.Value;
        Assert.True(map.IsKerf(map.CellAt(-9.9, 0)!.Value.I, map.CellAt(-9.9, 0)!.Value.J));
        Assert.True(map.RemovePiece(centre.I, centre.J) > 0);
        Assert.False(map.IsOutside(corner.I, corner.J));
        Assert.True(WireTaperCut.Apply(map, tp));

        // The part's wall: material only above the leaning wire, no gap left.
        var probe = map.CellAt(wallTop - Lean / 2, 0)!.Value;
        Assert.Null(map.Gap(probe.I, probe.J));
        Assert.InRange(map.Floor(probe.I, probe.J), 7, 13);
        Assert.Equal(20, map[probe.I, probe.J], 3);
    }

    [Fact]
    public void An_upright_wire_still_cuts_right_through()
    {
        var tp = Interpreter.Run(string.Join("\n",
            "H000 = +000000.100000;", "TP 20.;", "TN 0.;", "G92 X0 Y0;", "G41 H000;", "G01 X10.;",
            "Y10.;", "X-10.;", "Y-10.;", "X10.;", "Y0.;", "G40 H000;", "G01 X0.;", "M02;"));
        var (map, _) = MaterialSimulation.RunAll(tp, Stock, 300);
        Assert.False(map.HasGaps);
        var kerf = map.CellAt(-9.9, 0)!.Value;
        Assert.False(map.SolidAt(kerf.I, kerf.J, 10));
        Assert.Equal(0, map[kerf.I, kerf.J], 3);
    }

    [Fact]
    public void Leaning_walls_have_the_colour_of_their_cut()
    {
        var (tp, _) = Setup();
        var (map, _) = MaterialSimulation.RunAll(tp, Stock, 400);
        var slug = map.CellAt(0, 5)!.Value;
        Assert.True(map.RemovePiece(slug.I, slug.J) > 0);
        Assert.True(WireTaperCut.Apply(map, tp));
        var surface = StockSurface.Tile(map, -1, -1, map.Nx, map.Ny);
        var walls = surface.Triangles.Select(t => surface.Points[t]).Where(p => Math.Abs(p.X) < 15 && Math.Abs(p.Y) < 15 && p.Z is > 1 and < 19).ToList();
        Assert.True(walls.Count > 1000);
        Assert.All(walls, p => Assert.Equal(1, p.Operation));
    }

    [Fact]
    public void Nothing_stays_of_a_cut_with_the_pieces_out_on_both_sides()
    {
        string[] two = [.. Die[..^1], "G00 X30.;", "G41 H000;", "G51 A0.;", "G01 X35.;", "A5.;", "Y5.;", "X25.;", "Y-5.;", "X35.;", "Y0.;", "G50 A0.;", "G40 H000;", "G01 X30.;", "M02;"];
        var tp = Interpreter.Run(string.Join("\n", two));
        var (map, _) = MaterialSimulation.RunAll(tp, new StockBox(new Vec3(-20, -20, 0), new Vec3(45, 20, 20)), 400);
        foreach (var (x, y) in new[] { (0, 5), (-18, -18) }) // the big slug, then the frame round both
        {
            var at = map.CellAt(x, y)!.Value;
            Assert.True(map.RemovePiece(at.I, at.J) > 0);
        }
        WireTaperCut.Apply(map, tp);
        var surface = StockSurface.Tile(map, -1, -1, map.Nx, map.Ny);
        Assert.NotEmpty(surface.Points);
        Assert.All(surface.Points, p => Assert.InRange(p.X, 22, 38)); // only the small slug is left
    }

    /// <summary>
    /// A square of 20 in two passes there and back, A5, with the wire upright in the start hole between them. The program plane
    /// is a face of the stock: with the slug out, the wall is that of the second pass and nothing is left of what fell.
    /// </summary>
    [Theory]
    [InlineData(20, 0)]
    [InlineData(0, 20)]
    public void Two_leaning_passes_leave_one_wall_once_the_slug_is_out(double programPlane, double otherFace)
    {
        string text = FormattableString.Invariant($"H001 = 0.35;\nH002 = 0.14;\nTP {programPlane}.;\nTN {otherFace}.;\nG92 X0 Y0;\n")
            + "G41 H001;\nG51 A5.;\nG01 X10. Y2.;\nY10.;\nX-10.;\nY-10.;\nX10.;\nY2.;\nG50 A0;\nG40 G01 X0 Y0;\n"
            + "G42 H002;\nG52 A5.;\nG01 X10. Y2.;\nY-10.;\nX-10.;\nY10.;\nX10.;\nY2.;\nG50 A0;\nG40 G01 X0 Y0;\nM02;";
        var tp = Interpreter.Run(text, new InterpreterOptions { WireDiameter = 0.25 });
        foreach (int back in Enumerable.Range(0, tp.Moves.Count).Where(i => Vec3.Distance(tp.Moves[i].End, Vec3.Zero) < 1e-6))
            Assert.True(tp.OtherEnd(back, 1) is not { } end || Math.Abs(end.X) + Math.Abs(end.Y) < 1e-6);

        var (map, _) = MaterialSimulation.RunAll(tp, Stock, 800); // 0.05 mm cells
        var slug = map.CellAt(-3, 0)!.Value;
        Assert.True(map.RemovePiece(slug.I, slug.J) > 0);
        Assert.True(WireTaperCut.Apply(map, tp));
        foreach (double z in (double[])[1, 10, 19])
        {
            // The part begins at 10 − 0.14 + 0.125 from the middle on the program plane, and leans the same way on both sides of it: wider further down.
            double wall = 9.985 + (programPlane - z) * Math.Tan(5 * Math.PI / 180);
            foreach (double from in (double[])[-0.6, -0.4, -0.2, -0.1, 0.1, 0.3])
            {
                foreach (var (x, y) in ((double, double)[])[(-1, 0), (0, 1), (0, -1), (1, -0.4)])
                {
                    var at = map.CellAt(x * (wall + from), y * (wall + from))!.Value;
                    Assert.True(map.SolidAt(at.I, at.J, z) == from > 0, $"Z{z}, {from} from the wall, towards {x}, {y}");
                }
            }
        }
    }
}
