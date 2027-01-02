using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Faults found in version b81e309: units of lines that never run, and LinuxCNC's feed modes, G10, G28.1, G92 and parameters. What LinuxCNC does was seen with its interpreter 2.9.4.</summary>
public class FourthControlAuditTests
{
    private static Toolpath Read(Dialect dialect, string program) => Interpreter.Run(program, new InterpreterOptions { Dialect = dialect });

    /// <summary>From X5 Y4 Z9, in millimetres and with G94.</summary>
    private static Toolpath Linux(string program) => Read(Dialect.LinuxCncNgc, $"G21 G17 G90 G94\nS400 M3\nG0 X5 Y4 Z9\n{program}\nM2");

    private static List<string> Errors(Toolpath path) => [.. path.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Text.ToString()!)];

    private static List<string> Warnings(Toolpath path) => [.. path.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning).Select(d => d.Text.ToString()!)];

    // ---------------------------------------------------------------- units of lines that never run

    private const string Plain = "G90 G17\nG0 X4. Y3. Z8.\nG1 X20. F90.\n";

    [Theory]
    [InlineData(Plain + "M2\nG20")]
    [InlineData(Plain + "M30\nG20\nG0 X1.")]
    [InlineData("%\n" + Plain + "%\nG20")]
    [InlineData("o7 sub\nG20\no7 endsub\n" + Plain + "M2")]
    [InlineData("#1=0\no8 if [#1 EQ 1]\nG20\no8 endif\n" + Plain + "M2")]
    public void LinuxCNC_units_that_never_run_do_not_count(string program)
    {
        var path = Read(Dialect.LinuxCncNgc, program);
        Assert.False(path.InchUnits);
        Assert.Equal(new Vec3(20, 3, 8), path.Moves[^1].End);
        Assert.Contains(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Info && d.Text.ToString()!.Contains("units set here do not count"));
    }

    [Theory]
    [InlineData("o7 sub\nG20\no7 endsub\no7 call\n" + Plain + "M2")]
    [InlineData("G20\n" + Plain + "M2\nG21")]
    public void LinuxCNC_units_that_run_count(string program)
    {
        var path = Read(Dialect.LinuxCncNgc, program);
        Assert.True(path.InchUnits);
        Assert.Equal(20 * 25.4, path.Moves[^1].End.X, 6);
    }

    [Fact]
    public void Philips_and_Heidenhain_ISO_units_after_the_end_do_not_count()
    {
        string philips = "%PM9005\nN9005\nN1 G17\nN2 G90\nN3 G0 X4. Y3. Z8.\nN4 G1 X20. F90.\nN5 M30\n";
        Assert.Equal(20, Read(Dialect.Philips432, philips).Moves[^1].End.X, 6);
        Assert.Equal(20, Read(Dialect.Philips432, philips + "G70").Moves[^1].End.X, 6);
        Assert.Equal(508, Read(Dialect.Philips432, philips.Replace("G17", "G17 G70")).Moves[^1].End.X, 6);

        string iso = "N10 G17\nN20 G0 G90 X+4 Y+3 Z+8\nN30 G1 X+20 F90\nN40 M30\n";
        Assert.Equal(20, Read(Dialect.HeidenhainIso, iso + "N50 G70").Moves[^1].End.X, 6);
        Assert.Equal(508, Read(Dialect.HeidenhainIso, "%PART G70 *\n" + iso + "N99999999 %PART G70 *").Moves[^1].End.X, 6);
    }

    // ---------------------------------------------------------------- the F that G94 and G95 forget

    [Theory]
    [InlineData("G1 X8 F200\nG95\nG1 X11")]
    [InlineData("G95\nG1 X8 F0.3\nG94\nG1 X11")]
    [InlineData("G93\nG1 X8 F20\nG94\nG1 X11")]
    [InlineData("G1 X8 F200\nG93\nG1 X9 F20\nG94\nG1 X11")]
    [InlineData("G1 X8 F200\nG94\nG1 X11")] // the same mode again: the F is gone all the same
    [InlineData("G1 X8 F200\nG95\nG81 X11 Z2 R7")]
    public void LinuxCNC_needs_a_new_F_after_G94_and_G95(string program) =>
        Assert.Contains("forgets the F", Assert.Single(Errors(Linux(program))));

    [Theory]
    [InlineData("G1 X8 F200\nG95\nG1 X11 F0.3", 120)]
    [InlineData("G1 X8 F200\nG95 F0.3\nG1 X11", 120)]
    [InlineData("G1 X8 F200\nF70 G94\nG1 X11", 70)]
    [InlineData("G1 X8 F200\nM70\nG95\nM72\nG1 X11", 200)]
    [InlineData("o3 sub\nM73\nG95\nG1 X9 F0.3\no3 endsub\nG1 X8 F200\no3 call\nG1 X11", 200)]
    public void LinuxCNC_takes_the_F_given_with_or_after_them_and_the_one_that_M72_brings_back(string program, double feed)
    {
        var path = Linux(program);
        Assert.Empty(Errors(path));
        Assert.Equal(feed, path.Moves[^1].Feed, 6);
    }

    [Fact]
    public void Haas_keeps_the_F_at_the_same_G94()
    {
        var path = Read(Dialect.Haas, "G21 G90 G94\nS400 M3\nG0 X5. Y4. Z9.\nG1 X8. F200.\nG94\nG1 X11.\nM30");
        Assert.Empty(Errors(path));
        Assert.Equal(200, path.Moves[^1].Feed, 6);
    }

    // ---------------------------------------------------------------- the positions of G28.1 and G30.1

    [Theory]
    [InlineData("28", 5161)]
    [InlineData("30", 5181)]
    public void A_kept_position_is_read_in_the_coordinates_of_the_machine(string code, int first)
    {
        var path = Linux($"G10 L2 P1 X100 Y50 Z-20\nG{code}.1\nG0 X0 Y0 Z15\nG0 X[#{first}-100] Y[#{first + 1}-50] Z[#{first + 2}+20]");
        Assert.Empty(Errors(path));
        Assert.Empty(Warnings(path));
        Assert.Equal(new Vec3(5, 4, 9), path.Moves[^1].End);
    }

    [Fact]
    public void A_kept_position_in_a_turned_system_is_that_of_the_machine()
    {
        // As rs274 prints it: X5 Y6 Z7 of a G55 at X100, turned by 90 degrees, is X94 Y5 Z7.
        var path = Linux("G10 L2 P1 X10 Y0 Z0\nG55\nG10 L2 P2 X100 R90\nG0 X5 Y6 Z7\nG28.1\nG54\nG10 L2 P1 R0\nG0 X#5161 Y#5162 Z#5163\nG28");
        Assert.Equal(new Vec3(94, 5, 7), Round(path.Moves[^2].End));
        Assert.Equal(new Vec3(84, 5, 7), Round(path.Moves[^1].End));
    }

    [Fact]
    public void A_kept_position_is_read_with_a_warning_when_the_place_of_G54_is_not_known()
    {
        var path = Linux("G28.1\nG0 X0 Y0 Z15\nG0 X#5161 Y#5162 Z#5163");
        Assert.Equal(new Vec3(5, 4, 9), path.Moves[^1].End);
        Assert.Contains("where G54 is on it is not known", Assert.Single(Warnings(path)));
        Assert.Contains("keeps from before", Assert.Single(Warnings(Linux("G0 X#5181"))));
    }

    [Theory]
    [InlineData("G10 L2 P1 X100 Y50 Z-20", 20, 10, 80)]
    [InlineData("G10 L2 P1 X0 Y0 Z0", 120, 60, 60)] // zeros that the program itself gives
    public void G28_goes_to_the_position_that_the_program_writes(string origin, double x, double y, double z)
    {
        var path = Linux($"{origin}\n#5161=120 #5162=60 #5163=60\nG28");
        Assert.Empty(Warnings(path));
        Assert.Equal(new Vec3(x, y, z), path.Moves[^1].End);
        Assert.Equal(60, Linux($"{origin}\n#5163=60\nG0 X#5163").Moves[^1].End.X, 6);
    }

    [Fact]
    public void G28_to_a_written_position_shows_only_the_way_up_when_the_place_of_G54_is_not_known()
    {
        var path = Linux("#5161=0 #5162=0 #5163=0\nG28");
        Assert.Contains("only the way up in Z is shown", Assert.Single(Warnings(path)));
        Assert.Equal((5, 4), (path.Moves[^1].End.X, path.Moves[^1].End.Y));
        Assert.True(path.Moves[^1].End.Z > 9);
    }

    // ---------------------------------------------------------------- G10

    [Theory]
    [InlineData("G10 L2 P1.5 X40", "whole numbers")]
    [InlineData("G10 L2 P1.4 X40", "whole numbers")]
    [InlineData("G10 L20 P1.9 X40", "whole numbers")]
    [InlineData("G10 L2.5 P1 X40", "whole numbers")]
    [InlineData("G10 L1 P2.5 R3", "whole numbers")]
    [InlineData("G10 L2 P2 I6 J7 X40", "with I or J")]
    public void A_wrong_G10_changes_no_origin(string block, string message)
    {
        var path = Linux($"G10 L2 P1 X0\nG10 L2 P2 X1\n{block}\nG0 X0\nG55 G0 X0");
        Assert.Contains(message, Assert.Single(Errors(path)));
        Assert.Equal((0, 1), (path.Moves[^2].End.X, path.Moves[^1].End.X));
    }

    [Fact]
    public void G10_of_the_system_in_force_is_an_error_with_compensation_on()
    {
        Assert.Contains("cutter compensation on", Assert.Single(Errors(Linux("G41.1 D2\nG1 X15 F90\nG10 L2 P1 X1\nG1 X30\nG40\nG1 X40"))));
        Assert.Empty(Errors(Linux("G41.1 D2\nG1 X15 F90\nG10 L2 P2 X1\nG1 X30\nG40\nG1 X40")));
    }

    [Fact]
    public void G10_L0_is_no_error() => Assert.Empty(Errors(Linux("G10 L0")));

    // ---------------------------------------------------------------- probing

    [Theory]
    [InlineData("G38.2")]
    [InlineData("G38.3")]
    [InlineData("G38.4")]
    [InlineData("G38.5")]
    public void LinuxCNC_does_not_probe_with_feed_per_turn(string code)
    {
        var path = Linux($"G95\n{code} Z-3 F0.2\nG0 X#5070");
        Assert.Contains("feed per turn", Assert.Single(Errors(path)));
        Assert.Equal(new Vec3(0, 4, 9), path.Moves[^1].End); // the probe did not go, and #5070 is still 0
        Assert.Empty(Errors(Linux($"G94\n{code} Z-3 F60")));
    }

    [Fact]
    public void Only_the_probing_codes_that_ask_for_a_touch_stop_at_a_move_of_no_length()
    {
        Assert.Single(Errors(Linux("G38.2 Z9 F60")));
        Assert.Empty(Errors(Linux("G38.3 Z9 F60")));
    }

    // ---------------------------------------------------------------- parameters

    [Theory]
    [InlineData("", 0)]
    [InlineData("G92 X5", 1)]
    [InlineData("G52 X0", 1)]
    [InlineData("G92 X5\nG92.1", 0)]
    [InlineData("G92 X5\nG92.2", 0)]
    [InlineData("G92 X5\nG92.2\nG92.3", 1)]
    [InlineData("G92.1\n#5210=1", 1)]
    public void Parameter_5210_says_whether_an_offset_is_applied_also_one_of_nothing(string offsets, double applied) =>
        Assert.Equal(40 + applied, Linux($"{offsets}\nG0 Y[40+#5210]").Moves[^1].End.Y, 6);

    [Theory]
    [InlineData("#5400=5")]
    [InlineData("#5409=5")]
    [InlineData("#5413=5")]
    [InlineData("#5420=5")]
    [InlineData("#[5420+8]=5")]
    [InlineData("#5602=5")]
    [InlineData("#[1.5]=5")]
    [InlineData("T1.5")]
    [InlineData("G43 H1.5")]
    public void LinuxCNC_stops_at_a_number_it_does_not_take(string block) => Assert.Single(Errors(Linux(block)));

    [Theory]
    [InlineData("#100=5")]
    [InlineData("#5399=5")]
    [InlineData("#5601=5")]
    [InlineData("#[1.00005]=5")]
    public void LinuxCNC_takes_the_others(string block) => Assert.Empty(Errors(Linux(block)));

    private static Vec3 Round(Vec3 v) => new(Math.Round(v.X, 6), Math.Round(v.Y, 6), Math.Round(v.Z, 6));
}
