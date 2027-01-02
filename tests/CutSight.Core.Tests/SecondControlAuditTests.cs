using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// What the audit of 0.12.0 found: probing that cut, alarms that were taken as unsure for too long, and what programs that never run
/// changed in the one that does. The sources are in docs/controls.
/// </summary>
public class SecondControlAuditTests
{
    private static Toolpath Run(Dialect dialect, params string[] lines) => Interpreter.Run(string.Join("\n", lines), new InterpreterOptions { Dialect = dialect });

    private static Toolpath Wire(Dialect dialect, params string[] lines) =>
        Interpreter.Run(string.Join("\n", lines), new InterpreterOptions { Dialect = dialect, Machine = MachineKind.WireEdm });

    private static bool Says(Toolpath path, DiagnosticSeverity severity, string text) =>
        path.Diagnostics.Any(d => d.Severity == severity && d.Message.Contains(text));

    private static void NoErrors(Toolpath path) => Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

    private static void At(double x, double y, double z, Vec3 point)
    {
        Assert.Equal(x, point.X, 6);
        Assert.Equal(y, point.Y, 6);
        Assert.Equal(z, point.Z, 6);
    }

    private static void SamePath(IReadOnlyList<Move> expected, IReadOnlyList<Move> moves)
    {
        Assert.Equal(expected.Count, moves.Count);
        foreach (var (a, b) in expected.Zip(moves))
        {
            At(a.Start.X, a.Start.Y, a.Start.Z, b.Start);
            At(a.End.X, a.End.Y, a.End.Z, b.End);
        }
    }

    // ---------------------------------------------------------------- G31 and G38 do not cut

    private static readonly StockBox Block = new(new Vec3(-40, -40, -30), new Vec3(40, 40, 0));

    /// <summary>The lines with a rapid in the stock, counted from the first line after the start, which is 0.</summary>
    private static List<int> Hits(Dialect dialect, params string[] lines)
    {
        string[] start = ["G21 G90 G17", "T1 M6 (D8 FLAT)", "S900 M3", "G0 X0 Y0 Z12."];
        var path = Run(dialect, [.. start, .. lines]);
        NoErrors(path);
        return [.. MaterialSimulation.RunAll(path, Block, 400).Collisions.Select(hit => hit.Line - start.Length).Distinct().Order()];
    }

    public static TheoryData<string, string> Probes => new() { { "Haas", "G31" }, { "Fanuc", "G31" }, { "LinuxCNC", "G38.2" } };

    private static Dialect Mill(string name) => name switch { "Haas" => Dialect.Haas, "Fanuc" => Dialect.Fanuc, _ => Dialect.LinuxCncNgc };

    [Theory]
    [MemberData(nameof(Probes))]
    public void What_a_probe_goes_through_is_still_there_for_the_next_move(string control, string probe)
    {
        var mill = Mill(control);
        Assert.Equal([2], Hits(mill, $"{probe} Z-9. F90.", "G0 Z12.", "G0 Z-7.", "G0 Z12."));
        Assert.Equal([2], Hits(mill, $"{probe} Z-9. F90.", "G0 Z-4.", "G0 X15.", "G0 Z12.").Take(1)); // not as far up as the probing began, then across
        Assert.Equal([1], Hits(mill, $"{probe} Z-9. F90.", "G0 X20. Z12.")); // back another way
    }

    [Theory]
    [MemberData(nameof(Probes))]
    public void The_way_back_out_of_a_probing_move_is_no_rapid_in_the_stock(string control, string probe)
    {
        var mill = Mill(control);
        Assert.Empty(Hits(mill, $"{probe} Z-9. F90.", "G0 Z12."));
        Assert.Empty(Hits(mill, $"{probe} Z-9. F90.", "G0 Z45.")); // further up than it began
        Assert.Empty(Hits(mill, $"{probe} Z-9. F90.", "G91 G0 Z2.", $"{probe} Z-3. F20.", "G90 G0 Z12.")); // touched twice
        Assert.Empty(Hits(mill, $"{probe} Z-9. F90.", "G0 Z3.", "G0 X10.")); // free above the block
        Assert.Empty(Hits(mill, "G0 X-50. Y0", "Z-5.", $"{probe} X-20. F90.", "G0 X-50.", "Z12."));
    }

