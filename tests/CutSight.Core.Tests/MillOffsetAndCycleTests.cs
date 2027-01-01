using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Fanuc and Haas mills: what the offsets, the transformations and the cycles do when they come together.</summary>
public class MillOffsetAndCycleTests
{
    private static Toolpath Run(Dialect dialect, params string[] lines) =>
        Interpreter.Run(string.Join("\n", lines), new InterpreterOptions { Dialect = dialect });

    private static Toolpath Fanuc(params string[] lines) => Run(Dialect.Fanuc, lines);

    private static Toolpath Haas(params string[] lines) => Run(Dialect.Haas, lines);

    private static List<Diagnostic> Problems(Toolpath path) => path.Diagnostics.Where(d => d.Severity != DiagnosticSeverity.Info).ToList();

    private static bool Says(Toolpath path, DiagnosticSeverity severity, string text) =>
        path.Diagnostics.Any(d => d.Severity == severity && d.Message.Contains(text));

    private static void At(double x, double y, double z, Vec3 point)
    {
        Assert.Equal(x, point.X, 3);
        Assert.Equal(y, point.Y, 3);
        Assert.Equal(z, point.Z, 3);
    }

    /// <summary>The bottoms of the holes, in their order.</summary>
    private static List<Vec3> Holes(Toolpath path) =>
        path.Moves.Where(m => m.Kind == MoveKind.Linear && m.End.Z < m.Start.Z && m.End.Z < 0).Select(m => m.End).ToList();

    // ---------------------------------------------------------------- the angle of a work offset

    [Theory]
    [InlineData("G10 L2 P1 A0", "G10 L2 P1 A90", 90)]
    [InlineData("", "G10 L2 P1 A90", 90)]
    [InlineData("G10 L2 P1 A30", "G91 G10 L2 P1 A60", 60)]
    [InlineData("G10 L2 P0 A0", "G10 L2 P0 A90", 90)]
    [InlineData("", "G10 L2 P0 A90", 90)]
    [InlineData("G10 L2 P1 A15", "", 0)]
    public void A_new_angle_of_the_work_offset_turns_the_table_for_what_follows(string before, string after, double turned)
    {
        var path = Fanuc("(CUTSIGHT ROTARY Y0 Z0)", "G21 G90", before, "G54 G0 X0 Y0 Z50. A0.", "G1 Z20. F100", "G0 Z50.", after, "G90", "G0 X10. A0.", "G1 Z20.", "M30");
        Assert.Empty(Problems(path));
        Assert.Equal(0, path.Moves.First(m => !m.IsRapid).Rotary!.StartA, 6);
        var cut = path.Moves.Last(m => !m.IsRapid);
        Assert.Equal(turned, cut.Rotary!.EndA, 6);
        double a = turned * Math.PI / 180;
        At(10, 20 * Math.Sin(a), 20 * Math.Cos(a), cut.End with { Y = Math.Abs(cut.End.Y) });
    }

    [Fact]
    public void The_same_holds_for_C_on_a_mill_with_five_axes()
    {
        var path = Fanuc("(CUTSIGHT AXES A TABLE Y0 Z0 C TABLE X0 Y0)", "G21 G90", "G10 L2 P1 C0.", "G54 G0 X10. Y0 Z50. A0. C0.", "G1 Z20. F100", "G0 Z50.",
            "G10 L2 P1 C90.", "G0 X10. C0.", "G1 Z20.", "M30");
        Assert.Empty(Problems(path));
        At(10, 0, 20, path.Moves.First(m => !m.IsRapid).End);
        var end = path.Moves.Last(m => !m.IsRapid).End;
        At(0, 10, 20, end with { Y = Math.Abs(end.Y) });
    }

    [Fact]
    public void An_angle_that_comes_first_after_the_moves_says_what_is_assumed()
    {
        var path = Fanuc("(CUTSIGHT ROTARY Y0 Z0)", "G21 G90 G54 G0 X0 Y0 Z50. A0.", "G1 Z20. F100", "G10 L2 P1 A90.", "M30");
        Assert.True(Says(path, DiagnosticSeverity.Info, "G54 gets its angle here"));
    }

    [Fact]
    public void Home_of_the_table_is_counted_from_the_offsets_of_the_first_moves()
    {
        var path = Fanuc("(CUTSIGHT ROTARY Y0 Z0)", "G21 G90", "G10 L2 P1 A30.", "G10 L2 P0 A10.", "G54 G0 X0 Y0 Z50. A0.", "G10 L2 P1 A90.", "G91 G28 A0", "M30");
        Assert.Equal(-40, path.Moves[^1].Rotary!.EndA, 6);
    }

    // ---------------------------------------------------------------- repeats

    [Theory]
    [InlineData("K3")]
    [InlineData("L3")]
    public void Repeats_with_an_angle_in_G91_go_round_the_circle(string repeats)
    {
        var path = Fanuc("G21 G90 G0 X0 Y0 Z10.", "G16", "G90 G81 X50. Y0. Z-5. R2. F100", $"G91 Y30. {repeats}", "Y30.", "G80 G15", "M30");
        var holes = Holes(path);
        Assert.Equal(5, holes.Count);
        for (int i = 0; i < 5; i++)
            At(50 * Math.Cos(i * Math.PI / 6), 50 * Math.Sin(i * Math.PI / 6), -5, holes[i]);
    }
}
