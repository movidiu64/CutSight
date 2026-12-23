using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

public class OperationTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    [Fact]
    public void Each_tool_change_starts_an_operation_at_its_line()
    {
        var tp = Run(
            "G90 G0 Z50",          // 0: before any tool
            "T1 M6 (D10 FLAT)",    // 1
            "G0 X0 Y0",            // 2
            "G1 X10 F500",         // 3
            "T2 M6 (D6 DRILL)",    // 4
            "G0 X5 Y5",            // 5
            "G1 Z-5 F100",         // 6
            "T1 M6",               // 7: the first tool again
            "G1 X20 F500",         // 8
            "M30");

        var ops = tp.Operations;
        Assert.Equal(new[] { 0, 1, 2, 1 }, ops.Select(o => o.Tool));
        Assert.Equal(new[] { 0, 1, 4, 7 }, ops.Select(o => o.StartLine));
        Assert.Equal(new[] { 1, 2, 3, 4 }, ops.Select(o => o.Number));
        Assert.Equal(10, ops[1].FeedLength, 9);
        Assert.Equal(80, ops[2].FeedLength, 9); // from home after M6 (25 above Z50) down to Z-5
        Assert.Equal(ops[1].FirstMove, ops[0].LastMove + 1);
        Assert.Equal(tp.Moves.Count - 1, ops[^1].LastMove);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 1)]
    [InlineData(5, 2)]
    [InlineData(6, 2)]
    [InlineData(0, 0)]
    [InlineData(7, -1)] // the end of the program
    public void A_line_belongs_to_the_operation_of_the_tool_change_above_it(int line, int operation)
    {
        var tp = Run("G90 G0 Z50", "T1 M6", "G0 X0 Y0", "G1 X10 F500", "(NEXT)", "T2 M6", "G1 Z-5 F100", "M30");
        Assert.Equal(operation, Operation.AtLine(tp.Operations, line, tp.ProgrammedMoves));
        Assert.Equal((1, 4), Operation.LinesOf(tp.Operations, 1, tp.ProgrammedMoves));
    }

    [Fact]
    public void The_operations_share_the_time_of_the_run()
    {
        var tp = Run("G4 X2.", "G90 G0 Z50", "T1 M6", "G0 X0 Y0", "G1 X10 F500", "G4 X3.", "T2 M6", "G1 Z-5 F100", "M30");
        var timeline = new ToolpathTimeline(tp);
        var spans = tp.Operations.Select(timeline.SpanOf).ToList();
        Assert.Equal(0, spans[0].Start);
        for (int i = 1; i < spans.Count; i++)
            Assert.Equal(spans[i - 1].End, spans[i].Start, 9); // with the waiting after the last move
        Assert.Equal(timeline.TotalSeconds, spans[^1].End, 9);

        Assert.Equal(1, timeline.OperationAt(0)?.Number);
        Assert.Equal(2, timeline.OperationAt((spans[1].Start + spans[1].End) / 2)?.Number);
        Assert.Equal(3, timeline.OperationAt(spans[2].Start)?.Number);
        Assert.Equal(3, timeline.OperationAt(1e9)?.Number);
        Assert.Null(new ToolpathTimeline(Run("M30")).OperationAt(0));
    }

    [Fact]
    public void Changing_to_the_same_tool_again_still_starts_a_new_operation()
    {
        var tp = Run("T3 M6", "G1 X1 F100", "T3 M6", "G1 X2 F100");
        Assert.Equal(2, tp.Operations.Count);
        Assert.Equal(2, tp.Operations[1].StartLine);
    }

    [Fact]
    public void Tool_change_after_the_last_move_adds_nothing()
    {
        var tp = Run("T1 M6", "G1 X1 F100", "T2 M6", "M30");
        Assert.Single(tp.Operations);
    }

    [Fact]
    public void Compensated_moves_stay_in_their_operation()
    {
        var tp = Run(
            "T1 M6 (D10)",
            "G0 X-20 Y-20",
            "G41 D1 G1 X0 Y0 F300",
            "Y20", "X20", "Y0", "X0",
            "G40 G0 X-20 Y-20",
            "T2 M6 (D6)",
            "G0 X0 Y0",
            "M30");

        Assert.Equal(2, tp.Operations.Count);
        var first = tp.Operations[0];
        Assert.All(tp.Moves.Where(m => m.Index >= first.FirstMove && m.Index <= first.LastMove), m => Assert.Equal(1, m.Tool));
        Assert.Equal(tp.Moves.Count - 1, tp.Operations[1].LastMove);
    }

    [Fact]
    public void Empty_program_has_no_operations() => Assert.Empty(Run("").Operations);
}
