using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Rapids over what an arc in another plane has cut, and slanting ones of tools with a shape of their own.</summary>
public class RapidOverACutTests
{
    private static IReadOnlyList<Collision> Hits(string tools, string moves)
    {
        var (dialect, machine) = ControlCatalog.All["linuxcnc"];
        var path = Interpreter.Run($"(CUTSIGHT STOCK X0 Y0 Z-40 X100 Y80 Z0)\n{tools}\nG21 G90 G17\nT1 M6\nG0 Z50\n{moves}\nG0 Z50\nM30\n", new InterpreterOptions { Dialect = dialect, Machine = machine });
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return MaterialSimulation.Run(path, StockBox.Automatic(path)!, 400).Collisions;
    }

    [Theory]
    [InlineData("G0 X20 Y40\nG0 Z2\nG1 Z0 F200\nG18 G2 X60 Z0 I20 K0\nG17\nG0 Z5\nG0 X40", -19.9, -20.5)]
    [InlineData("G0 X40 Y20\nG0 Z2\nG1 Z0 F200\nG19 G3 Y60 Z0 J20 K0\nG17\nG0 Z5\nG0 Y40", -19.9, -20.5)]
    public void A_hollow_that_an_arc_has_cut_is_open_down_to_its_middle(string cut, double clear, double deep)
    {
        Assert.Empty(Hits("(CUTSIGHT T1 BALL D10 FL30 SO50)", FormattableString.Invariant($"{cut}\nG0 Z{clear}")));
        Assert.Equal(CollisionKind.Rapid, Assert.Single(Hits("(CUTSIGHT T1 BALL D10 FL30 SO50)", FormattableString.Invariant($"{cut}\nG0 Z{deep}"))).Kind);
    }

    /// <summary>The tool comes over the edge of a pocket 10 deep and goes down in it, clear all the way, or a little too early.</summary>
    [Theory]
    [InlineData("FORM D6/16 L5 D16 L10 D12 L40 SO50", 45, false)]
    [InlineData("FORM D6/16 L5 D16 L10 D12 L40 SO50", 62.5, true)]
    [InlineData("FORM D0/16 L8 R8 D16 L10 D12 L40 SO50", 45, false)]
    [InlineData("FORM D0/16 L8 R8 D16 L10 D12 L40 SO50", 62.5, true)]
    [InlineData("FORM D16 L10 D12 L40 SO50", 45, false)]
    [InlineData("FORM D16 L3 D8 L40 FL3 SO40", 45, false)]
    [InlineData("FORM D16 L3 D8 L40 FL3 SO40", 62.5, true)]
    public void A_slanting_rapid_of_a_custom_tool_is_as_high_as_it_is(string tool, double x, bool told)
    {
        string tools = $"(CUTSIGHT T1 D40 FL30 SO50)\n(CUTSIGHT T2 {tool})";
        string moves = FormattableString.Invariant($"G0 X50 Y40\nG1 Z-10 F200\nG0 Z50\nT2 M6\nG0 X10 Y40\nG0 X{x} Z-8");
        Assert.Equal(told, Hits(tools, moves).Any());
    }

    /// <summary>What such a tool has cut on a slope stands as it was left: no lower.</summary>
    [Fact]
    public void A_slope_cut_by_a_custom_tool_is_no_deeper_than_it_went()
    {
        string tools = "(CUTSIGHT T1 FORM D16 L30 D12 L10 SO40)\n(CUTSIGHT T2 D0.6 FL20 SO40 HOLDER D3 L30)";
        string At(double z) => FormattableString.Invariant($"G0 X20 Y40\nG0 Z0\nG1 X80 Z-15 F200\nG0 Z50\nT2 M6\nG0 X50.05 Y40.03\nG0 Z{z}");
        // Under the edge of the tool behind, which was 2 mm higher there than its end at the other side.
        Assert.Empty(Hits(tools, At(-9.3)));
        Assert.Contains(Hits(tools, At(-9.9)), h => h.Kind == CollisionKind.Rapid);
    }
}
