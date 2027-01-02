using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Fanuc and Haas mills: which blocks run, in what order, and the words that are not codes: skips, names, output.</summary>
public class MillProgramFlowTests
{
    private static Toolpath Run(Dialect dialect, params string[] lines) =>
        Interpreter.Run(string.Join("\n", lines), new InterpreterOptions { Dialect = dialect });

    private static Toolpath Fanuc(params string[] lines) => Run(Dialect.Fanuc, lines);

    private static Toolpath Haas(params string[] lines) => Run(Dialect.Haas, lines);

    private static List<Diagnostic> Problems(Toolpath path) => path.Diagnostics.Where(d => d.Severity != DiagnosticSeverity.Info).ToList();

    private static bool Says(Toolpath path, DiagnosticSeverity severity, string text) =>
        path.Diagnostics.Any(d => d.Severity == severity && d.Message.Contains(text));

    /// <summary>The X where each move ends.</summary>
    private static double[] Ways(Toolpath path) => path.Moves.Select(m => Math.Round(m.End.X, 6)).ToArray();

    // ---------------------------------------------------------------- M99 in the main program

    [Fact]
    public void M99_P_in_the_main_program_goes_on_at_its_block()
    {
        var path = Fanuc("G21 G90", "G0 X1.", "/M99 P100", "G1 X10. F100", "N100 G1 X20. F100", "M30");
        Assert.Empty(Problems(path));
        Assert.Equal([1, 20], Ways(path));
    }

    [Fact]
    public void M99_P_back_runs_as_long_as_the_program_counts()
    {
        var path = Fanuc("G21 G90", "#1=0", "N10 #1=#1+1", "G0 X[#1*10.]", "IF [#1 GE 3] GOTO 20", "M99 P10", "N20 G0 X100.", "M30");
        Assert.Empty(Problems(path));
        Assert.Equal([10, 20, 30, 100], Ways(path));
        path = Fanuc("G21", "G90 G0 X0", "N10 G91 G0 X10.", "IF [#5001 GE 30.] GOTO 20", "M99 P10", "N20 G90 G0 X100.", "M30");
        Assert.Equal([10, 20, 30, 100], Ways(path));
    }

    [Fact]
    public void M99_without_an_end_is_simulated_once()
    {
        foreach (string again in new[] { "M99", "M99 P10" })
        {
            var path = Fanuc("G21 G90", "#1=5.", "N10 G0 X10.", "G0 X#1", again);
            Assert.Empty(Problems(path));
            Assert.Equal([10, 5], Ways(path));
            Assert.Equal(1, path.Diagnostics.Count(d => d.Message.Contains("the simulation stops here")));
        }
        // A question that always has the same answer does not count as an end.
        var asks = Fanuc("G21 G90", "#1=5.", "N10 G0 X10.", "G0 X5.", "IF [#1 EQ 1] GOTO 20", "M99 P10", "N20 M30");
        Assert.True(asks.Moves.Count <= 4);
        Assert.Empty(Problems(asks));
    }

    [Fact]
    public void M99_P_without_its_block_is_an_error()
    {
        var path = Fanuc("G21 G90", "G0 X1.", "M99 P77", "G0 X10.", "M30");
        Assert.Equal([1], Ways(path));
        Assert.True(Says(path, DiagnosticSeverity.Error, "N77"));
    }

    // ---------------------------------------------------------------- subprograms

    [Theory]
    [InlineData("M98 P2000 L2")]
    [InlineData("G65 P2000 L2")]
    public void The_words_beside_the_program_number_are_run(string call)
    {
        var path = Fanuc("G21 G90", "G0 X10. Y0 Z5.", call, "G90", "M30", "O2000 G91 (STEP)", "X5.", "M99");
        Assert.Empty(Problems(path));
        Assert.Equal([10, 15, 20], Ways(path));
    }

    [Fact]
    public void They_are_run_in_a_file_beside_the_program_too()
    {
        var path = Interpreter.Run("G21 G90\nG0 X10. Y0 Z5.\nM98 P2000\nM30", new InterpreterOptions
        {
            Dialect = Dialect.Fanuc,
            SubprogramSource = n => n == 2000 ? ("%\nO2000 G91\nX5.\nM99\n%", "O2000.nc") : null,
        });
        Assert.Empty(Problems(path));
        Assert.Equal([10, 15], Ways(path));
    }