    [Fact]
    public void The_way_back_goes_on_from_where_the_probing_began()
    {
        // From inside the stock further out: only as far as the probing began nothing is hit.
        var path = Run(Dialect.Haas, "G21 G90", "T1 M6 (D8 FLAT)", "S900 M3", "G0 X0 Y0 Z12.", "G31 Z3. F90.", "G31 X25. F90.", "G0 X-10.", "G0 Z12.");
        var back = path.Moves.Where(m => m.Line == 6).ToList();
        Assert.Equal(2, back.Count);
        Assert.True(back[0].NotCutting);
        At(0, 0, 3, back[0].End);
        Assert.False(back[1].NotCutting);
        At(-10, 0, 3, back[1].End);
    }

    [Fact]
    public void After_a_new_origin_the_way_back_is_the_same()
    {
        Assert.Empty(Hits(Dialect.LinuxCncNgc, "G38.2 Z-9. F90.", "G10 L20 P1 Z0", "G0 Z21."));
        Assert.Empty(Hits(Dialect.Haas, "G31 Z-9. F90.", "G92 Z0.", "G0 Z21."));
    }

    [Fact]
    public void A_probe_on_a_lathe_does_not_cut_and_counts_for_its_block_only()
    {
        foreach (var lathe in new[] { Dialect.FanucLathe, Dialect.HaasLathe })
        {
            var path = Run(lathe, "G21 G40 G99", "T0101", "G97 S800 M3", "G0 X50. Z4.", "G31 Z-12. F0.3", "Z4.", "X56.", "M30");
            NoErrors(path);
            var moves = path.Moves.Where(m => m.Line >= 4).ToList();
            Assert.Equal([true, true, false], moves.Select(m => m.NotCutting));
            Assert.Equal([MoveKind.Linear, MoveKind.Rapid, MoveKind.Rapid], moves.Select(m => m.Kind));
        }
    }

    [Fact]
    public void G31_says_what_is_wrong_in_its_block()
    {
        string[] Skip(string before, string block) => ["G21 G90", "G0 X0 Y0 Z9.", "D2", before, block, "G40", "M30"];
        InterpreterOptions With(Dialect dialect) => new() { Dialect = dialect, CutterRadii = new Dictionary<int, double> { [2] = 3 } };
        Toolpath Path(Dialect dialect, string before, string block) => Interpreter.Run(string.Join("\n", Skip(before, block)), With(dialect));

        Assert.True(Says(Path(Dialect.Haas, "G1 X4. F70.", "G31 Z5."), DiagnosticSeverity.Warning, "G31 without F"));
        Assert.False(Says(Path(Dialect.Haas, "G1 X4. F70.", "G31 Z5. F70."), DiagnosticSeverity.Warning, "G31 without F"));
        Assert.False(Says(Path(Dialect.Fanuc, "G1 X4. F70.", "G31 Z5."), DiagnosticSeverity.Warning, "G31 without F"));
        Assert.True(Says(Path(Dialect.Haas, "G1 G41 X9. F70.", "G31 X20. F70."), DiagnosticSeverity.Warning, "G31 with G41"));
        Assert.True(Says(Path(Dialect.Fanuc, "G1 G41 X9. F70.", "G31 X20. F70."), DiagnosticSeverity.Error, "PS0035"));
    }

    [Fact]
    public void Places_read_with_G171_on_are_told_to_be_assumed()
    {
        string[] Program(string code) => ["G21 G99", "T101", "G0 X44. Z6.", code, "#110=#5041", "G172", "G0 X#110", "M30"];
        var path = Run(Dialect.HaasLathe, Program("G171"));
        Assert.True(Says(path, DiagnosticSeverity.Warning, "#5041 with G171"));
        Assert.Equal(22, path.Moves[^1].End.X, 6);
        Assert.False(Says(Run(Dialect.HaasLathe, Program("G172")), DiagnosticSeverity.Warning, "with G171"));
    }

