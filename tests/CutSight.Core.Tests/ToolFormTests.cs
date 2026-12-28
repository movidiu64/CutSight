using System.Globalization;
using CutSight.Core.Analysis;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;
using Xunit;

namespace CutSight.Core.Tests;

/// <summary>Tools of a custom shape: how they are written, what they cut and what they run into. The geometry is invented.</summary>
public class ToolFormTests
{
    private const string TSlot = "FORM D25 L8 D12 L20 D16 L40 FL8";
    private const string Dovetail = "FORM D20/14 L6 D14 L30 FL6";
    private const string Lollipop = "FORM D0/6 L9 R5 D6 L30 FL9";

    private static readonly StockBox Block = new(new Vec3(0, 0, -40), new Vec3(100, 60, 0));

    private static ToolDefinition Tool(string text, double scale = 1) => ToolDefinition.FromComment(5, text, scale)!;

    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static (Heightmap Map, IReadOnlyList<Collision> Collisions) Cut(Toolpath path, int cells = 400) => MaterialSimulation.RunAll(path, Block, cells);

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

    private static void Near(double expected, double actual, double part = 0.01) => Assert.True(Math.Abs(expected - actual) <= part * Math.Abs(expected), $"{actual} instead of {expected}");

    // ---------------------------------------------------------------- written

    [Fact]
    public void A_shape_is_read_from_a_comment()
    {
        var tool = Tool("FORM D20/14 L6 D14 L30 FL6 SO36");
        Assert.Equal(ToolShape.Form, tool.Shape);
        Assert.Equal([new FormStep(20, 14, 6), new FormStep(14, 14, 30)], tool.Form!.Steps);
        Assert.Equal((20, 6, 36), (tool.Diameter, tool.EffectiveFluteLength, tool.EffectiveStickOut));
        Assert.Null(tool.HeldBy);
    }

    [Theory]
    [InlineData("FORM D25 L8 D12 L20 D16 L40", 25, 8, 68)]       // to the end of the widest part
    [InlineData("FORM D20/14 L6 D14 L30", 20, 6, 36)]            // a dovetail cuts with its cone
    [InlineData("FORM D0/6 L9 R5 D6 L30", 10, 9, 39)]            // a lollipop down to its neck
    [InlineData("FORM D0/6 L9 R5 D6 L20 D10 L40", 10, 9, 69)]    // also when the shank is as thick as the ball
    [InlineData("FORM D6 L20 D6/10 L2 D10 L15", 10, 37, 37)]     // a step drill all the way
    public void What_cuts_follows_from_the_shape(string text, double diameter, double flutes, double stickOut)
    {
        var tool = Tool(text);
        Assert.Equal(diameter, tool.Diameter, 6);
        Assert.Equal(flutes, tool.EffectiveFluteLength, 6);
        Assert.Equal(stickOut, tool.EffectiveStickOut, 6);
    }

    [Fact]
    public void The_shape_above_the_stick_out_is_the_holder()
    {
        var tool = Tool("FORM D10 L50 D32 L40 D32/50 L10 D50 L20 FL22 SO50");
        Assert.Null(tool.Holder);
        Assert.Equal([new HolderStep(32, 40, 32), new HolderStep(32, 10, 50), new HolderStep(50, 20, 50)], tool.HeldBy!.Steps);
        // One that is named wins.
        Assert.NotNull(Tool("FORM D10 L50 D32 L40 FL22 SO50 HOLDER BT40-ER32-70").HeldBy!.Standard);
    }

