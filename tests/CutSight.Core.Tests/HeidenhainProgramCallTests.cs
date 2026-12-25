using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Programs called from a Heidenhain ISO program: %name, %:PGM: with %&lt;&gt;%, G39 (TNC 640 ISO programming 9/2016, p. 317–318).</summary>
public class HeidenhainProgramCallTests
{
    private const string Head = "%MAIN G71 *\nN10 T1 G17 S1000 *\nN20 G00 G90 X+10 Y+20 Z+5 G40 *\n";
    private const string Tail = "\nN99999999 %MAIN G71 *";

    private static Toolpath Run(string main, params (string Name, string Text)[] files) => Interpreter.Run(Head + main + Tail, new InterpreterOptions
    {
        Dialect = Dialect.HeidenhainIso,
        NamedSubprogramSource = name => files.Where(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(f => ((string, string)?)(f.Text, f.Name + ".I")).FirstOrDefault(),
    });

    private static void NoProblems(Toolpath tp) =>
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);

    private static string Ends(Toolpath tp, int skip = 0) => FormattableString.Invariant($"{string.Join(" ", tp.ProgrammedMoves.Where(m => m.Line >= 3).Skip(skip).Select(m => FormattableString.Invariant($"{m.End.X:0.###},{m.End.Y:0.###},{m.End.Z:0.###}")))}");

    private static readonly (string, string) Slot = ("SLOT", "%SLOT G71 *\nN10 G91 G01 Z-7 F100 *\nN20 X+30 F400 *\nN30 G00 Z+7 *\nN40 G90 *\nN99999999 %SLOT G71 *");

    [Theory]
    [InlineData("N30 %SLOT*")]
    [InlineData("N30 %SLOT.I *")]
    [InlineData("N30 %TNC:\\PARTS\\SLOT.I*")]
    [InlineData("%SLOT")]
    [InlineData("N30 %:PGM: \"TNC:\\PARTS\\SLOT.I\" *\nN31 %<>% *")]
    [InlineData("N30 G39 P01 TNC:\\PARTS\\SLOT.I *\nN31 G79 *")]
    [InlineData("N30 G39 P01 SLOT *\nN31 X+10 M99 *")]
    public void A_called_program_runs_from_where_the_tool_is(string call)
    {
        var tp = Run(call + "\nN40 G00 X+0 *\nN50 M30 *", Slot);
        NoProblems(tp);
        Assert.EndsWith("10,20,-2 40,20,-2 40,20,5 0,20,5", Ends(tp));
        // Its moves are shown on the line of the call.
        int line = 3 + call.Split('\n').Length - 1;
        Assert.Equal([line, line, line, line + 1], tp.ProgrammedMoves.TakeLast(4).Select(m => m.Line));
    }

    [Fact]
    public void Each_program_has_labels_and_jumps_of_its_own_and_q_parameters_are_shared()
    {
        // LBL 1 in both programs: a step of 1 in Y in the main one, a step of Q1 in X in the other one, three times.
        var tp = Run("N30 Q1=5 *\nN40 %ROW *\nN50 L1,0 *\nN60 G00 X+Q1 *\nN70 M30 *\nN80 G98 L1 *\nN90 G91 G00 Y+1 *\nN95 G90 *\nN100 G98 L0 *",
            ("ROW", "%ROW G71 *\nN5 Q9 = 0 *\nN10 G98 L1 *\nN20 G91 G00 X+Q1 *\nN22 G90 *\nN25 Q9 = Q9 + 1 *\nN30 D12 P01 +Q9 P02 +3 P03 1 *\nN40 D00 Q1 P01 +8 *\nN99999999 %ROW G71 *"));
        NoProblems(tp);
        Assert.EndsWith("15,20,5 20,20,5 25,20,5 25,21,5 8,21,5", Ends(tp));
    }

    [Fact]
    public void A_datum_shift_in_the_called_program_stays_and_a_called_program_can_call_another()
    {
        var tp = Run("N30 %SHIFT *\nN40 G00 X+0 Y+0 *\nN50 M30 *",
            ("SHIFT", "%SHIFT G71 *\nN10 G54 X+100 *\nN20 %SLOT *\nN99999999 %SHIFT G71 *"), Slot);
        NoProblems(tp);
        Assert.EndsWith("40,20,5 100,0,5", Ends(tp));
    }

    [Fact]
    public void A_called_program_without_percent_lines_or_with_a_blank_and_m30()
    {
        var tp = Run("N30 %BARE *\nN40 G00 X+0 *\nN50 M30 *", ("BARE", "N5 G30 G17 X+0 Y+0 Z-90 *\nN6 G31 G90 X+500 Y+500 Z+0 *\nN10 G00 X+33 *\nN20 M30 *"));
        Assert.EndsWith("33,20,5 0,20,5", Ends(tp));
        Assert.Contains(tp.Diagnostics, d => d.Line == 3 && d.Message.Contains("M2 / M30 in a called program") && d.Message.Contains("BARE.I"));
        Assert.Null(tp.Blank);
    }

    [Theory]
    [InlineData("N30 %OTHER *", "OTHER is not in the folder")]
    [InlineData("N30 G39 P01 OTHER *\nN35 G79 *", "OTHER is not in the folder")]
    [InlineData("N30 %<>% *", "none is selected")]
    [InlineData("N30 %DIALOG.H *", "Klartext")]
    [InlineData("N30 %INCHES *", "inches")]
    [InlineData("N30 G39 P01 INCHES *\nN35 X+10 M89 *", "M89")]
    [InlineData("N30 L\"NOWHERE\",0 *", "NOWHERE")]
    public void A_call_that_is_not_followed_is_said(string call, string expected)
    {
        var tp = Run(call + "\nN40 G00 X+0 *\nN50 M30 *", ("DIALOG", "BEGIN PGM DIALOG MM\nL X+1 FMAX\nEND PGM DIALOG MM"), ("INCHES", "%INCHES G70 *\nN10 G00 X+7 *\nN99999999 %INCHES G70 *"));
        Assert.Contains(tp.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning && d.Line is 3 or 4 && d.Message.Contains(expected));
        Assert.Equal(new Vec3(0, 20, 5), tp.ProgrammedMoves[^1].End);
    }

    [Fact]
    public void Labels_with_names()
    {
        var tp = Run("N30 L\"UP1\",0 *\nN40 D09 P01 +1 P02 +1 P03 \"END\" *\nN50 G00 X+99 *\nN60 G98 L\"END\" *\nN70 G00 X+0 M30 *\nN80 G98 L\"UP1\" *\nN90 G00 Y+44 *\nN100 G98 L0 *");
        NoProblems(tp);
        Assert.EndsWith("10,20,5 10,44,5 0,44,5", "10,20,5 " + Ends(tp));
    }

    [Fact]
    public void Klartext_says_that_a_called_program_is_in_other_units()
    {
        var tp = Interpreter.Run("BEGIN PGM A MM\nL X+0 Y+0 Z+5 R0 FMAX\nCALL PGM B\nEND PGM A MM", new InterpreterOptions
        {
            NamedSubprogramSource = name => ("BEGIN PGM B INCH\nL X+5 FMAX\nEND PGM B INCH", "B.H"),
        });
        Assert.Contains(tp.Diagnostics, d => d is { Severity: DiagnosticSeverity.Warning, Line: 2 } && d.Message.Contains("inches"));
    }

    [Theory]
    [InlineData("SEL PGM \"TNC:\\ROW.H\"\nCALL SELECTED PGM")]
    [InlineData("CYCL DEF 12.0 PGM CALL\nCYCL DEF 12.1 PGM TNC:\\ROW.H\nL X+10 FMAX M99")]
    [InlineData("CYCL DEF 12.0 PGM CALL\nCYCL DEF 12.1 PGM ROW\nCYCL CALL")]
    public void Klartext_calls_a_selected_program_and_a_program_as_a_cycle(string call)
    {
        var tp = Interpreter.Run($"BEGIN PGM A MM\nTOOL CALL 1 Z S1000\nL X+10 Y+20 Z+5 R0 FMAX\n{call}\nL X+0 FMAX M30\nEND PGM A MM", new InterpreterOptions
        {
            NamedSubprogramSource = name => name == "ROW" ? ("BEGIN PGM ROW MM\nL IX+5 FMAX\nL IY+5 FMAX\nEND PGM ROW MM", "ROW.H") : null,
        });
        NoProblems(tp);
        Assert.EndsWith("15,20,5 15,25,5 0,25,5", Ends(tp));
    }
}

/// <summary>Q parameters that the program does not set: the control does (Q108 …), or nobody (TNC 640 ISO programming 9/2016, p. 378–380).</summary>
public class HeidenhainPresetParameterTests
{
    private static Toolpath Run(string main, string tool = "(CUTSIGHT T1 D12)") =>
        Interpreter.Run($"%P G71 *\n; {tool}\nN10 T1 G17 S1000 *\nN20 G00 G90 X+0 Y+0 Z+5 G40 M3 *\n{main}\nN90 M30 *\nN99999999 %P G71 *", new InterpreterOptions { Dialect = Dialect.HeidenhainIso });

    private static List<string> Warnings(Toolpath tp) => [.. tp.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).Select(d => d.Message)];

    [Theory]
    [InlineData("N30 D01 Q26 P01 +45 P02 +Q108 *\nN40 G00 X+Q26 *", 51)] // the way of the sphere example, p. 387
    [InlineData("N30 G00 X-Q108 *", -6)]
    [InlineData("N30 Q1 = Q108 * 2 + 1 *\nN40 G00 X+Q1 *", 13)]
    [InlineData("N30 G00 X+Q109 *", 2)]
    [InlineData("N30 D01 Q1 P01 +7 P02 +Q110 *\nN40 G00 X+Q1 *", 7)]
    [InlineData("N30 D01 Q1 P01 +7 P02 +Q113 *\nN40 G00 X+Q1 *", 7)]
    public void The_control_sets_them(string code, double x)
    {
        var tp = Run(code);
        Assert.Empty(Warnings(tp));
        Assert.Equal(x, tp.ProgrammedMoves[^1].End.X, 9);
    }

    [Theory]
    [InlineData("N30 G00 X+Q114 *", "Q114 gets its value from the control")]
    [InlineData("N30 G00 X+Q5 *", "Q5 has no value here")]
    [InlineData("N30 Q1 = Q7 + 3 *", "Q7 has no value here")]
    public void What_has_no_value_is_said(string code, string text) => Assert.Contains(Warnings(Run(code)), m => m.Contains(text, StringComparison.Ordinal));

    [Fact]
    public void The_radius_of_a_tool_that_is_not_known_is_said() =>
        Assert.Contains(Warnings(Run("N30 G00 X+Q108 *", "")), m => m.Contains("Q108 is the radius of the tool", StringComparison.Ordinal));

    [Fact]
    public void In_inches_the_radius_is_in_inches()
    {
        var tp = Interpreter.Run("BEGIN PGM P INCH\n; (CUTSIGHT T1 D0.5)\nTOOL CALL 1 Z S1000\nL X+Q108 Y+0 Z+1 R0 FMAX M3\nL M30\nEND PGM P INCH");
        Assert.Equal(0.25 * 25.4, tp.ProgrammedMoves[0].End.X, 9);
    }
}
