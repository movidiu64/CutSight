using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;

namespace CutSight.Core.Tests;

/// <summary>What an edit of a program must not change without a word: blocks that may be skipped, programs that are not there, parameters, the settings in comments.</summary>
public class SafeEditingTests
{
    private const string Head = "G21 G90 G54\nT1 M6\nS1000 M3\nG0 X0 Y0\nG43 Z5 H1\n";

    private static string Done(ProgramEdit edit)
    {
        Assert.True(edit.Refusal is null, edit.Refusal?.English);
        return edit.Apply();
    }

    private static InterpreterOptions On(Dialect dialect) => new() { Dialect = dialect };

    private static Vec3 End(string program) => Interpreter.Run(program).ProgrammedMoves[^1].End;

    private static string Skipped(string program) => string.Join('\n', program.Split('\n').Where(l => !l.StartsWith('/')));

    // ------------------------------------------------------------ the skip switch

    [Fact]
    public void After_a_block_that_may_be_skipped_a_place_stays_a_place()
    {
        string places = Head + "G1 X10 F100\n/G1 X20\nG1 X30\nX35 Y5\nM30\n";
        string steps = Done(DistanceForm.ToIncremental(places));
        Assert.Contains("G1 X10.", steps);
        Assert.Contains("X30\nG91 X5. Y5.\n", steps);
        Assert.Equal(End(places), End(steps));
        Assert.Equal(End(Skipped(places)), End(Skipped(steps)));

        string distances = Head + "G91 G1 X10 F100\n/X10\nX10\nM30\n";
        string back = Done(DistanceForm.ToAbsolute(distances));
        Assert.Equal(30, End(back).X, 6);
        Assert.Equal(20, End(Skipped(back)).X, 6);
    }

    [Fact]
    public void A_turn_that_hangs_on_a_block_that_may_be_skipped_is_refused()
    {
        var edit = PathTransform.Rotate(Head + "G1 X10 F100\n/G1 X20\nG1 Y30\nM30\n", 90);
        Assert.Contains("skip switch", edit.Refusal?.English);
        string turned = Done(PathTransform.Rotate(Head + "G1 X10 F100\n/G1 X20\nG1 X30 Y30\nM30\n", 90));
        Assert.Contains("G1 X-30 Y30", turned);
    }

    [Theory]
    [InlineData("/G91\nG1 X10 F100\nM30\n")]
    [InlineData("G1 X10 F100\nN10 /G91\nN20 X5\nM30\n")]
    public void Both_ways_of_the_skip_switch_are_checked(string program)
    {
        // With the switch on the places are the part's, with it off they are distances: only one of them could be shifted right.
        Assert.NotNull(OriginShift.Run(Head + program, new Vec3(10, 0, 0)).Refusal);
    }

    [Fact]
    public void A_division_is_no_skipped_block()
    {
        Assert.Equal(-1, ProgramEdit.SkipAt("G1 X[10/2]", false));
        Assert.Equal(-1, ProgramEdit.SkipAt("#1=#2/2", false));
        Assert.Equal(4, ProgramEdit.SkipAt("N10 /2 G1 X5", false));
        Assert.Equal(0, ProgramEdit.SkipAt("/#1=#2/2", false));
        Assert.Equal(-1, ProgramEdit.SkipAt("N10 X5 /Y5", true));
        Assert.Equal(3, ProgramEdit.SkipAt("12 /L X+5", true));
    }

    // ------------------------------------------------------------ calls of programs that are not there

    [Theory]
    [InlineData("G65 P9010 X50. Y30. Z-10. F200", true)]
    [InlineData("M98 P7777", false)]
    public void A_call_of_a_program_that_is_not_found_does_not_go_by_silently(string call, bool refused)
    {
        string program = "O1\n" + Head + "G1 Z-1 F100\n" + call + "\nG1 X10\nM30\n";
        ProgramEdit[] edits = [OriginShift.Run(program, new Vec3(10, 0, 0)), PathTransform.Mirror(program, true), PathTransform.Rotate(program, 90), PathTransform.Scale(program, 2)];
        Assert.All(edits, e =>
        {
            if (refused)
                Assert.Contains("Line 8", e.Refusal?.English);
            else
                Assert.Contains(e.Notes, n => n.Line == 7 && n.Text.English.Contains("not found"));
        });
    }

    // ------------------------------------------------------------ comments

