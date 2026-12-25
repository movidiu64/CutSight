using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// What each control does with its codes: every code of the tables in docs/controls is run once and has to do what its table
/// says, a code of no table is an error, and the codes that go wrong without being seen have their moves checked.
/// </summary>
public class ControlCodesTests
{
    private static Dialect Control(string name) => name switch
    {
        "fanuc-mill" => Dialect.Fanuc,
        "haas-mill" => Dialect.Haas,
        "heidenhain-iso" => Dialect.HeidenhainIso,
        "philips-432" => Dialect.Philips432,
        "linuxcnc" => Dialect.LinuxCncNgc,
        "fanuc-lathe" => Dialect.FanucLathe,
        _ => Dialect.HaasLathe,
    };

    private static Toolpath Run(string control, params string[] lines) =>
        Interpreter.Run(string.Join("\n", lines), new InterpreterOptions { Dialect = Control(control) });

    private static bool Says(Toolpath path, int line, string text) => path.Diagnostics.Any(d => d.Line == line && d.Message.Contains(text));

    private static bool Says(Toolpath path, string text) => path.Diagnostics.Any(d => d.Message.Contains(text));

    private static void At(Vec3 expected, Move move)
    {
        Assert.Equal(expected.X, move.End.X, 6);
        Assert.Equal(expected.Y, move.End.Y, 6);
        Assert.Equal(expected.Z, move.End.Z, 6);
    }

    public static TheoryData<string, string> AllCodes()
    {
        var data = new TheoryData<string, string>();
        foreach (string control in new[] { "fanuc-mill", "haas-mill", "heidenhain-iso", "philips-432", "linuxcnc", "fanuc-lathe", "haas-lathe" })
        {
            foreach (string code in CodeReference.ReadRows(control).Keys)
                data.Add(control, code);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(AllCodes))]
    public void A_code_does_what_its_table_says(string control, string code)
    {
        // Some only say something with their own words, or when the cycle that they define is called.
        string words = (control, code) switch { ("fanuc-mill", "G54.4") => " P1", _ => "" };
        string call = control == "heidenhain-iso" && code[0] == 'G' && code.Length == 4 ? " M99" : "";
        var path = Run(control, "S500 M3", "G0 X50. Z5.", code + words, "G1 X40. F100" + call);
        var said = path.Diagnostics.Where(d => d.Line == 2 || (d.Line == 3 && call.Length > 0)).Select(d => d.Message).ToList();
        Assert.DoesNotContain(said, m => m.Contains("Unknown") || m.Contains("is not a code of") || m.Contains("is not one of the codes"));
        if (CodeReference.ReadRows(control)[code].Simulated)
            Assert.DoesNotContain(said, m => m.Contains($"{code} is not simulated ("));
        else
            Assert.NotEmpty(said);
    }

    [Theory]
    [InlineData("fanuc-mill", "G154 P1")]
    [InlineData("fanuc-mill", "G35 X5.")] // of the 30i, so not simulated, but known
    [InlineData("haas-mill", "G05.1 Q1 X20.")]
    [InlineData("haas-mill", "G45 X20. D1")]
    [InlineData("heidenhain-iso", "G92 X20")]
    [InlineData("heidenhain-iso", "G52 X20")]
    [InlineData("philips-432", "G68 X20")]
    [InlineData("fanuc-lathe", "G154 P1 X20.")]
    [InlineData("haas-lathe", "G07.1 C20.")]
    public void A_code_of_another_control_never_moves(string control, string block)
    {
        var path = Run(control, "S500 M3", "G0 X50. Z5.", block);
        Assert.Contains(path.Diagnostics, d => d.Line == 2 && d.Severity >= DiagnosticSeverity.Warning);
        Assert.DoesNotContain(path.Moves, m => m.Line == 2);
    }