    // ---------------------------------------------------------------- an alarm that comes whatever the signal was

    private static readonly string[] Skip = ["G21 G90", "G0 X3. Y8. Z16.", "G31 Z2. F70."];

    [Theory]
    [InlineData("IF [#5063 LT 1.] THEN #140=8.\n#3000=4 (STOP)")]
    [InlineData("IF [#5063 LT 1.] GOTO 60\n#140=8.\nN60 #141=9.\n#3000=4 (STOP)")]
    [InlineData("IF [#5063 LT 1.] GOTO 60\n#140=8.\nGOTO 70\nN60 #140=9.\nN70\n#3000=4 (STOP)")]
    [InlineData("#140=0\nWHILE [#140 LT #5063] DO1\n#140=#140+1.\nEND1\n#3000=4 (STOP)")]
    [InlineData("IF [#5063 GT 9.] GOTO 60\n#3000=3 (NO PART)\nN60\n#3000=4 (STOP)")]
    [InlineData("IF [#5063 GT 9.] GOTO 60\nIF [#5063 GT 7.] GOTO 50\n#140=1.\nN50 #141=2.\nN60\n#3000=4 (STOP)")]
    [InlineData("G65 P9040 Z#5063\n#3000=4 (STOP)")]
    public void An_alarm_after_the_ways_have_met_ends_the_simulation(string lines)
    {
        foreach (var mill in new[] { Dialect.Haas, Dialect.Fanuc })
        {
            var path = Run(mill, [.. Skip, lines, "G0 Z16.", "X71.", "M30", "O9040", "IF [#26 LT 1.] GOTO 20", "#150=1.", "N20 #151=2.", "M99"]);
            Assert.True(Says(path, DiagnosticSeverity.Error, "Alarm 4 (#3000)"));
            At(3, 8, 2, path.Moves[^1].End);
        }
    }

    [Theory]
    [InlineData("IF [#5063 LT 1.] GOTO 60\n#3000=4 (STOP)\nN60")]
    [InlineData("IF [#5063 LT 1.] THEN #140=8.\nIF [#140 NE 8.] THEN #3000=4 (STOP)")]
    [InlineData("#140=5.\nIF [#5063 LT 1.] GOTO 60\n#140=8.\nN60\nIF [#140 EQ 8.] THEN #3000=4 (STOP)")]
    [InlineData("IF [#5063 LT 1.] GOTO 60\nG65 P9040 Z1.\nN60\nIF [#150 EQ 1.] THEN #3000=4 (STOP)")] // what the macro sets is not followed
    [InlineData("IF [#5063 LT 1.] GOTO #160\n#3000=4 (STOP)")]
    public void An_alarm_on_one_of_the_ways_or_on_what_they_set_stays_a_warning(string lines)
    {
        var path = Run(Dialect.Haas, ["#160=60.", .. Skip, lines, "N60 G0 Z16.", "X71.", "M30", "O9040", "#150=1.", "M99"]);
        NoErrors(path);
        Assert.True(Says(path, DiagnosticSeverity.Warning, "#3000"));
        At(71, 8, 16, path.Moves[^1].End);
    }

    // ---------------------------------------------------------------- G65 L

    [Theory]
    [InlineData("A4. X6. L3", 1)]
    [InlineData("I4. X6. L3", 4)]
    public void Haas_gives_the_arguments_for_the_first_repetition_only(string arguments, int variable)
    {
        string[] program = ["G21 G90", "G0 X0 Y0 Z7.", $"G65 P9050 {arguments}", "M30", "O9050", $"G0 X#{variable} Y#24", $"#{variable}=#{variable}+6.", "#24=#24*2.", "M99"];
        var haas = Run(Dialect.Haas, program);
        NoErrors(haas);
        Assert.Equal([4.0, 10.0, 16.0], haas.Moves.TakeLast(3).Select(m => m.End.X));
        Assert.Equal([6.0, 12.0, 24.0], haas.Moves.TakeLast(3).Select(m => m.End.Y));
        At(4, 6, 7, Run(Dialect.Fanuc, program).Moves[^1].End); // nothing in its manual says so: each one gets the arguments
    }

