using CutSight.Core.Analysis;
using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

public class ProgramCheckTests
{
    private static (Toolpath Toolpath, AnalysisReport Report) Check(params string[] lines)
    {
        var tp = Interpreter.Run(string.Join("\n", lines));
        return (tp, ProgramAnalyzer.Analyze(tp, lines));
    }

    private static Diagnostic Finding(AnalysisReport report, string text) =>
        Assert.Single(report.Findings, d => d.Message.Contains(text, StringComparison.Ordinal));

    private static readonly string[] WireHeader = ["H000 = +000000.000000;", "TP 0.0;", "TN 10.0;", "G92 X0 Y0;", "T84;", "T91;"];

    [Fact]
    public void Messages_say_what_was_assumed_and_what_was_left_out()
    {
        Assert.Equal(DiagnosticKind.NotSimulated, Diagnostic.KindOf("Feed per revolution (G95) is not simulated yet: feeds are read as mm/min."));
        Assert.Equal(DiagnosticKind.NotSimulated, Diagnostic.KindOf("G12 (circular pocket) is not simulated yet: its moves are left out."));
        Assert.Equal(DiagnosticKind.Assumption, Diagnostic.KindOf("Cutter radius 6 for T1 taken from the tool comment."));
        Assert.Equal(DiagnosticKind.Assumption, Diagnostic.KindOf("G68 without R: the machine takes the angle from a parameter; 0° is used."));
        Assert.Equal(DiagnosticKind.General, Diagnostic.KindOf("Unknown G-code G133."));

        var tp = Interpreter.Run("G141 X10 D1 F100\nG133 X20");
        Assert.Contains(tp.Diagnostics, d => d.Kind == DiagnosticKind.NotSimulated && d.Message.Contains("G141"));
        Assert.Contains(tp.Diagnostics, d => d.Kind == DiagnosticKind.NotSimulated && d.Message.Contains("G133"));
    }

    [Fact]
    public void A_clean_program_has_no_findings()
    {
        var (_, report) = Check("(T1 D10)", "T1 M6", "G90 G0 X0 Y0 Z5", "G1 Z-1 F100", "X20", "Y20", "G0 Z5", "M30");
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void Short_and_back_tracking_moves()
    {
        var (_, report) = Check("(T1 D10)", "T1 M6", "G90 G0 X0 Y0 Z5", "G1 Z-1 F100", "X10", "X10", "X10.001", "X0", "M30");
        Assert.Equal(6, Finding(report, "shorter than 0.002 mm").Line);
        // X10.001 → X0 does not go back over X10 → X10.001 (it is longer).
        Assert.DoesNotContain(report.Findings, d => d.Message.Contains("straight back"));

        var (_, again) = Check("(T1 D10)", "T1 M6", "G90 G0 X0 Y0 Z5", "G1 Z-1 F100", "X10", "X0", "M30");
        Assert.Equal(5, Finding(again, "straight back").Line);
    }

    [Fact]
    public void A_tool_without_a_definition_is_an_assumption()
    {
        var (_, report) = Check("T5 M6", "G90 G0 X0 Y0 Z5", "G1 Z-1 F100", "X20", "M30");
        var finding = Finding(report, "T5 cuts without a definition");
        Assert.Equal(DiagnosticKind.Assumption, finding.Kind);
    }

    [Fact]
    public void Units_switched_in_the_middle_and_g91_after_the_start()
    {
        var (_, report) = Check("(T1 D10)", "T1 M6", "G21 G90 G0 X0 Y0 Z5", "G1 Z-1 F100", "X10", "G20", "G1 X1",
            "G91 G28 Z0", "G91 G1 X1", "G90", "M30");
        Assert.Equal(5, Finding(report, "units change").Line);
        var g91 = Finding(report, "Incremental moves (G91)");
        Assert.Equal(8, g91.Line); // G91 G28 (home) does not count
    }

    [Fact]
    public void Code_after_the_end_that_nothing_calls()
    {
        var (_, report) = Check("G0 X0", "M30", "G1 X5 F100", "N100 G0 X1", "M99");
        var finding = Finding(report, "never run");
        Assert.Equal(2, finding.Line);
        Assert.Contains("3 line(s)", finding.Message);

        var (_, called) = Check("G0 X0", "M97 P100", "M30", "N100 G0 X1", "M99", "O2000", "G0 X2", "M99", "%");
        Assert.DoesNotContain(called.Findings, d => d.Message.Contains("never run"));
    }

    [Fact]
    public void Heidenhain_end_line_and_labels_are_not_dead_code()
    {
        var (_, report) = Check("%P1 G71", "N10 G00 G90 X+0 Y+0 Z+5", "N20 L1,0", "N30 M30", "N40 G98 L1", "N50 G00 X+5",
            "N60 G98 L0", "N99999999 %P1 G71");
        Assert.DoesNotContain(report.Findings, d => d.Message.Contains("never run"));
        // M99 calls a cycle there, and a comment has a number too.
        (_, report) = Check("0 BEGIN PGM A MM", "1 CALL LBL 1", "2 L Z+50 FMAX M30", "3 ; HOLES", "4 LBL 1", "5 L X+5 FMAX M99", "6 L X+9 FMAX", "7 LBL 0", "8 END PGM A MM");
        Assert.DoesNotContain(report.Findings, d => d.Message.Contains("never run"));
    }

    [Fact]
    public void Wire_contour_that_nearly_closes()
    {
        var (_, report) = Check([.. WireHeader, "G01 X10;", "Y10;", "X0;", "Y0.01;", "T90;", "M02;"]);
        Assert.Contains("0.01 mm", Finding(report, "nearly closed").Message);

        var (_, closed) = Check([.. WireHeader, "G01 X10;", "Y10;", "X0;", "Y0;", "T90;", "M02;"]);
        Assert.Empty(closed.Findings);
    }

    [Fact]
    public void Wire_contour_that_crosses_itself()
    {
        // A bow tie: the second diagonal crosses the first.
        var (_, report) = Check([.. WireHeader, "G01 X10 Y10;", "Y0;", "X0 Y10;", "Y0;", "T90;", "M02;"]);
        var finding = Finding(report, "crosses itself");
        Assert.Contains("line 9 crosses line 7", finding.Message);
    }

    [Fact]
    public void Report_counts_the_interpreters_messages_by_kind()
    {
        var (tp, report) = Check("G141 X10 D1 F100", "G133 X20");
        Assert.Equal(tp.Diagnostics.Count(d => d.Kind == DiagnosticKind.NotSimulated), report.MessagesByKind[DiagnosticKind.NotSimulated]);
        Assert.True(report.All.Count >= tp.Diagnostics.Count);
    }
}
