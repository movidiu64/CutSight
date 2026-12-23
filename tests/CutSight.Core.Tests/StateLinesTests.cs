using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Which line set each state in force (the lines are zero-based).</summary>
public class StateLinesTests
{
    private static StateLines Last(params string[] lines) => LastOf(new InterpreterOptions(), lines);

    private static StateLines LastOf(InterpreterOptions options, params string[] lines)
    {
        var tp = Interpreter.Run(string.Join("\n", lines), options);
        return tp.ModeOf(tp.ProgrammedMoves[^1])!.SetAt;
    }

    [Fact]
    public void Each_state_knows_the_line_that_set_it()
    {
        var at = Last(
            "G21",
            "G17 G90 G40",
            "T3 M6",
            "G55 G0 X0 Y0",
            "S2000",
            "M3",
            "G43 H3 Z5.",
            "G1 Z-2. F200",
            "G41 D3 X10. F500",
            "Y20.",
            "X30.");
        Assert.Equal(new StateLines(Motion: 7, Feed: 8, Speed: 4, Spindle: 5, Tool: 2, Offset: 8, Length: 6,
            Compensation: 8, Plane: 1, Distance: 1, Work: 3, Condition: -1), at);
    }

    [Fact]
    public void What_no_line_sets_has_none()
    {
        var at = Last("G0 X10. Y0", "Z5.");
        Assert.Equal(StateLines.None with { Motion = 0 }, at);
    }

    [Fact]
    public void The_last_line_that_names_a_code_counts_also_without_a_change()
    {
        var at = Last("G90 G54 G0 X0 Y0", "G1 X10. F100", "G54 X20. F100", "G1 X30.");
        Assert.Equal(2, at.Work);
        Assert.Equal(2, at.Feed);
        Assert.Equal(3, at.Motion);
        Assert.Equal(0, at.Distance);
    }

    [Fact]
    public void A_state_that_changes_without_its_code_is_of_the_line_that_changed_it()
    {
        // The change of the tool stops the spindle; a T alone only gets the tool ready.
        var at = Last("T1 M6", "S1000 M3", "G0 X0 Y0", "T2", "X5.", "M6", "X10.");
        Assert.Equal(5, at.Spindle);
        Assert.Equal(5, at.Tool);
        Assert.Equal(1, at.Speed);
    }

    [Fact]
    public void A_cycle_is_the_motion_until_it_ends()
    {
        Assert.Equal(2, Last("G90 G0 X0 Y0 Z5.", "F100", "G81 X5. Y0 Z-5. R2.", "X10.").Motion);
        Assert.Equal(3, Last("G90 G0 X0 Y0 Z5.", "G81 X5. Y0 Z-5. R2. F100", "X10.", "G0 G80 X0").Motion);
    }

    [Fact]
    public void A_dwell_does_not_set_the_feed()
    {
        Assert.Equal(1, Last("G0 X0 Y0", "G1 X10. F100", "G4 P500", "X20.").Feed);
    }

    [Fact]
    public void A_move_has_the_states_of_its_own_line()
    {
        var tp = Interpreter.Run("G90 G0 X5. Y0\nG1 X10. F100\nG91 X10. F200");
        Assert.Equal(1, tp.Modes[1].SetAt.Feed);
        Assert.Equal(2, tp.Modes[2].SetAt.Feed);
        Assert.Equal(2, tp.Modes[2].SetAt.Distance);
        Assert.Equal(0, tp.Modes[1].SetAt.Distance);
    }

    [Fact]
    public void A_move_that_is_not_the_motion_in_force_is_of_its_own_line()
    {
        // G28 goes at rapid while G01 stays in force.
        var tp = Interpreter.Run("G90 G1 X5. Y0 F100\nX9.\nG28 X20. Z30.\nG1 X1.");
        var home = tp.ProgrammedMoves.First(m => m.Line == 2);
        Assert.True(home.IsRapid);
        Assert.Equal(2, tp.ModeOf(home)!.SetAt.Motion);
        Assert.Equal(0, tp.ModeOf(tp.ProgrammedMoves.First(m => m.Line == 1))!.SetAt.Motion);
    }

    [Fact]
    public void A_subprogram_keeps_the_lines_of_what_was_set_before_it()
    {
        var at = Last("O1", "G90 G54 G0 X0 Y0", "G1 X1. F300", "M98 P2", "M30", "O2", "G91 X5.", "M99");
        Assert.Equal(6, at.Distance);
        Assert.Equal(2, at.Feed);
        Assert.Equal(1, at.Work);
    }
}
