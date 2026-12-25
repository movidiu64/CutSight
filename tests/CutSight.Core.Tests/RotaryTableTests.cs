using CutSight.Core.Analysis;
using CutSight.Core.Editing;
using CutSight.Core.Export;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machines;
using CutSight.Core.Machining;
using CutSight.Core.Measure;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Milling with a rotary table on A: the path lies on the part, which stands still while the tool goes round it. The geometry is invented.</summary>
public class RotaryTableTests
{
    private const string Head = "G21\nG17 G40 G80 G90 G94\n(CUTSIGHT T1 D10)\nT1 M6\nG0 G54 X0 Y0 S1000 M3\nG43 H1 Z50.\n";

    private static Toolpath Run(string program, Dialect? dialect = null) => Interpreter.Run(Head + program + "\nM30\n", new InterpreterOptions { Dialect = dialect ?? Dialect.Haas });

    private static void At(double x, double y, double z, Vec3 p) => Assert.True(Vec3.Distance(new Vec3(x, y, z), p) < 1e-6, $"{p} instead of {new Vec3(x, y, z)}");

    private static void NoWarnings(Toolpath path) =>
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);

    private static void Tells(Toolpath path, DiagnosticSeverity severity, string text) =>
        Assert.Contains(path.Diagnostics, d => d.Severity == severity && d.Message.Contains(text, StringComparison.Ordinal));

    private static List<Move> Feeds(Toolpath path) => [.. path.Moves.Where(m => !m.IsRapid)];

    private static double Volume(Heightmap map)
    {
        double sum = 0;
        for (int j = 0; j < map.Ny; j++)
        {
            for (int i = 0; i < map.Nx; i++)
            {
                int n = map.LayersOf(i, j, out var layer, out var all);
                for (int k = 0; k < n; k++)
                    sum += all is null ? layer.High - layer.Low : all[k].High - all[k].Low;
            }
        }
        return sum * map.Cell * map.Cell;
    }

    [Theory]
    [InlineData("A90.", 0, -20, 0)]     // the front of the part comes up to the tool
    [InlineData("A-90.", 0, 20, 0)]
    [InlineData("A270.", 0, 20, 0)]
    [InlineData("A180.", 0, 0, -20)]
    [InlineData("A720.", 0, 0, 20)]
    public void The_part_is_indexed_and_drilled(string a, double x, double y, double z)
    {
        var path = Run($"G0 {a}\nG0 Z25.\nG1 Z20. F100");
        NoWarnings(path);
        var cut = Assert.Single(Feeds(path));
        At(x, y, z, cut.End);
        At(x, y * 1.25, z * 1.25, cut.Start);
        var axis = cut.Frame?.Z ?? new Vec3(0, 0, 1);
        At(x / 20, y / 20, z / 20, axis);
        Assert.Equal(25, cut.Rotary!.OnMachine(cut.Start, 0).Point.Z, 9);
    }

    [Fact]
    public void Where_the_axis_is_comes_from_the_comment()
    {
        const string cut = "G0 A90.\nG0 Z5.\nG1 Z-5. F100";
        var assumed = Run(cut);
        Tells(assumed, DiagnosticSeverity.Info, "assumed at Y0 Z0 of G54");
        At(0, 5, 0, Feeds(assumed)[0].End);

        var given = Run("(CUTSIGHT ROTARY Y2 Z-20)\n" + cut);
        Assert.DoesNotContain(given.Diagnostics, d => d.Message.Contains("assumed at Y0 Z0"));
        At(0, 2 - 15, -20 - 2, Feeds(given)[0].End);

        var reversed = Run("(CUTSIGHT ROTARY Y0 Z-20 REVERSED)\n" + cut);
        At(0, 15, -20, Feeds(reversed)[0].End);
        Assert.DoesNotContain(reversed.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning);

        Tells(Run("(CUTSIGHT ROTARY X5)\n" + cut), DiagnosticSeverity.Warning, "where the axis of the rotary table A is");
    }

    [Fact]
    public void A_table_that_stays_at_zero_changes_nothing()
    {
        const string cut = "G0 {0}Z2.\nG1 Z-2. F100\nX20.\nG2 X30. Y-10. R10.\nG0 Z50.";
        var (with, without) = (Run(string.Format(cut, "A0. ")), Run(string.Format(cut, "")));
        Assert.Equal(without.Moves.Select(m => (m.Kind, m.Start, m.End, m.Center, m.Frame, m.Feed)), with.Moves.Select(m => (m.Kind, m.Start, m.End, m.Center, m.Frame, m.Feed)));
        Assert.Equal(without.Diagnostics.Select(d => d.Message), with.Diagnostics.Select(d => d.Message));
        Assert.Null(with.TurnedTable);
        Assert.Equal(StockBox.Automatic(without), StockBox.Automatic(with));
    }

    [Fact]
    public void A_groove_round_the_bar_keeps_its_depth()
    {
        var path = Run("G0 X10.\nG0 Z25.\nG1 Z18. F100\nG1 X40. A360. F500\nG0 Z50.");
        NoWarnings(path);
        var groove = path.Moves.Where(m => m.Rotary is { Turns: true } && !m.IsRapid).ToList();
        Assert.True(groove.Count > 70);
        foreach (var m in groove)
        {
            Assert.InRange(m.Rotary!.Table.Out((m.Start + m.End) * 0.5), 18 - 0.0101, 18 + 1e-9);
            Assert.Equal(18, m.Rotary.Table.Out(m.End), 9);
            Assert.Equal(10 + 30 * m.Rotary.EndA / 360, m.End.X, 9);
        }
        At(40, 0, 18, groove[^1].End);
        // In the program it is one move; Haas: F is the speed on the part.
        Assert.Single(path.ProgrammedMoves, m => m.Rotary is { Turns: true });
        Assert.All(groove, m => Assert.Equal(500, m.Feed, 6));
        Tells(path, DiagnosticSeverity.Info, "Setting 34");
    }

    [Fact]
    public void A_ring_is_an_arc_about_the_axis()
    {
        var ring = Assert.Single(Run("G0 Z25.\nG1 Z20. F100\nG1 A90. F500").ProgrammedMoves, m => m.IsArc);
        Assert.Equal((Plane.YZ, 90.0), (ring.Plane, Math.Round(Math.Abs(ArcMath.Sweep(ring)) * 180 / Math.PI, 6)));
        At(0, 0, 0, ring.Center);
        At(0, -20, 0, ring.End);
        var middle = ArcMath.PointAt(ring, 0.5);
        At(0, -20 / Math.Sqrt(2), 20 / Math.Sqrt(2), middle);
    }

    [Fact]
    public void Inverse_time_gives_the_time_of_a_move()
    {
        var path = Run("G0 Z25.\nG1 Z20. F100\nG93 G1 X30. A90. F4.\nG94");
        var turning = Feeds(path).Where(m => m.Rotary is { Turns: true }).ToList();
        Assert.Equal(0.25, turning.Sum(m => m.Length / m.Feed), 9);
        Assert.DoesNotContain(path.Diagnostics, d => d.Message.Contains("Setting 34"));
    }

    [Fact]
    public void A_Fanuc_counts_a_degree_as_a_millimetre()
    {
        var path = Run("G0 Z25.\nG1 Z20. F100\nG1 X30. A40. F50.", Dialect.Fanuc);
        Assert.Equal(1.0, Feeds(path).Where(m => m.Rotary is { Turns: true }).Sum(m => m.Length / m.Feed), 9); // √(30² + 40²) at 50
    }

    [Fact]
    public void Cycles_drill_round_the_part()
    {
        var path = Run("G0 X20. Z30.\nG98 G81 Z10. R22. F100\nA90.\nG91 A45. L2\nG90 G80\nG0 Z50.");
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
        var holes = Feeds(path);
        double d = 10 / Math.Sqrt(2);
        Assert.Equal(4, holes.Count);
        At(20, 0, 10, holes[0].End);
        At(20, -10, 0, holes[1].End);
        At(20, -d, -d, holes[2].End);
        At(20, 0, -10, holes[3].End);
        // Between two holes the tool is at the height it started from.
        Assert.All(path.Moves.Where(m => m.IsRapid && m.Rotary is { Turns: true }), m => Assert.True(m.Rotary!.Table.Out(m.End) > 29.99));
    }

    [Fact]
    public void Steps_and_home_of_A()
    {
        var path = Run("G0 A30.\nG91 G0 A60.\nG90 G1 Z20. F100\nG0 Z50.\nG91 G28 A0.\nG90 G1 Z20.\nG0 Z50.\nG53 G0 A180.\nG1 Z20.");
        var cuts = Feeds(path);
        At(0, -20, 0, cuts[0].End);
        At(0, 0, 20, cuts[1].End);
        At(0, 0, -20, cuts[2].End);
    }

    [Fact]
    public void A_work_offset_may_turn_the_table()
    {
        var path = Run("G10 L2 P2 X0 Y0 Z0 A90.\nG55\nG0 A0.\nG0 Z25.\nG1 Z20. F100");
        At(0, -20, 0, Feeds(path)[^1].End);
    }

    [Theory]
    [InlineData("G0 A90.\nG92 A0.\nG0 A0.", 0, -20, 0)]                 // where the table is gets the angle 0
    [InlineData("G0 A90.\nG92 A0.\nG0 A90.", 0, 0, -20)]                // so 90 further on is 180
    [InlineData("G0 A90.\nG92 A0.\nG92 A90.\nG0 A0.", 0, 0, 20)]        // and back
    [InlineData("G52 A90.\nG0 A0.", 0, -20, 0)]
    [InlineData("G52 A90.\nG0 A90.\nG52 A0.\nG0 A90.", 0, -20, 0)]
    [InlineData("G52 A90.\nG52 X0 Y0 Z0\nG0 A0.", 0, -20, 0)]           // the other axes do not end it
    [InlineData("G52 A90.\nG0 A0.\nG92 A0.\nG0 A90.", 0, 0, -20)]       // G92 takes the place of the G52
    [InlineData("G52 A90.\nG0 A0.\nG92 A0.\nG52 A0.\nG0 A0.", 0, -20, 0)]
    [InlineData("G52 A30.\nG10 L2 P2 X0 Y0 Z0 A60.\nG55\nG0 A0.", 0, -20, 0)] // added to every work offset
    public void The_zero_of_A_is_shifted(string program, double x, double y, double z)
    {
        var path = Run(program + "\nG0 Z25.\nG1 Z20. F100");
        NoWarnings(path);
        At(x, y, z, Feeds(path)[^1].End);
    }

    [Fact]
    public void On_Fanuc_G92_1_takes_the_shifts_of_A_off()
    {
        var path = Run("G0 A90.\nG92 A0.\nG92.1 X0 Y0 Z0 A0.\nG0 A90.\nG0 Z25.\nG1 Z20. F100", Dialect.Fanuc);
        At(0, -20, 0, Feeds(path)[^1].End);
    }

    [Fact]
    public void Compensation_is_worked_out_before_the_table_turns()
    {
        // The outline of a 40 x 20 rectangle on the side that is up at A90, 15 from the axis.
        var path = Run("G10 L12 P1 R5.\nG0 A90.\nG0 X-30. Y-30.\nG0 Z17.\nG1 Z12. F100\nG41 D1 G1 X-20. Y-10.\nY10.\nX20.\nY-10.\nX-20.\nG40 G1 X-30. Y-30.\nG0 Z50.");
        NoWarnings(path);
        var side = Feeds(path).Where(m => m.Compensation == CutterCompensation.Left).ToList();
        Assert.All(side, m => Assert.Equal(-12, m.End.Y, 9));
        Assert.Contains(side, m => Math.Abs(m.End.X + 25) < 1e-6);   // beside the edge by the radius
        Assert.Contains(side, m => Math.Abs(m.End.Z - 15) < 1e-6 || Math.Abs(m.End.Z + 15) < 1e-6);
    }

    [Fact]
    public void Four_sides_of_a_block_are_cut()
    {
        const string stock = "(CUTSIGHT STOCK X-50 Y-20 Z-20 X0 Y20 Z20)\n";
        string cuts = string.Concat(new[] { 0, 90, 180, 270 }.Select(a => $"G0 X-20.\nG0 A{a}.\nG0 Z22.\nG1 Z15. F100\nG0 Z40.\n"));
        var path = Run(stock + cuts);
        var (map, collisions) = MaterialSimulation.RunAll(path, StockBox.Automatic(path)!, 500);
        Assert.Empty(collisions);
        Assert.Equal(50 * 40 * 40 - 4 * Math.PI * 25 * 5, Volume(map), 25.0);
        var (i, j) = map.CellAt(-20, 0)!.Value;
        Assert.Equal(1, map.LayersOf(i, j, out var middle, out var all));
        var layer = all?[0] ?? middle;
        Assert.Equal((-15f, 15f), (layer.Low, layer.High)); // from above and from below
        var (_, front) = map.CellAt(-20, -17)!.Value;
        Assert.False(map.SolidAt(i, front, 0));
        Assert.True(map.SolidAt(i, front, 10));
    }

    [Fact]
    public void A_table_turned_with_the_tool_down_runs_into_the_part()
    {
        var path = Run("(CUTSIGHT STOCK X-50 Y-20 Z-20 X50 Y20 Z20)\nG0 Z22.\nG0 A90.\nG0 Z40.");
        var (_, collisions) = MaterialSimulation.RunAll(path, StockBox.Automatic(path)!, 300);
        Assert.Equal(CollisionKind.Rapid, Assert.Single(collisions).Kind); // the corner is 28.3 from the axis
        var clear = Run("(CUTSIGHT STOCK X-50 Y-20 Z-20 X50 Y20 Z20)\nG0 Z30.\nG0 A90.\nG0 Z22.");
        Assert.Empty(MaterialSimulation.RunAll(clear, StockBox.Automatic(clear)!, 300).Collisions);
    }

    [Fact]
    public void At_its_home_height_the_head_is_clear_of_a_turning_part()
    {
        var path = Run("(CUTSIGHT STOCK X-50 Y-90 Z-20 X50 Y90 Z20)\nG0 Z30.\nG91 G28 Z0.\nG90 G0 A90.\nG0 Z100.");
        Assert.Contains(path.Moves, m => m.Rotary is { Turns: true });
        Assert.Empty(MaterialSimulation.RunAll(path, StockBox.Automatic(path)!, 200).Collisions);
    }

    [Theory]
    [InlineData("D40 X-60 X0", 0, 0, 0)]
    [InlineData("D40 B12 X-60 X0", 12, 0, 0)]
    [InlineData("D40 X-60 X0 Y5 Z-20", 0, 5, -20)]
    public void A_bar_lies_along_X(string words, double bore, double y, double z)
    {
        var path = Run($"(CUTSIGHT STOCK {words})\nG1 Z50. F100");
        NoWarnings(path);
        var bar = StockBox.Automatic(path)!;
        Assert.Equal((StockShape.Bar, 40.0, 60.0, bore), (bar.Shape, bar.Diameter, bar.Length, bar.Bore));
        Assert.Equal((y, z), (bar.CentreY, bar.CentreZ));
        Assert.Equal("STOCK " + words, SettingsComments.For(bar, false, path.Settings!.StockOnAxis)!.Value.Text);
        Assert.Equal(Math.PI / 4 * (1600 - bore * bore) * 60, Volume(new Heightmap(bar, 400)), 150.0);
    }

    [Theory]
    [InlineData("(CUTSIGHT STOCK D40 X-60 X0)\n(CUTSIGHT ROTARY Y1 Z-20)", 1, -20)]
    [InlineData("(CUTSIGHT ROTARY Y0 Z-20)\n(CUTSIGHT STOCK D40 X-60 X0)", 0, -20)]
    [InlineData("(CUTSIGHT STOCK D40 X-60 X0 Y0 Z-20)", 0, -20)]
    [InlineData("(CUTSIGHT STOCK D40 X-60 X0)", 0, 0)]
    public void A_bar_lies_round_the_axis_of_the_table(string comments, double y, double z)
    {
        // Z0 on top of the bar: a groove 2 mm deep all round it, and no rapid through the material.
        var path = Run($"{comments}\nG0 X-30. Y{y} Z{z + 22}\nG1 Z{z + 18} F100\nG1 A360.\nG0 Z{z + 40}");
        NoWarnings(path);
        var bar = StockBox.Automatic(path)!;
        Assert.Equal((y, z), (bar.CentreY, bar.CentreZ));
        Assert.Equal((y, z), (path.TurnedTable!.Y, path.TurnedTable.Z));
        Assert.Null(StockDoubt.BarBesideAxis(path, bar));
        Assert.Empty(MaterialSimulation.RunAll(path, bar, 300).Collisions);
    }

    [Fact]
    public void A_bar_beside_the_axis_of_the_table_is_told_once()
    {
        var path = Run("(CUTSIGHT STOCK D40 X-60 X0 Y0 Z0)\n(CUTSIGHT ROTARY Y0 Z-20)\nG0 X-30. Z2.\nG1 Z-2. F100\nG1 A360.\nG0 Z50.");
        var told = StockDoubt.BarBesideAxis(path, StockBox.Automatic(path)!)!;
        Assert.Equal(DiagnosticSeverity.Error, told.Severity);
        Assert.Contains("its middle is at Y0 Z0 mm, the axis of the table at Y0 Z-20 mm", told.Message);
        // The middle is written out, or the bar would lie elsewhere when it is read again.
        Assert.Equal("STOCK D40 X-60 X0 Y0 Z0", SettingsComments.For(StockBox.Automatic(path)!, false)!.Value.Text);
        // A bar that never turns is not the business of the table.
        Assert.Null(StockDoubt.BarBesideAxis(Run("(CUTSIGHT STOCK D40 X-60 X0 Y0 Z-20)\nG0 X-30. Z2.\nG1 Z-2. F100"), StockBox.Lying(0, -20, 40, -60, 0)));
    }

    [Fact]
    public void A_bar_without_its_middle_stays_so_in_other_units() =>
        Assert.Equal("STOCK D2 X-5 X0", SettingsComments.InUnits("STOCK D50.8 X-127 X0", Dialect.Haas, true));

    [Fact]
    public void A_hit_after_a_line_that_is_not_simulated_says_so()
    {
        // The rapid before the line is sure, the one after it is not.
        var path = Run("G0 X10. Z-1.\nG0 Z5.\nG7.1 C20.\nG0 X30.\nG0 Z-1.", Dialect.Fanuc);
        int left = path.Diagnostics.Single(d => d.Kind == DiagnosticKind.NotSimulated && d.Severity != DiagnosticSeverity.Info).Line;
        var hits = MaterialSimulation.RunAll(path, new StockBox(new(-20, -20, -20), new(60, 20, 0)), 200).Collisions.Where(c => c.Kind == CollisionKind.Rapid).ToList();
        Assert.True(hits.Count >= 2 && hits[0].Line < left && hits[^1].Line > left);
        Assert.Null(StockDoubt.NotSimulatedBefore(path, hits[0].MoveIndex));
        Assert.Equal(left, StockDoubt.NotSimulatedBefore(path, hits[^1].MoveIndex));
        Assert.Contains($"But line {left + 1} is not simulated", StockDoubt.After(path, hits[^1], "Hit.").English);
    }

    [Fact]
    public void Lines_of_a_subprogram_count_when_they_are_run()
    {
        // The subprogram stands below the main program; its line that is not simulated runs between the two rapids.
        var path = Run("G0 X10. Z5.\nM97 P100\nG0 X30.\nM30\nN100 G0 X20.\nG5.1 Q1\nG12.1\nG0 X25.\nM99");
        int left = path.Diagnostics.First(d => d.Kind == DiagnosticKind.NotSimulated && d.Severity != DiagnosticSeverity.Info).Line;
        int Move(double x) => path.Moves.ToList().FindIndex(m => Math.Abs(m.End.X - x) < 1e-6 && Math.Abs(m.Start.X - x) > 1e-6);
        Assert.Null(StockDoubt.NotSimulatedBefore(path, Move(10)));
        Assert.Null(StockDoubt.NotSimulatedBefore(path, Move(20)));
        Assert.Equal(left, StockDoubt.NotSimulatedBefore(path, Move(30)));
    }

    [Fact]
    public void A_groove_is_cut_round_a_bar()
    {
        var path = Run("(CUTSIGHT STOCK D40 X-60 X0)\nG0 X-30. Z22.\nG1 Z17. F100\nG1 A360.\nG0 Z50.");
        var (map, collisions) = MaterialSimulation.RunAll(path, StockBox.Automatic(path)!, 600);
        Assert.Empty(collisions);
        // The flat end cuts a little deeper beside the middle only where it is wider than the curve: it leaves at least the core of 17.
        foreach (double angle in new[] { 0, 0.7, 1.5, 2.4, 3.1, 4.4, 5.5 })
        {
            Assert.True(SolidAt(-30, 16.7, angle), $"the core is cut at {angle}");
            Assert.False(SolidAt(-30, 17.3, angle), $"the groove is not cut at {angle}");
            Assert.True(SolidAt(-24.5, 19.7, angle) && SolidAt(-35.5, 19.7, angle), $"beside the groove at {angle}");
        }

        bool SolidAt(double x, double r, double angle)
        {
            var (i, j) = map.CellAt(x, r * Math.Cos(angle))!.Value;
            return map.SolidAt(i, j, (float)(r * Math.Sin(angle)));
        }
    }

    [Fact]
    public void The_stock_is_estimated_round_the_axis()
    {
        var bar = StockBox.Automatic(Run("G0 X-30. Z22.\nG1 Z17. F100\nG1 A360.\nG1 X-50.\nG0 Z50."))!;
        Assert.Equal((StockShape.Bar, 34.0, 0.0, 0.0), (bar.Shape, bar.Diameter, bar.CentreY, bar.CentreZ));
        Assert.Equal((-57.0, -23.0), (bar.Min.X, bar.Max.X));

        // Z0 on top of each side, the axis 15 under it.
        var block = StockBox.Automatic(Run("(CUTSIGHT ROTARY Y0 Z-15)\n" + string.Concat(new[] { 0, 90, 180, 270 }.Select(a => $"G0 A{a}.\nG0 Z2.\nG1 Z-3. F100\nX-40.\nG0 Z50.\n"))))!;
        Assert.Equal((StockShape.Box, new Vec3(-47, -15, -30), new Vec3(7, 15, 0)), (block.Shape, block.Min, block.Max));
    }

    [Fact]
    public void Travels_are_those_of_the_machine()
    {
        var machine = new MachineProfile { Name = "Small", X = new AxisTravel(100), Y = new AxisTravel(50), Z = new AxisTravel(100) };
        var path = Interpreter.Run(Head + "G0 A90.\nG0 Z40.\nG1 Z-20. F100\nG1 X50.\nG0 Z50.\nM30\n", new InterpreterOptions { Dialect = Dialect.Haas, MillingMachine = machine });
        var fit = MachineCheck.Find(path)!;
        Assert.False(fit.Tilted);
        // On the part the way in goes along Y; the machine does it with Z.
        Assert.Equal(0, fit.Axes.Single(a => a.Axis == 'Y').Needs, 6);
        Assert.Equal(70, fit.Axes.Single(a => a.Axis == 'Z').Needs, 6);
    }

    [Fact]
    public void Rapids_have_their_corners_on_an_indexed_side()
    {
        var path = Run("G0 A90.\nG0 X20. Y40.\nG0 Z20.");
        var bent = RapidPath.Bend(path.Moves, new Vec3(1000, 1000, 1000)).Where(m => m.Rotary is { Turns: false } && Math.Abs(m.End.X - m.Start.X) > 1e-9).ToList();
        Assert.Single(bent);
        At(20, -50, 20, bent[0].End); // X and Y together, up to X20
        Assert.Contains(RapidPath.Bend(path.Moves, new Vec3(1000, 1000, 1000)), m => Vec3.Distance(m.Start, bent[0].End) < 1e-9 && Vec3.Distance(m.End, new Vec3(20, -50, 40)) < 1e-6);
    }

    [Fact]
    public void Lists_tell_the_angle()
    {
        var path = Run("G0 A90.\nG0 Z25.\nG1 Z20. F100\nG1 A180.");
        Assert.EndsWith(" A90", MoveList.Text(Feeds(path)[0]));
        using var csv = new StringWriter();
        MoveList.WriteCsv(csv, path);
        string[] lines = csv.ToString().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.EndsWith(",tilted,a0,a1", lines[0]);
        Assert.Contains(lines, l => l.EndsWith(",no,90,180"));
        using var json = new MemoryStream();
        MoveList.WriteJson(json, path);
        Assert.Contains("\"startA\":90,\"endA\":90", System.Text.Encoding.UTF8.GetString(json.ToArray()));
    }

    [Fact]
    public void Holes_of_one_side_are_measured_as_programmed()
    {
        var path = Run("G0 A90.\nG0 X10. Y5. Z30.\nG1 Z20. F100\nG0 Z30.\nG0 X40. Y45.\nG1 Z20.\nG0 Z30.\nG0 A0.\nG0 X0 Y0\nG1 Z20.");
        var holes = Feeds(path);
        PathPick Pick(int i) => new(PickKind.Point, holes[i].End, holes[i], SnapKind.End);
        double Of(PathMeasureResult result, string label) => result.Values.First(v => v.Label.English == label).Value;

        var place = PathMeasure.Of(Pick(0));
        Assert.Equal((10.0, 5.0, 20.0, 90.0), (Of(place, "X"), Of(place, "Y"), Of(place, "Z"), Of(place, "At A")));
        var between = PathMeasure.Between(Pick(0), Pick(1));
        Assert.Contains(between.Values, v => Math.Abs(v.Value - 50) < 1e-9);
        Assert.Contains(between.Dimensions, d => Vec3.Distance(d.A, holes[0].End) < 1e-6 && Vec3.Distance(d.B, holes[1].End) < 1e-6);
        // From one side to another only the way through the part is told.
        Assert.Equal(Vec3.Distance(holes[0].End, holes[2].End), Of(PathMeasure.Between(Pick(0), Pick(2)), "Distance"), 9);
    }

    [Fact]
    public void The_table_goes_into_a_template_in_other_units()
    {
        var path = Run("(CUTSIGHT ROTARY Y0 Z-25.4 REVERSED)\nG0 A90.\nG1 Z20. F100");
        Assert.Contains(SettingsComments.InUse(path, new InterpreterOptions(), null, SimpleFixture.None, null, null), s => s.Text == "ROTARY Y0 Z-25.4 REVERSED");
        Assert.Equal("ROTARY Y0 Z-1 REVERSED", SettingsComments.InUnits("ROTARY Y0 Z-25.4 REVERSED", Dialect.Haas, true));
    }

    [Fact]
    public void Editing_does_not_break_a_turned_program()
    {
        string program = Head + "(CUTSIGHT ROTARY Y0 Z-20)\nG0 A90.\nG0 Z5.\nG1 Z-5. F100\nG0 Z50.\nM30\n";
        Assert.NotNull(PathTransform.Rotate(program, 90).Refusal);
        var moved = OriginShift.Run(program, new Vec3(5, 0, 10));
        Assert.Null(moved.Refusal);
        Assert.Contains("ROTARY Y0 Z-10", moved.Apply());
        var inch = UnitForm.ToInch(program);
        Assert.Null(inch.Refusal);
        Assert.Contains("A90.", inch.Apply());
        Assert.Contains("ROTARY Y0 Z-.7874", inch.Apply().Replace("Z-0.7874", "Z-.7874"));
    }

    [Fact]
    public void A_lathe_and_other_mills_do_not_take_the_table()
    {
        Tells(Interpreter.Run("(CUTSIGHT ROTARY Y0 Z0)\nG0 X20. Z5.\n", new InterpreterOptions { Dialect = Dialect.FanucLathe }), DiagnosticSeverity.Warning, "a lathe has no rotary table");
        Assert.DoesNotContain(Run("G0 A90.\nG1 Z20. F100", Dialect.LinuxCncNgc).Moves, m => m.Rotary is not null);
    }

    [Fact]
    public void What_holds_the_part_is_asked_for_on_a_table_too()
    {
        static bool Advised(string cut)
        {
            var path = Run(cut);
            return NextStep.Find(path, new(), path.Diagnostics).Any(s => s.Kind == StepKind.Fixture);
        }
        Assert.True(Advised("G0 Z5.\nG1 Z-5. F100"));
        Assert.True(Advised("G0 A90.\nG0 Z25.\nG1 Z20. F100"));
    }
}