    [Fact]
    public void Another_call_and_the_program_that_calls_have_variables_of_their_own()
    {
        var path = Run(Dialect.Haas, "G21 G90", "G0 X0 Y0 Z7.", "#1=33.", "G65 P9050 A4. L2", "G65 P9050 A5. L2", "G0 X#1", "M30",
            "O9050", "G0 X#1", "#1=#1+6.", "G65 P9051 A#1", "M99", "O9051", "#1=#1+50.", "G0 Y#1", "M99");
        NoErrors(path);
        Assert.Equal([4.0, 10, 5, 11, 33], path.Moves.Where(m => Math.Abs(m.End.X - m.Start.X) > 1e-9).Select(m => m.End.X).TakeLast(5));
        Assert.Equal([60.0, 66, 61, 67], path.Moves.Where(m => Math.Abs(m.End.Y - m.Start.Y) > 1e-9).Select(m => m.End.Y).TakeLast(4));
    }

    // ---------------------------------------------------------------- programs of the file that never run

    private static readonly string[] Sodick = ["H001 = +0.150;", "G90", "G92 X0. Y0.", "T91", "G41 H001", "G01 X7. Y0.", "Y9.", "G40 G01 X0.", "T90", "M02"];

    [Theory]
    [InlineData("FLAG3D3000")]
    [InlineData("H001 = +0.900;")]
    [InlineData("TP15.\nTN25.")]
    [InlineData("N0009\nG70\nG92 X0. Y0.\nT91\nG01 X2.\nM02")]
    public void What_stands_after_M02_changes_nothing_in_a_Sodick_program(string tail)
    {
        var alone = Wire(Dialect.Generic, Sodick);
        var path = Wire(Dialect.Generic, [.. Sodick, tail]);
        SamePath(alone.ProgrammedMoves, path.ProgrammedMoves);
        SamePath(alone.Moves, path.Moves);
        Assert.True(Says(path, DiagnosticSeverity.Info, "does not come to this line"));
        Assert.Equal(alone.Wire!.Offsets[1].Value, path.Wire!.Offsets[1].Value);
    }

    [Fact]
    public void A_subprogram_after_M02_that_is_called_counts()
    {
        string[] main = ["G90", "G92 X0. Y0.", "T91", "M98 P0500", "G41 H001", "G01 X7. Y0.", "Y9.", "G40 G01 X0.", "T90", "M02"];
        var path = Wire(Dialect.Generic, [.. main, "N0500", "H001 = +0.150;", "M99"]);
        Assert.Equal(0.15, path.Wire!.Offsets[1].Value, 9);
        Assert.False(Says(path, DiagnosticSeverity.Info, "does not come to this line"));
    }

    [Fact]
    public void A_wire_that_only_another_program_threads_is_told()
    {
        // T91 stands only after M02: this program cuts with a wire threaded by hand, as if nothing came after it.
        string[] main = ["H001 = +0.150;", "G90", "G92 X0. Y0.", "G41 H001", "G01 X7. Y0.", "Y9.", "M02"];
        var path = Wire(Dialect.Generic, [.. main, "G92 X0. Y0.", "T91", "M02"]);
        Assert.Equal(Wire(Dialect.Generic, main).Moves.Select(m => m.NotCutting), path.Moves.Select(m => m.NotCutting));
    }

    [Fact]
    public void Planes_after_the_end_are_not_those_of_the_program()
    {
        string[] charmilles = ["G92 X0. Y0.", "G29", "G01 X6. Y0. A3.", "Y11.", "M02"];
        var path = Wire(Dialect.CharmillesRobofil, [.. charmilles, "G92 X0. Y0. W4. H30.", "M02"]);
        Assert.True(Says(path, DiagnosticSeverity.Warning, "without the part height H"));
        SamePath(Wire(Dialect.CharmillesRobofil, charmilles).Moves, path.Moves);

        string[] fanuc = ["G92 X0. Y0.", "M60", "G51 T3.", "G01 X6. Y0. F4.", "Y11.", "M50", "M02"];
        path = Wire(Dialect.FanucWireEdm, [.. fanuc, "O7", "G92 X0. Y0. I30. J4.", "M02"]);
        Assert.True(Says(path, DiagnosticSeverity.Warning, "without I in the G92 block"));
        SamePath(Wire(Dialect.FanucWireEdm, fanuc).Moves, path.Moves);
    }

