using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>A tool that leans is checked as wide as it is at each height: a nut ends where the thinner body over it begins, and a cone is a cone.</summary>
public class HolderOutlineTests
{
    private static (IReadOnlyList<FixtureHit> Fixture, IReadOnlyList<Collision> Stock) Lean(string tool, string clamp, string moves, string stock = "X0 Y5 Z-40 X100 Y80 Z0")
    {
        var (dialect, machine) = ControlCatalog.All["fanuc"];
        var path = Interpreter.Run($"(CUTSIGHT STOCK {stock})\n{(clamp == "" ? "" : $"(CUTSIGHT CLAMP {clamp})\n")}(CUTSIGHT T1 {tool})\nG90 G17 G40\nT1 M6\nG0 Z150.\nG0 X150. Y-100.\nG68.2 X0 Y0 Z0 I0 J90. K0\nG53.1\n{moves}\nG0 Z200.\nG69\nM30\n",
            new InterpreterOptions { Dialect = dialect, Machine = machine });
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var block = StockBox.Automatic(path)!;
        return (FixtureCheck.Run(path, path.Settings?.Fixture ?? SimpleFixture.None, block).Hits, MaterialSimulation.Run(path, block, 300).Collisions);
    }

    // The tool lies along Y, with its tip at Y-10 and its axis at this height. It goes by under something that reaches down to Z-5.
    private static string Past(double height) => FormattableString.Invariant($"G0 X150. Y{height}\nG0 Z10.\nG1 X20. F500\nG0 X150.");

    [Theory]
    [InlineData("HOLDER D63 L15 D30 L100", -35, false)] // the nut would reach into it, but it ends at Y-55; the body reaches up to Z-20
    [InlineData("HOLDER D63 L15 D30 L100", -19, true)]
    [InlineData("HOLDER D63/30 L15 D30 L100", -35, false)]
    [InlineData("HOLDER D63 L60 D30 L100", -35, true)]
    public void Over_its_nut_a_holder_is_as_thin_as_its_body(string holder, double height, bool told) =>
        Assert.Equal(told, Lean($"D6 FL20 SO30 {holder}", "X0 Y-90 Z-5 X30 Y-70 Z5", Past(height), "X0 Y0 Z-40 X100 Y80 Z0").Fixture.Any(h => h.Part == ToolPart.Holder));

    [Theory]
    [InlineData("HOLDER D16/57 L40", 7, false)] // 13 mm from the axis, where the cone has 12.6
    [InlineData("HOLDER D16/57 L40", 7.35, false)]
    [InlineData("HOLDER D16/57 L40", 7.6, true)]
    [InlineData("HOLDER D57/16 L40", 7, true)]
    public void A_cone_is_as_wide_as_it_is_at_each_height(string holder, double top, bool told)
    {
        var hits = Lean($"D10 FL30 SO30 {holder}", FormattableString.Invariant($"X0 Y-41 Z-40 X30 Y-30 Z{top}"), "G0 X150. Y20.\nG0 Z0.\nG0 X20.\nG0 X150.").Fixture;
        Assert.Equal(told, hits.Any(h => h.Part == ToolPart.Holder));
    }

    [Theory]
    [InlineData("HOLDER D63 L15 D30 L100", "X0 Y-90 Z-5 X30 Y-70 Z5", -35, false)]
    [InlineData("HOLDER D63 L15 D30 L100", "X0 Y-90 Z-5 X30 Y-70 Z5", -19, true)]
    [InlineData("HOLDER D16/57 L40", "X0 Y-68 Z-5 X30 Y-60 Z5", -28, false)] // a radius of 22.35 at the end of the part
    [InlineData("HOLDER D16/57 L40", "X0 Y-68 Z-5 X30 Y-60 Z5", -27.45, false)]
    [InlineData("HOLDER D16/57 L40", "X0 Y-68 Z-5 X30 Y-60 Z5", -27.1, true)]
    public void In_the_stock_too(string holder, string stock, double height, bool told)
    {
        var hits = Lean($"D6 FL20 SO30 {holder}", "", Past(height), stock).Stock;
        Assert.Equal(told, hits.Any(h => h.Kind == CollisionKind.Holder));
    }

    /// <summary>A collar on the neck of a T-slot cutter, in the room that a cutter of its size has made, with its thin neck in the slot over it.</summary>
    [Theory]
    [InlineData("D16 L2 D6 L28", false)]
    [InlineData("D16 L9 D6 L21", true)]
    [InlineData("D14/16 L2 D6 L28", false)]
    [InlineData("D6 L0.5 D12 L2 D6 L27.5", false)]
    [InlineData("D6 L12 D12 L2 D6 L16", true)]
    public void A_collar_on_a_neck_ends_where_it_ends(string neck, bool told)
    {
        var (dialect, machine) = ControlCatalog.All["linuxcnc"];
        var path = Interpreter.Run("(CUTSIGHT STOCK X0 Y0 Z-60 X100 Y80 Z0)\n(CUTSIGHT T1 D10 FL20 SO20)\n(CUTSIGHT T2 FORM D20 L5 D6 L30 D20 L40 FL5 SO35)\n"
            + $"(CUTSIGHT T3 FORM D20 L5 {neck} FL5 SO35)\nG90 G17\nT1 M6\nG0 X-20 Y40\nG0 Z50\nG0 Z-18\nG1 X120 F500\nG0 Z50\nT2 M6\nG0 X-30 Y40\nG0 Z-20\nG1 X130 F500\nG0 Z-17\nG1 X-30\nG0 Z50\n"
            + "T3 M6\nG0 X-30 Y40\nG0 Z-20\nG1 X130 F500\nG0 Z50\nM30\n", new InterpreterOptions { Dialect = dialect, Machine = machine });
        var hits = MaterialSimulation.Run(path, StockBox.Automatic(path)!, 400).Collisions;
        Assert.Equal(told ? [CollisionKind.Shank] : [], hits.Select(h => h.Kind).Distinct());
    }

    /// <summary>The same beside a clamp, where such a cutter leans.</summary>
    [Theory]
    [InlineData("FORM D40 L10 D10 L50 FL10 SO60 HOLDER D20 L60", false)]
    [InlineData("D40 FL10 SH10 SO60 HOLDER D20 L60", false)]
    [InlineData("FORM D40 L50 D10 L10 FL10 SO60 HOLDER D20 L60", true)]
    [InlineData("D40 FL10 SO60 HOLDER D20 L60", true)]
    public void Behind_a_wide_cutter_there_is_room(string tool, bool told) =>
        Assert.Equal(told, Lean(tool, "X0 Y-60 Z-5 X30 Y-40 Z5", Past(-20), "X0 Y0 Z-40 X100 Y80 Z0").Fixture.Count > 0);
}
