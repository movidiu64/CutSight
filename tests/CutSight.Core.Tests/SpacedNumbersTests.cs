using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Spaces inside a number: Y- 5, X1 0.5. Fanuc takes them out (B-64604EN/01, J.3, p. 1698).</summary>
public class SpacedNumbersTests
{
    private static Toolpath Run(string program, Dialect? dialect = null, MachineKind machine = MachineKind.Mill) =>
        Interpreter.Run(program, new InterpreterOptions { Dialect = dialect ?? Dialect.Generic, Machine = machine });

    private static List<Diagnostic> Told(Toolpath path) => [.. path.Diagnostics.Where(d => d.Message.Contains("space", StringComparison.OrdinalIgnoreCase))];

    [Theory]
    [InlineData("G1 Y- 5 F100", "G1 Y-5  F100", "G1 Y-5 F100")]
    [InlineData("G1 X1 0.5 Y2", "G1 X10.5  Y2", "G1 X10.5 Y2")]
    [InlineData("X + 1 0 . 5Z1", "X +10.5    Z1", "X +10.5Z1")]
    [InlineData("X1\t0", "X10 ", "X10")]
    [InlineData("M9 8 P12 34", "M98  P1234 ", "M98 P1234")]
    [InlineData(",R 1 0 X1 (Y- 5) Z- 1", ",R 10  X1 (Y- 5) Z-1 ", ",R 10 X1 (Y- 5) Z-1")]
    // These stay.
    [InlineData("G 1 X 5 Y -2.5", null, null)]
    [InlineData("X5 -3", null, null)]
    [InlineData("X1.5 .5", null, null)]
    [InlineData("N1 0 G1 X5 (X1 0) ; Y- 5", null, null)]
    [InlineData("O1 000", null, null)]
    [InlineData("GOTO 1 0", null, null)]
    [InlineData("IF [#1 EQ 1 0] GOTO 1 0", null, null)]
    [InlineData("DPRNT[X1 0 Y- 5]", null, null)]
    [InlineData("M98 <PART 1 X1 0>", null, null)]
    [InlineData("X#1 0", null, null)]
    [InlineData("X- Y5", null, null)]
    [InlineData("% X1 0", null, null)]
    [InlineData("(OPEN X1 0", null, null)]
    public void What_is_closed(string line, string? closed, string? written)
    {
        Assert.Equal(closed ?? line, SpacedNumbers.Close(line));
        Assert.Equal(written ?? line, SpacedNumbers.Written(line));
        Assert.Equal(line.Length, SpacedNumbers.Close(line).Length);
    }

    private const string Spaced = "G21 G90 G17 F1 00\nG0 X1 0.5 Y- 5\nG1 Z- 1\nX2 0\nM30", Plain = "G21 G90 G17 F100\nG0 X10.5 Y-5\nG1 Z-1\nX20\nM30";

    public static TheoryData<Dialect> Mills => [Dialect.Generic, Dialect.Fanuc, Dialect.Haas, Dialect.LinuxCncNgc];

    [Theory]
    [MemberData(nameof(Mills))]
    public void The_same_moves_as_without_them(Dialect dialect)
    {
        var path = Run(Spaced, dialect);
        Assert.Null(PathCheck.Same(Run(Plain, dialect), path));
        Assert.All(path.ProgrammedMoves.Where(m => !m.IsRapid), m => Assert.Equal(100, m.Feed));
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void A_space_between_digits_is_told_on_each_line_and_one_after_the_sign_is_not()
    {
        var told = Told(Run(Spaced, Dialect.Fanuc));
        Assert.Equal([(0, "F1 00", "F100"), (1, "X1 0.5", "X10.5"), (3, "X2 0", "X20")],
            told.Select(d => (d.Line, d.Message.Split(" has a space")[0], d.Message.Split("read as ")[1].Split(". If")[0])));
        Assert.All(told, d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
        Assert.Empty(Told(Run("G21 G90 F100\nG1 X5 Y- 5\nM30", Dialect.Fanuc)));
    }

    [Fact]
    public void For_Haas_and_an_unknown_control_it_is_an_assumption()
    {
        foreach (var dialect in new[] { Dialect.Haas, Dialect.Generic })
        {
            var told = Assert.Single(Told(Run("G21 G90 F100\nG1 X5 Y- 5\nX- 2\nM30", dialect)));
            Assert.Equal((1, DiagnosticSeverity.Info, DiagnosticKind.Assumption), (told.Line, told.Severity, told.Kind));
        }
    }

    [Fact]
    public void A_lathe_and_a_subprogram_of_its_own_file()
    {
        var lathe = Run("G21 G90 G18 G99\nT0101\nG0 X5 0 Z2\nG1 Z- 20 F0.2\nM30", Dialect.FanucLathe, MachineKind.Lathe);
        Assert.Equal(new Vec3(25, 0, -20), lathe.ProgrammedMoves[^1].End);
        var path = Interpreter.Run("G21 G90 F100\nM98 P12\nM30", new InterpreterOptions { Dialect = Dialect.Fanuc, Machine = MachineKind.Mill, SubprogramSource = _ => ("O0012\nG1 X1 2 Y- 3\nM99", "O0012.nc") });
        Assert.Equal((12.0, -3.0), (path.ProgrammedMoves[^1].End.X, path.ProgrammedMoves[^1].End.Y));
        Assert.Equal(1, Assert.Single(Told(path)).Line);
    }

    [Theory]
    [InlineData("heidenhain")]
    [InlineData("philips")]
    public void Other_controls_are_as_they_were(string control)
    {
        var path = Run("G90 G17 F100\nG1 X1 0.5\nM30", control == "philips" ? Dialect.Philips432 : Dialect.HeidenhainIso);
        Assert.DoesNotContain(path.ProgrammedMoves, m => m.End.X == 10.5);
        Assert.Contains(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void One_press_takes_the_space_out()
    {
        string[] lines = Spaced.Split('\n');
        var told = Told(Run(Spaced, Dialect.Fanuc))[1];
        Assert.Equal(new LineFix("Write the number without the space", 1, "G0 X10.5 Y-5"), LineFix.For(lines, told.Line, told.Message));
    }

    [Fact]
    public void The_editing_tools_ask_for_plain_numbers_and_one_of_them_makes_these()
    {
        var options = new InterpreterOptions { Dialect = Dialect.Fanuc, Machine = MachineKind.Mill };
        foreach (var edit in new[]
        {
            OriginShift.Run(Spaced, new Vec3(1, 0, 0), options), PathTransform.Mirror(Spaced, true, options), PathTransform.Scale(Spaced, 2, options), UnitForm.Swap(Spaced, options),
            DistanceForm.ToIncremental(Spaced, options), ArcForm.ToRadius(Spaced, options), FeedsByPercent.Run(Spaced, 50, 100, null, options),
        })
        {
            Assert.Equal("Line 1 has a space inside a number. Take it out first, with \"Tidy the spaces\".", edit.Refusal?.English);
            Assert.Equal(Spaced, edit.Apply());
        }
        var tidy = Spacing.Run(Spaced + "\n#1=5 X1 0 (X1 0)", true, options);
        Assert.Null(tidy.Refusal);
        Assert.StartsWith(Plain, tidy.Apply());
        Assert.DoesNotContain(" ", Spacing.Run(Spaced, false, options).Apply());
        // Block numbers can be written: that leaves the numbers alone.
        var numbered = Renumber.Run(Spaced, new RenumberOptions(NumberedLines.All, 10, 10, true), options);
        Assert.Null(numbered.Refusal);
        Assert.Contains("X1 0.5 Y- 5", numbered.Apply());
    }
}