    [Fact]
    public void Codes_of_no_table_are_said_when_no_control_is_known()
    {
        var path = Interpreter.Run("G0 X10. Z5.\nG133 X20.\nM77");
        Assert.True(Says(path, 1, "Unknown G-code G133"));
        Assert.True(Says(path, 2, "M77 is not one of the codes"));
        At(new Vec3(20, 0, 5), path.Moves[^1]);
    }

    // ---------------------------------------------------------------- tool changes and the end of a program

    [Fact]
    public void Haas_M16_changes_the_tool_as_M06()
    {
        var path = Run("haas-mill", "T1 M06", "G0 X10. Y0 Z2.", "T2 M16", "G0 X20.");
        Assert.Equal([1, 2], path.Moves.Select(m => m.Tool).Distinct());
        Assert.Equal(2, path.Moves[^1].Tool);
        Assert.True(path.Moves[^1].Start.Z > 2); // the head went home, as with M06
    }

    [Theory]
    [InlineData("haas-mill", "M199")]
    [InlineData("haas-lathe", "M299")]
    public void Haas_M199_and_M299_end_the_program(string control, string end)
    {
        var path = Run(control, "G0 X10. Z5.", end, "G0 X99.");
        Assert.DoesNotContain(path.Moves, m => m.Line == 2);
    }

    [Fact]
    public void Philips_M66_and_M67_change_the_tool_where_it_stands()
    {
        // Manual 7.4.5: "With M66 there is no retract to the tool change position".
        var path = Run("philips-432", "G17 S500 T1 M6", "G0 X10 Y0 Z20", "T2 M66", "G0 X30", "T3 M67", "G0 X40");
        Assert.Equal([1, 2, 3], path.Moves.Select(m => m.Tool).Distinct());
        var after = path.Moves.Where(m => m.Line >= 2).ToList();
        Assert.All(after, m => Assert.Equal((20.0, 20.0), (m.Start.Z, m.End.Z)));
        At(new Vec3(40, 0, 20), after[^1]);
    }

    [Fact]
    public void Philips_drawings_for_the_screen_cut_nothing()
    {
        var path = Run("philips-432", "S500 M3", "G0 X0 Y0 Z5", "G199 X0 Y0 Z0 B1 I100 J100 K-20", "G198 X0 Y0 Z0 D10", "G1 X100 F100", "G2 X0 I50 J0", "G196", "X10 Y10");
        Assert.DoesNotContain(path.Moves, m => m.Line is >= 2 and <= 6);
        var last = path.Moves[^1];
        Assert.True(last.IsRapid); // the G1 and G2 of the drawing are not in force after it
        At(new Vec3(10, 10, 5), last);
    }

    [Fact]
    public void Philips_arcs_under_G43_are_said()
    {
        var path = Run("philips-432", "S500 M3 T1 M6", "G0 X0 Y0 Z5", "G43 G1 X20 F100", "G3 X20 Y20 I20 J10");
        Assert.True(Says(path, 3, "An arc with G43 / G44"));
    }

    [Fact]
    public void Fanuc_M198_runs_a_program_beside_this_one()
    {
        var options = new InterpreterOptions { Dialect = Dialect.Fanuc, SubprogramSource = n => n == 40 ? ("O0040\nG0 X33.\nM99", "O0040") : null };
        var path = Interpreter.Run("G0 X1. Y0 Z5.\nM198 P40\nG0 Y7.\nM30", options);
        Assert.Contains(path.Moves, m => Math.Abs(m.End.X - 33) < 1e-9);
        At(new Vec3(33, 7, 5), path.Moves[^1]);
    }

    [Fact]
    public void A_change_with_the_tool_still_down_is_said_on_Fanuc()
    {
        string[] down = ["T1 M06", "G0 X0 Y0 Z5.", "T2 M06", "G0 X10."];
        Assert.True(Says(Run("fanuc-mill", down), 2, "M06 without going home in Z"));
        Assert.False(Says(Run("haas-mill", down), "M06 without going home in Z")); // M06 goes there by itself
        Assert.False(Says(Run("fanuc-mill", "T1 M06", "G0 X0 Y0 Z5.", "G91 G28 Z0", "T2 M06"), "M06 without going home in Z"));
    }

