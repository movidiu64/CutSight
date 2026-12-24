using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Holders written as cylinders on top of each other, D32 L50 D50 L30.</summary>
public class ToolHolderTests
{
    [Theory]
    [InlineData("D32 L50 D50 L30", 1, "D32 L50 D50 L30")]
    [InlineData(" d32l50, d50.5 l30 ", 1, "D32 L50 D50.5 L30")]
    [InlineData("D1.25 L2", 25.4, "D31.75 L50.8")]
    [InlineData("D32,5 L50", 1, "D32.5 L50")]
    [InlineData("D21/27 L38 D27 L20", 1, "D21/27 L38 D27 L20")]
    [InlineData("D1 / 1.5 L2", 25.4, "D25.4/38.1 L50.8")]
    public void Is_read_step_by_step(string text, double scale, string expected) =>
        Assert.Equal(expected, ToolHolder.Parse(text, scale)?.ToString());

    [Theory]
    [InlineData("")]
    [InlineData("D32")]
    [InlineData("L50 D32")]
    [InlineData("D0 L50")]
    [InlineData("D32 L50 ER32")]
    [InlineData("D32/ L50")]
    [InlineData("BT41-ER32-70")]
    [InlineData("BT40-ER33-70")]
    [InlineData("BT40-ER32")]
    [InlineData("BT40-ER32-20")] // shorter than its flange
    [InlineData("SK40-WELDON50-100")]
    public void Anything_else_is_no_holder(string text) => Assert.Null(ToolHolder.Parse(text));

    [Fact]
    public void Two_with_the_same_sizes_are_equal()
    {
        var a = ToolDefinition.FromComment(1, "D10 HOLDER D32 L50")!;
        Assert.Equal(a, ToolDefinition.FromComment(1, "D10 HOLDER D32 L50"));
        Assert.NotEqual(a, ToolDefinition.FromComment(1, "D10 HOLDER D32 L51"));
    }

    [Theory]
    [InlineData("T1 D10 FL30 SO45 HOLDER D32 L50 D50 L30")]
    [InlineData("T1 HOLDER D32 L50 D50 L30 D10 FL30 SO45")]
    public void In_a_CUTSIGHT_comment_with_its_tool(string text)
    {
        var tool = Interpreter.Run($"(CUTSIGHT {text})\nG21 T1 M6\nG1 X10 F100").Settings!.Tools[1];
        if (text.EndsWith("L30"))
            Assert.Equal((10, 30, 45), (tool.Diameter, tool.FluteLength, tool.StickOut));
        Assert.StartsWith("D32 L50 D50 L30", tool.Holder!.ToString());
    }

