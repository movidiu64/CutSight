using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Behaviour checked against the controls' manuals (see docs/controls).</summary>
public class ControlSpecTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static void NoErrors(Toolpath tp) =>
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

    [Fact]
    public void Heidenhain_g51_prepares_the_next_tool_and_does_not_scale()
    {
        var tp = Run("%P G71", "N10 G99 T1 L+0 R+5", "N20 T1 G17 S1000", "N30 G51 T2", "N40 G00 G90 X+10 Y+0 Z+5", "N99999999 %P G71");
        NoErrors(tp);
        Assert.Equal(10, tp.Moves[^1].End.X, 9);
        Assert.Equal(1, tp.Moves[^1].Tool);
    }

    [Fact]
    public void Heidenhain_fn_jumps_go_to_labels()
    {
        // Q1 counts 0, 1, 2; D12 jumps back to label 1 while Q1 < 3: three moves of +10.
        var tp = Run("%P G71", "N10 G00 G90 X+0 Y+0 Z+5", "N20 D00 Q1 P01 +0", "N30 G98 L1", "N40 G91 G00 X+10",
            "N50 G90", "N60 D01 Q1 P01 +Q1 P02 +1", "N70 D12 P01 +Q1 P02 +3 P03 1", "N80 M30", "N99999999 %P G71");
        NoErrors(tp);
        Assert.Equal(new[] { 10.0, 20, 30 }, tp.Moves.Skip(1).Select(m => Math.Round(m.End.X, 6)));
    }

    [Fact]
    public void Heidenhain_d13_angle_and_g05_takes_the_last_direction()
    {
        var tp = Run("%P G71", "N10 D13 Q5 P01 +1 P02 -1", "N20 G00 G90 X+10 Y+0 Z+0", "N30 G01 X+Q5 F100",
            "N40 G00 X+10 Y+0", "N50 I+0 J+0", "N60 G02 X+0 Y-10", "N70 G05 X-10 Y+0", "N99999999 %P G71");
        NoErrors(tp);
        Assert.Contains(tp.Moves, m => m.Line == 3 && Math.Abs(m.End.X - 135) < 1e-9); // ATAN2(1, -1) = 135°
        Assert.Equal(MoveKind.ArcClockwise, tp.Moves.Single(m => m.Line == 7).Kind);
    }

    [Fact]
    public void Heidenhain_m98_is_not_a_subprogram_call()
    {
        var tp = Run("%P G71", "N10 G00 G90 X+0 Y+0 Z+5", "N20 G01 X+10 F100 M98", "N99999999 %P G71");
        NoErrors(tp);
        Assert.Contains(tp.Diagnostics, d => d.Kind == DiagnosticKind.NotSimulated && d.Message.Contains("M97 / M98"));
    }

    [Fact]
    public void Haas_g77_back_bores()
    {
        var tp = Run("G90 G0 X0 Y0 Z50.", "G98 G77 X20. Z-10. R-35. Q1. F80", "G80");
        NoErrors(tp);
        Assert.Contains(tp.Moves, m => m.Kind == MoveKind.Linear && Math.Abs(m.Start.Z + 35) < 1e-9 && Math.Abs(m.End.Z + 10) < 1e-9);
    }
}