    [Fact]
    public void Blocks_with_a_slash_are_run_and_said()
    {
        var path = Run("fanuc-mill", "G0 X0 Y0 Z5.", "/G0 X10.", "/G0 X20.");
        Assert.Equal(20, path.Moves[^1].End.X, 9);
        Assert.Single(path.Diagnostics, d => d.Message.Contains("block skip"));
    }

    // ---------------------------------------------------------------- the reference point

    [Theory]
    [InlineData("haas-mill")]
    [InlineData("haas-lathe")]
    public void Haas_G28_alone_goes_home_in_all_axes(string control)
    {
        // Haas mill manual p. 324, lathe manual p. 337: without axes all of them return.
        var path = Run(control, "G0 X10. Z5.", "G0 X20. Z2.", "G28");
        var home = Assert.Single(path.Moves, m => m.Line == 2);
        Assert.True(home.IsRapid && home.End.Z > 5);
        Assert.True(Says(path, 2, "G28 without an axis"));
    }

    [Fact]
    public void Fanuc_G28_alone_moves_nothing_and_is_said()
    {
        var path = Run("fanuc-mill", "G0 X10. Y0 Z2.", "G28");
        Assert.DoesNotContain(path.Moves, m => m.Line == 1);
        Assert.True(Says(path, 1, "no axis moves"));
    }

    [Theory]
    [InlineData("fanuc-mill")]
    [InlineData("haas-mill")]
    public void G29_comes_back_through_the_point_of_G28(string control)
    {
        var path = Run(control, "G90 G0 X0 Y0 Z5.", "G28 X30. Y10. Z40.", "G29 X60. Y20. Z8.");
        var back = path.Moves.Where(m => m.Line == 2).ToList();
        Assert.Equal(2, back.Count);
        At(new Vec3(30, 10, 40), back[0]);
        At(new Vec3(60, 20, 8), back[1]);
        Assert.All(back, m => Assert.True(m.IsRapid));
    }

    [Fact]
    public void G29_counts_from_the_point_of_G28_in_G91()
    {
        var path = Run("fanuc-mill", "G90 G0 X0 Y0 Z5.", "G28 X30. Y10. Z40.", "G91 G29 X5. Y-2. Z-10.");
        At(new Vec3(35, 8, 30), path.Moves[^1]);
    }

    [Fact]
    public void G29_on_a_lathe_in_diameters()
    {
        var path = Run("fanuc-lathe", "G0 X20. Z5.", "G28 X80. Z10.", "G29 X40. Z2.");
        var back = path.Moves.Where(m => m.Line == 2).ToList();
        Assert.Equal((40.0, 10.0), (back[0].End.X, back[0].End.Z));
        Assert.Equal((20.0, 2.0), (back[1].End.X, back[1].End.Z));
    }

    [Theory]
    [InlineData("fanuc-mill")]
    [InlineData("fanuc-lathe")]
    public void G27_is_a_rapid_to_its_point(string control)
    {
        var path = Run(control, "S500 M3", "G1 X10. Z5. F100", "G27 X30. Z6.");
        var check = Assert.Single(path.Moves, m => m.Line == 2);
        Assert.True(check.IsRapid);
        Assert.Equal(6, check.End.Z, 9);
        Assert.Equal(control == "fanuc-lathe" ? 15 : 30, check.End.X, 9);
    }

    // ---------------------------------------------------------------- codes whose words are not the end of a move

