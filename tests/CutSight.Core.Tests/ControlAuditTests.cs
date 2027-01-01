using CutSight.Core.Analysis;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;
using System.Text.RegularExpressions;

namespace CutSight.Core.Tests;

/// <summary>
/// What an audit of the controls found: words that were read at the wrong time, for the wrong variable, or as if the machine had
/// told what only it knows. The sources are in docs/controls.
/// </summary>
public class ControlAuditTests
{
    private static Toolpath Run(Dialect? dialect, params string[] lines) =>
        Interpreter.Run(string.Join("\n", lines), dialect is null ? new InterpreterOptions() : new InterpreterOptions { Dialect = dialect });

    private static IEnumerable<Diagnostic> Problems(Toolpath path) => path.Diagnostics.Where(d => d.Severity != DiagnosticSeverity.Info);

    private static bool Says(Toolpath path, DiagnosticSeverity severity, string text) =>
        path.Diagnostics.Any(d => d.Severity == severity && d.Message.Contains(text));

    private static void At(double x, double y, double z, Vec3 point)
    {
        Assert.Equal(x, point.X, 6);
        Assert.Equal(y, point.Y, 6);
        Assert.Equal(z, point.Z, 6);
    }

    // ---------------------------------------------------------------- G65 / G66 with sets of I, J and K

    private static Dialect Mill(bool haas) => haas ? Dialect.Haas : Dialect.Fanuc;

