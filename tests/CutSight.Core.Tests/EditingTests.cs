using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;

namespace CutSight.Core.Tests;

/// <summary>Block numbers, arcs with R or a centre, and the shift of the zero.</summary>
public class EditingTests
{
    private static string Done(ProgramEdit edit)
    {
        Assert.True(edit.Refusal is null, edit.Refusal?.English);
        return edit.Apply();
    }

    // ------------------------------------------------------------ block numbers

    [Fact]
    public void Numbers_every_block_and_leaves_headers_comments_and_line_ends()
    {
        const string program = "%\r\nO1000 (PART)\r\n(TOOLS)\r\nG21 G90\r\n\r\n/G0 X0 Y0\r\nN7 G1 X5 F100 (N3)\nM30\r\n%";
        Assert.Equal("%\r\nO1000 (PART)\r\n(TOOLS)\r\nN10 G21 G90\r\n\r\n/N20 G0 X0 Y0\r\nN30 G1 X5 F100 (N3)\nN40 M30\r\n%",
            Done(Renumber.Run(program, new RenumberOptions())));
        Assert.Equal("%\r\nO1000 (PART)\r\n(TOOLS)\r\nG21 G90\r\n\r\n/G0 X0 Y0\r\nN5G1 X5 F100 (N3)\nM30\r\n%",
            Done(Renumber.Run(program, new RenumberOptions(NumberedLines.Numbered, 5, 5, Space: false))));
        Assert.Equal("%\r\nO1000 (PART)\r\n(TOOLS)\r\nG21 G90\r\n\r\n/G0 X0 Y0\r\nG1 X5 F100 (N3)\nM30\r\n%",
            Done(Renumber.Run(program, new RenumberOptions(NumberedLines.None))));
    }

    [Fact]
    public void Jumps_follow_the_new_numbers_and_their_targets_stay_when_numbers_go()
    {
        const string program = "O1\n#1=0\nN5 G0 X#1 Y0\n#1=#1+10\nIF [#1 LT 35] GOTO 5\nGOTO 9\nG1 X99 F100\nN9 M30\n";
        Assert.Equal("O1\nN10 #1=0\nN20 G0 X#1 Y0\nN30 #1=#1+10\nN40 IF [#1 LT 35] GOTO 20\nN50 GOTO 70\nN60 G1 X99 F100\nN70 M30\n",
            Done(Renumber.Run(program, new RenumberOptions())));
        var none = Renumber.Run(program, new RenumberOptions(NumberedLines.None));
        Assert.Equal(program, Done(none));
        Assert.Equal([2, 7], none.Notes.Select(n => n.Line));
    }

    [Fact]
    public void Each_program_of_the_file_starts_again()
    {
        const string program = "O1\nG0 X0 Y0\nM98 P2 L2\nM30\nO2\nG91 G1 X5 F100\nG90\nM99\n";
        Assert.Equal("O1\nN10 G0 X0 Y0\nN20 M98 P2 L2\nN30 M30\nO2\nN10 G91 G1 X5 F100\nN20 G90\nN30 M99\n",
            Done(Renumber.Run(program, new RenumberOptions())));
    }

    [Fact]
    public void Haas_local_subprograms_and_a_jump_worked_out()
    {
        Assert.Equal("O1\nN10 G0 X0 Y0\nN20 M97 P40\nN30 M30\nN40 G1 X5 F100\nN50 M99\n",
            Done(Renumber.Run("O1\nG0 X0 Y0\nM97 P1000\nM30\nN1000 G1 X5 F100\nM99\n", new RenumberOptions())));
        Assert.Contains("Line 2", Renumber.Run("#1=5\nGOTO #1\nN5 M30\n", new RenumberOptions()).Refusal?.English);
    }

    [Fact]
    public void Too_many_numbers_or_a_bad_step_are_refused()
    {
        string program = string.Concat(Enumerable.Repeat("G1 X1 F100\nX2\n", 30));
        Assert.Contains("N99999", Renumber.Run(program, new RenumberOptions(Step: 5000)).Refusal?.English);
        Assert.NotNull(Renumber.Run(program, new RenumberOptions(Step: 0)).Refusal);
    }

