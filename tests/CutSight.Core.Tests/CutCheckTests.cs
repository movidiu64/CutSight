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
}
