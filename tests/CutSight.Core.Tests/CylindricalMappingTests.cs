using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Haas G107 on a mill (manual 2025, p. 391): Y runs round a cylinder about A. The geometry is invented.</summary>
public class CylindricalMappingTests
{
    private const string Head = "G21\nG17 G40 G80 G90 G94\n(CUTSIGHT T1 D10)\nT1 M6\nG0 G54 X0 Y0 A0 S1000 M3\nG43 H1 Z50.\n";

    /// <summary>A quarter of the way round a cylinder of radius 20.</summary>
    private const string Quarter = "31.415927", Eighth = "15.707963";

    private static Toolpath Run(string program, Dialect? dialect = null) => Interpreter.Run(Head + program + "\nM30\n", new InterpreterOptions { Dialect = dialect ?? Dialect.Haas });

    private static void At(double x, double y, double z, Vec3 p) => Assert.True(Vec3.Distance(new Vec3(x, y, z), p) < 1e-5, $"{p} instead of {new Vec3(x, y, z)}");

    private static void NoWarnings(Toolpath path) =>
        Assert.Empty(path.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning && !d.Message.Contains("not mirrored")).Select(d => $"{d.Line}: {d.Message}"));

    private static void Tells(Toolpath path, DiagnosticSeverity severity, string text) =>
        Assert.Contains(path.Diagnostics, d => d.Severity == severity && d.Message.Contains(text, StringComparison.Ordinal));

    /// <summary>A point of the part on the drawing: how far round the cylinder from its top, towards +Y.</summary>
    private static (double X, double Y, double Out) Flat(Vec3 p, double radius) => (p.X, Math.Atan2(p.Y, p.Z) * radius, Math.Sqrt(p.Y * p.Y + p.Z * p.Z));

    [Theory]
    [InlineData("G107 A0. Y0. R20.")]
    [InlineData("G107 Y0. Q40.")]
    [InlineData("G107 R20.")]
    public void Y_runs_round_the_cylinder_until_G107_alone(string start)
    {
        var path = Run($"G0 Z25.\n{start}\nG1 Z20. F100\nY{Quarter}\nG0 Z25.\nG107\nX10.\nA0.");
        NoWarnings(path);
        var programmed = path.ProgrammedMoves.TakeLast(5).ToList();
        At(0, 0, 20, programmed[0].End);
        At(0, 20, 0, programmed[1].End);
        At(0, 25, 0, programmed[2].End);
        At(10, 25, 0, programmed[3].End); // the machine is at Y0, with the table where the drawing left it
        At(10, 0, 25, programmed[4].End);
        Assert.Equal(-90, programmed[2].Rotary!.EndA, 5);
        // In the program it is one move, an arc about the axis; in the path its depth stays.
        Assert.True(programmed[1].IsArc);
        var round = path.Moves.Where(m => !m.IsRapid && m.Rotary is { Turns: true }).ToList();
        Assert.All(round, m => Assert.Equal(20, Flat(m.End, 20).Out, 9));
        Assert.Equal(double.Parse(Quarter, System.Globalization.CultureInfo.InvariantCulture) / 100, round.Sum(m => m.Length / m.Feed), 6); // F is the speed on the drawing
        Tells(path, DiagnosticSeverity.Warning, "not mirrored");
    }

    [Fact]
    public void Other_moves_stand_where_the_drawing_has_them()
    {
        var path = Run($"G107 R20.\nG0 Y{Eighth} Z25.\nG1 Z18. F100\nX30.\nG91 Y{Eighth}\nG90 G0 Z30.\nG107\nG0 Y0. A0.");
        NoWarnings(path);
        double s = 1 / Math.Sqrt(2);
        var feeds = path.ProgrammedMoves.Where(m => !m.IsRapid).ToList();
        At(0, 18 * s, 18 * s, feeds[0].End);
        At(30, 18 * s, 18 * s, feeds[1].End);
        At(30, 18, 0, feeds[2].End);
        At(30, 0, 30, path.ProgrammedMoves[^1].End);
    }

    [Theory]
    [InlineData("", 5)]
    [InlineData("G41 D1 ", 10)] // round the outside of a circle of 5 the centre of a tool of D10 is at 10
    public void A_circle_and_its_compensation_are_those_of_the_drawing(string compensation, double radius)
    {
        // Clockwise with the tool on the left: outside.
        var path = Run($"G107 R20.\nG0 X-20. Z25.\nG1 Z19. F100\nG1 {compensation}X-5. Y0.\nG2 I5.\nG1 Y20.\nG40 X-20.\nG0 Z30.\nG107");
        NoWarnings(path);
        int line = Head.Count(c => c == '\n') + 4;
        var circle = path.Moves.Where(m => m.Line == line).SelectMany(m => new[] { m.Start, m.End }).Select(p => Flat(p, 20)).ToList();
        Assert.True(circle.Count > 40);
        Assert.All(circle, p =>
        {
            Assert.Equal(19, p.Out, 6);
            Assert.InRange(Math.Sqrt(p.X * p.X + p.Y * p.Y), radius - 0.005, radius + 1e-6); // chords of the circle, cut into pieces
        });
        Assert.True(circle.Max(p => p.Y) > radius - 0.1 && circle.Min(p => p.Y) < 0.1 - radius);
    }

    /// <summary>In larger pieces the side of a flat mill leaves a step on the floor at the end of each: 0.17 mm for D6 on R25 with 3 degrees.</summary>
    [Fact]
    public void A_cutting_tool_turns_in_small_pieces()
    {
        foreach (string program in new[] { $"G107 R20.\nG0 X0 Z25.\nG1 Z18. F100\nG1 X10. Y{Quarter}\nG107", "G0 X0 Y0 Z25.\nG1 Z18. F100\nG1 X10. A90.\nG0 Z30." })
        {
            var cuts = Run(program).Moves.Where(m => !m.IsRapid && m.Rotary is { Turns: true }).ToList();
            Assert.Equal(90, Math.Abs(cuts[^1].Rotary!.EndA - cuts[0].Rotary!.StartA), 4);
            Assert.All(cuts, m => Assert.True(Math.Abs(m.Rotary!.EndA - m.Rotary.StartA) < 0.5 + 1e-9));
        }
    }

    [Fact]
    public void The_drawing_is_the_same_on_a_table_that_turns_the_other_way()
    {
        string program = $"G107 R20.\nG0 Z25.\nG1 Z20. F100\nX8. Y{Quarter}\nG107";
        var (one, other) = (Run("(CUTSIGHT ROTARY Y0 Z0)\n" + program), Run("(CUTSIGHT ROTARY Y0 Z0 REVERSED)\n" + program));
        Assert.Equal(one.Moves.Count, other.Moves.Count);
        Assert.All(one.Moves.Zip(other.Moves), p => Assert.True(Vec3.Distance(p.First.End, p.Second.End) < 1e-9));
        Assert.Equal(-one.Moves[^1].Rotary!.EndA, other.Moves[^1].Rotary!.EndA, 9);
    }

    [Fact]
    public void The_mapping_begins_where_the_table_is_and_with_another_work_offset()
    {
        // G55 has its Y zero on the axis, 7 from that of G54.
        var path = Run($"(CUTSIGHT ROTARY Y7 Z0)\nG10 L2 P2 X0 Y7. Z0\nG55 G0 Y0. A-90. Z30.\nG107 Y0. A-90. R20.\nG1 Z20. F100\nY{Quarter}\nG0 Z30.\nG107");
        NoWarnings(path);
        var feeds = path.ProgrammedMoves.Where(m => !m.IsRapid).ToList();
        At(0, 27, 0, feeds[0].End);
        At(0, 7, -20, feeds[1].End);
    }

    [Fact]
    public void In_inches_and_with_a_cycle()
    {
        var path = Interpreter.Run("G20" + Head[3..] + "G0 X1. Z2.\nG107 R1.\nG98 G81 Y0. Z0.9 R1.05 F10.\nY1.5707963\nG80\nG107\nM30\n", new InterpreterOptions { Dialect = Dialect.Haas });
        NoWarnings(path);
        var holes = path.ProgrammedMoves.Where(m => !m.IsRapid).ToList();
        Assert.Equal(2, holes.Count);
        At(25.4, 0, 0.9 * 25.4, holes[0].End);
        At(25.4, 0.9 * 25.4, 0, holes[1].End);
    }

    [Fact]
    public void A_zero_on_top_of_the_bar_is_noticed()
    {
        const string cut = "G107 R20.\nG0 Z2.\nG1 Z-1. F100\nY31.415927\nG0 Z5.\nG107";
        Tells(Run(cut), DiagnosticSeverity.Warning, "(CUTSIGHT ROTARY Y0 Z-20)");
        var given = Run("(CUTSIGHT ROTARY Y0 Z-20)\n" + cut);
        NoWarnings(given);
        At(0, 19, -20, given.ProgrammedMoves.Last(m => !m.IsRapid).End);
    }

    [Theory]
    [InlineData("G107 Y0.", DiagnosticSeverity.Error, "without R")]
    [InlineData("G107 X0. A0. R20.", DiagnosticSeverity.Error, "Y laid round the A axis only")]
    [InlineData("G107 Y0. B0. R20.", DiagnosticSeverity.Error, "Y laid round the A axis only")]
    [InlineData("G107 Y0. A0. R-20.", DiagnosticSeverity.Error, "more than 0")]
    [InlineData("G107 Y5. A0. R20.", DiagnosticSeverity.Warning, "other than where the machine is")]
    [InlineData("G107 Y0. R20.\nG1 Z20. F100\nA10.", DiagnosticSeverity.Warning, "this A is left out")]
    [InlineData("G107 Y0. R20.\nG28 G91 A0.\nG90", DiagnosticSeverity.Warning, "the mapping ends here")]
    public void What_is_not_simulated_is_said(string code, DiagnosticSeverity severity, string text) => Tells(Run(code + "\nG1 Z20. F100\nY5."), severity, text);
}
