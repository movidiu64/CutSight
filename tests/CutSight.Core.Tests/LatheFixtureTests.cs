using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>The chuck, the tailstock and the shanks of the tools of a lathe: read from comments, and what runs into them.</summary>
public class LatheFixtureTests
{
    private const string Outside = "T0101\nG97 S1000 M3\n";

    private static Toolpath Read(string program, Dialect? dialect = null) =>
        Interpreter.Run(program, new InterpreterOptions { Dialect = dialect ?? Dialect.FanucLathe });

    private static FixtureRun Check(string program, Dialect? dialect = null)
    {
        var path = Read(program, dialect);
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return LatheFixtureCheck.Run(path, path.Settings!.Fixture, path.Settings.Stock);
    }

    private static TurnedRun Cut(string program)
    {
        var path = Read(program);
        return TurnedSimulation.Run(path, path.Settings!.Stock!);
    }

    [Theory]
    [InlineData("CHUCK D160 Z-70")]
    [InlineData("CHUCK D160 Z-70 L30")]
    [InlineData("CHUCK D160 Z-70 L30 J110")]
    [InlineData("CHUCK D163.5 Z-70 L28 J96 W72.5")]
    [InlineData("TAILSTOCK D60 Z0 L35")]
    public void They_are_read_from_a_comment_and_written_back(string setting)
    {
        var fixture = Read($"(CUTSIGHT {setting})\nT0101\nG0 X60. Z5.\n").Settings!.Fixture;
        Assert.Equal(setting, Assert.Single(SettingsComments.For(fixture, inch: false)).Text);
        Assert.NotNull(fixture.Mesh(null));
        Assert.NotEmpty(fixture.Describe(inch: false));
    }

    [Theory]
    [InlineData("CHUCK D160", true)]
    [InlineData("CHUCK D160 Z-70 J110", true)] // jaws of their own, and no length for them
    [InlineData("TAILSTOCK Z0 D60", true)]
    [InlineData("VISE Y Z-12 W150 T40", true)]
    [InlineData("CLAMP D20 X-10 Y25 Z0 Z30", true)]
    [InlineData("CHUCK D160 Z-70", false)]
    public void What_the_machine_does_not_have_is_refused(string setting, bool lathe)
    {
        var path = Read($"(CUTSIGHT {setting})\nT1\nG0 X60. Z5.\n", lathe ? Dialect.FanucLathe : Dialect.Fanuc);
        Assert.True(path.Settings is null || path.Settings.Fixture.IsEmpty);
        Assert.Contains(path.Diagnostics, d => d.Line == 0 && d.Severity == DiagnosticSeverity.Warning);
    }

    [Fact]
    public void An_insert_that_goes_on_into_the_jaws_is_told()
    {
        const string head = "(CUTSIGHT STOCK D50 Z-100 Z0)\n(CUTSIGHT CHUCK D160 Z-60 L30 J120)\n(T0101 CNMG120408)\n" + Outside + "G0 X40. Z2.\n";
        Assert.Empty(Check(head + "G1 Z-55. F0.2\nX54.\n").Hits);
        var run = Check(head + "G1 Z-70. F0.2\nX54.\n");
        Assert.Equal((6, ToolPart.Cutter), (run.Hits[0].Line, run.Hits[0].Part));
        Assert.InRange(run.Hits[0].Depth, 5, 10.1);
        var contact = run.Contacts[0];
        Assert.InRange(contact.From, 0.8, 0.88); // 62 of the 72 mm are clear
        Assert.Equal(1, contact.To);
        Assert.NotEmpty(run.Struck);
    }

    [Fact]
    public void A_drill_through_the_part_is_clear_of_the_chuck()
    {
        Assert.Empty(Check("(CUTSIGHT STOCK D50 Z-60 Z0)\n(CUTSIGHT CHUCK D160 Z-30)\n(T0303 D10 DRILL SO90)\nT0303\nG97 S800 M3\nG0 X0 Z5.\nG1 Z-66. F0.1\nG0 Z5.\n").Hits);
    }

