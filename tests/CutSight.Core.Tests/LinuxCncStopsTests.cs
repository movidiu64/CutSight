using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>LinuxCNC: where its documentation says that it stops with an error, and the program beside it that runs.</summary>
public class LinuxCncStopsTests
{
    private const string Start = "G21 G90 G0 X0 Y0 Z5\n", Compensated = Start + "G41.1 D4 F100\nG1 X10\n";

    private static List<Diagnostic> Said(string program) =>
        [.. Interpreter.Run(program, new InterpreterOptions { Dialect = Dialect.LinuxCncNgc }).Diagnostics.Where(d => d.Severity != DiagnosticSeverity.Info)];

    private static List<string> Errors(string program) => [.. Said(program).Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Message)];

    [Theory]
    [InlineData("G28", "G28")]
    [InlineData("G30 Z9", "G30")]
    [InlineData("G53 G0 Z0", "G53")]
    [InlineData("G55", "G55")]
    [InlineData("G59.1", "G59.1")]
    [InlineData("G38.2 X30", "G38.2")]
    [InlineData("G81 X1 Z-1 R1", "G81")]
    public void These_codes_need_compensation_off(string line, string code)
    {
        const string before = "G28.1\nG30.1\nG10 L2 P2 X1\nG10 L2 P7 X1\n";
        Assert.Equal($"{code} with cutter compensation on: LinuxCNC stops with an error.", Assert.Single(Errors(before + Compensated + line)));
        Assert.Empty(Errors(before + Compensated + "G40 G1 X20\n" + line));
    }

    [Fact]
    public void A_G40_of_the_same_block_comes_first() =>
        Assert.Empty(Errors("G10 L2 P2 X1\n" + Compensated + "G40 G55\nG0 X30"));

    [Theory]
    [InlineData("G93 G1 X10 F2\nG1 X20")]
    [InlineData("G93 G1 X10 F2\nX20")]
    [InlineData("G93 F2\nG1 X20")]
    [InlineData("G93 G1 X10 F2\nG2 X20 R5")]
    public void In_inverse_time_every_cutting_line_needs_its_F(string lines) =>
        Assert.StartsWith("G93 (inverse time): every line with G1, G2 or G3 needs its own F.", Assert.Single(Errors(Start + lines)));

    [Theory]
    [InlineData("G93 G1 X10 F2\nX20 F3\nG0 X0\nX5\nM5\nG94 G1 X2 F100\nX3")]
    [InlineData("G93 G1 X10 F2\nG4 P1\nG94 F100 G1 X20")]
    public void Inverse_time_with_an_F_on_each_cutting_line_runs(string lines) => Assert.Empty(Errors(Start + lines));

    [Theory]
    [InlineData("G93 F2 G81 X1 Z-1 R1", "G81 in inverse time (G93): LinuxCNC stops with an error.")]
    [InlineData("F100 G99 G86 X1 Z-1 R1 P1", "G86 with the spindle stopped (no M3 or M4): LinuxCNC stops with an error.")]
    [InlineData("F100 M3 S500 G99 G82 X1 Z-1 R1 P-1", "G82 with a negative P: LinuxCNC stops with an error; there is no pause.")]
    [InlineData("G43 H-1", "G43 with a negative H: LinuxCNC stops with an error.")]
    [InlineData("F100 M3 S500 G73 X1 Z-5 R1 Q0", "G73 needs a peck depth Q above 0: LinuxCNC stops with an error; the hole is drilled in one go.")]
    public void Cycles_and_offsets_with_wrong_values(string line, string error) => Assert.Equal(error, Assert.Single(Errors(Start + line)));

    [Theory]
    [InlineData("F100 M3 S500 G99 G86 X1 Z-1 R1 P1")]
    [InlineData("F100 M3 S500\nG99 G82 X1 Z-1 R1 P0")]
    [InlineData("M6 T1 G43 H1")]
    public void The_right_values_run(string line) => Assert.Empty(Errors(Start + line));

    [Fact]
    public void The_move_after_G40_is_at_least_as_long_as_the_cutter_is_wide()
    {
        Assert.Equal("The move after G40 is 1 mm long, less than the cutter diameter 4: LinuxCNC stops with an error.", Assert.Single(Errors(Compensated + "G40\nG1 X11")));
        Assert.Empty(Errors(Compensated + "G40\nG1 X14"));
        Assert.Empty(Errors(Compensated + "G40 G0 Z6\nX11")); // up first
    }

    [Theory]
    [InlineData(Compensated + "G40\nG2 X20 R5")]
    [InlineData(Compensated + "G18")]
    [InlineData(Start + "G41.1 D8 F100\nG1 X10\nY10\nG3 X8 Y12 I-2 J0\nG1 X0")]
    public void Nothing_speaks_of_Fanuc(string program)
    {
        var said = Said(program);
        Assert.NotEmpty(said);
        Assert.DoesNotContain(said, d => d.Message.Contains("Fanuc") || d.Message.Contains("PS00"));
    }
}