    [Fact]
    public void The_units_are_those_of_the_program_that_runs()
    {
        string[] main = ["O21", "G90", "G0 X3. Y4. Z5.", "M30"];
        At(3, 4, 5, Run(Dialect.Fanuc, [.. main, "O22", "G20", "G0 X1.", "M99"]).Moves[^1].End);
        At(3, 4, 5, Run(Dialect.Fanuc, ["O22", "G20", "G0 X1.", "M99", .. main]).Moves[^1].End);
        // A called one counts, as before.
        Assert.Equal(25.4, Run(Dialect.Fanuc, "O21", "G90", "M98 P22", "G0 X1. Y4. Z5.", "M30", "O22", "G20", "M99").Moves[^1].End.X, 6);
    }

    // ---------------------------------------------------------------- heights in the units of their line

    [Fact]
    public void Heights_are_in_the_units_of_their_own_line()
    {
        double Height(Dialect dialect, params string[] lines)
        {
            var setup = Wire(dialect, lines).Wire!;
            return setup.TableToNext!.Value - setup.TableToProgram!.Value;
        }
        string[] Charmilles(string first, string second) => [first, second, "G92 X0. Y0. W0. H2.", "G29", "G01 X6. Y0. A3.", "Y11.", "M02"];
        Assert.Equal(50.8, Height(Dialect.CharmillesRobofil, Charmilles("G71", "G70")), 6);
        Assert.Equal(2, Height(Dialect.CharmillesRobofil, Charmilles("G70", "G71")), 6);
        string[] Fanuc(string first, string second) => [first, second, "G92 X0. Y0. I2. J0.", "M60", "G51 T3.", "G01 X6. Y0. F4.", "Y11.", "M02"];
        Assert.Equal(50.8, Height(Dialect.FanucWireEdm, Fanuc("G21", "G20")), 6);
        Assert.Equal(2, Height(Dialect.FanucWireEdm, Fanuc("G20", "G21")), 6);
    }

    // ---------------------------------------------------------------- LinuxCNC: offsets

    [Theory]
    [InlineData(0)]
    [InlineData(45)]
    [InlineData(90)]
    public void G10_L20_with_one_axis_leaves_the_tool_where_it_is_on_the_others(double turned)
    {
        foreach (int system in new[] { 2, 3 })
        {
            // Both read the same point: with one axis given, the others keep their coordinates in that system.
            string select = system == 2 ? "G55" : "G56";
            string[] start = ["G21 G90 G17", $"G10 L2 P{system} X12 Y-5 Z2 R{turned}", "G55", "G0 X6 Y9 Z8", select];
            var before = Run(Dialect.LinuxCncNgc, [.. start, "G0 X#5420 Y#5421 Z#5422"]);
            NoErrors(before);
            var after = Run(Dialect.LinuxCncNgc, ["G21 G90 G17", $"G10 L2 P{system} X12 Y-5 Z2 R{turned}", "G55", "G0 X6 Y9 Z8", $"G10 L20 P{system} X1.5", select, "G0 X1.5 Y#5421 Z#5422"]);
            NoErrors(after);
            var tool = after.Moves[0].End;
            At(tool.X, tool.Y, tool.Z, after.Moves[^1].End);
        }
    }

    [Fact]
    public void G10_L20_does_not_take_R()
    {
        var path = Run(Dialect.LinuxCncNgc, "G21 G90 G17", "G55", "G0 X6 Y9 Z8", "G10 L20 P2 X1 R30", "G0 X10");
        Assert.True(Says(path, DiagnosticSeverity.Error, "G10 L20 with R"));
        At(10, 9, 8, path.Moves[^1].End);
    }

