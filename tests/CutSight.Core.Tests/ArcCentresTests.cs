using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Programs whose I and J are the place of the centre, without G90.1: what is said, and (CUTSIGHT CENTRES ABSOLUTE).</summary>
public class ArcCentresTests
{
    private const string Comment = "(CUTSIGHT CENTRES ABSOLUTE)\n";

    // From X30 Y20 a quarter to X40 Y30 about X30 Y30, and one to X30 Y40 about the same centre.
    private const string Places = "G21 G90 G17 F100\nG0 X30 Y20\nG1 Z-1\nG3 X40 Y30 I30 J30\nG3 X30 Y40 I30 J30\nM30";
    private const string Distances = "G21 G90 G17 F100\nG0 X30 Y20\nG1 Z-1\nG3 X40 Y30 I0 J10\nG3 X30 Y40 I-10 J0\nM30";

    private static Toolpath Run(string program, Dialect? dialect = null, MachineKind machine = MachineKind.Mill) =>
        Interpreter.Run(program, new InterpreterOptions { Dialect = dialect ?? Dialect.Generic, Machine = machine });

    private static Diagnostic? Look(Toolpath path) => path.Diagnostics.SingleOrDefault(d => d.Message.StartsWith("The centres of the arcs look absolute", StringComparison.Ordinal));

    public static TheoryData<Dialect> Mills => [Dialect.Generic, Dialect.Fanuc, Dialect.Haas, Dialect.LinuxCncNgc];

