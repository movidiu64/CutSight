using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

public class ToolDefinitionTests
{
    [Theory]
    [InlineData("D10 FLAT END MILL", ToolShape.Flat, 10, 0, 0, 0)]
    [InlineData("D=6. CR=0.5 - bull nose end mill", ToolShape.Bull, 6, 0.5, 0, 0)]
    [InlineData("BALL D8 FL20 SO45", ToolShape.Ball, 8, 0, 20, 45)]
    [InlineData("D=10. CR=0. - ZMIN=-5. - flat end mill", ToolShape.Flat, 10, 0, 0, 0)]
    [InlineData("BULL D12 RADIUS 1", ToolShape.Bull, 12, 1, 0, 0)]
    [InlineData("DRILL D6.8", ToolShape.Drill, 6.8, 0, 0, 0)]
    [InlineData("Ø16 FREZA SFERICA", ToolShape.Ball, 16, 0, 0, 0)]
    public void Reads_cam_comments(string comment, ToolShape shape, double diameter, double cornerRadius, double flute, double stickOut)
    {
        var tool = ToolDefinition.FromComment(1, comment);
        Assert.NotNull(tool);
        Assert.Equal(shape, tool.Shape);
        Assert.Equal(diameter, tool.Diameter, 9);
        Assert.Equal(cornerRadius, tool.CornerRadius, 9);
        Assert.Equal(flute, tool.FluteLength, 9);
        Assert.Equal(stickOut, tool.StickOut, 9);
    }

    [Fact]
    public void Comment_without_a_diameter_is_not_a_tool()
    {
        Assert.Null(ToolDefinition.FromComment(1, "ROUGHING PASS"));
    }

    [Theory]
    [InlineData(ToolShape.Flat)]
    [InlineData(ToolShape.Ball)]
    [InlineData(ToolShape.Bull)]
    [InlineData(ToolShape.Drill)]
    public void Profile_starts_at_the_tip_and_reaches_the_diameter(ToolShape shape)
    {
        var tool = new ToolDefinition(1, shape, 10, CornerRadius: 2);
        var profile = tool.Profile();

        Assert.Equal(0, profile[0].Radius);
        Assert.Equal(0, profile[0].Z);
        Assert.Contains(profile, p => p.Part == ToolPart.Cutter && Math.Abs(p.Radius - 5) < 1e-9);
        Assert.Contains(profile, p => p.Part == ToolPart.Holder);
        // The cutter never goes below the tip and never wider than its radius.
        Assert.All(profile.Where(p => p.Part == ToolPart.Cutter), p =>
        {
            Assert.InRange(p.Z, -1e-9, tool.EffectiveFluteLength + 1e-9);
            Assert.InRange(p.Radius, -1e-9, 5 + 1e-9);
        });
    }

    [Fact]
    public void Ball_profile_follows_the_sphere()
    {
        var profile = new ToolDefinition(1, ToolShape.Ball, 10).Profile();
        foreach (var p in profile.Where(p => p.Part == ToolPart.Cutter && p.Z <= 5 + 1e-9))
            Assert.Equal(5, Math.Sqrt(p.Radius * p.Radius + (p.Z - 5) * (p.Z - 5)), 9);
    }

    [Fact]
    public void Interpreter_keeps_the_tools_of_the_program()
    {
        var tp = Interpreter.Run("(T2 D=6. CR=0.5 - bull nose end mill)\nT1 M6 (D10 FLAT END MILL)\nG1 X10 F100");
        Assert.Equal(ToolShape.Flat, tp.Tools[1].Shape);
        Assert.Equal(6, tp.Tools[2].Diameter, 9);
        Assert.Equal(1, tp.ToolFor(tp.Moves[0]).Number);
    }

    [Fact]
    public void The_program_says_its_tools_and_the_tool_table_completes_them()
    {
        static InterpreterOptions Table(ToolDefinition tool) => new() { Tools = new Dictionary<int, ToolDefinition> { [1] = tool } };
        static Toolpath Cut(string comment, ToolDefinition table) => Interpreter.Run($"T1 M6 {comment}\nG1 X10 F100", Table(table));

        // Another tool of the table, from another job: only a message.
        var other = Cut("(D10 FLAT END MILL)", new(1, ToolShape.Ball, 12, FluteLength: 26));
        Assert.Equal((ToolShape.Flat, 10.0, 0.0), (other.Tools[1].Shape, other.Tools[1].Diameter, other.Tools[1].FluteLength));
        Assert.Single(other.Diagnostics, d => d.Message.Contains("in the tool table; the one of the program is used"));

        // The same tool: what the comment leaves out comes from the table, what it says stays.
        var same = Cut("(D10 END MILL FL20)", new(1, ToolShape.Bull, 10, 1, FluteLength: 26, StickOut: 45) { ShankDiameter = 12 });
        Assert.Equal(new ToolDefinition(1, ToolShape.Bull, 10, 1, 20, 45, "D10 END MILL FL20") { ShankDiameter = 12 }, same.Tools[1]);
        Assert.DoesNotContain(same.Diagnostics, d => d.Message.Contains("tool table"));
        Assert.Equal(ToolShape.Drill, Cut("(D10)", new(1, ToolShape.Drill, 10)).Tools[1].Shape);
        Assert.Equal(ToolShape.Flat, Cut("(D10 END MILL)", new(1, ToolShape.Drill, 10)).Tools[1].Shape);

        // A program that says nothing takes the tool of the table.
        var silent = Cut("", new(1, ToolShape.Ball, 12));
        Assert.Equal((ToolShape.Ball, 12.0), (silent.Tools[1].Shape, silent.Tools[1].Diameter));
        Assert.Empty(silent.SaidTools);
    }

