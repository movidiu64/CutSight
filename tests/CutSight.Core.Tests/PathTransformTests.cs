using CutSight.Core.Editing;
using CutSight.Core.GCode;

namespace CutSight.Core.Tests;

/// <summary>Mirror, turn and scale a program, and the blanks between its words.</summary>
public class PathTransformTests
{
    private static string Done(ProgramEdit edit)
    {
        Assert.True(edit.Refusal is null, edit.Refusal?.English);
        return edit.Apply();
    }

    private const string Contour = "G21 G90 G17\n(CUTSIGHT STOCK X0 Y0 Z-10 X60 Y40 Z0)\nT1 M6 (D8 FLAT)\nG0 X-10. Y5.\nG1 Z-2. F200\nG41 D1 X5. Y5.\nG2 X15. Y15. I10. J0.\nG3 X25 Y25 R10 F150\nG91 G1 X5. Y-2.5\nG90 G40 X50 Y0\nM30\n";

    [Fact]
    public void Mirrored_in_X_the_arcs_and_the_side_of_the_tool_change()
    {
        string mirrored = Done(PathTransform.Mirror(Contour, alongX: true));
        Assert.Equal("G21 G90 G17\n(CUTSIGHT STOCK X-60 Y0 Z-10 X0 Y40 Z0)\nT1 M6 (D8 FLAT)\nG0 X10. Y5.\nG1 Z-2. F200\nG42 D1 X-5. Y5.\n"
            + "G3 X-15. Y15. I-10. J0.\nG2 X-25 Y25 R10 F150\nG91 G1 X-5. Y-2.5\nG90 G40 X-50 Y0\nM30\n", mirrored);
        Assert.Equal(Contour, Done(PathTransform.Mirror(mirrored, alongX: true)));
        Assert.Contains("G3 X15. Y-15. I10. J0.\n", Done(PathTransform.Mirror(Contour, alongX: false)));
    }

    [Fact]
    public void Turned_by_90_degrees()
    {
        Assert.Equal("G21 G90 G17\n(CUTSIGHT STOCK X-40 Y0 Z-10 X0 Y60 Z0)\nT1 M6 (D8 FLAT)\nG0 X-5. Y-10.\nG1 Z-2. F200\nG41 D1 X-5. Y5.\n"
            + "G2 X-15. Y15. J10.\nG3 X-25 Y25 R10 F150\nG91 G1 X2.5 Y5.\nG90 G40 X0 Y50.\nM30\n".Replace("J10.\n", "I0. J10.\n"),
            Done(PathTransform.Rotate(Contour, 90)));
    }

    [Fact]
    public void A_turn_writes_the_axis_that_was_not_there()
    {
        const string program = "G90\nG0 X10. Y0.\nG1 X20. F100\nY10.\nG91 X-5.\nG2 X5. Y5. I5.\nM30\n";
        Assert.Equal("G90\nG0 X8.66 Y5.\nG1 X17.321 Y10. F100\nX12.321 Y18.66\nG91 X-4.33 Y-2.5\nG2 X1.83 Y6.83 I4.33 J2.5\nM30\n", Done(PathTransform.Rotate(program, 30)));
        Assert.Contains("Line 2", PathTransform.Rotate("G90\nG0 X10.\nY5.\nM30\n", 30).Refusal?.English);
        Assert.NotNull(PathTransform.Rotate(program, 360).Refusal);
    }

    [Fact]
    public void Scaled_in_X_and_Y_only()
    {
        string scaled = Done(PathTransform.Scale(Contour, 1.5));
        Assert.Contains("(CUTSIGHT STOCK X0 Y0 Z-10 X90 Y60 Z0)", scaled);
        Assert.Contains("G1 Z-2. F200\nG41 D1 X7.5 Y7.5\nG2 X22.5 Y22.5 I15. J0.\nG3 X37.5 Y37.5 R15 F150\nG91 G1 X7.5 Y-3.75\n", scaled);
        Assert.NotNull(PathTransform.Scale(Contour, 0).Refusal);
    }