    [Theory]
    [MemberData(nameof(Mills))]
    public void Arcs_that_fit_only_as_places_are_told_once_and_not_changed(Dialect dialect)
    {
        var path = Run(Places, dialect);
        Assert.Equal((3, DiagnosticSeverity.Warning), Look(path) is { } said ? (said.Line, said.Severity) : default);
        Assert.Equal(2, path.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error && d.Message.StartsWith("Arc end point", StringComparison.Ordinal)));
        Assert.Contains(dialect.LinuxCnc ? "G90.1" : "(CUTSIGHT CENTRES ABSOLUTE)", Look(path)!.Message);
    }

    [Theory]
    [MemberData(nameof(Mills))]
    public void The_comment_draws_them_about_their_place(Dialect dialect)
    {
        var path = Run(Comment + Places, dialect);
        var arcs = path.ProgrammedMoves.Where(m => m.IsArc).ToList();
        Assert.Equal(2, arcs.Count);
        Assert.All(arcs, a => Assert.Equal((30.0, 30.0), (a.Center.X, a.Center.Y)));
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Null(Look(path));
        // A control that has distances would do something else with this program: a warning where it is known to be one.
        DiagnosticSeverity? severity = dialect.LinuxCnc ? null : dialect.HaasRules is null ? DiagnosticSeverity.Info : DiagnosticSeverity.Warning;
        Assert.Equal(severity, path.Diagnostics.SingleOrDefault(d => d.Line == 0 && d.Message.Contains("on such a machine"))?.Severity);
        Assert.Null(PathCheck.Same(Run("(DISTANCES)\n" + Distances, dialect), path));
    }

    [Theory]
    [InlineData(Distances)]
    [InlineData("G21 G90 G17 F100\nG0 X30 Y20\nG3 X40 Y30 I30 J30\nG3 X30 Y40 I-10 J0\nM30")] // the second arc is right as it is, and wrong as a place
    [InlineData("G21 G90 G17 F100\nG0 X30 Y20\nG3 X40 Y30 I7 J3\nM30")] // fits in neither way
    [InlineData("G21 G90 G17 F100\nG0 X30 Y20\nG3 X40 Y30 I30 J30\nG91 G3 X10 Y10 I0 J10\nM30")]
    [InlineData("(CUTSIGHT CENTRES INCREMENTAL)\n" + Places)]
    [InlineData("G90.1\n" + Places)]
    [InlineData("G21 G90 G17 F100\nG0 X0 Y-5\nG3 X0 Y-5 I0 J5\nG3 X5 Y0 J5\nM30")]
    public void Nothing_is_said_where_it_is_not_so(string program) => Assert.Null(Look(Run(program)));

    [Fact]
    public void An_arc_that_is_right_both_ways_does_not_hide_the_others()
    {
        // A whole circle closes about any centre, and from X0 Y0 a place is a distance too.
        var path = Run("G21 G90 G17 F100\nG0 X0 Y0\nG2 X20 Y0 I10 J0\nG0 X30 Y20\nG3 X30 Y20 I30 J30\nG3 X40 Y30 I30 J30\nM30");
        Assert.Equal(5, Look(path)?.Line);
    }

    [Fact]
    public void A_centre_left_out_is_that_of_the_start_and_a_zero_radius_is_told_too()
    {
        Assert.Equal(2, Look(Run("G21 G90 G17 F100\nG0 X30 Y20\nG3 X40 Y30 J30\nM30"))?.Line);
        Assert.Null(Look(Run("G21 G90 G17 F100\nG0 X10 Y5\nG3 X0 Y15 I0 J0\nM30"))); // X0 Y0 is no centre of it
        Assert.Equal(2, Look(Run("G21 G90 G17 F100\nG0 X10 Y0\nG3 X0 Y10 I0 J0\nM30"))?.Line);
    }

    [Fact]
    public void Other_planes_offsets_and_inches()
    {
        Assert.Equal(2, Look(Run("G21 G90 G18 F100\nG0 X30 Z20\nG3 X40 Z30 I40 K20\nM30"))?.Line);
        var inch = Run("G20 G90 G17 F10\n" + Comment + "G55 G0 X3 Y2\nG3 X4 Y3 I3 J3\nM30");
        Assert.DoesNotContain(inch.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var offset = Interpreter.Run(Comment + "G21 G90 G17 F100\nG55 G0 X30 Y20\nG3 X40 Y30 I30 J30\nG52 X5\nG0 X30 Y20\nG3 X40 Y30 I30 J30\nM30",
            new InterpreterOptions { Machine = MachineKind.Mill, WorkOffsets = new Dictionary<int, Vec3> { [55] = new(100, 50, 0) } });
        Assert.DoesNotContain(offset.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal([(130.0, 80.0), (135.0, 80.0)], offset.ProgrammedMoves.Where(m => m.IsArc).Select(a => (a.Center.X, a.Center.Y)));
    }

    [Fact]
    public void G91_1_of_Fanuc_is_not_about_centres()
    {
        string with = Comment + Places.Replace("G0 X30", "G91.1\nG0 X30");
        Assert.DoesNotContain(Run(with, Dialect.Fanuc).Diagnostics, d => d.Message.StartsWith("Arc ", StringComparison.Ordinal));
        Assert.Contains(Run(with, Dialect.LinuxCncNgc).Diagnostics, d => d.Message.StartsWith("Arc ", StringComparison.Ordinal)); // there the code counts from its line on
    }

    [Fact]
    public void Where_the_comment_does_not_count_it_is_said()
    {
        Assert.Contains(Run(Comment + Places, Dialect.Philips432).Diagnostics, d => d.Line == 0 && d.Message.StartsWith("CUTSIGHT CENTRES does not count here", StringComparison.Ordinal));
        Assert.Contains(Run(Comment + Places, Dialect.FanucLathe, MachineKind.Lathe).Diagnostics, d => d.Line == 0 && d.Message.Contains("on a lathe I and K"));
        Assert.Contains(Run("(CUTSIGHT CENTRES YES)\n" + Places).Diagnostics, d => d.Line == 0 && d.Message.Contains("CENTRES INCREMENTAL"));
        Assert.DoesNotContain(Run("(CUTSIGHT CENTERS ABSOLUTE)\n" + Places).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void One_press_writes_the_comment()
    {
        string program = "%\nO0012 (PLATE)\n" + Places + "\n%";
        var said = Look(Run(program))!;
        var fix = LineFix.For(program.Split('\n'), said.Line, said.Message)!;
        var lines = program.Split('\n');
        lines[fix.Line] = fix.Text;
        string now = string.Join('\n', lines);
        Assert.Equal("%\nO0012 (PLATE)\n" + Comment + Places + "\n%", now);
        Assert.DoesNotContain(Run(now).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void The_editing_tools_keep_the_centres_as_places()
    {
        string program = Comment + Places;
        var options = new InterpreterOptions { Machine = MachineKind.Mill };
        void Moved(ProgramEdit edit, double u, double v)
        {
            Assert.Null(edit.Refusal);
            var arcs = Interpreter.Run(edit.Apply(), options).ProgrammedMoves.Where(m => m.IsArc).ToList();
            Assert.Equal(2, arcs.Count);
            Assert.All(arcs, a => Assert.True(Math.Abs(a.Center.X - u) < 2e-3 && Math.Abs(a.Center.Y - v) < 2e-3, $"{a.Center}"));
        }
        Moved(OriginShift.Run(program, new Vec3(5, -2, 0), options), 35, 28);
        Moved(PathTransform.Mirror(program, true, options), -30, 30);
        Moved(PathTransform.Rotate(program, 90, options), -30, 30);
        Moved(PathTransform.Scale(program, 2, options), 60, 60);
        var radius = ArcForm.ToRadius(program, options);
        Moved(radius, 30, 30);
        Assert.Contains("R10.", radius.Apply());
        Moved(ArcForm.ToCentres(radius.Apply(), options), 30, 30);
        Assert.Contains("I30.", ArcForm.ToCentres(radius.Apply(), options).Apply());
        foreach (var edit in new[] { UnitForm.Swap(program, options), DistanceForm.ToIncremental(program, options) })
        {
            if (edit.Refusal is null)
                Moved(edit, 30, 30);
        }
    }

    [Fact]
    public void A_template_can_say_it_and_the_program_goes_before_it()
    {
        var options = new InterpreterOptions { Machine = MachineKind.Mill, TemplateSource = name => ("(CUTSIGHT CENTRES ABSOLUTE)", "SHOP") };
        Assert.DoesNotContain(Interpreter.Run("(CUTSIGHT TEMPLATE SHOP)\n" + Places, options).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(Interpreter.Run("(CUTSIGHT TEMPLATE SHOP)\n(CUTSIGHT CENTRES INCREMENTAL)\n" + Places, options).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }
}