    [Theory]
    [InlineData("FORM")]
    [InlineData("FORM D10")]
    [InlineData("FORM D10 L0")]
    [InlineData("FORM D0 L5")]
    [InlineData("FORM D0/10 L2 R1")] // no circle of this radius goes from the one to the other
    public void A_shape_that_cannot_be_is_refused(string text)
    {
        var path = Run($"(CUTSIGHT T5 {text})", "T5 M6", "G0 X10 Y10 Z5", "G1 Z-1 F100");
        Assert.Contains(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("a shape is written with", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("FORM D25 L8 D12 L20 D16 L40 FL8 SO60", false)]
    [InlineData("FORM D0/6 L9 R5 D6 L30 FL9 SO39", false)]
    [InlineData("FORM D8/14 L3 R-3 D14 L11 D10 L20 FL14 SO34 HOLDER BT40-ER32-70", false)]
    [InlineData("FORM D1 L0.315 D0.5/0.625 L1.25 FL0.315 SO1.5", true)]
    public void What_is_written_is_read_back(string text, bool inch)
    {
        double scale = inch ? 25.4 : 1;
        var tool = Tool(text, scale);
        Assert.Equal(text, SavedTool.Write(tool, inch));
        var again = SavedTool.Read(ToolUse.Milling, SavedTool.Write(tool, inch), inch)!;
        Assert.Equal((tool.Form, tool.Diameter, tool.FluteLength, tool.StickOut), (again.Form, again.Diameter, again.FluteLength, again.StickOut));
        Assert.Contains($"T5 {text}", SettingsComments.For(tool, inch).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_saved_shape_completes_a_tool_that_the_program_only_names()
    {
        var saved = Tool(TSlot + " SO60");
        Assert.Equal(saved.Form, ToolDefinition.FromComment(5, "D25 T-SLOT")!.With(saved).Form);
        Assert.Equal(saved.Form, ToolDefinition.FromComment(5, "D25")!.With(saved).Form);
        Assert.Null(ToolDefinition.FromComment(5, "D25 END MILL")!.With(saved).Form);
        Assert.Null(ToolDefinition.FromComment(5, "D24 T-SLOT")!.With(saved).Form);
    }

    [Fact]
    public void Other_lengths_change_how_wide_it_cuts()
    {
        var tool = Tool("FORM D6 L20 D6/10 L2 D10 L40 FL15 SO60");
        Assert.Equal(6, tool.Diameter);
        Assert.Equal(10, tool.WithLengths(30, 60).Diameter);
        Assert.Equal(15, OperationFacts.With(tool with { StickOut = 0 }, ToolSize.StickOut, 55).FluteLength);
    }

    // ---------------------------------------------------------------- cut

    [Fact]
    public void A_T_slot_leaves_the_material_over_it()
    {
        var path = Run("(CUTSIGHT T1 D12 FL25)", $"(CUTSIGHT T5 {TSlot} SO60)", "T1 M6", "G0 X-20. Y30. Z5.", "Z-20.", "G1 X120. F200", "G0 Z5.",
            "T5 M6", "G0 X-20. Y30.", "Z-20.", "G1 X120. F200", "G0 Z5.");
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Error);
        var (map, collisions) = Cut(path);
        Assert.Empty(collisions);
        Near(100 * (12 * 20 + 13 * 8), 100 * 60 * 40 - Volume(map));
        var (i, j) = map.CellAt(50, 20)!.Value;
        Assert.True(map.SolidAt(i, j, -11.9) && !map.SolidAt(i, j, -12.1) && !map.SolidAt(i, j, -19.9) && map.SolidAt(i, j, -20.1));

        // Measured from the program, not from the grid.
        var probe = StockProbe.ForAll(path, map);
        var (a, b, material) = probe.Extent(new Vec3(50, 30, -16), 0, 1);
        Assert.False(material);
        Assert.Equal((17.5, 42.5), (Math.Round(Math.Min(a!.Value.Y, b!.Value.Y), 3), Math.Round(Math.Max(a.Value.Y, b.Value.Y), 3)));
        Assert.True(probe.IsMaterial(new Vec3(50, 20, -11.99)) && !probe.IsMaterial(new Vec3(50, 20, -12.01)) && probe.IsMaterial(new Vec3(50, 20, -20.01)));
    }

    private static StockRun Slotted(string slot, string tool, string move = "G1 X120. F200", string z = "Z-20.") => MaterialSimulation.Run(
        Run($"(CUTSIGHT T1 {slot} FL25)", $"(CUTSIGHT T5 {tool} SO60)", "T1 M6", "G0 X-20. Y30. Z5.", "Z-20.", "G1 X120. F200", "G0 Z5.", "T5 M6", "G0 X-20. Y30.", z, move, "G0 Z5."), Block, 400);

    [Theory]
    [InlineData("D12", "FORM D25 L8 D12 L52 FL8", 0.0, 12)]
    [InlineData("D12.1", "FORM D25 L8 D12 L52 FL8", 0.05, 12)]
    [InlineData("D12.18", "FORM D25 L8 D12 L52 FL8", 0.09, 12)]
    [InlineData("D12.3", "FORM D25 L8 D12 L52 FL8", null, 0)]
    [InlineData("D13", "FORM D25 L8 D12 L52 FL8", null, 0)]
    [InlineData("D12", "D10 FL8 SH12", 0.0, 12)] // a usual mill on a thicker shank
    [InlineData("D12", "FORM D25 L8 D10 L4 D10/12 L4 D12 L44 FL8", 0.0, 12)]
    [InlineData("D12", "FORM D12 L8 D12 L52 FL8", null, 0)] // as wide as its cutter, like any end mill
    public void A_neck_without_room_in_its_slot_is_told(string slot, string tool, double? distance, double diameter)
    {
        var run = Slotted(slot, tool);
        Assert.Empty(run.Collisions);
        if (distance is null)
        {
            Assert.Empty(run.TightShanks);
            return;
        }
        var tight = Assert.Single(run.TightShanks);
        Assert.Equal((5, 10, diameter), (tight.Tool, tight.Line, Math.Round(tight.Diameter, 3)));
        Assert.Equal(distance.Value, tight.Distance, 0.003);
        Assert.Equal(DiagnosticSeverity.Warning, Assert.Single(CutCheck.Tight(run)).Severity);
    }

    [Fact]
    public void A_neck_is_told_on_one_side_too_and_an_overlap_is_an_error()
    {
        Assert.Equal(0, Assert.Single(Slotted("D14", TSlot, "G0 Y31.\nG1 X120. F200").TightShanks).Distance);
        var deep = Slotted("D14", TSlot, "G0 Y32.\nG1 X120. F200");
        Assert.Empty(deep.TightShanks);
        Assert.Contains(deep.Collisions, c => c.Kind == CollisionKind.Shank);
    }

    [Fact]
    public void A_neck_without_room_is_told_in_a_tilted_plane_and_after_an_edit()
    {
        string[] Lines(string slot) => [$"(CUTSIGHT T1 {slot} FL25)", $"(CUTSIGHT T5 {TSlot} SO60)", "T1 M6", "G68.2 X100. Y30. Z-20. I90. J90. K0.", "G53.1", "G0 X-50. Y0. Z5.", "Z-20.",
            "G1 X50. F200", "G0 Z5.", "T5 M6", "G0 X-50. Y0.", "Z-20.", "G1 X50. F200", "G0 Z5.", "G69"];
        var tight = MaterialSimulation.Run(Run(Lines("D12")), Block, 400);
        Assert.Contains(tight.Toolpath.Moves, m => m.Frame is not null);
        Assert.Equal(0, Assert.Single(tight.TightShanks).Distance);
        var wide = MaterialSimulation.Run(Run(Lines("D14")), Block, 400, previous: tight);
        Assert.Empty(wide.TightShanks);
        Assert.Single(MaterialSimulation.Run(Run(Lines("D12")), Block, 400, previous: wide).TightShanks);
    }

    [Theory]
    [InlineData("Z-20.")] // as deep as the slot
    [InlineData("Z-24.")] // deeper than it
    public void The_walls_over_a_T_slot_stay_those_of_the_slot(string z)
    {
        var run = Slotted("D14", TSlot, z: z);
        double roof = z == "Z-20." ? -12 : -16;
        foreach (var map in new[] { run.Result, run.Result.Clone(), run.At(run.Saved.Values[^1].State) })
        {
            var surface = StockSurface.Tile(map, 0, 0, map.Nx - 1, map.Ny - 1);
            var (slot, head) = (new HashSet<byte>(), new HashSet<byte>());
            for (int t = 0; t < surface.Triangles.Count; t += 3)
            {
                var corners = Enumerable.Range(t, 3).Select(k => surface.Points[surface.Triangles[k]]).ToArray();
                double x = corners.Average(p => p.X), y = Math.Abs(corners.Average(p => p.Y) - 30), high = corners.Average(p => p.Z);
                if (x is < 10 or > 90 || Math.Abs(corners[0].NormalZ) > 0.5)
                    continue;
                if (Math.Abs(y - 7) < 0.3 && high > roof + 0.5) slot.Add(corners[0].Operation);
                if (Math.Abs(y - 12.5) < 0.3 && high < roof - 0.5) head.Add(corners[0].Operation);
            }
            Assert.Equal([1], slot);
            Assert.Equal([2], head);
        }
    }

    [Fact]
    public void A_neck_that_finds_no_slot_runs_into_the_material()
    {
        var path = Run($"(CUTSIGHT T5 {TSlot} SO60)", "T5 M6", "G0 X-20. Y30. Z5.", "Z-20.", "G1 X120. F200");
        var (_, collisions) = Cut(path);
        Assert.Equal(CollisionKind.Shank, Assert.Single(collisions.DistinctBy(c => c.Kind)).Kind);
    }

    [Fact]
    public void A_shank_thicker_than_its_cutter_does_not_cut()
    {
        // 14 deep with 10 that cut, and a shank of 12 over them.
        var path = Run("(CUTSIGHT T5 FORM D8 L10 D12 L40 FL10 SO40)", "T5 M6", "G0 X50. Y30. Z5.", "G1 Z-14. F100", "G0 Z5.");
        var (map, collisions) = Cut(path, 1000);
        Assert.Contains(collisions, c => c.Kind == CollisionKind.Shank && Math.Abs(c.Depth - 4) < 0.1);
        Near(Math.PI * 16 * 14, 100 * 60 * 40 - Volume(map), 0.03);
    }

    [Fact]
    public void What_is_over_the_stick_out_is_checked_as_the_holder()
    {
        const string tool = "FORM D10 L30 D40 L40 FL22 SO30";
        Assert.DoesNotContain(Cut(Run($"(CUTSIGHT T5 {tool})", "T5 M6", "G0 X50. Y30. Z5.", "G1 Z-20. F100", "G0 Z5.")).Collisions, c => c.Kind == CollisionKind.Holder);
        Assert.Contains(Cut(Run($"(CUTSIGHT T5 {tool})", "T5 M6", "G0 X50. Y30. Z5.", "G1 Z-33. F100", "G0 Z5.")).Collisions, c => c.Kind == CollisionKind.Holder && Math.Abs(c.Depth - 3) < 0.05);
    }

    [Fact]
    public void A_dovetail_leans_over_its_slot()
    {
        var path = Run("(CUTSIGHT T1 D14 FL20)", $"(CUTSIGHT T5 {Dovetail} SO36)", "T1 M6", "G0 X-20. Y30. Z5.", "Z-6.", "G1 X120. F200", "G0 Z5.",
            "T5 M6", "G0 X-20. Y30.", "Z-6.", "G1 X120. F200", "G0 Z5.");
        var (map, collisions) = Cut(path, 800);
        Assert.Empty(collisions);
        Near(100 * 17 * 6, 100 * 60 * 40 - Volume(map));
        // The side goes in by 3 over 6 of height.
        var probe = StockProbe.ForAll(path, map);
        Assert.True(probe.IsMaterial(new Vec3(50, 30 + 8.5, -2.95)) && !probe.IsMaterial(new Vec3(50, 30 + 8.5, -3.05)));
    }

    [Fact]
    public void A_ball_on_a_neck_cuts_a_round_slot()
    {
        var path = Run("(CUTSIGHT T1 D6 FL20)", $"(CUTSIGHT T5 {Lollipop} SO39)", "T1 M6", "G0 X-20. Y30. Z5.", "Z-15.", "G1 X120. F200", "G0 Z5.",
            "T5 M6", "G0 X-20. Y30.", "Z-20.", "G1 X120. F200", "G0 Z5.");
        var (map, collisions) = Cut(path, 800);
        Assert.Empty(collisions);
        // The circle of 10 without the piece over its neck, and the slot of 6 above it.
        double angle = Math.Asin(3.0 / 5), round = Math.PI * 25 - (25 * angle - 3 * 4);
        Near(100 * (round + 6 * 11), 100 * 60 * 40 - Volume(map));
    }

    [Fact]
    public void A_step_drill_cuts_its_cones_from_above()
    {
        var path = Run("(CUTSIGHT T5 FORM D0/6 L2 D6 L10 D6/10 L2 D10 L40 FL40 SO54)", "T5 M6", "G0 X50. Y30. Z5.", "G1 Z-20. F100", "G0 Z5.");
        var (map, collisions) = Cut(path, 1600);
        Assert.Empty(collisions);
        Assert.False(map.HasLayers);
        Near(Math.PI * (9 * 2 / 3.0 + 9 * 10 + 2 * (9 + 15 + 25) / 3.0 + 25 * 6), 100 * 60 * 40 - Volume(map));
        Assert.Equal(-7, StockProbe.ForAll(path, map).SurfaceAt(54, 30)!.Value, 6);
    }

    [Fact]
    public void A_concave_side_rounds_an_edge()
    {
        // R3 on the edge Y30 of a step: the tool goes along it with its thin end beside.
        var path = Run("(CUTSIGHT T5 FORM D8/14 L3 R-3 D14 L20 FL20 SO23)", "T5 M6", "G0 X-20. Y0 Z5.", "Z-3.", "G1 X120. F200", "G0 Z5.");
        var map = Cut(path, 800).Map;
        // At a distance s from the thin side the round is 3 - √(9 - (3 - s)²) high... measured from its centre at the outer edge, on the tip.
        foreach (double s in new[] { 0.5, 1.5, 2.5 })
            Assert.Equal(-3 + Math.Sqrt(9 - (3 - s) * (3 - s)), StockProbe.ForAll(path, map).SurfaceAt(50, 4 + s)!.Value, 0.01);
    }

    /// <summary>Shapes and ways at random, upright and tilted: every point is gone exactly when the tool was over it, worked out here by going along with it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Any_shape_takes_what_it_goes_over(bool tilted)
    {
        var stock = new StockBox(new Vec3(-20, -20, -20), new Vec3(20, 20, 0));
        for (int number = 0; number < 40; number++)
        {
            var random = new Random(number);
            double Any(double from, double to) => Math.Round(from + (to - from) * random.NextDouble(), 2);
            // Cones and cylinders, at times one that goes on where the last ended.
            var steps = new List<FormStep>();
            for (int k = random.Next(1, 6); k > 0; k--)
            {
                double low = steps.Count > 0 && random.Next(2) == 0 ? steps[^1].UpperDiameter : Any(0, 16);
                steps.Add(new FormStep(low, random.Next(3) == 0 ? low : Any(0, 16), Any(1, 7)));
            }
            if (number % 4 == 0)
                steps = [.. steps.Select(s => s with { Diameter = Math.Min(s.Diameter, s.UpperDiameter), UpperDiameter = Math.Max(s.Diameter, s.UpperDiameter) }).OrderBy(s => s.UpperDiameter)];
            if (steps.All(s => s is { Diameter: 0, UpperDiameter: 0 }))
                continue;
            steps.Add(new FormStep(5, 5, 60));
            var form = ToolForm.Of(steps)!;
            double flutes = form.Length - 60;
            var tool = new ToolDefinition(1, ToolShape.Form, 0).WithForm(form, flutes, form.Length);
            double lean = tilted ? Any(-1.4, 1.4) : 0, turn = Any(0, 6);
            var (sl, cl) = Math.SinCos(lean);
            var (st, ct) = Math.SinCos(turn);
            var frame = new PlaneFrame(new(ct * cl, st * cl, -sl), new(-st, ct, 0), new(ct * sl, st * sl, cl));
            Vec3 a = new(Any(-14, 14), Any(-14, 14), Any(-16, -4)), way = new(Any(-10, 10), Any(-10, 10), 0), b = a + (tilted ? frame.ToPart(way) : way);
            var map = new Heightmap(stock, 200);
            map.Cut(new Move(0, 0, MoveKind.Linear, a, b, default, Plane.XY, 100, 1, 1000, CutterCompensation.Off) { Frame = tilted ? frame : null }, tool, 1);

            // Inside the shape made a little thinner somewhere on the way, or outside one a little wider all the way.
            double Over(Vec3 p)
            {
                double most = double.NegativeInfinity;
                for (int k = 0; k <= 200; k++)
                {
                    var q = p - (a + (b - a) * (k / 200.0));
                    if (tilted)
                        q = frame.ToPlane(q);
                    double z = 0, r = Math.Sqrt(q.X * q.X + q.Y * q.Y);
                    foreach (var s in steps)
                    {
                        // Past the flutes it is no wider than what cuts.
                        double low = s.Diameter / 2, high = s.UpperDiameter / 2;
                        double at = Math.Min(low + (high - low) * Math.Clamp((q.Z - z) / s.Length, 0, 1), tool.Diameter / 2);
                        most = Math.Max(most, Math.Min(at - r, Math.Min(q.Z - z, z + s.Length - q.Z)));
                        z += s.Length;
                    }
                }
                return most;
            }
            for (int k = 0; k < 400; k++)
            {
                var (i, j) = (random.Next(map.Nx), random.Next(map.Ny));
                var p = new Vec3(map.CellX(i), map.CellY(j), -20 * random.NextDouble());
                double over = Over(p);
                // Where two steps meet nothing is inside either by much.
                if (over > 0.05)
                    Assert.False(map.SolidAt(i, j, p.Z), $"Shape {number} {form}: {p} is left, {over} inside");
                else if (over < -0.15)
                    Assert.True(map.SolidAt(i, j, p.Z), $"Shape {number} {form}: {p} is gone, {-over} outside");
            }
        }
    }

    [Fact]
    public void In_a_tilted_plane_it_cuts_as_in_an_upright_one()
    {
        // The same T-slot in the side X100 of the block, 20 under its top: the tool lies along X.
        var path = Interpreter.Run($"""
            0 BEGIN PGM T MM
            1 TOOL CALL 1 Z S2000 F300 ; D12 END MILL FL25 SO60
            2 L Z+150 R0 FMAX M3
            3 CYCL DEF 7.0 DATUM SHIFT
            4 CYCL DEF 7.1 X+100
            5 CYCL DEF 7.2 Z-20
            6 PLANE SPATIAL SPA+0 SPB+90 SPC+0 STAY
            7 L X+0 Y-20 R0 FMAX
            8 L Z-20 FMAX
            9 L Y+80 F200
            10 L Z+100 FMAX
            11 TOOL CALL 5 Z S500 ; {TSlot} SO60
            12 L X+0 Y-20 R0 FMAX
            13 L Z-20 FMAX
            14 L Y+80 F200
            15 L Z+100 FMAX
            99 END PGM T MM
            """);
        Assert.Equal(ToolShape.Form, path.Tools[5].Shape);
        var (map, collisions) = Cut(path, 800);
        Assert.Empty(collisions);
        Near(60 * (12 * 20 + 13 * 8), 100 * 60 * 40 - Volume(map));
    }

    [Fact]
    public void A_fixture_is_checked_against_the_whole_shape()
    {
        // A bar under the neck of the tool: the neck passes over the top, the head does not.
        var bar = new StlMesh([.. BoxTriangles(new Vec3(40, 10, -20), new Vec3(60, 20, -10))]);
        string[] Way(double y) => [$"(CUTSIGHT T5 {TSlot} SO60)", "T5 M6", "G0 X50. Y-20. Z5.", "Z-20.", FormattableString.Invariant($"G1 Y{y} F100"), "Y-20."];
        Assert.Empty(FixtureCheck.Check(Run(Way(-3)), bar));
        Assert.Equal(ToolPart.Cutter, FixtureCheck.Check(Run(Way(0)), bar)[0].Part); // 12.5 of the head, only 6 of the neck

        static IEnumerable<(Vec3, Vec3, Vec3)> BoxTriangles(Vec3 min, Vec3 max)
        {
            Vec3 P(int k) => new((k & 1) == 0 ? min.X : max.X, (k & 2) == 0 ? min.Y : max.Y, (k & 4) == 0 ? min.Z : max.Z);
            foreach (var (a, b, c, d) in new[] { (0, 2, 3, 1), (4, 5, 7, 6), (0, 1, 5, 4), (2, 6, 7, 3), (0, 4, 6, 2), (1, 3, 7, 5) })
            {
                yield return (P(a), P(b), P(c));
                yield return (P(a), P(c), P(d));
            }
        }
    }

    // ---------------------------------------------------------------- on a lathe

    [Fact]
    public void A_driven_T_slot_cutter_undercuts_the_side_of_a_turned_part()
    {
        var bar = StockBox.Cylinder(0, 0, 60, -60, 0);
        var path = Interpreter.Run($"(CUTSIGHT T3 D12 FL25 SO60 RADIAL)\n(CUTSIGHT T7 {TSlot} SO60 RADIAL)\nT0303\nG98 G97 S1500 M3\nG0 X90. Z20. C0\nX40.\nG1 Z-80. F200\nG0 X90.\nT0707\nG0 X90. Z20. C0\nX40.\nG1 Z-80. F200\nG0 X90.\n",
            new InterpreterOptions { Dialect = Dialect.FanucLathe });
        Assert.Equal(ToolShape.Form, path.Tools[7].Shape);
        var run = TurnedSimulation.Run(path, bar);
        Assert.Empty(run.Collisions);
        // From 20 to 28 over the axis it is 25 wide, above that 12.
        Assert.False(run.Result.SolidAt(new Vec3(24, 12.2, -30)));
        Assert.True(run.Result.SolidAt(new Vec3(24, 12.8, -30)));
        Assert.True(run.Result.SolidAt(new Vec3(28.3, 7, -30)));
        Assert.False(run.Result.SolidAt(new Vec3(28.3, 5.7, -30)));
        Assert.True(run.Result.SolidAt(new Vec3(19.8, 0, -30)));
    }

    [Fact]
    public void A_step_drill_on_the_axis_turns_its_cones()
    {
        var bar = StockBox.Cylinder(0, 0, 40, -40, 0);
        var path = Interpreter.Run("(CUTSIGHT T5 FORM D0/6 L2 D6 L10 D6/10 L2 D10 L40 FL40 SO54)\nT0505\nG98 G97 S1500 M3\nG0 X0 Z5.\nG1 Z-20. F100\nG0 Z20.\n",
            new InterpreterOptions { Dialect = Dialect.FanucLathe });
        var run = TurnedSimulation.Run(path, bar);
        Assert.Empty(run.Collisions);
        double gone = new TurnedStock(bar).Volume - run.Result.Volume;
        Near(Math.PI * (9 * 2 / 3.0 + 9 * 10 + 2 * (9 + 15 + 25) / 3.0 + 25 * 6), gone);
        Assert.True(run.Result.SolidAt(new Vec3(3.2, 0, -10)) && !run.Result.SolidAt(new Vec3(4.8, 0, -5)));
    }

    [Fact]
    public void At_the_second_spindle_it_works_from_the_other_end()
    {
        // The bar is not cut off here: the second side has its zero at Z-40, and its Z the other way.
        var bar = StockBox.Cylinder(0, 0, 40, -40, 0);
        var run = TurnedSimulation.Run(Interpreter.Run("(CUTSIGHT T5 FORM D0/6 L2 D6 L10 D6/10 L2 D10 L40 FL40 SO54)\n(CUTSIGHT G55 Z-40)\n(CUTSIGHT SPINDLE 2)\nG55\nT0505\nG98 G97 S1500 M3\nG0 X0 Z-5.\nG1 Z20. F100\nG0 Z-20.\n",
            new InterpreterOptions { Dialect = Dialect.FanucLathe }), bar);
        Near(Math.PI * (9 * 2 / 3.0 + 9 * 10 + 2 * (9 + 15 + 25) / 3.0 + 25 * 6), new TurnedStock(bar).Volume - run.Result.Volume);
        Assert.True(run.Result.SolidAt(new Vec3(3.2, 0, -30)) && !run.Result.SolidAt(new Vec3(4.8, 0, -35)));
    }

    [Fact]
    public void On_a_lathe_a_thick_shank_does_not_cut_either()
    {
        var bar = StockBox.Cylinder(0, 0, 40, -40, 0);
        var run = TurnedSimulation.Run(Interpreter.Run("(CUTSIGHT T5 FORM D8 L10 D12 L40 FL10 SO50)\nT0505\nG98 G97 S1500 M3\nG0 X0 Z5.\nG1 Z-14. F100\nG0 Z20.\n",
            new InterpreterOptions { Dialect = Dialect.FanucLathe }), bar);
        Assert.Contains(run.Collisions, c => c.Kind == CollisionKind.Shank);
        Near(Math.PI * 16 * 14, new TurnedStock(bar).Volume - run.Result.Volume);
    }

    // ---------------------------------------------------------------- the rest of the program

    [Fact]
    public void Another_unit_turns_every_size_of_the_shape()
    {
        var tool = Tool("FORM D20/14 L6 D14 L30 FL6 SO36");
        string inch = SettingsComments.For(tool, true).Text;
        Assert.Equal(tool.Form!.Steps.Select(s => Math.Round(s.UpperDiameter, 2)), Tool(inch, 25.4).Form!.Steps.Select(s => Math.Round(s.UpperDiameter, 2)));
    }

    [Fact]
    public void Another_shape_of_the_same_width_is_told()
    {
        Toolpath With(string tool) => Run($"(CUTSIGHT T5 {tool})", "T5 M6", "G0 X50. Y30. Z5.", "G1 Z-5. F100", "G0 Z5.");
        var changes = ProgramChanges.Find(With(TSlot + " SO60"), With("FORM D25 L6 D12 L22 D16 L40 FL6 SO60"));
        Assert.Contains(changes.SelectMany(c => c.Changes), c => c.Text.English.Contains("another shape of the tool", StringComparison.Ordinal));
    }
}
