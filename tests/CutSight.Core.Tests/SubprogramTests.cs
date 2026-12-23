using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

public class SubprogramTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    [Fact]
    public void M98_runs_the_subprogram_L_times_and_comes_back()
    {
        var tp = Run(
            "O1000",                   // 0
            "G90 G0 X0 Y0 Z5",         // 1
            "M98 P2000 L2",            // 2
            "G0 Z50",                  // 3
            "M30",                     // 4
            "O2000",                   // 5
            "G91 G1 X10 F100",         // 6
            "G90",                     // 7
            "M99");                    // 8

        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
        Assert.Equal(new[] { 1, 6, 6, 3 }, tp.Moves.Select(m => m.Line));
        Assert.True(tp.Moves[2].End.ApproximatelyEquals(new Vec3(20, 0, 5)));
        Assert.True(tp.Moves[3].End.ApproximatelyEquals(new Vec3(20, 0, 50)));
    }

    [Fact]
    public void Fanuc_P_with_repeats_in_the_upper_digits()
    {
        var tp = Run("G90 G0 X0 Y0", "M98 P32000", "M30", "O2000", "G91 G1 X1 F100", "G90", "M99");
        Assert.Equal(3, tp.Moves.Count(m => m.Line == 4));
        Assert.Equal(3, tp.Moves[^1].End.X, 9);
    }

    [Fact]
    public void Nested_subprograms()
    {
        var tp = Run(
            "G90 G0 X0 Y0",
            "M98 P2000",
            "M30",
            "O2000",
            "M98 P3000 L2",
            "M99",
            "O3000",
            "G91 G1 Y5 F100",
            "G90",
            "M99");

        Assert.Equal(10, tp.Moves[^1].End.Y, 9);
        Assert.Equal(2, tp.Moves.Count(m => m.Line == 7));
    }

    [Fact]
    public void Subprograms_before_the_main_program_are_not_run_first()
    {
        var tp = Run(
            "O2000",
            "G91 G1 X10 F100",
            "G90",
            "M99",
            "O1000",
            "G90 G0 X0 Y0 Z5",
            "M98 P2000",
            "M30");

        Assert.Equal(new[] { 5, 1 }, tp.Moves.Select(m => m.Line));
    }

    [Fact]
    public void Missing_subprogram_is_an_error_and_the_run_goes_on()
    {
        var tp = Run("G0 X1", "M98 P4321", "G0 X2", "M30");
        Assert.Contains(tp.Diagnostics, d => d.Line == 1 && d.Severity == DiagnosticSeverity.Error && d.Message.Contains("O4321"));
        Assert.Equal(2, tp.Moves[^1].End.X, 9);
    }

    [Fact]
    public void Recursive_call_stops_at_the_nesting_limit()
    {
        var tp = Run("M98 P2000", "M30", "O2000", "G91 G1 X1 F100", "M98 P2000", "M99");
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("nested"));
        Assert.Equal(Interpreter.MaxSubprogramDepth, tp.Moves.Count);
    }

    [Fact]
    public void M99_in_the_main_program_stops_the_run()
    {
        var tp = Run("G0 X1", "M99", "G0 X2");
        Assert.Single(tp.Moves);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Info && d.Message.Contains("M99"));
    }

    [Fact]
    public void A_problem_inside_a_subprogram_is_reported_once()
    {
        var tp = Run("M98 P2000 L3", "M30", "O2000", "G91 G1 X1", "G90", "M99");
        Assert.Single(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Line == 3);
    }
}

public class SubprogramFileTests
{
    private static Toolpath Run(Func<int, (string, string)?> source, params string[] lines) =>
        Interpreter.Run(string.Join("\n", lines), new InterpreterOptions { SubprogramSource = source });

    [Fact]
    public void Subprogram_from_another_file_runs_on_the_calling_line()
    {
        var tp = Run(n => n == 2001 ? ("%\nO2001 (SLOT)\nG91 G1 X10 F100\nG90\nM99\n%", "O2001.nc") : null,
            "G90 G0 X0 Y0 Z5", // 0
            "M98 P2001 L2",    // 1
            "G0 Z50",          // 2
            "M30");

        Assert.Equal(new[] { 0, 1, 1, 2 }, tp.Moves.Select(m => m.Line));
        Assert.Equal(20, tp.Moves[2].End.X, 9);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Info && d.Message.Contains("O2001.nc"));
    }

    [Fact]
    public void File_without_O_number_or_M99_still_returns()
    {
        var tp = Run(n => n == 7 ? ("G91 G1 Y5 F100\nG90", "7.nc") : null,
            "G90 G0 X0 Y0", "M98 P7", "M98 P7", "G0 X1", "M30");
        Assert.Equal(10, tp.Moves.Single(m => m.Line == 2).End.Y, 9);
        Assert.Equal(1, tp.Moves[^1].End.X, 9);
    }

    [Fact]
    public void Errors_in_the_other_file_name_it_and_show_on_the_call()
    {
        var tp = Run(n => ("G1 X5", "O0009.nc"), "M98 P9", "M30");
        Assert.Contains(tp.Diagnostics, d => d.Line == 0 && d.Severity == DiagnosticSeverity.Error && d.Message.Contains("feed"));
    }

    [Fact]
    public void Main_program_does_not_run_into_files_read_after_it()
    {
        // No M30: the run ends with the main program, not in the subprogram text added after it.
        var tp = Run(n => ("G0 X99", "O0003.nc"), "G0 X1", "M98 P3", "G0 X2");
        Assert.Equal(new[] { 1.0, 99, 2 }, tp.Moves.Select(m => m.End.X));
    }
}