    [Fact]
    public void Drilling_cycles_keep_their_levels()
    {
        const string program = "G90 G0 X10. Y10. Z5.\nG83 Z-10. R2. Q3. F100\nX20.\nG80\nM30\n";
        Assert.Equal("G90 G0 X-10. Y10. Z5.\nG83 Z-10. R2. Q3. F100\nX-20.\nG80\nM30\n", Done(PathTransform.Mirror(program, true)));
        Assert.Equal("G90 G0 X20. Y20. Z5.\nG83 Z-10. R2. Q3. F100\nX40.\nG80\nM30\n", Done(PathTransform.Scale(program, 2)));
    }

    [Fact]
    public void Arcs_in_the_other_planes()
    {
        const string program = "G90 G18\nG0 X0 Y5. Z0\nG2 X10. Z10. I10. K0 F100\nG19\nG2 Y15. Z0 J0 K-10.\nM30\n";
        string mirrored = Done(PathTransform.Mirror(program, true));
        Assert.Contains("G3 X-10. Z10. I-10. K0", mirrored);
        Assert.Contains("G19\nG2 Y15.", mirrored);
    }

    [Fact]
    public void Heidenhain_ISO_with_its_pole_and_blank()
    {
        const string program = "%A G71 *\nN5 G30 G17 X+0 Y+0 Z-20 *\nN6 G31 X+50 Y+30 Z+0 *\nN10 T1 G17 S1000 *\nN20 G00 G40 G90 X+20 Y+10 Z+5 *\nN30 I+20 J+20 *\nN40 G01 Z-1 F100 *\nN50 G03 X+30 Y+20 *\nN99999999 %A G71 *\n";
        string mirrored = Done(PathTransform.Mirror(program, true));
        Assert.Contains("N5 G30 G17 X-50 Y+0 Z-20 *\nN6 G31 X+0 Y+30 Z+0 *", mirrored);
        Assert.Contains("X-20 Y+10 Z+5 *\nN30 I-20 J+20 *", mirrored);
        Assert.Contains("N50 G02 X-30 Y+20 *", mirrored);
        Assert.Contains("N30 I-20 J+20 *\nN40 G01 Z-1 F100 *\nN50 G03 X-20 Y+30 *", Done(PathTransform.Rotate(program, 90)));
    }

    [Fact]
    public void Klartext_with_polar_moves_and_the_side()
    {
        const string program = "0 BEGIN PGM A MM\n1 BLK FORM 0.1 Z X+0 Y+0 Z-20\n2 BLK FORM 0.2 X+100 Y+80 Z+0\n3 TOOL CALL 1 Z S2000 F200 DR+0.1\n4 L Z+50 R0 FMAX M3\n5 L X-10 Y+10 R0 FMAX\n6 L Z-2 F100\n"
            + "7 L X+10 Y+10 RL\n8 CC X+20 Y+10\n9 C X+20 Y+0 DR+\n10 L IX+5 F200\n11 CR X+35 Y+10 R+10 DR+\n12 RND R2\n13 L X+35 Y+40\n14 CC X+35 Y+50\n15 LP PR+10 PA+30\n16 CP IPA+60 DR+\n17 L Z+50 R0 FMAX M30\n18 END PGM A MM\n";
        string mirrored = Done(PathTransform.Mirror(program, true));
        Assert.Contains("1 BLK FORM 0.1 Z X-100 Y+0 Z-20\n2 BLK FORM 0.2 X+0 Y+80 Z+0\n3 TOOL CALL 1 Z S2000 F200 DR+0.1\n", mirrored);
        Assert.Contains("5 L X+10 Y+10 R0 FMAX\n6 L Z-2 F100\n7 L X-10 Y+10 RR\n8 CC X-20 Y+10\n9 C X-20 Y+0 DR-\n10 L IX-5 F200\n11 CR X-35 Y+10 R+10 DR-\n12 RND R2\n", mirrored);
        Assert.Contains("15 LP PR+10 PA+150\n16 CP IPA-60 DR-\n", mirrored);
        string scaled = Done(PathTransform.Scale(program, 2));
        Assert.Contains("11 CR X+70 Y+20 R+20 DR+\n12 RND R4\n", scaled);
        Assert.Contains("15 LP PR+20 PA+30\n16 CP IPA+60 DR+\n", scaled);
        string turned = Done(PathTransform.Rotate(program, 90));
        Assert.Contains("1 BLK FORM 0.1 Z X-80 Y+0 Z-20\n2 BLK FORM 0.2 X+0 Y+100 Z+0\n", turned);
        Assert.Contains("10 L IX+0 F200".Replace("IX+0", "IY+5"), turned.Replace("IX+0 ", ""));
        Assert.Contains("15 LP PR+10 PA+120\n16 CP IPA+60 DR+\n", turned);
    }