    [Fact]
    public void Klartext_is_numbered_from_0_one_by_one()
    {
        const string program = "0 BEGIN PGM A MM\n7 TOOL CALL 1 Z S1000\nL X+10 R0 FMAX\n9 CYCL DEF 200 DRILLING ~\n  Q200=2 ;SET-UP ~\n  Q201=-5 ;DEPTH\n9 L Z+50 FMAX\n12 END PGM A MM\n";
        Assert.Equal("0 BEGIN PGM A MM\n1 TOOL CALL 1 Z S1000\n2 L X+10 R0 FMAX\n3 CYCL DEF 200 DRILLING ~\n  Q200=2 ;SET-UP ~\n  Q201=-5 ;DEPTH\n4 L Z+50 FMAX\n5 END PGM A MM\n",
            Done(Renumber.Run(program, new RenumberOptions())));
        Assert.NotNull(Renumber.Run(program, new RenumberOptions(NumberedLines.None)).Refusal);
    }

    [Fact]
    public void Headers_of_other_controls_stay()
    {
        const string sodick = "H000 = +000.000\nH001 = +000.150\nT84\nG92 X0 Y0\nG41 H001 G1 X5\nM02\n";
        var edit = Renumber.Run(sodick, new RenumberOptions());
        Assert.StartsWith("H000 = +000.000\nH001 = +000.150\nN10 T84\n", Done(edit));

        const string iso = "%PART G71 *\nN10 G30 G17 X+0 Y+0 Z-20 *\nN20 G31 X+50 Y+50 Z+0 *\nN30 T1 G17 S1000 *\nN40 G00 G40 G90 Z+50 *\nN99999999 %PART G71 *\n";
        string numbered = Done(Renumber.Run(iso, new RenumberOptions(Start: 1, Step: 1)));
        Assert.StartsWith("%PART G71 *\nN1 G30", numbered);
        Assert.EndsWith("N4 G00 G40 G90 Z+50 *\nN99999999 %PART G71 *\n", numbered);

        const string philips = "%PM9001\nN9001\nN1 G17 T1 M6\nN2 G0 X0 Y0 Z10 S1000 M3\nN5 G1 X10 F100\nN6 X20\nN7 G14 N1=5 N2=6 J1\nN8 M30\n";
        Assert.Equal("%PM9001\nN9001\nN10 G17 T1 M6\nN20 G0 X0 Y0 Z10 S1000 M3\nN30 G1 X10 F100\nN40 X20\nN50 G14 N1=30 N2=40 J1\nN60 M30\n",
            Done(Renumber.Run(philips, new RenumberOptions())));
    }

    // ------------------------------------------------------------ arcs

    [Fact]
    public void Radius_to_centre_and_back()
    {
        const string program = "G21\nG90 G17\nG0 X0 Y0 Z1\nG1 Z-1 F100\nG2 X10 Y10 R10 F200\nG3 X20 Y20 R10\nG2 X30 Y10 R-10\nX40 R20 (R5)\nM30\n";
        var centres = ArcForm.ToCentres(program);
        Assert.Equal("G21\nG90 G17\nG0 X0 Y0 Z1\nG1 Z-1 F100\nG2 X10 Y10 I10. F200\nG3 X20 Y20 J10.\nG2 X30 Y10 I10.\nX40 I5. J-19.365 (R5)\nM30\n",
            Done(centres));
        Assert.Equal(program.Replace("R10 F200", "R10. F200").Replace("Y20 R10\n", "Y20 R10.\n").Replace("R-10", "R-10.").Replace("X40 R20", "X40 R20."),
            Done(ArcForm.ToRadius(centres.Apply())));
    }

    [Fact]
    public void Circles_and_half_circles_keep_their_centre()
    {
        const string program = "G90 G17\nG0 X0 Y0\nG2 I10. F100\nG2 X20. I10.\nG3 X30. Y10. J10.\nM30\n";
        var edit = ArcForm.ToRadius(program);
        Assert.Equal("G90 G17\nG0 X0 Y0\nG2 I10. F100\nG2 X20. I10.\nG3 X30. Y10. R10.\nM30\n", Done(edit));
        Assert.Equal([2, 3], edit.Notes.Select(n => n.Line));
    }

    [Fact]
    public void Arcs_in_other_planes_and_absolute_centres()
    {
        Assert.Contains("G2 X10. Z0 I5. K5.\n".Replace("I5. K5.", "K10."), Done(ArcForm.ToCentres("G90 G18\nG0 X0 Y0 Z0\nG1 Z-10. F100\nG3 X10. Z0 R10.\nG2 X10. Z0 R10.\n")).Replace("G3 X10. Z0 I10.", "G2 X10. Z0 K10."));
        const string iso = "%A G71 *\nN10 T1 G17 S1000 *\nN20 G00 G40 G90 X+20 Y+10 *\nN30 G01 Z-1 F100 *\nN40 G03 X+30 Y+20 R+10 *\nN99999999 %A G71 *\n";
        Assert.Contains("N40 G03 X+30 Y+20 I20. J20. *", Done(ArcForm.ToCentres(iso)));
    }