    [Fact]
    public void One_that_cannot_be_read_is_named()
    {
        var tp = Interpreter.Run("(CUTSIGHT T1 D10 HOLDER ER32)\nG21 T1 M6\nG1 X10 F100");
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("HOLDER D32 L50 D50 L30"));
    }

    [Fact]
    public void Is_drawn_on_top_of_the_shank()
    {
        var profile = ToolDefinition.FromComment(1, "D10 FL30 SO45 HOLDER D32 L50 D20 L30")!.Profile();
        var holder = profile.Where(p => p.Part == ToolPart.Holder).Select(p => (p.Radius, p.Z));
        Assert.Equal([(5, 45), (16, 45), (16, 95), (10, 95), (10, 125), (0, 125)], holder);
    }

    private static double DeepestHolder(string tool, string cut)
    {
        var tp = Interpreter.Run($"(CUTSIGHT STOCK X0 Y0 Z-40 X100 Y100 Z0)\n(CUTSIGHT T1 {tool})\nG21 G90 T1 M6\nG0 X50 Y-30 Z5 S1000 M3\n{cut}\nG0 Z50\nM30");
        var map = new Heightmap(StockBox.Automatic(tp)!, 200_000);
        return tp.Moves.Max(move => map.Cut(move, tp.ToolFor(move), 1).Holder);
    }

    [Theory]
    [InlineData("D10 FL20 SO25 HOLDER D9 L40", 0.0)]          // as thin as the slot: goes in
    [InlineData("D10 FL20 SO25 HOLDER D20 L40", 5.0)]         // 30 deep with 25 out
    [InlineData("D10 FL20 SO25 HOLDER D9 L3 D40 L40", 2.0)]   // the second step, 28 above the tip
    [InlineData("D10 FL20 SO35 HOLDER D40 L40", 0.0)]
    public void Its_own_steps_are_checked_against_the_stock(string tool, double depth)
    {
        // One slot, 30 mm deep in three passes.
        double found = DeepestHolder(tool, "G1 Z-10 F500\nY130\nG0 Z5\nY-30\nG1 Z-20\nY130\nG0 Z5\nY-30\nG1 Z-30\nY130");
        Assert.Equal(depth, found, 0.2);
    }

    [Theory]
    [InlineData("BT40-ER32-70", 1, "BT40-ER32-70", "D50 L43 D63 L27")]
    [InlineData("bt40-er32-70", 1, "BT40-ER32-70", "D50 L43 D63 L27")]
    [InlineData("CAT40-ER32-4", 25.4, "CAT40-ER32-101.6", "D50 L82.55 D63.5 L19.05")]
    [InlineData("HSK63A-HYDRO12-85", 1, "HSK-A63-HYDRO12-85", "D32 L46 D50 L13 D63 L26")]
    [InlineData("HSK-A63-SHRINK12-90", 1, "HSK-A63-SHRINK12-90", "D24/32 L50.825 D32 L13.175 D63 L26")]
    [InlineData("SK40-WELDON16-63", 1, "SK40-WELDON16-63", "D48 L43.9 D63.55 L19.1")]
    [InlineData("CAT40-WELDON0.75-3", 25.4, "CAT40-WELDON19.05-76.2", "D52 L57.15 D63.5 L19.05")] // as the next larger size
    [InlineData("SK50-ARBOR27-40", 1, "SK50-ARBOR27-40", "D58 L20.9 D97.5 L19.1")]
    [InlineData("BT30-SHRINK6-60", 1, "BT30-SHRINK6-60", "D21/26.981 L38 D46 L22")] // the flange cuts the cone short
    public void One_of_the_standards_by_its_name(string text, double scale, string name, string steps)
    {
        var holder = ToolHolder.Parse(text, scale)!;
        Assert.Equal((name, steps), (holder.ToString(), holder.WriteSteps(false)));
        Assert.Equal(holder.Standard!.Length, holder.Length, 1e-9);
        Assert.Equal(name, ToolHolder.Parse(name)?.ToString());
    }

    [Fact]
    public void Every_standard_one_can_be_made_written_and_read()
    {
        foreach (var taper in SpindleTaper.All)
        {
            foreach (var kind in Enum.GetValues<HolderKind>())
            {
                double before = 0;
                foreach (double size in StandardHolder.Sizes(kind))
                {
                    var holder = ToolHolder.Of(new StandardHolder(taper, kind, size, 100));
                    Assert.Equal(holder, ToolHolder.Parse(holder.ToString()));
                    Assert.All(holder.Steps, s => Assert.True(s is { Diameter: > 0, Length: > 0 } && s.UpperDiameter >= s.Diameter));
                    Assert.True(holder.Steps[0].Diameter >= before && holder.Steps[0].Diameter > (kind == HolderKind.Collet ? 0 : size));
                    before = holder.Steps[0].Diameter;
                }
                foreach (double diameter in new[] { 3.0, 6, 9.5, 16, 20, 25 })
                {
                    var usual = StandardHolder.Usual(taper, kind, diameter);
                    Assert.Equal(usual, StandardHolder.Parse(usual.Write(false)));
                    Assert.True(kind == HolderKind.Arbor || usual.Capacity >= diameter);
                }
            }
        }
    }

    [Theory]
    [InlineData("T1 D10 FL30 SH10 SO45 HOLDER BT40-ER32-70", false)]
    [InlineData("T1 D6 FL13 SH8 SO30 HOLDER HSK-A63-SHRINK8-80", false)]
    [InlineData("T1 D0.5 FL1 SO2 HOLDER CAT40-ER32-3.5", true)]
    [InlineData("T1 D0.5 FL1 SO2 HOLDER CAT40-WELDON0.5-3", true)]
    [InlineData("T1 D50 FL10 HOLDER SK40-ARBOR22-35", false)]
    [InlineData("T1 D12 FL20 SO60 HOLDER D21/27 L38 D27 L20 D63 L26", false)]
    public void Is_written_as_it_was_read(string text, bool inch)
    {
        var tool = Interpreter.Run($"(CUTSIGHT {text})\n{(inch ? "G20" : "G21")} T1 M6\nG1 X1 F10").Settings!.Tools[1];
        Assert.Equal(text, Editing.SettingsComments.For(tool, inch).Text);
    }

    [Theory]
    [InlineData("D10 HOLDER BT40-ER16-70", false)]
    [InlineData("D12 HOLDER BT40-ER16-70", true)]
    [InlineData("D12 SH10 HOLDER BT40-ER16-70", false)]
    [InlineData("D12 HOLDER BT40-WELDON16-63", false)] // its shank is that of the hole
    [InlineData("D12 SH12 HOLDER BT40-WELDON16-63", true)]
    [InlineData("D12 SH12 HOLDER BT40-HYDRO16-90", false)] // with a sleeve
    [InlineData("D80 HOLDER BT40-ARBOR27-50", false)]
    [InlineData("D80 HOLDER D50 L50", false)]
    public void A_shank_that_does_not_go_into_it_is_told(string tool, bool told)
    {
        var tp = Interpreter.Run($"(CUTSIGHT STOCK X0 Y0 Z-40 X100 Y100 Z0)\n(CUTSIGHT T1 {tool})\nG21 G90 T1 M6\nG0 X50 Y50 Z5 S1000 M3\nG1 Z-1 F100\nG0 Z50\nM30");
        Assert.Equal(told, CutCheck.Shanks(tp).Any());
    }

    [Fact]
    public void The_shank_is_that_of_the_tool_of_the_hole_or_as_the_tool_cuts()
    {
        Assert.Equal(8, ToolDefinition.FromComment(1, "D6 SH8 HOLDER BT40-ER16-70")!.EffectiveShankDiameter);
        Assert.Equal(16, ToolDefinition.FromComment(1, "D12 HOLDER BT40-WELDON16-63")!.EffectiveShankDiameter);
        Assert.Equal(12, ToolDefinition.FromComment(1, "D12 HOLDER BT40-ER32-70")!.EffectiveShankDiameter);
        Assert.Equal(8, ToolDefinition.FromComment(1, "D6 FL12 SH8 SO30")!.Profile().Where(p => p.Part == ToolPart.Shank).Max(p => p.Radius) * 2);
    }

    [Fact]
    public void A_face_mill_on_an_arbor_is_as_high_as_usual()
    {
        Assert.Equal((40, 40), (ToolDefinition.FromComment(1, "D50 HOLDER BT40-ARBOR22-50")!.EffectiveStickOut, ToolDefinition.FromComment(1, "D50 HOLDER BT40-ARBOR22-50")!.EffectiveFluteLength));
        Assert.Equal((55, 10), (ToolDefinition.FromComment(1, "D50 FL10 SO55 HOLDER BT40-ARBOR22-50")!.EffectiveStickOut, ToolDefinition.FromComment(1, "D50 FL10 SO55 HOLDER BT40-ARBOR22-50")!.EffectiveFluteLength));
    }

    private static CutResult Slot(string tool, string tilt = "")
    {
        // One slot, 30 mm deep in three passes.
        var tp = Interpreter.Run($"(CUTSIGHT STOCK X0 Y0 Z-40 X100 Y100 Z0)\n(CUTSIGHT T1 {tool})\nG21 G90 T1 M6\nG0 X50 Y-30 Z5 S1000 M3\nG1 Z-10 F500\nY130\nG0 Z5\nY-30\nG1 Z-20\nY130\nG0 Z5\nY-30\nG1 Z-30\nY130\nG0 Z50\nM30");
        var map = new Heightmap(StockBox.Automatic(tp)!, 200_000);
        return tp.Moves.Aggregate(default(CutResult), (all, move) => all.Max(map.Cut(move, tp.ToolFor(move), 1)));
    }

    [Theory]
    [InlineData("D6 FL20 SO60", 0.0)]          // as thick as the cutter: in its own slot
    [InlineData("D6 FL20 SH8 SO60", 10.0)]     // a thicker one stands on both edges of it
    [InlineData("D6 FL31 SH8 SO60", 0.0)]
    [InlineData("D20 FL9 SO60", 1.0)]          // passes of 10 with flutes of 9
    [InlineData("D20 FL9 SH12 SO60", 1.0)]     // in front of a thinner shank there is material too
    public void A_shank_of_its_own_thickness_is_checked(string tool, double depth) => Assert.Equal(depth, Slot(tool).Shank, 0.2);

    [Fact]
    public void Beside_a_thinner_shank_there_is_room()
    {
        // Along a wall 30 deep that the tool cuts 1 mm wide, with flutes of 10.
        static double Beside(string tool)
        {
            var tp = Interpreter.Run($"(CUTSIGHT STOCK X0 Y0 Z-40 X100 Y100 Z0)\n(CUTSIGHT T1 {tool})\nG21 G90 T1 M6\nG0 X-9 Y-30 Z5 S1000 M3\nG1 Z-30 F500\nY130\nG0 Z50\nM30");
            var map = new Heightmap(StockBox.Automatic(tp)!, 200_000);
            return tp.Moves.Max(move => map.Cut(move, tp.ToolFor(move), 1).Shank);
        }
        Assert.Equal(20, Beside("D20 FL10 SO60"), 0.2);
        Assert.Equal(0, Beside("D20 FL10 SH16 SO60"));
    }

    [Theory]
    [InlineData("D10 FL32 SO35 HOLDER D9/29 L20 D29 L20", 0.0)]
    [InlineData("D10 FL20 SO25 HOLDER D9/29 L20 D29 L20", 3.0)] // the cone is as wide as the slot 1 mm up, in slices of 2.5
    [InlineData("D10 FL20 SO25 HOLDER D29/9 L20 D9 L20", 5.0)]
    public void A_cone_is_checked_as_wide_as_it_is(string tool, double depth) => Assert.InRange(Slot(tool).Holder, depth, depth + 2.0);

    [Fact]
    public void A_wide_shank_meets_the_fixture()
    {
        static ToolPart? Meets(string tool)
        {
            var tp = Interpreter.Run($"(CUTSIGHT STOCK X0 Y0 Z-40 X100 Y100 Z0)\n(CUTSIGHT CLAMP X-40 Y40 Z-40 X-4 Y60 Z10)\n(CUTSIGHT T1 {tool})\nG21 G90 T1 M6\nG0 X0 Y-30 Z50 S1000 M3\nG0 Z-5\nG1 Y130 F500\nG0 Z50\nM30");
            Assert.Single(tp.Settings!.Fixture.Clamps);
            return FixtureCheck.Run(tp, tp.Settings!.Fixture.Mesh(null)!).Hits.Select(h => (ToolPart?)h.Part).FirstOrDefault();
        }
        Assert.Null(Meets("D6 FL10 SO60"));
        Assert.Equal(ToolPart.Shank, Meets("D6 FL10 SH12 SO60"));
    }
}