    [Theory]
    [InlineData("G52 X4 Y15", 15)]
    [InlineData("G92 X2 Y30", -19)]
    public void G92_changes_the_offset_of_its_own_axes_only(string first, double y)
    {
        var path = Run(Dialect.LinuxCncNgc, "G21 G90 G17", "G0 X9 Y11 Z8", first, "G92 X1", "G0 X0 Y0", "G92.1", "G0 X0 Y0");
        NoErrors(path);
        // X9 is X1 now, so the zero is at X8; that of Y stays where the first offset put it.
        Assert.Equal(8, path.Moves.First(m => m.Line == 4).End.X, 6);
        Assert.Equal(y, path.Moves.First(m => m.Line == 4).End.Y, 6);
        At(0, 0, 8, path.Moves[^1].End);
    }

    // ---------------------------------------------------------------- Heidenhain D09 / FN 9: IS DEFINED

    [Theory]
    [InlineData("N30 D00 Q61 P01 +4 *", "DEFINED", 8)]
    [InlineData("N30 D00 Q61 P01 +4 *", "UNDEFINED", 30)]
    [InlineData("N30 D00 Q61 SET UNDEFINED *", "DEFINED", 30)]
    [InlineData("N30 D00 Q61 SET UNDEFINED *", "UNDEFINED", 8)]
    public void Heidenhain_jumps_when_a_parameter_is_defined_or_not(string set, string asked, double x)
    {
        var path = Run(Dialect.HeidenhainIso, "%PART G71 *", "N10 G17 *", "N20 G00 G90 X+8 Y+6 Z+9 *", set, $"N40 D09 P01 +Q61 IS {asked} P03 5 *", "N50 G01 X+30 F150 *",
            "N60 G98 L5 *", "N70 G01 Y+14 F150 *", "N80 M2 *", "N99999999 %PART G71 *");
        NoErrors(path);
        Assert.False(Says(path, DiagnosticSeverity.Warning, "not simulated"));
        At(x, 14, 9, path.Moves[^1].End);

        string fn = set.Contains("SET") ? "FN 0: Q61 = SET UNDEFINED" : "FN 0: Q61 = +4";
        path = Interpreter.Run(string.Join("\n", "0 BEGIN PGM PART MM", "1 L X+8 Y+6 Z+9 R0 FMAX", $"2 {fn}", $"3 FN 9: IF +Q61 IS {asked} GOTO LBL 5", "4 L X+30 F150", "5 LBL 5", "6 L Y+14 F150", "7 END PGM PART MM"));
        NoErrors(path);
        At(x, 14, 9, path.Moves[^1].End);
    }

    [Fact]
    public void A_parameter_the_program_never_set_is_told_to_be_assumed_undefined()
    {
        var path = Run(Dialect.HeidenhainIso, "%PART G71 *", "N20 G00 G90 X+8 Y+6 Z+9 *", "N40 D09 P01 +Q61 IS DEFINED P03 5 *", "N50 G01 X+30 F150 *", "N60 G98 L5 *", "N80 M2 *", "N99999999 %PART G71 *");
        Assert.True(Says(path, DiagnosticSeverity.Warning, "assumed to be undefined"));
        Assert.Equal(30, path.Moves[^1].End.X, 6);
    }

    // ---------------------------------------------------------------- Fanuc wire: a G10 that is left out

    [Fact]
    public void A_G10_that_is_left_out_changes_neither_the_offset_nor_the_feed()
    {
        string[] Program(string data) => ["G90", "G92 X0. Y0. I25. J0.", "G10 P1 R0.15", "G10 P2 R0.8", "M60", "D1", "G01 X4. Y3. F2.", data, "G41 G01 X9. Y3.", "Y12.", "G40 G01 X15.", "M50", "M02"];
        var without = Wire(Dialect.FanucWireEdm, Program(""));
        foreach (string word in new[] { "D2.", "F7." })
        {
            var path = Wire(Dialect.FanucWireEdm, Program($"G10 X21. Y33. {word}"));
            SamePath(without.Moves, path.Moves);
            Assert.Equal(without.Moves.Select(m => m.Feed), path.Moves.Select(m => m.Feed));
        }
    }
}