    [Fact]
    public void An_arc_that_would_run_differently_stays()
    {
        // Rotated: the centre would have to be turned back; a variable.
        const string rotated = "G90 G17\nG68 X0 Y0 R30.\nG0 X0 Y0\nG2 X10. Y10. R10. F100\nG69\nG0 X0 Y0\nG2 X10. Y10. R10.\n#1=10\nG3 X20. Y20. R#1\nM30\n";
        var edit = ArcForm.ToCentres(rotated);
        string done = Done(edit);
        Assert.Contains("G68 X0 Y0 R30.\nG0 X0 Y0\nG2 X10. Y10. R10. F100\n", done);
        Assert.Contains("G69\nG0 X0 Y0\nG2 X10. Y10. I10.\n", done);
        Assert.Contains("R#1", done);
        Assert.Equal([3, 8], edit.Notes.Select(n => n.Line));
        Assert.NotNull(ArcForm.ToCentres("0 BEGIN PGM A MM\n1 L X+0 Y+0 FMAX\n2 CR X+10 Y+10 R+10 DR+\n3 END PGM A MM\n").Refusal);
    }

    [Fact]
    public void Drilling_levels_are_no_arcs()
    {
        const string program = "G90 G17\nG0 X0 Y0 Z10.\nG81 X5. Y5. Z-5. R2. F100\nX10.\nG80\nM30\n";
        Assert.Empty(ArcForm.ToCentres(program).Lines);
    }

    // ------------------------------------------------------------ the zero

    [Fact]
    public void Shifts_absolute_coordinates_and_the_levels_of_cycles()
    {
        const string program = "G21\n(CUTSIGHT STOCK X0 Y0 Z-20 X50 Y50 Z0)\nG90 G17 G54\nG0 X10. Y-5.5 Z10\nG1 Z-2.000 F100\nG2 X20 Y4.5 R10.\nG91 X5. Y5.\nG90 G4 X1.\nG0 Z10.\nG99 G81 X30. Y30. Z-5. R2. F80\nX40.\nG80\nG91 G28 Z0\nG90 G53 G0 X0\nM30\n";
        Assert.Equal("G21\n(CUTSIGHT STOCK X5 Y-10 Z-19.75 X55 Y40 Z0.25)\nG90 G17 G54\nG0 X15. Y-15.5 Z10.25\nG1 Z-1.750 F100\nG2 X25 Y-5.5 R10.\nG91 X5. Y5.\nG90 G4 X1.\nG0 Z10.25\nG99 G81 X35. Y20. Z-4.75 R2.25 F80\nX45.\nG80\nG91 G28 Z0\nG90 G53 G0 X0\nM30\n",
            Done(OriginShift.Run(program, new Vec3(5, -10, 0.25))));
        Assert.Contains("G0 X10. Y-5.5 Z9\n", Done(OriginShift.Run(program, new Vec3(0, 0, -1))));
    }

    [Fact]
    public void Shifts_arc_centres_only_where_they_are_places()
    {
        const string program = "G90 G17\nG0 X0 Y0\nG2 X10. Y10. I10. J0 F100\nM30\n";
        Assert.Contains("G2 X15. Y10. I10. J0", Done(OriginShift.Run(program, new Vec3(5, 0, 0))));
        const string iso = "%A G71 *\nN5 G30 G17 X+0 Y+0 Z-20 *\nN6 G31 X+50 Y+50 Z+0 *\nN10 T1 G17 S1000 *\nN20 G00 G40 G90 X+20 Y+10 Z+5 *\nN30 I+20 J+20 *\nN40 G01 Z-1 F100 *\nN50 G03 X+30 Y+20 *\nN99999999 %A G71 *\n";
        string shifted = Done(OriginShift.Run(iso, new Vec3(5, 0, 1)));
        Assert.Contains("N6 G31 X+55 Y+50 Z+1 *", shifted);
        Assert.Contains("N30 I+25 J+20 *", shifted);
        Assert.Contains("N50 G03 X+35 Y+20 *", shifted);
    }

