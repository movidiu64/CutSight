using CutSight.Core.GCode;
using CutSight.Core.Languages;
using CutSight.Core.Machines;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Analysis;

/// <summary>What there is to do with a program, in the order of the work.</summary>
public enum StepKind
{
    /// <summary>There is no program yet.</summary>
    Open,

    /// <summary>An error to look at.</summary>
    Error,

    /// <summary>A tool that the program does not describe.</summary>
    Tool,

    /// <summary>The stock is only estimated.</summary>
    Stock,

    /// <summary>No vise, clamps or chuck: the tools are not checked against them.</summary>
    Fixture,

    /// <summary>No machine chosen: travel and speeds are not checked.</summary>
    Machine,

    /// <summary>A size of a tool that a check needs.</summary>
    ToolSize,

    /// <summary>All is given: run it.</summary>
    Run,
}

/// <summary>One thing to do.</summary>
/// <param name="Line">The zero-based line of an error; -1 for the others.</param>
/// <param name="Tool">The number of the tool that it is about; -1 for the others.</param>
public sealed record NextStep(StepKind Kind, LocalText Text, int Line = -1, int Tool = -1)
{
    /// <summary>
    /// What is still to do: first what is wrong, then what is not known, and last to run the program. Empty when there is no program.
    /// Whoever reads it shows the first one that was not put aside.
    /// </summary>
    public static IReadOnlyList<NextStep> Find(Toolpath toolpath, CheckInput input, IEnumerable<Diagnostic> messages)
    {
        if (toolpath.LineCount == 0)
            return [];
        var steps = messages.Where(d => d.Severity == DiagnosticSeverity.Error).OrderBy(d => d.Line).DistinctBy(d => d.Line).Select(d => new NextStep(StepKind.Error, d.Text, d.Line)).ToList();
        if (toolpath.Moves.Count == 0)
            return steps;

        var tools = toolpath.Operations.DistinctBy(o => o.Tool).Select(o => OperationFacts.ToolOf(toolpath, o)).OfType<ToolDefinition>().OrderBy(t => t.Number).ToList();
        if (!toolpath.IsWireEdm)
        {
            steps.AddRange(tools.Where(OperationFacts.IsUnknown).Select(t => new NextStep(StepKind.Tool,
                t.Number == 0 ? "The program does not say which tool it runs with: one is assumed." : (LocalText)$"T{t.Number}: the program does not say what it is, so it is assumed.", Tool: t.Number)));
        }
        // A wire cuts right through: the size of its stock changes nothing.
        if (input.StockEstimated && !toolpath.IsWireEdm)
            steps.Add(new(StepKind.Stock, "The stock is estimated from the program: give the real one."));
        if (!toolpath.IsWireEdm && !input.FixtureChosen && toolpath.Settings?.NoFixture != true)
        {
            steps.Add(new(StepKind.Fixture, toolpath.IsTurning ? "Give the chuck, so that the tools are checked against its jaws."
                : "Show how the part is held, so that the tools are checked against it."));
        }
        if (MachineCheck.Find(toolpath) is null)
            steps.Add(new(StepKind.Machine, toolpath.IsWireEdm ? "Choose the machine, so that the program is checked against its travels." : "Choose the machine, so that travel and speeds are checked."));
        if (!toolpath.IsWireEdm)
        {
            steps.AddRange(tools.Where(t => Needed(t)).Select(t => new NextStep(StepKind.ToolSize,
                $"T{t.Number}: give what is missing of its size, so that its shank and its holder are checked.", Tool: t.Number)));
        }
        steps.Add(new(StepKind.Run, "Ready: run the program."));
        return steps;
    }

    private static bool Needed(ToolDefinition tool) => OperationFacts.Missing(tool).Count > 0;
}