    [Theory]
    [InlineData("STOCK D60 L40", "STOCK D60 L40 X10 Y-5 Z2")]
    [InlineData("STOCK D60 L40 Z1", "STOCK D60 L40 Z3 X10 Y-5")]
    [InlineData("STOCK D60 Z-40 Z0", "STOCK D60 Z-38 Z2 X10 Y-5")]
    [InlineData("STOCK X0,5 Y0 Z-20 X=100 Y80 Z0", "STOCK X10.5 Y-5 Z-18 X=110 Y75 Z2")]
    [InlineData("STOCK D50 X-120 X0", "STOCK D50 X-110 X10 Y-5 Z2")]
    [InlineData("CLAMP D20 X40 Y5 Z0 Z30", "CLAMP D20 X50 Y0 Z2 Z32")]
    [InlineData("VISE Y Z-5 W100 T30 C25", "VISE Y Z-3 W100 T30 C35")]
    [InlineData("ROTARY Y0 REVERSED", "ROTARY Y-5 Z2 REVERSED")]
    [InlineData("AXES A TABLE Y0 Z-50 FROM -30 TO 120 C TABLE X0 Y0 D400", "AXES A TABLE Y-5 Z-48 FROM -30 TO 120 C TABLE X10 Y-5 D400 Z2")]
    [InlineData("AXES B HEAD C TABLE X0", "AXES B HEAD C TABLE X10 Y-5")]
    [InlineData("G55 X100 Y0 Z0", "G55 X100 Y0 Z0")]
    [InlineData("T1 D10 FL30", "T1 D10 FL30")]
    public void The_settings_go_along_with_a_shift(string before, string after)
    {
        string shifted = Done(OriginShift.Run($"(CUTSIGHT {before})\n{Head}G1 Z-5 F100\nX20\nM30\n", new Vec3(10, -5, 2)));
        Assert.StartsWith($"(CUTSIGHT {after})\n", shifted);
        Assert.DoesNotContain(Interpreter.Run(shifted).Settings!.Messages, m => m.Message.Contains("is not read"));
    }

    [Fact]
    public void A_bar_on_the_axis_of_the_table_follows_the_table()
    {
        string shifted = Done(OriginShift.Run($"(CUTSIGHT STOCK D50 X-120 X0)\n(CUTSIGHT ROTARY Y0 Z-25)\n{Head}G1 Z-5 F100\nX20\nM30\n", new Vec3(0, 3, 5)));
        Assert.StartsWith("(CUTSIGHT STOCK D50 X-120 X0)\n(CUTSIGHT ROTARY Y3 Z-20)\n", shifted);
    }

    [Fact]
    public void A_round_blank_of_Klartext_and_a_round_stock_that_stay_are_named()
    {
        const string klartext = "0 BEGIN PGM A MM\n1 BLK FORM CYLINDER Z R50 L40 DIST+0\n2 TOOL CALL 1 Z S1000\n3 L X+10 Y+0 R0 FMAX M3\n4 L Z-5 F200\n5 L X+20\n6 L Z+50 FMAX M30\n7 END PGM A MM\n";
        Assert.Contains(OriginShift.Run(klartext, new Vec3(10, 0, 5)).Notes, n => n.Line == 1);
        Assert.Contains(PathTransform.Scale(klartext, 2).Notes, n => n.Line == 1);
        Assert.Empty(PathTransform.Rotate(klartext, 90).Notes);
        string round = "(CUTSIGHT STOCK D60 Z-40 Z0)\n" + Head + "G1 Z-5 F100\nX20\nM30\n";
        Assert.Contains(PathTransform.Scale(round, 2).Notes, n => n.Line == 0);
        Assert.Empty(PathTransform.Mirror(round, true).Notes);
    }

    [Fact]
    public void A_mirrored_stock_with_a_decimal_comma_and_the_rotary_axes_beside_it()
    {
        var edit = PathTransform.Mirror("(CUTSIGHT STOCK X0,5 Y0 Z-20 X=100 Y80 Z0)\n(CUTSIGHT AXES C TABLE X20 Y0)\n(CUTSIGHT ROTARY Y0 Z0)\n" + Head + "G1 X20 F100\nM30\n", true);
        Assert.StartsWith("(CUTSIGHT STOCK X-100. Y0 Z-20 X=-0.5 Y80 Z0)\n", Done(edit));
        Assert.Equal([1, 2], edit.Notes.Select(n => n.Line));
    }

