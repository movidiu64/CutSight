using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Core.Tests;

/// <summary>Messages that need the stock: the spindle while the tool is in the material, operations above it.</summary>
public class CutCheckTests
{
    private static readonly StockBox Block = new(new Vec3(0, 0, -20), new Vec3(60, 40, 0));

    private static List<(int Line, string Text)> Check(bool estimated, params string[] lines) =>
        [.. CutCheck.Find(MaterialSimulation.Run(Interpreter.Run(string.Join("\n", lines)), Block, 200), estimated).Select(d => (d.Line, d.Message))];

    private static List<(int Line, string Text)> Check(params string[] lines) => Check(false, lines);

    [Theory]
    [InlineData("S3000 M3")]
    [InlineData("S3000 M13")] // with the coolant
    public void A_turning_spindle_is_fine(string start) =>
        Assert.Empty(Check("T1 M6 (D10 FLAT)", start, "G0 X10 Y10 Z5", "G1 Z-2 F100", "X40", "G0 Z50", "M5", "M30"));

    [Fact]
    public void M3_in_the_block_of_the_tool_change_or_of_the_cut_counts()
    {
        Assert.Empty(Check("T1 M6 S900 M3 (D10 FLAT)", "G0 X10 Y10 Z5", "G1 Z-2 F100"));
        Assert.Empty(Check("T1 M6 (D10 FLAT)", "G0 X10 Y10 Z1", "G1 Z-2 F100 S900 M3"));
        Assert.Empty(Check("T1 M6 S900 M3 (D10 FLAT)", "G0 X10 Y10 Z1", "G1 Z-2 F100 M5")); // M05 comes after the move
    }

    [Fact]
    public void After_a_change_to_another_tool_the_spindle_has_to_be_started_again()
    {
        var found = Assert.Single(Check("T1 M6 (D10 FLAT)", "S3000 M3", "G0 X10 Y10 Z5", "G1 Z-2 F100", "G0 Z50",
            "T2 M6 (D6 FLAT)", "S4000", "G0 X30 Y10 Z5", "G1 Z1 F100", "Z-2", "X40", "G0 Z50"));
        Assert.Equal(9, found.Line); // the first move in the material, not the one above it
        Assert.StartsWith("T2 cuts with the spindle stopped", found.Text);

        Assert.Empty(Check("T1 M6 (D10 FLAT)", "S3000 M3", "G0 X10 Y10 Z5", "G1 Z-2 F100", "G0 Z50", "T1 M6", "S4000", "G0 X30 Y10 Z5", "G1 Z-2 F100"));
    }

    [Fact]
    public void Stopped_by_M5_in_the_middle()
    {
        var found = Assert.Single(Check("T1 M6 (D10 FLAT)", "S3000 M3", "G0 X10 Y10 Z5", "G1 Z-2 F100", "M5", "X40", "X45"));
        Assert.Equal(5, found.Line);
    }

    [Fact]
    public void The_wrong_way_and_no_speed_are_told()
    {
        Assert.Contains("(M04)", Assert.Single(Check("T1 M6 (D10 FLAT)", "S3000 M4", "G0 X10 Y10 Z5", "G1 Z-2 F100", "X20")).Text);
        Assert.Contains("no S", Assert.Single(Check("T1 M6 (D10 FLAT)", "M3", "G0 X10 Y10 Z5", "G1 Z-2 F100", "X20")).Text);
    }

    [Fact]
    public void A_program_that_never_speaks_of_the_spindle_gets_one_note()
    {
        var found = Assert.Single(Check("T1 M6 (D10 FLAT)", "G0 X10 Y10 Z5", "G1 Z-2 F100", "G0 Z5", "T2 M6 (D6 FLAT)", "G0 X30 Y10 Z5", "G1 Z-2 F100"));
        Assert.Contains("without ever", found.Text);
    }