    [Fact]
    public void A_wire_program_with_its_start_offset_and_taper()
    {
        const string program = "H001 = +000000.150000;\nTP 0.;\nTN 20.;\nG92 X5. Y0;\nG41 H001;\nG51 A0.;\nG01 X10.;\nA1.;\nY10.;\nG03 X0. Y20. I-10. J0.;\nM02;\n";
        string mirrored = Done(PathTransform.Mirror(program, true));
        Assert.Contains("G92 X-5. Y0;\nG42 H001;\nG52 A0.;\nG01 X-10.;\nA1.;\nY10.;\nG02 X0. Y20. I10. J0.;", mirrored);
        Assert.Contains("G92 X0. Y5.;", Done(PathTransform.Rotate(program, 90)));
    }

    [Fact]
    public void A_shift_of_the_zero_is_changed_too() =>
        Assert.Equal("G90\nG52 X-50. Y10.\nG0 X-10. Y5.\nG52 X0 Y0\nG1 X-1. F100\nM30\n",
            Done(PathTransform.Mirror("G90\nG52 X50. Y10.\nG0 X10. Y5.\nG52 X0 Y0\nG1 X1. F100\nM30\n", true)));

    [Theory]
    [InlineData("G90\n#1=5\nG0 X#1 Y0\nM30\n", "Line 3")]
    [InlineData("G90 G17\nG0 X10. Y0\nG68 X0 Y0 R30.\nG1 X20. F100\nG69\nM30\n", "Line")]
    [InlineData("0 BEGIN PGM A MM\n1 TOOL CALL 1 Z S2000\n2 CYCL DEF 7.0 DATUM SHIFT\n3 CYCL DEF 7.1 X+10\n4 L X+10 Y+0 R0 FMAX\n5 END PGM A MM\n", "zero")]
    public void What_cannot_be_mirrored_is_refused(string program, string why) =>
        Assert.Contains(why, PathTransform.Mirror(program, true).Refusal?.English);

    [Fact]
    public void The_samples_are_changed_or_refused_with_a_reason()
    {
        int done = 0;
        foreach (string file in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "samples")))
        {
            string program = File.ReadAllText(file);
            foreach (var edit in new[] { PathTransform.Mirror(program, true), PathTransform.Rotate(program, 30), PathTransform.Scale(program, 0.5), Spacing.Run(program, false) })
            {
                Assert.True(edit.Refusal is not null || edit.Lines.Count > 0);
                done += edit.Refusal is null ? 1 : 0;
            }
        }
        Assert.True(done >= 14, $"{done} done");
    }

    // ------------------------------------------------------------ spacing

    [Fact]
    public void One_blank_between_the_words_or_none()
    {
        const string program = "%\nO1000 (PART  A)\nN10G21G90\nN20  G0X10.Y5.   Z2. (START  HERE)\n/ N30 G1 X-3 ,R2. F100\n#1 = #2+3\nIF[#1GT5]GOTO20\nG1 (IN) X5.\nM30\n%";
        Assert.Equal("%\nO1000 (PART  A)\nN10 G21 G90\nN20 G0 X10. Y5. Z2. (START  HERE)\n/N30 G1 X-3,R2. F100\n#1 = #2+3\nIF[#1GT5]GOTO20\nG1 (IN) X5.\nM30\n%",
            Done(Spacing.Run(program, blanks: true)));
        Assert.Contains("N20G0X10.Y5.Z2.(START  HERE)\n/N30G1X-3,R2.F100\n", Done(Spacing.Run(program, blanks: false)));
        Assert.NotNull(Spacing.Run("0 BEGIN PGM A MM\n1 L  X+1\n2 END PGM A MM\n", true).Refusal);
    }
}
