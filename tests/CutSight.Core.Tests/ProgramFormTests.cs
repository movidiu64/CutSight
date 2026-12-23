using CutSight.Core.Editing;

namespace CutSight.Core.Tests;

public class ProgramFormTests
{
    private static string Done(ProgramEdit edit)
    {
        Assert.True(edit.Refusal is null, edit.Refusal?.English);
        return edit.Apply();
    }

    private const string Absolute = "G21 G90 G17\nT1 M6 (D10 FLAT END MILL)\nG0 X10. Y5. S2000 M3\nG43 Z5. H1\nG1 Z-2. F100\nG1 X30.\nG2 X40. Y15. R10.\nG1 Y15.5\nX10. Y5.\nG0 Z5.\nM30\n";
    private const string Incremental = "G21 G90 G17\nT1 M6 (D10 FLAT END MILL)\nG0 X10. Y5. S2000 M3\nG43 Z5. H1\nG91 G1 Z-7. F100\nG1 X20.\nG2 X10. Y10. R10.\nG1 Y0.5\nX-30. Y-10.5\nG0 Z7.\nG90 M30\n";

    [Fact]
    public void Places_become_distances_once_the_place_before_is_known()
    {
        var edit = DistanceForm.ToIncremental(Absolute);
        Assert.Equal(Incremental, Done(edit));
        Assert.Equal([2, 3], edit.Notes.Select(n => n.Line));
    }

    [Fact]
    public void Distances_become_places() =>
        Assert.Equal(Absolute.Replace("G1 Z-2. F100", "G90 G1 Z-2. F100").Replace("M30", "G90 M30"), Done(DistanceForm.ToAbsolute(Incremental)));

    [Fact]
    public void A_drilling_cycle_and_the_way_home_keep_their_own_form()
    {
        const string program = "G90G0X10.Y10.\nZ20.\nG81X10.Y10.Z-5.R2.F100\nX20.\nG80\nG0X0.Y0.\nX5.\nG91G28Z0\nG90\nM30\n";
        Assert.Equal("G90G0X10.Y10.\nZ20.\nG81X10.Y10.Z-5.R2.F100\nX20.\nG80\nG91G0X-20.Y-10.\nX5.\nG91G28Z0\nG90\nM30\n", Done(DistanceForm.ToIncremental(program)));
    }

    [Theory]
    [InlineData("G90 G0 X0 Y0\nM98 P100\nM30\nO100\nG91 G1 X1. F100\nM99\n", "Line 2")]
    [InlineData("0 BEGIN PGM A MM\n1 L X+1\n2 END PGM A MM\n", "Klartext")]
    public void Subprograms_and_Klartext_are_refused(string program, string why) =>
        Assert.Contains(why, DistanceForm.ToAbsolute(program).Refusal?.English);

    [Fact]
    public void Millimetres_to_inches_with_feeds_tool_and_stock()
    {
        const string program = "(CUTSIGHT STOCK X0 Y0 Z-25.4 X50.8 Y25.4 Z0)\nG21 G90\nT1 M6 (D12.7 FLAT END MILL)\nG0 X25.4 Y0 S2000 M3\nZ5.08\nG1 Z-2.54 F254\n"
            + "G2 X50.8 Y25.4 R25.4\nG1 X40. ,R2.54\nY10.\nG0 Z25.4\nG4 X1.5\nG98 G83 X10. Y10. Z-12.7 R2.54 Q2.54 F100.\nG80\nM30\n";
        string inch = Done(UnitForm.ToInch(program));
        Assert.Equal("(CUTSIGHT STOCK X0 Y0 Z-1 X2 Y1 Z0)\nG20 G90\nT1 M6 (D0.5 FLAT END MILL)\nG0 X1. Y0 S2000 M3\nZ0.2\nG1 Z-0.1 F10.\n"
            + "G2 X2. Y1. R1.\nG1 X1.5748 ,R0.1\nY0.3937\nG0 Z1.\nG4 X1.5\nG98 G83 X0.3937 Y0.3937 Z-0.5 R0.1 Q0.1 F3.937\nG80\nM30\n", inch);
        Assert.Contains("G1 X40. ,R2.54\nY10.\n", Done(UnitForm.Swap(inch)));
    }

    [Theory]
    [InlineData("G90 G0 X1. Y1.\nG1 X2. F10\nM30\n", "does not say its units")]
    [InlineData("G20 G90 G0 X1. Y1.\nG1 X2. F10\nM30\n", "already")]
    [InlineData("G21 G90 G0 X1. Y1.\n#1=5.\nG1 X#1 F10\nM30\n", "Line 2")]
    [InlineData("G21 G90 G0 X1. Y1.\nG20\nG1 X1. F10\nM30\n", "both")]
    public void What_cannot_be_changed_surely_is_refused(string program, string why) =>
        Assert.Contains(why, UnitForm.ToInch(program).Refusal?.English);
}