    [Theory]
    [InlineData("fanuc-mill", "G05.1 Q3 X0 Y0 Z0")]
    [InlineData("fanuc-mill", "G22 X100. Y80. Z10. I-5. J-5. K-50.")]
    [InlineData("fanuc-lathe", "G22 X100. Z10. I-5. K-50.")]
    [InlineData("heidenhain-iso", "M118 X1 Y1 B5")]
    [InlineData("heidenhain-iso", "M120 LA10")]
    public void Words_that_are_no_move(string control, string block)
    {
        var path = Run(control, "S500 M3", "G0 X20. Z5.", "G1 X30. F100", block, "G1 X40.");
        Assert.DoesNotContain(path.Moves, m => m.Line == 3);
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("G45 X20. D7", 23)] // 20 + 3
    [InlineData("G46 X20. D7", 17)]
    [InlineData("G47 X20. D7", 26)]
    [InlineData("G48 X20. D7", 14)]
    [InlineData("G45 X-20. D7", -23)]
    [InlineData("G91 G45 X0 D7", 3)] // Fanuc p. 144: a distance of 0 goes by the offset …
    [InlineData("G91 G45 X-0 D7", -3)] // … with the sign written before it
    [InlineData("G91 G46 X0 D7", -3)]
    [InlineData("G90 G45 X0 D7", 0)]
    public void G45_to_G48_make_a_move_longer_or_shorter(string block, double x)
    {
        var path = Run("fanuc-mill", "G10 L12 P7 R3.", "S500 M3", "G90 G0 X0 Y0 Z5.", "G1 F100 " + block);
        Assert.Equal(x, path.Moves[^1].End.X, 9);
        Assert.Equal(0, path.Moves[^1].End.Y, 9);
    }

    [Fact]
    public void G45_holds_for_its_own_block_only()
    {
        var path = Run("fanuc-mill", "G10 L12 P7 R3.", "S500 M3", "G90 G0 X0 Y0 Z5.", "G45 G1 X20. Y10. D7 F100", "X50. Y10.");
        At(new Vec3(23, 13, 5), path.Moves[^2]);
        At(new Vec3(50, 10, 5), path.Moves[^1]);
    }

    [Fact]
    public void G33_cuts_a_thread_at_its_lead()
    {
        var path = Run("fanuc-mill", "S400 M3", "G90 G0 X0 Y0 Z5.", "G33 Z-20. F1.5", "Z-25.", "G1 Z-26. F120");
        Assert.Equal([600.0, 600, 120], path.Moves.TakeLast(3).Select(m => m.Feed));
    }

    [Fact]
    public void G96_on_a_mill_is_not_read_as_rpm()
    {
        var path = Run("fanuc-mill", "S1000 M3", "G90 G0 X0 Y0 Z5.", "G96 S200", "G95 G1 X10. F0.1");
        Assert.Equal(100, path.Moves[^1].Feed, 9);
        Assert.True(Says(path, 2, "G96"));
    }