    [Fact]
    public void The_tailstock_is_in_the_way_until_it_is_sent_back()
    {
        const string head = "(CUTSIGHT TAILSTOCK Z0 D60 L35)\n(CUTSIGHT STOCK D50 Z-100 Z0)\n(T1 CNMG120408)\n", face = "T101\nG97 S1000 M3\nG0 X54. Z0.\nG1 X-1. F0.2\nG0 X54.\n";
        Assert.NotEmpty(Check(head + face, Dialect.HaasLathe).Hits);
        Assert.Empty(Check(head + "M22\n" + face, Dialect.HaasLathe).Hits);
        Assert.NotEmpty(Check(head + "M22\nM21\n" + face, Dialect.HaasLathe).Hits);
    }

    [Fact]
    public void Rapids_that_may_not_be_straight_are_checked_on_the_other_way_too()
    {
        // Straight it passes over the edge of the chuck; with both axes at the same speed Z arrives first, and that way is nearer to it.
        var run = Check("(CUTSIGHT STOCK D50 Z-100 Z0)\n(CUTSIGHT CHUCK D160 Z-60)\n(T0101 CNMG120408)\n" + Outside + "G0 X20. Z0.\nX260. Z-80.\n");
        Assert.Contains(run.Hits, h => h.IfEachAxis);
        Assert.DoesNotContain(run.Hits, h => !h.IfEachAxis);
    }

    [Theory]
    [InlineData("SH12", false)]
    [InlineData("SH20", true)] // needs a hole of about 25 mm
    [InlineData("", false)] // not known: not checked
    public void A_boring_bar_needs_its_room_in_the_hole(string shank, bool hits)
    {
        var run = Cut($"(CUTSIGHT STOCK D50 B18 Z-60 Z0)\n(CUTSIGHT T2 ID CCMT060204 {shank})\nT0202\nG97 S1000 M3\nG0 X20. Z2.\nG1 Z-40. F0.1\nX17.\nG0 Z2.\n");
        Assert.Equal(hits, run.Collisions.Any(c => c.Kind == CollisionKind.Shank));
    }

    [Theory]
    [InlineData(60, false)]
    [InlineData(30, true)]
    public void A_boring_bar_is_as_long_as_it_stands_out(double stickOut, bool hits)
    {
        var run = Cut($"(CUTSIGHT STOCK D50 B18 Z-60 Z0)\n(CUTSIGHT T2 ID CCMT060204 SH12 SO{stickOut})\nT0202\nG97 S1000 M3\nG0 X20. Z2.\nG1 Z-40. F0.1\nX17.\nG0 Z2.\n");
        Assert.Equal(hits, run.Collisions.Any(c => c.Kind == CollisionKind.Holder));
    }

    [Theory]
    [InlineData(12, false)]
    [InlineData(6, true)]
    public void A_groove_deeper_than_its_blade_is_told(double reach, bool hits)
    {
        var run = Cut($"(CUTSIGHT STOCK D50 Z-60 Z0)\n(CUTSIGHT T3 GROOVE W3 SH20 SO{reach})\nT0303\nG97 S1000 M3\nG0 X54. Z-20.\nG1 X30. F0.1\nG0 X54.\n");
        Assert.Equal(hits, run.Collisions.Any(c => c.Kind == CollisionKind.Shank));
    }

    [Fact]
    public void The_sizes_of_a_shank_are_written_back()
    {
        var tool = Read("(CUTSIGHT T2 ID CCMT060204 SH12 SO40)\nT0202\nG0 X60. Z5.\n").Tools[2];
        Assert.Equal((12.0, 40.0), (tool.Turning!.Shank, tool.Turning.StickOut));
        Assert.Equal("T2 CCMT060204 ID SH12 SO40", SettingsComments.For(tool, inch: false).Text);
        Assert.Equal(25, Read("(T0101 PCLNL SHANK 25X25 CNMG120408)\nT0101\nG0 X60. Z5.\n").Tools[1].Turning!.Shank);
    }
}