    /// <summary>The value of a variable in a macro called with these arguments; null when it is vacant.</summary>
    private static double? Argument(bool haas, string arguments, int variable)
    {
        var path = Run(Mill(haas), "G21 G90", "G0 X0 Y0 Z5.", $"G65 P9020 {arguments}", "M30",
            "O9020", $"IF [#{variable} EQ #0] THEN #101 = -77.", $"IF [#{variable} NE #0] THEN #101 = #{variable}", "G0 X#101", "M99");
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        double x = path.Moves[^1].End.X;
        return x == -77 ? null : x;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void I_J_and_K_more_than_once_are_sets(bool haas)
    {
        const string three = "I1. J2. K3. I4. J5. K6. I7. J8. K9.";
        for (int n = 4; n <= 12; n++)
            Assert.Equal(n - 3.0, Argument(haas, three, n));
        Assert.Null(Argument(haas, three, 13));

        // A letter left out leaves its variable empty; one that comes again, or before the last one, begins the next set.
        Assert.Equal(6.0, Argument(haas, "I2. I6.", 7));
        Assert.Null(Argument(haas, "I2. I6.", 5));
        Assert.Equal(9.0, Argument(haas, "I2. K3. J9. K1.", 8));
        Assert.Null(Argument(haas, "I2. K3. J9. K1.", 7));

        string ten = string.Join(" ", Enumerable.Range(1, 10).Select(i => $"I{i}. J{i + 20}. K{i + 40}."));
        Assert.Equal(10.0, Argument(haas, ten, 31));
        Assert.Equal(50.0, Argument(haas, ten, 33));
    }

    [Fact]
    public void Of_a_set_and_a_letter_for_the_same_variable_the_later_one_counts()
    {
        Assert.Equal(8.0, Argument(true, "I2. I6. D8.", 7)); // D is #7, as the second I
        Assert.Equal(6.0, Argument(true, "D8. I2. I6.", 7));
        Assert.Equal(3.0, Argument(false, "A3. I2. I6.", 1));
    }

    [Fact]
    public void More_than_ten_sets_are_an_error_and_outside_G65_a_second_I_is_one_too()
    {
        var path = Run(Dialect.Haas, "G0 X0 Y0 Z5.", "G65 P9020 " + string.Join(" ", Enumerable.Range(1, 11).Select(i => $"I{i}.")), "M30", "O9020", "M99");
        Assert.True(Says(path, DiagnosticSeverity.Error, "more than ten sets"));
        path = Run(Dialect.Haas, "G0 X0 Y0 Z5.", "G1 X5. F100.", "G2 X0 Y5. I-5. I-5. J0", "M30");
        Assert.True(Says(path, DiagnosticSeverity.Error, "Address I appears more than once"));
    }

    [Fact]
    public void Fanuc_says_that_a_parameter_decides_and_G66_has_sets_too()
    {
        string[] program = ["G21 G90", "G0 X0 Y0 Z5.", "G66 P9020 I1. J2. I30. J40.", "X3.", "G67", "M30", "O9020", "G0 X#7 Y#8", "M99"];
        var path = Run(Dialect.Fanuc, program);
        Assert.Empty(Problems(path));
        At(30, 40, 5, path.Moves[^1].End);
        Assert.True(Says(path, DiagnosticSeverity.Info, "6008"));
        Assert.False(Says(Run(Dialect.Haas, program), DiagnosticSeverity.Info, "6008"));
    }

    // ---------------------------------------------------------------- G31: the skip signal is not known

    private static readonly string[] Skip = ["G21 G90", "G0 X7. Y4. Z18.", "G31 Z6. F80."];

    [Theory]
    [InlineData("IF [ABS[#5063-6.] GT 0.02] THEN #3000=5 (NO PART)")]
    [InlineData("#120=#5063\n#121=#120-6.\nIF [#121 LT 1.] THEN #3000=5 (NO PART)")]
    [InlineData("IF [#5063 GT 9.] GOTO 40\n#3000=5 (NO PART)\nN40")]
    [InlineData("G65 P9031 Z#5063")]
    public void An_alarm_that_the_skip_signal_decides_does_not_end_the_simulation(string check)
    {
        foreach (var dialect in new[] { Dialect.Haas, Dialect.Fanuc })
        {
            var path = Run(dialect, [.. Skip, check, "G0 Z18.", "X31.", "M30", "O9031", "IF [#26 LT 9.] THEN #3000=6 (TOO LOW)", "M99"]);
            Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.True(Says(path, DiagnosticSeverity.Warning, "#5063 is where the skip signal stopped"));
            Assert.True(Says(path, DiagnosticSeverity.Warning, "#3000"));
            At(31, 4, 18, path.Moves[^1].End);
        }
    }

    [Theory]
    [InlineData("#3000=5 (ALWAYS)")]
    [InlineData("#5=3.\nIF [#5 GT 2.] THEN #3000=5 (ALWAYS)")]
    [InlineData("#120=#5063\n#120=3.\nIF [#120 GT 2.] THEN #3000=5 (ALWAYS)")] // another value since
    public void Other_alarms_still_stop(string check)
    {
        var path = Run(Dialect.Haas, [.. Skip, check, "G0 Z18.", "X31.", "M30"]);
        Assert.True(Says(path, DiagnosticSeverity.Error, "#3000"));
        At(7, 4, 6, path.Moves[^1].End);
    }

    [Fact]
    public void A_skip_on_a_lathe_has_X_as_a_diameter_then_Z()
    {
        var path = Run(Dialect.HaasLathe, "T101", "G18 G21 G40 G99", "G0 X42. Z8.", "G98 G31 Z3. F90.", "#101=#5061", "#102=#5062", "G0 X[#101+4.] Z[#102+10.]", "M30");
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        At(23, 0, 13, path.Moves[^1].End);
    }

    // ---------------------------------------------------------------- Haas: G150 and G170–G172

    private static Toolpath Pocket(params string[] outlines) => Run(Dialect.Haas,
        ["T1 M6 (D10 END MILL)", "G90 G17 G40 G0 X50. Y40. Z20.", "#110=70.", "G150 P300 Z-4. Q5. R2. J6. G41 D1 F500.", "G40 G1 X50. Y40.", "G0 Z20.", "M30", .. outlines]);

    private static string Outline(string label, string top) => $"{label}\nG1 Y10.\nX90.\nY{top}\nX10.\nY10.\nX50.\nM99";

    private static double Top(Toolpath path) => path.Moves.Where(m => m.End.Z < 0).Max(m => m.End.Y);

    [Fact]
    public void G150_looks_for_N_first_then_for_O()
    {
        Assert.Equal(65, Top(Pocket(Outline("N300", "70."))), 3);
        Assert.Equal(55, Top(Pocket(Outline("O300", "60."))), 3);
        Assert.Equal(65, Top(Pocket(Outline("N300", "70."), Outline("O300", "60."))), 3);
        Assert.Equal(55, Top(Pocket(Outline("O300", "60."), Outline("N300", "70."))), 3); // that N is in another program
        var none = Pocket();
        Assert.True(Says(none, DiagnosticSeverity.Error, "alarm 314"));
        Assert.DoesNotContain(none.Moves, m => m.End.Z < 0);
    }

    [Fact]
    public void A_macro_variable_in_the_outline_of_G150_gets_a_warning()
    {
        var path = Pocket(Outline("N300", "#110"));
        Assert.True(Says(path, DiagnosticSeverity.Warning, "macro variable in the outline"));
        Assert.Equal(65, Top(path), 3);
        Assert.False(Says(Pocket(Outline("N300", "70.")), DiagnosticSeverity.Warning, "macro variable"));
    }

    [Fact]
    public void The_outline_at_N_is_known_to_the_checks_and_to_new_block_numbers()
    {
        string Program(string label) => "(CUTSIGHT CONTROL HAAS)\nT1 M6 (D10 END MILL)\nG90 G17 G40 G0 X50. Y40. Z20.\nG150 P300 Z-4. Q5. R2. J6. G41 D1 F500.\nG40 G1 X50. Y40.\nG0 Z20.\nM30\n" + Outline(label, "70.");
        string inside = Program("N300");
        Assert.DoesNotContain(ProgramAnalyzer.Analyze(Interpreter.Run(inside), inside.Split('\n')).Findings, d => d.Message.Contains("never run"));

        var edit = Renumber.Run(inside, new(Start: 5, Step: 5));
        Assert.Null(edit.Refusal);
        string call = edit.Apply().Split('\n').Single(l => l.Contains("G150"));
        string to = Regex.Match(call, @"P(\d+)").Groups[1].Value;
        Assert.NotEqual("300", to);
        Assert.Contains(edit.Apply().Split('\n'), l => l.TrimEnd() == "N" + to);
        Assert.Equal(65, Top(Interpreter.Run(edit.Apply())), 3);

        edit = Renumber.Run(Program("O300"), new());
        Assert.Null(edit.Refusal);
        Assert.Empty(edit.Notes);
    }

    [Fact]
    public void G171_reads_X_and_U_as_radii_until_G172_or_G170()
    {
        var path = Run(Dialect.HaasLathe, "T101", "G18 G21 G40 G99", "G97 S800 M3", "G0 X44. Z5.", "G171 G1 X20. F0.1", "Z-6.", "U2.", "G172 X46.", "U4.", "G170 X30.", "M30");
        Assert.Equal(new double[] { 22, 20, 20, 22, 23, 25, 15 }, path.Moves.Select(m => Math.Round(m.End.X, 6)));
        Assert.True(Says(path, DiagnosticSeverity.Info, "Setting 285"));
        Assert.DoesNotContain(path.Diagnostics, d => d.Kind == DiagnosticKind.NotSimulated);
    }

    [Theory]
    [InlineData("G171")]
    [InlineData("G172")]
    public void G170_to_G172_are_only_on_a_Haas_lathe(string code)
    {
        string[] program = ["T0101", "G18 G21 G40 G99 " + code, "G97 S800 M3", "G0 X12. Z5.", "G1 Z-6. F0.1", "M30"];
        Assert.Same(Dialect.HaasLathe, Dialect.Detect(program));
        Assert.Equal(code == "G171" ? 12 : 6, Run(null, program).Moves[^1].End.X, 6);
    }

    // ---------------------------------------------------------------- Heidenhain: SET UNDEFINED and the older pecking

    [Fact]
    public void A_move_with_an_undefined_Q_is_not_made()
    {
        static Toolpath Iso(params string[] lines) => Interpreter.Run(string.Join("\n", ["%HOLES G71 *", "N10 T1 G17 S900 *", "N20 G00 G90 G40 X+3 Y+4 Z+9 *", .. lines, "N99999999 %HOLES G71 *"]));
        var path = Iso("N30 D00 Q61 P01 +25 *", "N40 D00 Q61 SET UNDEFINED *", "N50 G01 X+Q61 Y+18 F200 *", "N60 D00 Q62 P01 +Q61 *", "N70 G01 X+Q62 *", "N80 D00 Q61 P01 +14 *", "N90 G01 X+Q61 *");
        Assert.Equal(2, path.Diagnostics.Count(d => d.Message.Contains("undefined (SET UNDEFINED)")));
        Assert.Equal(2, path.Moves.Count);
        At(14, 4, 9, path.Moves[^1].End);

        path = Interpreter.Run("0 BEGIN PGM B MM\n1 TOOL CALL 1 Z S900\n2 L X+3 Y+4 Z+9 R0 FMAX M3\n3 FN 0: Q61 = +25\n4 FN 0: Q61 = SET UNDEFINED\n5 L X+Q61 Y+18 F200\n6 L Y+11\n7 END PGM B MM");
        At(3, 11, 9, path.Moves[^1].End);
        Assert.DoesNotContain(path.Diagnostics, d => d.Kind == DiagnosticKind.NotSimulated && d.Message.Contains("FN function"));
    }

    [Theory]
    [InlineData(-20, -9, 0.6)]
    [InlineData(-45, -20, 0.9)] // a 50th of the depth
    public void The_older_pecking_feeds_again_a_little_above_the_last_depth(double depth, double peck, double above)
    {
        // TNC 410 user's manual, p. 125: 0.6 mm up to 30 mm deep, then depth / 50, 7 mm at most.
        var path = Interpreter.Run(FormattableString.Invariant($"%P G71 *\nN10 T1 G17 S900 *\nN20 G00 G90 G40 X+3 Y+4 Z+2 *\nN30 G83 P01 -2 P02 {depth} P03 {peck} P04 0 P05 150 *\nN40 G79 *\nN99999999 %P G71 *"));
        var feeds = path.Moves.Where(m => m.Kind == MoveKind.Linear && m.End.Z < m.Start.Z).ToList();
        Assert.Equal(3, feeds.Count);
        Assert.Equal(peck + above, feeds[1].Start.Z, 6);
    }

    // ---------------------------------------------------------------- wire

    [Fact]
    public void A_G10_of_a_Fanuc_wire_machine_never_moves_the_wire()
    {
        var path = Run(Dialect.FanucWireEdm, "G90", "G92 X0 Y0 I12. J0", "G01 X4. F3.", "G10 X25. Y31.", "X9.", "G10 P1 R0.17", "Y6.", "M30");
        Assert.Equal(new[] { (4.0, 0.0), (9.0, 0.0), (9.0, 6.0) }, path.Moves.Select(m => (m.End.X, m.End.Y)));
        Assert.Single(path.Diagnostics, d => d.Message.Contains("G10 without P and R"));
    }

    private static Toolpath TwoContours((double Tp, double Tn) first, (double Tp, double Tn) second)
    {
        string Planes((double Tp, double Tn) p) => FormattableString.Invariant($"TP{p.Tp:0.0}\nTN{p.Tn:0.0}");
        static string Contour(int y) => $"G0 X0 Y{y}.\nG74\nG01 X6. Y{y}. U0 V0\nY{y + 8}. U1.\nX0 U1.\nU0\nG75";
        return Interpreter.Run($"{Planes(first)}\nG90\nG92 X0 Y0\n{Contour(0)}\n{Planes(second)}\n{Contour(30)}\nM02",
            new InterpreterOptions { WireMachine = new WireMachine(UpperGuide: 60, LowerGuide: 0, MaxAngle: 4) });
    }

    [Fact]
    public void Each_contour_is_checked_with_its_own_TP_and_TN()
    {
        // U 1 mm over 10 mm is 5.7°, over 20 mm 2.9°.
        (double, double) low = (0, 10), high = (0, 20);
        static int? Line(Toolpath path) => path.Diagnostics.FirstOrDefault(d => d.Message.Contains("The wire leans"))?.Line;
        static bool Said(Toolpath path) => Says(path, DiagnosticSeverity.Warning, "for the first one");

        Assert.Null(Line(TwoContours(high, high)));
        Assert.False(Said(TwoContours(high, high)));
        var path = TwoContours(low, high);
        Assert.True(Line(path) < 12);
        Assert.True(Said(path));
        Assert.DoesNotContain(path.Diagnostics, d => d.Message.Contains("lines over it: 5"));
        path = TwoContours(high, low);
        Assert.True(Line(path) > 12);
        Assert.True(Said(path));
        Assert.Equal((0, 20), path.Wire is { } wire ? (wire.TableToProgram, wire.TableToNext) : default);
    }
}