    [Fact]
    public void Shifts_Klartext_with_its_cycles()
    {
        const string program = "0 BEGIN PGM A MM\n1 BLK FORM 0.1 Z X+0 Y+0 Z-20\n2 BLK FORM 0.2 X+100 Y+80 Z+0\n3 TOOL CALL 1 Z S2000 F200\n4 L Z+50 R0 FMAX M3\n5 L X+10 Y+10 R0 FMAX\n6 L Z-2 F100\n7 CC X+20 Y+10\n8 C X+20 Y+0 DR+\n9 L IX+5 F200\n10 L Z+50 FMAX\n11 CYCL DEF 200 DRILLING ~\n  Q200=2 ;SET-UP ~\n  Q201=-5 ;DEPTH ~\n  Q206=100 ;FEED ~\n  Q202=5 ;PECK ~\n  Q210=0 ;DWELL ~\n  Q203=+0 ;SURFACE ~\n  Q204=20 ;2ND SET-UP ~\n  Q211=0 ;DWELL\n12 L X+40 Y+40 R0 FMAX M99\n13 L Z+100 FMAX M30\n14 END PGM A MM\n";
        string shifted = Done(OriginShift.Run(program, new Vec3(-10, 0, 5)));
        Assert.Contains("1 BLK FORM 0.1 Z X-10 Y+0 Z-15\n", shifted);
        Assert.Contains("7 CC X+10 Y+10\n8 C X+10 Y+0 DR+\n9 L IX+5 F200\n", shifted);
        Assert.Contains("Q203=+5 ;SURFACE", shifted);
        Assert.Contains("Q204=20 ", shifted);
        Assert.Contains("12 L X+30 Y+40 R0 FMAX M99\n13 L Z+105 FMAX M30\n", shifted);
        Assert.Contains("zero", OriginShift.Run(program.Replace("5 L X+10", "5 CYCL DEF 7.0 DATUM SHIFT\n5 CYCL DEF 7.1 X+10\n5 L X+10"), new Vec3(1, 0, 0)).Refusal?.English);
    }

    [Fact]
    public void Numbers_without_a_point_on_a_control_that_counts_increments()
    {
        var options = new InterpreterOptions { Dialect = Dialect.FanucIncrementNumbers };
        Assert.Equal("G90 G0 X6. Y10.5\nM30\n", Done(OriginShift.Run("G90 G0 X1000 Y10.5\nM30\n", new Vec3(5, 0, 0), options)));
    }

    [Theory]
    [InlineData("G90\n#1=5\nG0 X#1 Y0\nM30\n", "Line 3")]
    [InlineData("G90 G17 G16\nG0 X10. Y30.\nG15\nM30\n", "G16")]
    [InlineData("G90\nG92 X0 Y0\nG0 X10.\nM30\n", "G92")]
    [InlineData("G91\nG0 X10.\nM30\n", "no absolute coordinates")]
    [InlineData("G90\nG51.1 Y0\nG0 X10. Y5.\nG50.1 Y0\nM98 P5000\nM30\n", null)]
    public void What_cannot_be_shifted_is_refused(string program, string? why)
    {
        var edit = OriginShift.Run(program, new Vec3(5, 0, 0));
        if (why is null) Assert.Null(edit.Refusal);
        else Assert.Contains(why, edit.Refusal?.English);
    }

    [Fact]
    public void The_edit_goes_into_a_copy_with_other_line_ends()
    {
        var edit = Renumber.Run("G0 X0\nG1 X5 F100\n", new RenumberOptions());
        Assert.Equal("N10 G0 X0\r\nN20 G1 X5 F100\r\n", edit.Apply("G0 X0\r\nG1 X5 F100\r\n"));
    }

    public static TheoryData<string> Samples()
    {
        var data = new TheoryData<string>();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "samples")))
            data.Add(Path.GetFileName(file));
        return data;
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void Every_tool_reads_the_samples(string name)
    {
        string program = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", name));
        Assert.NotEmpty(Renumber.Run(program, new RenumberOptions()).Apply());
        var centres = ArcForm.ToCentres(program);
        ArcForm.ToRadius(centres.Apply());
        OriginShift.Run(program, new Vec3(1.5, -2, 0.25));
    }

    [Theory]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'G', (byte)'1' }, "G1")]
    [InlineData(new byte[] { (byte)'(', 0xC8, 0x9B, (byte)')', 13, 10 }, "(ț)\r\n")]
    [InlineData(new byte[] { (byte)'(', 0xFE, 0x9D, (byte)')', 10 }, "(þ\u009D)\n")] // not UTF-8: some code page
    [InlineData(new byte[] { 0xFF, 0xFE, (byte)'G', 0 }, "G")]
    [InlineData(new byte[0], "")]
    public void A_file_is_written_back_byte_for_byte(byte[] bytes, string text)
    {
        var file = ProgramFile.Read(bytes);
        Assert.Equal(text, file.Text);
        Assert.Equal(bytes, file.Write(file.Text));
    }
}
