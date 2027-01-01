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
}