    [Fact]
    public void The_cutter_radius_is_that_of_the_tool_in_the_program()
    {
        var table = new InterpreterOptions { Tools = new Dictionary<int, ToolDefinition> { [1] = new(1, ToolShape.Flat, 12) } };
        const string pocket = "G0 X0 Y0\nG41 D1 G1 X10 F200\nG1 Y10\nG3 X4 Y16 R6\nG1 X-10\nG40 G1 X-10 Y0";
        var said = Interpreter.Run("(T1 D10 END MILL)\nT1 M6\n" + pocket, table);
        Assert.DoesNotContain(said.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(said.Diagnostics, d => d.Message.StartsWith("Cutter radius 5 for T1 taken from the tool comment"));
        Assert.Contains(Interpreter.Run("T1 M6\n" + pocket, table).Diagnostics, d => d.Message.StartsWith("Cutter radius 6 for T1 taken from the tool table"));
        // One set by hand for this program wins over what it says.
        var set = Interpreter.Run("(T1 D10 END MILL)\nT1 M6\n" + pocket, table with { SetTools = new HashSet<int> { 1 } });
        Assert.Equal(12, set.Tools[1].Diameter);
        Assert.Contains(set.Diagnostics, d => d.Message.StartsWith("Cutter radius 6 for T1 taken from the tool set in the viewer"));
        // A CUTSIGHT comment wins over all.
        Assert.Equal(8, Interpreter.Run("(CUTSIGHT T1 D8)\n(T1 D10 END MILL)\nT1 M6\n" + pocket, table).Tools[1].Diameter);
    }

    [Fact]
    public void Unknown_tool_gets_an_assumed_flat_end_mill()
    {
        var tp = Interpreter.Run("T7 M6\nG1 X10 F100");
        var tool = tp.ToolFor(tp.Moves[0]);
        Assert.Equal(7, tool.Number);
        Assert.Equal(ToolShape.Flat, tool.Shape);
        Assert.True(tool.Diameter > 0);
    }
}

public class ToolpathTimelineTests
{
    [Fact]
    public void Time_follows_feed_and_rapid_rate()
    {
        var tp = Interpreter.Run("G0 X10\nG1 X20 F100");
        var timeline = new ToolpathTimeline(tp, rapidFeedRate: 10_000);

        // 10 mm rapid at 10 000 mm/min = 0.06 s, then 10 mm at 100 mm/min = 6 s.
        Assert.Equal(6.06, timeline.TotalSeconds, 9);
        Assert.Equal(0.06, timeline.StartOf(1), 9);
    }

    [Fact]
    public void Locate_finds_the_move_and_the_point()
    {
        var tp = Interpreter.Run("G0 X10\nG1 X20 F100");
        var timeline = new ToolpathTimeline(tp, rapidFeedRate: 10_000);

        var mid = timeline.Locate(0.06 + 3);
        Assert.Equal(1, mid.MoveIndex);
        Assert.Equal(0.5, mid.Fraction, 9);
        Assert.True(mid.Position.ApproximatelyEquals(new Vec3(15, 0, 0), 1e-9));

        Assert.Equal(0, timeline.Locate(-1).MoveIndex);
        var end = timeline.Locate(1000);
        Assert.Equal(1, end.MoveIndex);
        Assert.True(end.Position.ApproximatelyEquals(new Vec3(20, 0, 0), 1e-9));
    }

    [Fact]
    public void Arcs_are_followed_along_the_circle()
    {
        var tp = Interpreter.Run("G0 X10 Y0\nG3 X-10 Y0 I-10 J0 F600");
        var timeline = new ToolpathTimeline(tp);
        var arc = tp.Moves[1];
        double halfway = timeline.StartOf(1) + (timeline.TotalSeconds - timeline.StartOf(1)) / 2;

        var p = timeline.Locate(halfway);
        Assert.Equal(1, p.MoveIndex);
        Assert.True(p.Position.ApproximatelyEquals(new Vec3(0, 10, 0), 1e-6), $"got {p.Position}");
        Assert.Equal(arc.Length / 600 * 60, timeline.TotalSeconds - timeline.StartOf(1), 9);
    }

    [Fact]
    public void Empty_program_has_no_time()
    {
        var timeline = new ToolpathTimeline(Toolpath.Empty);
        Assert.Equal(0, timeline.TotalSeconds);
        Assert.Equal(-1, timeline.Locate(1).MoveIndex);
    }
}

public class DrillPointTests
{
    [Theory]
    [InlineData("D6 SPOT DRILL", 90)]
    [InlineData("D3.15 CENTER DRILL", 90)]
    [InlineData("D8 DRILL 135DEG", 135)]
    [InlineData("D8 BURGHIU 140°", 140)]
    [InlineData("D5 DRILL", 118)]
    public void Point_angle_from_the_comment(string comment, double angle)
    {
        var tool = ToolDefinition.FromComment(1, comment)!;
        Assert.Equal(ToolShape.Drill, tool.Shape);
        Assert.Equal(angle, tool.EffectivePointAngle, 9);
    }

    [Fact]
    public void End_mill_has_no_point()
    {
        var tool = ToolDefinition.FromComment(1, "D10 FLAT END MILL")!;
        Assert.Equal(ToolShape.Flat, tool.Shape);
        Assert.Equal(0, tool.PointLength, 9);
    }

    [Fact]
    public void Spot_drill_cone_is_as_high_as_its_radius()
    {
        var tool = ToolDefinition.FromComment(1, "D6 SPOT DRILL")!;
        Assert.Equal(3, tool.PointLength, 9);
        Assert.Equal(3, tool.Profile()[1].Z, 9);
    }
}