    [Fact]
    public void G70_and_G71_on_Fanuc_are_units()
    {
        Assert.Equal(25.4, Run("fanuc-mill", "G70", "G0 X1. Y0 Z5.").Moves[^1].End.X, 9);
        Assert.Equal(1, Run("fanuc-mill", "G71", "G0 X1. Y0 Z5.").Moves[^1].End.X, 9);
        Assert.Contains(Run("fanuc-mill", "G81 X0 Y0 Z-5. R2. F100", "G70 I20. J0 L4").Diagnostics, d => d.Line == 1 && d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("G1 X20. R5. F100", "R")]
    [InlineData("G0 X20. I5. J0", "I, J")]
    public void Words_of_an_arc_in_a_straight_move_are_said(string block, string words)
    {
        var path = Run("fanuc-mill", "S500 M3", "G90 G0 X0 Y0 Z5.", block);
        Assert.True(Says(path, 2, $"{words} in a straight move"));
        Assert.False(Says(Run("haas-mill", "S500 M3", "G90 G0 X0 Y0 Z5.", "G1 X20. ,R5. F100", "Y20."), "in a straight move"));
    }

    // ---------------------------------------------------------------- Heidenhain

    [Fact]
    public void Heidenhain_M136_reads_F_per_revolution()
    {
        var path = Run("heidenhain-iso", "S500 M3", "G00 G90 X+0 Y+0 Z+5", "G01 X+10 F0.2 M136", "G01 X+20 F300 M137");
        Assert.Equal([100.0, 300], path.Moves.TakeLast(2).Select(m => m.Feed));
    }

    [Fact]
    public void Heidenhain_M103_keeps_the_feed_of_the_block()
    {
        // TNC 640 ISO 9/2016 p. 398: F20 after M103 is per cent.
        var path = Run("heidenhain-iso", "S500 M3", "G00 G90 X+0 Y+0 Z+5", "G01 X+20 Y+20 F500 M103 F20", "Y+50");
        Assert.Equal([500.0, 500], path.Moves.TakeLast(2).Select(m => m.Feed));
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Heidenhain_M140_goes_back_along_the_tool()
    {
        // TNC 640 ISO 9/2016 p. 405–406.
        var path = Run("heidenhain-iso", "S500 M3", "G00 G90 X+0 Y+0 Z-5", "G01 X+0 Y+38.5 F125 M140 MB50", "G00 Z-5", "M140 MB MAX");
        var first = path.Moves.Where(m => m.Line == 2).ToList();
        At(new Vec3(0, 0, 45), first[0]);
        At(new Vec3(0, 38.5, 45), first[1]);
        Assert.Equal(125, first[0].Feed);
        Assert.True(path.Moves.Single(m => m.Line == 4) is { IsRapid: true } up && up.End.Z > 5);
    }

    [Fact]
    public void Klartext_M140_in_a_block_with_a_move_keeps_the_move()
    {
        var path = Interpreter.Run("0 BEGIN PGM A MM\n1 TOOL CALL 1 Z S500\n2 L X+0 Y+0 Z-5 R0 FMAX M3\n3 L X+0 Y+38.5 F125 M140 MB50\n4 L Z-2 FMAX\n5 M140 MB MAX\n6 END PGM A MM",
            new InterpreterOptions { Dialect = Dialect.HeidenhainIso });
        At(new Vec3(0, 38.5, 45), path.Moves[^3]);
        Assert.True(path.Moves[^1].End.Z > 0);
    }

    // ---------------------------------------------------------------- lathes

    [Fact]
    public void Haas_lathe_offsets_G110_and_on_are_those_of_G154()
    {
        double Shifted(string code) => Run("haas-lathe", "G10 L20 P1 X0 Z-7.", "G10 L20 P2 X0 Z-9.", "G10 L20 P5 X0 Z-11.", "G54 G0 X20. Z5.", code, "G0 X30. Z1.").Moves[^1].End.Z;
        Assert.Equal(-6, Shifted("G110"));
        Assert.Equal(-8, Shifted("G111"));
        Assert.Equal(-10, Shifted("G114"));
        Assert.Equal(Shifted("G154 P5"), Shifted("G114"));
    }

    [Fact]
    public void Haas_lathe_G390_and_G391()
    {
        var path = Run("haas-lathe", "G0 X20. Z5.", "G391 X10. Z-1.", "G390 X40. Z2.");
        Assert.Equal((15.0, 4.0), (path.Moves[^2].End.X, path.Moves[^2].End.Z));
        Assert.Equal((20.0, 2.0), (path.Moves[^1].End.X, path.Moves[^1].End.Z));
    }

    [Fact]
    public void Fanuc_lathe_codes_of_system_B_only()
    {
        var path = Run("fanuc-lathe", "G97 S500 M3", "G0 X40. Z5.", "G77 X30. Z-20. F0.2");
        Assert.True(Says(path, "system B, because of G77"));
        Assert.Contains(path.Moves, m => m.Line == 2 && Math.Abs(m.End.X - 15) < 1e-9 && Math.Abs(m.End.Z + 20) < 1e-9);
    }
}