    [Fact]
    public void The_settings_go_along_into_inches()
    {
        string inch = Done(UnitForm.ToInch("(CUTSIGHT STOCK X0 Y0 Z-25,4 X=101,6 Y50.8 Z0)\n(CUTSIGHT T1 D12,7)\n(CUTSIGHT AXES A TABLE Y0 Z-50.8 FROM -30 TO 120 C TABLE X0 Y0 D254)\n(CUTSIGHT G154 P2 X254 Y0 Z0)\n(CUTSIGHT G54.1 P3 X25.4)\n" + Head + "G1 X20 F100\nM30\n"));
        Assert.StartsWith("(CUTSIGHT STOCK X0 Y0 Z-1 X=4 Y2 Z0)\n(CUTSIGHT T1 D0.5)\n(CUTSIGHT AXES A TABLE Y0 Z-2 FROM -30 TO 120 C TABLE X0 Y0 D10)\n(CUTSIGHT G154 P2 X10 Y0 Z0)\n(CUTSIGHT G54.1 P3 X1)\n", inch);
    }

    // ------------------------------------------------------------ units

    [Fact]
    public void Lengths_and_factors_of_each_control_in_the_other_units()
    {
        string path = "T1 M6\nG0 X1. Y0 S1000 M3\nG43 Z0.5 H1\nG1 X1. F10.\nM30\n";
        Assert.Contains("G64 P0.051 Q0.025\n", Done(UnitForm.ToMillimetres("G20 G90 G54\nG64 P0.002 Q0.001\n" + path, On(Dialect.LinuxCncNgc))));
        Assert.Contains("G187 P3 E0.254\n", Done(UnitForm.ToMillimetres("G20 G90 G54\nG187 P3 E0.01\n" + path, On(Dialect.Haas))));
        Assert.Contains("G05.1 Q1 R5\n", Done(UnitForm.ToMillimetres("G20 G90 G54\nG05.1 Q1 R5\n" + path, On(Dialect.Fanuc))));
        string tapped = Done(UnitForm.ToMillimetres("G20 G90 G54\n" + path.Replace("M30", "G84 X1. Y1. Z-0.5 R0.1 F50. J2\nX2. J3\nG80\nM30"), On(Dialect.Haas)));
        Assert.Contains("R2.54 F1270. J2\nX50.8 J3\n", tapped);
    }

    [Fact]
    public void Ordinary_pecking_goes_into_inches()
    {
        const string program = "G21 G90 G54\nT3 M6\nS2500 M3\nG0 X25. Y16.\nG43 H3 Z50.\nG83 G98 Z-22. R2. Q5. F250\nX40.\nG80\nG0 Z50.\nM30\n";
        string inch = Done(UnitForm.ToInch(program));
        Assert.Contains("G83 G98 Z-0.8661 R0.0787 Q0.1969", inch);
        Assert.Equal(Interpreter.Run(program).ProgrammedMoves.Count, Interpreter.Run(inch).ProgrammedMoves.Count);
    }

    // ------------------------------------------------------------ numbers of blocks

    [Fact]
    public void Numbers_of_parameters_are_no_block_numbers()
    {
        const string program = "O1\nN1 G21 G90 G54\nN2 G10 L52\nN1820 P1 R2\nN3003 R01000100\nN3 G11\nN4 T1 M6\nN5 G0 X10 Y0 S1000 M3\nN6 M30\n";
        Assert.Equal("O1\nN10 G21 G90 G54\nN20 G10 L52\nN1820 P1 R2\nN3003 R01000100\nN30 G11\nN40 T1 M6\nN50 G0 X10 Y0 S1000 M3\nN60 M30\n", Done(Renumber.Run(program, new RenumberOptions())));
        Assert.Contains("G10 L52\nN1820 P1 R2\nN3003 R01000100\nG11\n", Done(Renumber.Run(program, new RenumberOptions(NumberedLines.None))));
        Assert.Contains("Line 4", UnitForm.ToInch(program).Refusal?.English);
        Assert.Contains("N1820 P1 R2\n", Done(PathTransform.Scale(program.Replace("N2 ", "N1 G0 X0 Y0\nN1 G2 X10 Y0 R5 F100\nN2 "), 2)));
    }

    [Fact]
    public void A_jump_on_an_input_keeps_its_target()
    {
        const string program = "O1\nN1 G21 G90 G54\nN2 T1 M6\nN3 G0 X1. Y0 S1000 M3\nN4 M96 P6 Q2\nN5 G4 P1.\nN6 G1 X2. F10.\nN7 M30\n";
        Assert.Contains("M96 P60 Q2\n", Done(Renumber.Run(program, new RenumberOptions(), On(Dialect.Haas))));
        Assert.Contains("M96 P6 Q2\nG4 P1.\nN6 G1", Done(Renumber.Run(program, new RenumberOptions(NumberedLines.None), On(Dialect.Haas))));
        Assert.Contains("M96 P6 Q2\n", Done(Renumber.Run(program, new RenumberOptions(), On(Dialect.Fanuc)))); // a program there
    }
}
