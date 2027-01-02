using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>What the tests after the audit of 0.12.0 found. The sources are in docs/controls.</summary>
public class ThirdControlAuditTests
{
    private static Toolpath Run(Dialect dialect, params string[] lines) => Interpreter.Run(string.Join("\n", lines), new InterpreterOptions { Dialect = dialect });

    private static bool Says(Toolpath path, DiagnosticSeverity severity, string text) =>
        path.Diagnostics.Any(d => d.Severity == severity && d.Message.Contains(text));

    private static void NoErrors(Toolpath path) => Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

    private static readonly string[] Skip = ["G21 G90", "G0 X3. Y8. Z16.", "G31 Z2. F70."];

    // ---------------------------------------------------------------- a probing that finds nothing ends in an alarm

    [Theory]
    [InlineData("IF [#5063 LT 2.1] GOTO 90\nG0 Z16.\nX71.\nM30\nN90 G0 Z16.\n#3000=4 (NO PART)\nM30")]
    [InlineData("IF [#5063 LT 2.1] GOTO 90\nG0 Z16.\nX71.\nM30\nN90 #3000=4 (NO PART)")]
    [InlineData("IF [#5063 GT 2.1] GOTO 50\nG0 Y60.\n#3000=4 (NO PART)\nN50 G0 Z16.\nX71.\nM30")]
    [InlineData("IF [#5063 LT 2.1] GOTO 90\nG0 Z16.\nX71.\nGOTO 95\nN90 #3000=4 (NO PART)\nN95 M30")]
    public void The_program_goes_on_as_if_the_part_was_found(string lines)
    {
        foreach (var mill in new[] { Dialect.Haas, Dialect.Fanuc })
        {
            var path = Run(mill, [.. Skip, lines]);
            NoErrors(path);
            Assert.True(Says(path, DiagnosticSeverity.Warning, "the simulation takes the other way"));
            Assert.True(path.Moves[^1].End.ApproximatelyEquals(new Vec3(71, 8, 16)));
        }
    }

    [Fact]
    public void After_an_alarm_that_did_not_come_the_next_one_is_sure()
    {
        // What the way into the first alarm moves and sets does not count later: the machine has stopped there.
        var path = Run(Dialect.Haas, [.. Skip, "#140=1.", "IF [#5063 LT 2.1] GOTO 90", "G0 Z16.", "IF [#140 EQ 1.] THEN #3000=5 (STOP)", "M30", "N90 #140=2.", "G0 X9.", "#3000=4 (NO PART)"]);
        Assert.True(Says(path, DiagnosticSeverity.Error, "Alarm 5 (#3000)"));
    }

    [Fact]
    public void With_an_alarm_on_both_ways_the_machine_stops()
    {
        var path = Run(Dialect.Haas, [.. Skip, "IF [#5063 LT 2.1] GOTO 90", "G0 X9.", "#3000=5", "N90 #3000=4"]);
        Assert.False(Says(path, DiagnosticSeverity.Warning, "takes the other way"));
        Assert.True(Says(path, DiagnosticSeverity.Error, "Alarm 4 (#3000)"));
    }

    [Fact]
    public void A_GOTO_to_a_number_from_the_skip_signal_is_told()
    {
        string[] lines = [.. Skip, "#140=60.", "IF [#5063 LT 1.] THEN #140=70.", "GOTO #140", "N60 #3000=4 (STOP)", "N70 G0 Z16.", "X71.", "M30"];
        var path = Run(Dialect.Haas, lines);
        NoErrors(path); // whether the alarm comes is not known
        Assert.True(Says(path, DiagnosticSeverity.Warning, "N60 is taken"));
        Assert.Equal(71, path.Moves[^1].End.X, 6);
    }
}
