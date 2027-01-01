using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Heidenhain blocks: the words of M functions, tool calls with allowances, steps and parameters, M140 and comments before the program.</summary>
public class HeidenhainBlockTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(
        $"BEGIN PGM T MM\nTOOL CALL \"D10 END MILL\" Z S2000 F300\n{string.Join("\n", lines)}\nEND PGM T MM");

    private static Toolpath RunIso(params string[] lines) => Interpreter.Run(
        "%T G71 *\n" + string.Join("\n", lines.Select((l, i) => $"N{10 + 10 * i} {l}*")) + "\nN99999999 %T G71 *");

    private static List<string> Problems(Toolpath tp) =>
        tp.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).Select(d => $"{d.Severity}: {d.Message}").ToList();

    [Theory]
    [InlineData("R0 FMAX M103 F20 M99")]
    [InlineData("M103 FQ1 R0 FMAX M99")]
    [InlineData("R0 FMAX M118 X1 Y1 B5 M99")]
    [InlineData("M118 X+1 Y+1 R0 FMAX M99")]
    [InlineData("R0 FMAX M120 LA5 M99")]
    [InlineData("R0 FMAX M124 T0.01 M99")]
    [InlineData("M128 F1000 R0 FMAX M99")]
    public void What_follows_an_M_function_with_words_of_its_own_is_read(string words)
    {
        var tp = Run("CYCL DEF 200 DRILLING Q200=2 Q201=-10 Q206=100 Q202=10 Q210=0 Q203=+0 Q204=20 Q211=0", "L X+0 Y+0 Z+50 R0 FMAX M3", "L X+20 " + words);
        Assert.Empty(Problems(tp));
        Assert.Equal((MoveKind.Rapid, new Vec3(20, 0, 50)), (tp.Moves[1].Kind, tp.Moves[1].End));
        Assert.Contains(tp.Moves, m => m.End.ApproximatelyEquals(new Vec3(20, 0, -10)));
        Assert.DoesNotContain(tp.Moves, m => m.Tool != tp.Moves[0].Tool);
    }

    [Fact]
    public void The_spindle_starts_after_M128_in_the_same_block()
    {
        Assert.Empty(Problems(Run("L X+0 Y+0 Z+50 R0 FMAX M128 M3", "L Z-1 F200", "L X+20")));
    }

    [Theory]
    [InlineData("DR+1", "DR")]
    [InlineData("DR+0.5", "DR")]
    [InlineData("DR-0.25", "DR")]
    [InlineData("DR2+0.05", "DR2")]
    [InlineData("DR+Q5", "DR")]
    [InlineData("DL+0.5", "DL")]
    [InlineData("DL+1 DR-.2 DR2+0", "DL, DR")]
    [InlineData("DL+0 DR+0 DR2+0", null)]
    [InlineData("DL+0.0 DR-0.00", null)]
    public void An_allowance_of_the_tool_call_is_told_when_it_is_not_0(string words, string? names)
    {
        string[] moves = ["L X+0 Y+0 Z+10 R0 FMAX M3"];
        var iso = RunIso("T1 G17 S1000 F250 " + words, "G00 G40 G90 X+0 Y+0 Z+10 M03");
        var tp = Interpreter.Run($"BEGIN PGM T MM\nTOOL CALL 1 Z S3000 F500 {words}\n{moves[0]}\nEND PGM T MM");
        foreach (var path in new[] { tp, iso })
        {
            if (names is null)
                Assert.Empty(Problems(path));
            else
                Assert.StartsWith($"Warning: The tool oversize {names} is not simulated", Assert.Single(Problems(path)));
            Assert.Equal(1, path.Moves[^1].Tool);
        }
    }

    [Fact]
    public void Dl_in_an_iso_tool_call_does_not_call_a_label()
    {
        var tp = RunIso("G98 L1", "T1 G17 S1000 F250 DL+1", "G00 G90 X+5 Y+0 Z+10 M03", "M30");
        Assert.Single(Problems(tp));
        Assert.Single(tp.Moves);
    }

    [Fact]
    public void A_tool_is_called_by_a_parameter_or_by_a_step_of_it()
    {
        string[] Program(string first, string second, string third) => ["Q5 = 7", "L X+0 Y+0 Z+10 R0 FMAX M3", first, "L X+1 Z+10 FMAX M3", second, "L X+2 Z+10 FMAX M3", third, "L X+3 Z+10 FMAX M3"];
        var tp = Run(Program("TOOL CALL Q5 Z S1000", "TOOL CALL 12.1 Z S1000", "TOOL CALL QS5 Z S900"));
        int ToolAt(double x) => tp.Moves.First(m => Math.Abs(m.End.X - x) < 1e-9).Tool;
        Assert.Equal((7, 12, 12), (ToolAt(1), ToolAt(2), ToolAt(3)));
        Assert.Collection(Problems(tp), m => Assert.Contains("T12.1", m), m => Assert.Contains("QS5", m));

        var iso = RunIso("Q5 = 7", "T Q5 G17 S1000", "G00 G90 X+1 Y+0 Z+10 M03", "T12.1 G17 S1000", "G00 X+2 Z+10 M03");
        Assert.Equal([7, 12], iso.Moves.Where(m => m.End.X != m.Start.X).Select(m => m.Tool));
        Assert.Contains("T12.1", Assert.Single(Problems(iso)));
    }

    [Theory]
    [InlineData("TOOL CALL 5 6 Z S100")]
    [InlineData("TOOL CALL 5.1.2 Z S100")]
    public void What_is_not_read_in_a_tool_call_is_told(string call) =>
        Assert.Contains(Problems(Run(call, "L X+0 Y+0 Z+10 R0 FMAX")), m => m.Contains("not read"));

    [Fact]
    public void M140_goes_back_by_a_parameter()
    {
        var tp = Run("Q5 = 30", "L X+0 Y+0 Z+10 R0 FMAX M3", "L M140 MB+Q5 F200");
        Assert.Empty(Problems(tp));
        Assert.Equal((MoveKind.Linear, 200.0, 40.0), (tp.Moves[^1].Kind, tp.Moves[^1].Feed, tp.Moves[^1].End.Z));
    }

    [Fact]
    public void A_string_parameter_does_not_change_the_Q_parameter_of_its_number()
    {
        var tp = Run("Q1 = 20", "QS1 = \"MILL\"", "L X+Q1 Y+0 Z+5 R0 FMAX");
        Assert.Equal(20, tp.Moves[^1].End.X);
        Assert.Contains("QS1", Assert.Single(Problems(tp)));
    }

    [Theory]
    [InlineData("QS13=\"D8 MILL\"")]
    [InlineData("QS13=\"D8 MILL\" ;ROUGH-OUT TOOL")]
    public void The_tool_of_a_cycle_by_its_name_is_read_on_a_line_of_its_own(string name)
    {
        var tp = Run("CYCL DEF 14.0 CONTOUR", "CYCL DEF 14.1 CONTOUR LABEL1", "CYCL DEF 20 CONTOUR DATA Q1=-4 Q2=1 Q3=+0 Q4=+0 Q5=+0 Q6=2 Q7=+20 Q8=0 Q9=+1",
            "TOOL CALL \"D8 MILL\" Z S2000", "TOOL CALL \"D6 DRILL\" Z S2000", "CYCL DEF 21 PILOT DRILLING ~", "Q10=-4 ;PLUNGING DEPTH ~", "Q11=100 ~", name, "L X+0 Y+0 Z+50 R0 FMAX M3",
            "CYCL CALL", "L Z+50 FMAX M30", "LBL 1", "L X-20 Y-20 RR", "L Y+20", "L X+20", "L Y-20", "L X-20", "LBL 0");
        Assert.Empty(Problems(tp));
        Assert.Equal(-4, tp.Moves.Min(m => m.End.Z), 6);
    }

    [Fact]
    public void Names_of_labels_and_tools_are_not_mixed_with_numbers()
    {
        var tp = Run("TOOL CALL \"D6 END MILL\" Z S2000", "L X+0 Y+0 Z+50 R0 FMAX M3", "CALL LBL \"SUB\"", "CALL LBL 5002", "TOOL CALL 1001 Z S2000", "L X+9 Z+50 R0 FMAX M30",
            "LBL \"SUB\"", "L X+1 FMAX", "LBL 0", "LBL 5002", "L X+2 FMAX", "LBL 0");
        Assert.Empty(Problems(tp));
        Assert.Equal([1.0, 2, 9], tp.Moves.Where(m => m.End.X != m.Start.X).Select(m => m.End.X));
        Assert.Equal(2, tp.Moves.Where(m => m.End.X != m.Start.X).Select(m => m.Tool).Distinct().Count());
        Assert.Equal(1001, tp.Moves[^1].Tool);
    }

    [Theory]
    [InlineData("; a note\n")]
    [InlineData("\n  ; a note\n;\n0 ; another\n")]
    public void Comments_before_the_program_are_passed_over(string before)
    {
        var tp = Interpreter.Run(before + "0 BEGIN PGM T MM\n1 TOOL CALL 1 Z S1000 F100\n2 L X+5 Y+0 Z+10 R0 FMAX M3\n3 END PGM T MM");
        Assert.Empty(Problems(tp));
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("Klartext"));
        Assert.Equal(5, tp.Moves[^1].End.X);
    }

    [Theory]
    [InlineData("F500", 500)]
    [InlineData("FMAX", 100)]
    public void The_arc_of_dep_lct_has_the_feed_and_the_line_of_its_block(string feed, double expected)
    {
        var tp = Run("L X-30 Y-30 Z-5 R0 FMAX M3", "APPR LCT X+0 Y+0 R10 RL F100", "L Y+50", "L X+50", "L Y+0", "L X+0", "DEP LCT X-30 Y-30 R10 " + feed);
        Assert.Empty(Problems(tp));
        var arc = tp.Moves.Last(m => m.IsArc);
        Assert.Equal((8, expected), (arc.Line, arc.Feed));
    }

    [Fact]
    public void Feeds_of_inch_programs_are_tenths_of_an_inch_per_minute()
    {
        var tp = Interpreter.Run("BEGIN PGM T INCH\nTOOL CALL 1 Z S1000 F100\nL X+0 Y+0 Z+2 R0 FMAX M3\nCYCL DEF 200 D Q200=0.1 Q201=-0.5 Q206=50 Q202=1 Q210=0 Q203=+0 Q204=1 Q211=0\n"
            + "CYCL CALL\nL Z+0.5 F AUTO\nL X+1 F200\nRND R0.1 F30\nL Y+1\nL X+2 M136 F0.01\nEND PGM T INCH");
        Assert.Empty(Problems(tp));
        double FeedOf(int line) => tp.Moves.Last(m => m.Line == line && !m.IsRapid && !m.IsArc).Feed;
        Assert.Equal((254.0, 508.0, 127.0), (FeedOf(5), FeedOf(6), FeedOf(4)));
        Assert.Equal(76.2, tp.Moves.Single(m => m.IsArc).Feed, 6);
        var iso = Interpreter.Run("%T G70 *\nN10 T1 G17 S1000 *\nN20 G00 G90 X+0 Y+0 Z+1 M03 *\nN30 G01 X+1 F100 *\nN40 G83 P01 .1 P02 -.5 P03 1 P04 0 P05 40 *\nN50 G79 *\nN99999999 %T G70 *");
        Assert.Equal([254.0, 101.6], iso.Moves.Where(m => !m.IsRapid).Select(m => Math.Round(m.Feed, 6)));
    }

    [Fact]
    public void Subprograms_are_nested_up_to_19_levels()
    {
        Toolpath Nested(int levels) => Run(["L X+0 Y+0 Z+5 R0 FMAX", "CALL LBL 1", "L M30",
            .. Enumerable.Range(1, levels).SelectMany(n => new[] { $"LBL {n}", $"L X+{n} FMAX", n < levels ? $"CALL LBL {n + 1}" : "L Y+1 FMAX", "LBL 0" })]);
        Assert.Empty(Problems(Nested(19)));
        Assert.Equal(19, Nested(19).Moves[^1].End.X);
        string said = Assert.Single(Problems(Nested(20)));
        Assert.StartsWith("Error: Subprograms nested more than 19 deep", said);
        Assert.DoesNotContain("Fanuc", said);
    }

    [Fact]
    public void Programs_call_each_other_up_to_19_levels_beside_the_subprograms()
    {
        Toolpath Nested(int levels) => Interpreter.Run("BEGIN PGM T MM\nL X+0 Y+0 Z+5 R0 FMAX\nCALL LBL 1\nL M30\nLBL 1\nCALL PGM P1\nLBL 0\nEND PGM T MM", new InterpreterOptions
        {
            NamedSubprogramSource = name => int.TryParse(name.TrimStart('P').Split('.')[0], out int n) && n <= levels
                ? ($"BEGIN PGM {name} MM\nL X+{n} FMAX\n{(n < levels ? $"CALL PGM P{n + 1}" : "")}\nEND PGM {name} MM", $"{name}.H") : null,
        });
        Assert.Empty(Problems(Nested(19)));
        Assert.Equal(19, Nested(19).Moves[^1].End.X);
        Assert.Contains("Programs that call each other more than 19 deep", Assert.Single(Problems(Nested(20))));
    }
}