    [Fact]
    public void The_samples_have_nothing_to_tell()
    {
        foreach (string file in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "samples"), "mill-*"))
        {
            var toolpath = Interpreter.Run(File.ReadAllText(file));
            var stock = StockBox.Automatic(toolpath)!;
            Assert.Empty(CutCheck.Find(MaterialSimulation.Run(toolpath, stock, 200), estimatedStock: true));
        }
    }

    [Fact]
    public void Tapping_turns_the_spindle_itself() =>
        Assert.Empty(Check("T1 M6 (D6 TAP)", "S300", "G0 X10 Y10 Z5", "G84 Z-8 R2 F300", "G80"));

    [Fact]
    public void Heidenhain_tool_calls_stop_the_spindle_too()
    {
        string[] Program(string start) => ["0 BEGIN PGM A MM", "1 TOOL CALL 1 Z S2000", start, "3 L X+10 Y+10 Z+5 R0 FMAX", "4 L Z-2 F100",
            "5 L X+30", "6 L Z+50 FMAX", "7 END PGM A MM"];
        Assert.Empty(Check(Program("2 L Z+50 R0 FMAX M3")));
        Assert.Contains("spindle stopped", Assert.Single(Check(Program("2 L Z+50 R0 FMAX"))).Text);
    }

    [Fact]
    public void An_operation_at_the_top_of_the_stock_cuts_nothing()
    {
        string[] program = ["T1 M6 (D10 FLAT)", "S3000 M3", "G0 X10 Y10 Z5", "G1 Z-2 F100", "X40", "G0 Z50",
            "T2 M6 (D10 FLAT)", "S3000 M3", "G0 X10 Y10 Z5", "G1 Z0 F100", "X40", "G0 Z50"];
        var found = Assert.Single(Check(program));
        Assert.Equal(10, found.Line);
        Assert.StartsWith("T2 cuts nothing", found.Text);
        Assert.Contains("estimated", Assert.Single(Check(estimated: true, program)).Text);
    }

    [Fact]
    public void Facing_an_estimated_stock_first_is_not_told()
    {
        string[] program = ["T1 M6 (D10 FLAT)", "S3000 M3", "G0 X10 Y10 Z5", "G1 Z0 F100", "X40", "G0 Z50"];
        Assert.Empty(Check(estimated: true, program));
        Assert.Single(Check(estimated: false, program));
    }

    [Fact]
    public void After_an_edit_the_spindle_is_checked_again_although_nothing_is_cut_again()
    {
        string program = "T1 M6 (D10 FLAT)\nS3000\nG0 X10 Y10 Z5\nG1 Z-2 F100\nX40\nX50\nG0 Z50";
        var before = MaterialSimulation.Run(Interpreter.Run(program), Block, 200);
        Assert.Single(CutCheck.Find(before, false));
        var after = MaterialSimulation.Run(Interpreter.Run(program.Replace("S3000", "S3000 M3")), Block, 200, previous: before);
        Assert.True(after.ReusedMoves > 0);
        Assert.Empty(CutCheck.Find(after, false));
        Assert.Equal(before.Cuts, after.Cuts);
    }

    private static string[] TwoTools(string first, string second, string change = "G0 Z100", string number = "T2 M6 (D6 FLAT)") =>
        ["T1 M6 (D10 FLAT)", "G49 S3000 M3", "G0 X10 Y10", first, "G1 Z-2 F100", "X40", change, number, "S3000 M3", "G0 X30 Y30", second, "G1 Z-2 F100", "X40", "G0 Z100", "M30"];

    [Theory]
    [InlineData("G43 H1 Z5", "G43 H2 Z5")]
    [InlineData("G43 H1 Z5", "Z5 H2")] // G43 stays on, H alone changes the length
    [InlineData("Z5", "Z5")] // never used: left to the control, or a part of a program
    [InlineData("G49 Z5", "H0 Z5")]
    public void Each_tool_with_its_own_length_is_fine(string first, string second) =>
        Assert.Empty(Check(TwoTools(first, second)));

    [Fact]
    public void A_length_left_from_the_tool_before_is_told_where_the_tool_comes_down()
    {
        var found = Assert.Single(Check(TwoTools("G43 H1 Z5", "Z5")));
        Assert.Equal(10, found.Line); // the rapid to Z5, before any cut
        Assert.StartsWith("T2 works with H1, the length of T1", found.Text);
    }

    [Theory]
    [InlineData("G0 G49 Z100", "Z5")]
    [InlineData("G0 Z100 H0", "Z5")]
    [InlineData("G0 G49 Z100", "H2 Z5")] // H without G43
    public void A_tool_without_its_length_is_told(string change, string second)
    {
        var found = Assert.Single(Check(TwoTools("G43 H1 Z5", second, change)));
        Assert.Equal(10, found.Line);
        Assert.StartsWith("T2 goes down to Z5 mm without its length", found.Text);
    }

    [Fact]
    public void The_length_may_come_at_a_height_where_nothing_can_be_hit()
    {
        Assert.Empty(Check(TwoTools("G43 H1 Z5", "Z90\nG43 H2 Z5", "G0 G49 Z200")));
        Assert.Single(Check(TwoTools("G43 H1 Z5", "Z10\nG43 H2 Z5", "G0 G49 Z200"))); // Z10: the tool stands out more than that
    }

    [Fact]
    public void An_H_that_is_of_no_tool_depends_on_the_control()
    {
        string[] program = TwoTools("G43 H1 Z5", "G43 H22 Z5");
        Assert.Contains("check that its length", Assert.Single(Check(program)).Text);
        var haas = CutCheck.Find(MaterialSimulation.Run(Interpreter.Run(string.Join("\n", program), new InterpreterOptions { Dialect = Dialect.Haas }), Block, 200), false);
        Assert.Equal(DiagnosticSeverity.Warning, haas.Single().Severity);
        Assert.Contains("alarm 332", haas.Single().Message);
    }

    [Fact]
    public void A_new_Haas_changes_the_length_with_the_tool()
    {
        var found = CutCheck.Find(MaterialSimulation.Run(Interpreter.Run(string.Join("\n", TwoTools("G43 H1 Z5", "Z5")), new InterpreterOptions { Dialect = Dialect.Haas }), Block, 200), false);
        Assert.Contains("NGC 100.21", Assert.Single(found).Message);
    }

    [Fact]
    public void LinuxCnc_takes_the_tool_in_the_spindle_without_H()
    {
        List<Diagnostic> Read(string second) => [.. CutCheck.Find(MaterialSimulation.Run(Interpreter.Run(
            string.Join("\n", TwoTools("G43 Z5", second)), new InterpreterOptions { Dialect = Dialect.LinuxCncNgc }), Block, 200), false)];
        Assert.Empty(Read("G43 Z5"));
        Assert.Empty(Read("G43 H0 Z5"));
        Assert.StartsWith("T2 works with H1", Assert.Single(Read("Z5")).Message); // the change does not take the new length
    }
}
