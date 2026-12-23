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
    public void Is_read_step_by_step(string text, double scale, string expected) =>
        Assert.Equal(expected, ToolHolder.Parse(text, scale)?.ToString());

    [Theory]
    [InlineData("")]
    [InlineData("D32")]
    [InlineData("L50 D32")]
    [InlineData("D0 L50")]
    [InlineData("D32 L50 ER32")]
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
}