    [Fact]
    public void A_macro_gets_M_as_a_number_and_not_as_a_code()
    {
        foreach (var dialect in new[] { Dialect.Fanuc, Dialect.Haas })
        {
            foreach (int m in new[] { 13, 16, 31 })
            {
                var path = Run(dialect, "G21 G90", "G0 X0 Y0 Z5.", $"G65 P2000 M{m}", "M30", "O2000", "G0 X#13", "M99");
                Assert.Equal([0, m], Ways(path).Prepend(0).Distinct());
                Assert.DoesNotContain(path.Diagnostics, d => d.Message.Contains($"M{m} "));
            }
        }
    }

    // ---------------------------------------------------------------- variables

    [Theory]
    [InlineData("G93", 93)]
    [InlineData("G94", 94)]
    [InlineData("G95", 95)]
    public void Variable_4005_is_the_kind_of_feed(string code, int value)
    {
        var path = Fanuc("G21 G90", code, "G0 X#4005", "M30");
        Assert.Equal([value], Ways(path));
    }

    [Fact]
    public void Variable_4109_of_an_inverse_time_is_not_a_length()
    {
        var path = Fanuc("G20 G90", "G0 X0 Y0 Z1.", "G93 G1 X1. F4.", "G94 G0 X#4109", "M30");
        Assert.Equal([0, 25.4, 4 * 25.4], Ways(path).Prepend(0).Distinct().Select(x => Math.Round(x, 3)));
    }

    // ---------------------------------------------------------------- block skip

    [Theory]
    [InlineData("/2 G0 X10.", 10)]
    [InlineData("/2G0X10.", 10)]
    [InlineData("N10 /G0 X10.", 10)]
    [InlineData("N10 /3 G0 X10.", 10)]
    [InlineData("/1 /3 N123 G0 X10.", 10)]
    [InlineData("G0 X10. /2 Y5.", 10)]
    [InlineData("G0 X[40/4] /Y5.", 10)]
    [InlineData("G0 X#101 /2 Y5.", 7)]
    [InlineData("/2 #102=3.", 1)]
    [InlineData("N10 /2 #102=3.", 1)]
    public void A_slash_with_a_number_or_in_the_middle_is_read(string line, double x)
    {
        foreach (var dialect in new[] { Dialect.Fanuc, Dialect.Haas })
        {
            var path = Run(dialect, "G21 G90", "#101=7.", "#102=1.", "G0 X1.", line, "G0 Y9.", "M30");
            Assert.Empty(Problems(path));
            Assert.Equal(x, path.Moves[^1].End.X, 6);
            Assert.Equal(1, path.Diagnostics.Count(d => d.Message.StartsWith("Blocks with '/'")));
        }
    }

    [Fact]
    public void Only_what_follows_the_slash_is_marked_for_the_switch()
    {
        Block Lex(string text) => Lexer.Lex(text, 0, []);
        Assert.Equal((true, null), (Lex("/2 G0 X1.").BlockDelete, Lex("/2 G0 X1.").SkipFrom));
        Assert.Equal((false, 1), (Lex("N10 /G0 X1.").BlockDelete, Lex("N10 /G0 X1.").SkipFrom));
        Assert.Equal((false, 2), (Lex("G0 X10. /2 Y5.").BlockDelete, Lex("G0 X10. /2 Y5.").SkipFrom));
        Assert.Equal((false, null), (Lex("G0 X[10/2] Y5.").BlockDelete, Lex("G0 X[10/2] Y5.").SkipFrom));
    }

    [Fact]
    public void New_block_numbers_keep_the_slash()
    {
        string program = "G21 G90\n/2 N5 G0 X10.\nN7 /G0 X20.\n/1 /3 N9 G0 X30.\nGOTO 9\nM30".Replace("GOTO 9\n", "");
        var edit = Renumber.Run(program, new RenumberOptions());
        Assert.Equal("N10 G21 G90\n/2 N20 G0 X10.\nN30 /G0 X20.\n/1 /3 N40 G0 X30.\nN50 M30", edit.Apply().ReplaceLineEndings("\n"));
    }

    // ---------------------------------------------------------------- output to a file or a printer

