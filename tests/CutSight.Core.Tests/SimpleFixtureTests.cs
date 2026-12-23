using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>A vise and clamps from a few sizes, in the program or in the viewer.</summary>
public class SimpleFixtureTests
{
    private static readonly StockBox Block = new(new Vec3(0, 0, -30), new Vec3(100, 60, 0));

    private static SimpleFixture Read(string comments, string units = "G21") => Interpreter.Run(comments + "\n" + units + "\nG0 X0 Y0 Z50").Settings!.Fixture;

    private static string Refused(string comment) =>
        Assert.Single(Interpreter.Run(comment + "\nG21\nG0 X0").Diagnostics, d => d.Severity == DiagnosticSeverity.Warning).Message;

    [Fact]
    public void The_jaws_stand_on_the_two_sides_of_the_stock()
    {
        var jaws = new Vise(false, -12, 150, 40).Jaws(Block);
        Assert.Equal([new StockBox(new Vec3(-25, -40, -30), new Vec3(125, 0, -12)), new StockBox(new Vec3(-25, 60, -30), new Vec3(125, 100, -12))], jaws);
        jaws = new Vise(true, -5, 50, 20, 10).Jaws(Block);
        Assert.Equal([new StockBox(new Vec3(-20, -15, -30), new Vec3(0, 35, -5)), new StockBox(new Vec3(100, -15, -30), new Vec3(120, 35, -5))], jaws);
        Assert.Empty(new Vise(false, -40, 150, 40).Jaws(Block)); // below the stock
    }

    [Fact]
    public void Comments_give_a_vise_and_any_number_of_clamps()
    {
        var fixture = Read("(CUTSIGHT VISE Y Z-12 W150 T40 C30)\n(CUTSIGHT CLAMP X-20 Y10 Z-20 X15 Y40 Z12)\n(cutsight clamp D20 X-10 Y25 Z0 Z30)");
        Assert.Equal(new Vise(false, -12, 150, 40, 30), fixture.Vise);
        Assert.Equal([new StockBox(new Vec3(-20, 10, -20), new Vec3(15, 40, 12)), StockBox.Cylinder(-10, 25, 20, 0, 30)], fixture.Clamps);
        Assert.True(Read("(CUTSIGHT VISE X Z-12 W150 T40)").Vise!.AlongX);
        Assert.Equal(25.4, Read("(CUTSIGHT CLAMP X0 Y0 Z0 X1 Y1 Z1)", "G20").Clamps[0].Max.X, 6);
    }

    [Theory]
    [InlineData("(CUTSIGHT VISE Z-12 W150 T40)")] // along which axis
    [InlineData("(CUTSIGHT VISE Y5 Z-12 W150 T40)")]
    [InlineData("(CUTSIGHT VISE Y Z-12 W150)")]
    [InlineData("(CUTSIGHT VISE Y Z-12 W0 T40)")]
    [InlineData("(CUTSIGHT CLAMP X-20 Y10 X15 Y40 Z12)")]
    [InlineData("(CUTSIGHT CLAMP D20 X5 Y5)")]
    public void What_is_missing_is_not_guessed(string comment) => Assert.Contains("is not read", Refused(comment));

    [Fact]
    public void The_comments_written_give_the_same_fixture_back()
    {
        var fixture = new SimpleFixture(new Vise(true, -7.5, 125, 32, 12.5), [new StockBox(new Vec3(-20, 10, -20), new Vec3(15, 40, 12.25)), StockBox.Cylinder(-10, 25, 20, 0, 30)]);
        var back = Read(string.Join("\n", fixture.Comments(Dialect.Generic, inch: false)));
        Assert.Equal(fixture.Vise, back.Vise);
        Assert.Equal(fixture.Clamps, back.Clamps);
        Assert.StartsWith("; CUTSIGHT VISE X ", fixture.Comments(Dialect.HeidenhainIso, inch: false)[0]);
    }

    [Fact]
    public void A_rapid_over_the_hole_pattern_runs_into_the_clamp_between_the_holes()
    {
        // G99 stays at Z2 between the holes; the clamp between them is 12 high.
        string Holes(string back) => $"(T1 D6 DRILL FL40 SO60)\nT1 M6\nG0 X20 Y30 Z50\n{back} G81 X20 Y30 Z-10 R2 F100\nX80\nG80\nG0 Z50";
        var fixture = new SimpleFixture(null, [new StockBox(new Vec3(45, 0, 0), new Vec3(55, 60, 12))]).Mesh(null)!;
        var hit = Assert.Single(FixtureCheck.Check(Interpreter.Run(Holes("G99")), fixture));
        Assert.Equal((4, ToolPart.Cutter), (hit.Line, hit.Part));
        Assert.InRange(hit.Depth, 9.5, 10); // less the cone of the drill
        Assert.Empty(FixtureCheck.Check(Interpreter.Run(Holes("G98")), fixture));
    }

    [Fact]
    public void A_round_clamp_is_round_and_a_vise_needs_a_stock()
    {
        var bolt = new SimpleFixture(null, [StockBox.Cylinder(0, 0, 20, 0, 10)]).Mesh(null)!;
        FixtureHit? At(double x, double y) => FixtureCheck.Check(Interpreter.Run($"(T1 D2 FLAT FL30 SO40)\nT1 M6\nG0 X{x} Y{y} Z50\nZ5\nZ50"), bolt).FirstOrDefault();
        Assert.NotNull(At(9, 0));
        Assert.NotNull(At(6, 6));
        Assert.Null(At(8.5, 8.5)); // the corner of its square

        var vise = new SimpleFixture(new Vise(false, -12, 150, 40), []);
        Assert.Null(vise.Mesh(null));
        Assert.Equal(24, vise.Mesh(Block)!.Triangles.Count);
        Assert.Equal(24 + bolt.Triangles.Count, vise.Mesh(Block, bolt)!.Triangles.Count);
    }
}
