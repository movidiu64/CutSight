using CutSight.Core.Analysis;
using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>The panel on the right: what an operation does, and what there is to do next.</summary>
public class NextStepTests
{
    private static string Milling(string tool = "", string line = "G01 X50 F400") => $"""
        G21 G90
        {tool}
        T1 M06
        M03 S3000
        G00 X-10 Y0
        G43 H1 Z5
        G01 Z-3 F150
        {line}
        G00 Z50
        M30
        """;

    private static List<NextStep> Steps(string program, CheckInput? input = null)
    {
        var path = Interpreter.Run(program);
        return [.. NextStep.Find(path, input ?? new() { StockEstimated = true }, path.Diagnostics)];
    }

    private static Dictionary<string, Fact> Cut(string program)
    {
        var path = Interpreter.Run(program);
        return OperationFacts.Find(path, path.Operations[0]).Cut.ToDictionary(f => f.Name.English);
    }

    [Fact]
    public void An_error_comes_first_and_running_last()
    {
        var steps = Steps(Milling(line: "G01 X50 Y[1/0] F400"));
        Assert.Equal(StepKind.Error, steps[0].Kind);
        Assert.Equal(7, steps[0].Line);
        Assert.Equal([StepKind.Error, StepKind.Tool, StepKind.Stock, StepKind.Fixture, StepKind.Machine, StepKind.Run], steps.Select(s => s.Kind));
        Assert.Equal(1, steps[1].Tool);
    }

    [Fact]
    public void What_is_given_is_not_asked_for()
    {
        var steps = Steps("(CUTSIGHT MACHINE HAAS VF-2)\n" + Milling("(CUTSIGHT T1 D10 FL30 SO45)"), new() { FixtureChosen = true });
        Assert.DoesNotContain(steps, s => s.Kind is StepKind.Tool or StepKind.Stock or StepKind.Fixture or StepKind.ToolSize);
        Assert.Equal(StepKind.Run, steps[^1].Kind);
    }

    [Fact]
    public void A_tool_without_its_length_is_asked_for_its_size()
    {
        var step = Assert.Single(Steps(Milling("(CUTSIGHT T1 D10)")), s => s.Kind is StepKind.ToolSize or StepKind.Tool);
        Assert.Equal((StepKind.ToolSize, 1), (step.Kind, step.Tool));
    }

    [Fact]
    public void A_wire_needs_no_stock_clamps_or_tool_sizes()
    {
        var steps = Steps(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", "wire-sodick-punch-die.nc")));
        Assert.DoesNotContain(steps, s => s.Kind is StepKind.Tool or StepKind.Stock or StepKind.Fixture or StepKind.ToolSize);
    }

    [Fact]
    public void An_empty_document_has_no_steps() => Assert.Empty(Steps(""));

    [Fact]
    public void An_operation_tells_its_speed_feeds_and_depth()
    {
        var facts = Cut(Milling());
        Assert.Equal("S3000 rpm", facts["Speed"].Value.English);
        Assert.Equal("F150–400 mm/min", facts["Feed"].Value.English);
        Assert.Equal("Z-3", facts["Lowest Z"].Value.English);
    }

    [Fact]
    public void An_inch_program_has_its_own_units()
    {
        var facts = Cut("G20 G90\nT1 M06\nM03 S3000\nG00 X0 Y0 Z0.2\nG01 Z-0.125 F10\nX2\nM30");
        Assert.Equal("F10 in/min", facts["Feed"].Value.English);
        Assert.Equal("Z-0.125", facts["Lowest Z"].Value.English);
    }

    [Fact]
    public void Turning_with_G96_without_a_limit_says_so()
    {
        var path = Interpreter.Run("(CUTSIGHT T1 CNMG120408)\nG21\nT0101\nG96 S200 M03\nG00 X52 Z2\nG01 X40 F0.2\nZ-20\nX54\nM30", new() { Dialect = Dialect.FanucLathe });
        var facts = OperationFacts.Find(path, path.Operations[0]);
        var cut = facts.Cut.ToDictionary(f => f.Name.English);
        Assert.Equal("G96 S200 m/min", cut["Speed"].Value.English);
        Assert.True(cut["At most"].Assumed);
        Assert.Equal("F0.2 mm/turn", cut["Feed"].Value.English);
        Assert.Equal("Z-20", cut["Furthest Z"].Value.English);
        Assert.Equal([ToolSize.Shank], OperationFacts.Missing(OperationFacts.ToolOf(path, path.Operations[0])!));
    }

    [Fact]
    public void A_size_that_is_filled_in_is_no_longer_missing()
    {
        var path = Interpreter.Run(Milling("(CUTSIGHT T1 D10)"));
        var tool = OperationFacts.ToolOf(path, path.Operations[0])!;
        Assert.Equal([ToolSize.Flutes, ToolSize.StickOut], OperationFacts.Missing(tool));
        tool = OperationFacts.With(OperationFacts.With(tool, ToolSize.Flutes, 25), ToolSize.StickOut, 40);
        Assert.Empty(OperationFacts.Missing(tool));
        Assert.Equal((25.0, 40.0), (tool.FluteLength, tool.StickOut));
    }
}