    [Fact]
    public void Commands_of_output_are_no_moves_and_no_errors()
    {
        foreach (var dialect in new[] { Dialect.Fanuc, Dialect.Haas })
        {
            var path = Run(dialect, "G21 G90", "POPEN", "N10 DPRNT[X#100[53]*Y#101[53]*DIA*C90]", "BPRNT[C**X#100[3]Z#101[3]M#10[0]] (LOG)", "/DPRNT[]", "PCLOS", "G0 X10.", "M30");
            Assert.Empty(Problems(path));
            Assert.Equal([10], Ways(path));
            Assert.DoesNotContain(path.Diagnostics, d => d.Message.Contains("rotary"));
        }
    }

    // ---------------------------------------------------------------- names of programs

    [Fact]
    public void Programs_with_names_are_called_on_Fanuc()
    {
        var path = Fanuc("%", "<PART_1>", "G21 G90", "G0 X1. Y0 Z5.", "M98 <SUB.1> L2", "G90 G65 <SUB_2> A30.", "M30",
            "<SUB.1>", "G91 G0 X5.", "M99", "<SUB_2>", "G0 X#1", "M99", "%");
        Assert.Empty(Problems(path));
        Assert.Equal([1, 6, 11, 30], Ways(path));
    }

    [Fact]
    public void New_block_numbers_start_again_at_a_program_with_a_name()
    {
        string program = "<MAIN>\nG21 G90\nM98 <SUB>\nM30\n<SUB>\nG0 X5.\nM99";
        var edit = Renumber.Run(program, new RenumberOptions(), new InterpreterOptions { Dialect = Dialect.Fanuc });
        Assert.Equal("<MAIN>\nN10 G21 G90\nN20 M98 <SUB>\nN30 M30\n<SUB>\nN10 G0 X5.\nN20 M99", edit.Apply().ReplaceLineEndings("\n"));
    }

    [Fact]
    public void A_named_program_is_found_beside_the_program()
    {
        var options = new InterpreterOptions
        {
            Dialect = Dialect.Fanuc,
            NamedSubprogramSource = name => name == "SLOT" ? ("<SLOT>\nG91 G0 X5.\nM99", "SLOT.nc") : null,
        };
        var path = Interpreter.Run("G21 G90\nG0 X1.\nM98 <SLOT>\nM30", options);
        Assert.Empty(Problems(path));
        Assert.Equal([1, 6], Ways(path));
        path = Interpreter.Run("G21 G90\nG0 X1.\nM98 <OTHER>\nM30", options);
        Assert.Contains("<OTHER>", Assert.Single(Problems(path)).Message);
    }

    [Fact]
    public void Subprograms_with_names_first_in_the_file_are_not_the_main_program()
    {
        var path = Fanuc("<SUB>", "G91 G0 X5.", "M99", "<MAIN>", "G21 G90", "G0 X1.", "M98 <SUB>", "M30");
        Assert.Equal([1, 6], Ways(path));
    }

    [Fact]
    public void Names_in_brackets_are_errors_on_Haas_and_when_they_are_none()
    {
        Assert.NotEmpty(Problems(Haas("G21 G90", "M98 <SUB>", "M30", "<SUB>", "M99")).Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.NotEmpty(Problems(Fanuc("G21 G90", "M98 <SUB A*>", "M30")).Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.NotEmpty(Problems(Fanuc("G21 G90", "G0 X1. < Y2.", "M30")).Where(d => d.Severity == DiagnosticSeverity.Error));
    }

    // ---------------------------------------------------------------- DO without WHILE

    [Fact]
    public void DO_without_WHILE_goes_round_until_GOTO_leaves_it()
    {
        var path = Fanuc("G21 G90", "#1=0", "DO1", "#1=#1+1", "G0 X[#1*10.]", "IF [#1 GE 3] GOTO 20", "END1", "N20 G0 X100.", "M30");
        Assert.Empty(Problems(path));
        Assert.Equal([10, 20, 30, 100], Ways(path));
    }

    [Fact]
    public void DO_that_nothing_leaves_is_told()
    {
        var path = Fanuc("G21 G90", "DO1", "G0 X10.", "G0 X0", "END1", "G0 X50.", "M30");
        Assert.Equal([10, 0], Ways(path));
        Assert.True(Says(path, DiagnosticSeverity.Warning, "DO1"));
    }
}
