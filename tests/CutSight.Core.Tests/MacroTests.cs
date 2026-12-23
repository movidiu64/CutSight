using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

public class MacroTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static void NoProblems(Toolpath tp) =>
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);

    [Fact]
    public void Variables_and_expressions_drive_the_moves()
    {
        var tp = Run("#1 = 10", "#2 = #1 * 2 + 1", "G90 G0 X#1 Y#2", "G1 X[#1 + #2] Y-#1 F100");
        NoProblems(tp);
        Assert.True(tp.Moves[0].End.ApproximatelyEquals(new Vec3(10, 21, 0)));
        Assert.True(tp.Moves[1].End.ApproximatelyEquals(new Vec3(31, -10, 0)));
    }

    [Fact]
    public void Functions_work_in_degrees()
    {
        var tp = Run("#1 = 30", "G0 X[100 * COS[#1]] Y[100 * SIN[#1]] Z[ATAN[1]/[1]]");
        NoProblems(tp);
        var p = tp.Moves[0].End;
        Assert.Equal(86.6025, p.X, 4);
        Assert.Equal(50, p.Y, 9);
        Assert.Equal(45, p.Z, 9);
    }

    [Fact]
    public void While_loop_drills_a_bolt_circle()
    {
        var tp = Run(
            "#1 = 0 (counter)",
            "G90 G0 Z5",
            "WHILE [#1 LT 6] DO1",
            "#2 = 60 * #1",
            "G0 X[50 * COS[#2]] Y[50 * SIN[#2]]",
            "G1 Z-5 F100",
            "G0 Z5",
            "#1 = #1 + 1",
            "END1",
            "M30");
        NoProblems(tp);
        var holes = tp.Moves.Where(m => m.Line == 5).Select(m => m.End).ToList();
        Assert.Equal(6, holes.Count);
        Assert.True(holes[3].ApproximatelyEquals(new Vec3(-50, 0, -5)));
    }

    [Fact]
    public void If_goto_jumps_to_its_N_number()
    {
        var tp = Run("#1 = 3", "N10 G91 G0 X1", "#1 = #1 - 1", "IF [#1 GT 0] GOTO 10", "G90", "M30");
        NoProblems(tp);
        Assert.Equal(3, tp.Moves.Count);
        Assert.Equal(3, tp.Moves[^1].End.X, 9);
    }

    [Fact]
    public void If_then_assigns_only_when_true()
    {
        var tp = Run("#1 = 5", "IF [#1 EQ 5] THEN #2 = 7", "IF [#1 NE 5] THEN #2 = 9", "G0 X#2");
        Assert.Equal(7, tp.Moves[0].End.X, 9);
    }

    [Fact]
    public void Vacant_variable_leaves_the_address_out()
    {
        var tp = Run("G0 X5 Y5", "G0 X#10 Y8");
        Assert.True(tp.Moves[1].End.ApproximatelyEquals(new Vec3(5, 8, 0)));
    }

    [Fact]
    public void G65_passes_arguments_as_local_variables()
    {
        var tp = Run(
            "G90 G0 X0 Y0 Z5",
            "G65 P9001 X20 Y10 R3 L2",
            "#1 = 99 (the caller's locals are its own)",
            "G0 X#1",
            "M30",
            "O9001 (POCKET CORNER)",
            "G0 X#24 Y#25",
            "G1 Z-#18 F100",
            "G0 Z5",
            "#24 = 0 (a local of the macro only)",
            "M99");
        NoProblems(tp);
        Assert.Equal(2, tp.Moves.Count(m => m.Line == 7 && m.End.Z < 0));
        Assert.Equal(-3, tp.Moves.First(m => m.Line == 7).End.Z, 9);
        Assert.True(tp.Moves.Last(m => m.Line == 6).End.ApproximatelyEquals(new Vec3(20, 10, 5)));
        Assert.Equal(99, tp.Moves[^1].End.X, 9);
    }

    [Fact]
    public void Common_variables_survive_subprograms()
    {
        var tp = Run("#100 = 0", "M98 P1 L4", "G0 X#100", "M30", "O1", "#100 = #100 + 2.5", "M99");
        Assert.Equal(10, tp.Moves[^1].End.X, 9);
    }

    [Fact]
    public void System_variables_give_position_and_modes()
    {
        var tp = Run("G90 G1 X12 Y3 F250", "#1 = #5001 + #4109 / 250", "G0 X#1");
        Assert.Equal(13, tp.Moves[^1].End.X, 9);
    }

    [Fact]
    public void Alarm_3000_stops_with_an_error()
    {
        var tp = Run("G0 X1", "#3000 = 12 (STOCK TOO SMALL)", "G0 X2");
        Assert.Single(tp.Moves);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Line == 1 && d.Message.Contains("Alarm 12"));
    }

    [Fact]
    public void Endless_loop_is_stopped()
    {
        var tp = Run("WHILE [1 EQ 1] DO1", "END1");
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("endless loop"));
    }

    [Fact]
    public void Division_by_zero_is_reported()
    {
        var tp = Run("#1 = 0", "#2 = 5 / #1", "G0 X1");
        Assert.Contains(tp.Diagnostics, d => d.Line == 1 && d.Message.Contains("Division by zero"));
    }

    [Fact]
    public void G66_calls_the_macro_after_each_move_until_G67()
    {
        var tp = Interpreter.Run(string.Join("\n",
            "G90 G0 X0 Y0 Z10.",
            "G66 P9010 Z-5. R2. F100.",
            "G0 X10.",
            "X20.",
            "G67",
            "X30.",
            "M30",
            "O9010",
            "G1 Z#26 F#9",
            "G0 Z#18",
            "M99"));
        var bottoms = tp.Moves.Where(m => m.Kind == MoveKind.Linear).Select(m => m.End).ToList();
        Assert.Equal(2, bottoms.Count);
        Assert.Equal(10, bottoms[0].X, 9);
        Assert.Equal(20, bottoms[1].X, 9);
        Assert.All(bottoms, b => Assert.Equal(-5, b.Z, 9));
        Assert.Equal(30, tp.Moves[^1].End.X, 9);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
    }
}
