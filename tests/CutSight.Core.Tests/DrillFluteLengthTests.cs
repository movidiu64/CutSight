using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Flute lengths assumed when neither the comment nor the tool table gives one.</summary>
public class DrillFluteLengthTests
{
    [Theory]
    [InlineData("DRILL D6", 57)] // DIN 338
    [InlineData("DRILL D7", 66)] // between Ø6 and Ø8
    [InlineData("BURGHIU D25", 160)] // DIN 345
    [InlineData("DRILL D100", 250)] // past the table: 2.5 D is longer
    [InlineData("DRILL D6 FL20", 20)] // given
    [InlineData("DRILL D10 140°", 87)]
    [InlineData("SPOT DRILL D10", 25)]
    [InlineData("SPOT DRILL D10 120°", 25)]
    [InlineData("COUNTERSINK D10", 25)]
    [InlineData("FLAT END MILL D10", 25)]
    public void Assumed_flute_length(string comment, double flutes)
    {
        var tool = ToolDefinition.FromComment(1, comment)!;
        Assert.Equal(flutes, tool.EffectiveFluteLength, 6);
        Assert.True(tool.EffectiveStickOut > flutes);
    }

    [Theory]
    [InlineData(-30, false)] // an ordinary hole
    [InlineData(-65, true)] // deeper than the flutes
    public void Only_a_hole_deeper_than_the_flutes_rubs_the_shank(int depth, bool rubs)
    {
        var tp = Interpreter.Run($"G90 G21\nT1 M6 (DRILL D6)\nG0 X20 Y20 Z5\nG1 Z{depth} F100\nG0 Z5\nM30");
        var (_, hits) = MaterialSimulation.RunAll(tp, new StockBox(new Vec3(0, 0, -70), new Vec3(40, 40, 0)), 400);
        Assert.Equal(rubs, hits.Any(c => c.Kind == CollisionKind.Shank));
    }
}
