using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Haas G47, text engraved by one block (mill manual 2025, p. 347–353).</summary>
public class EngravingTests
{
    private const string Head = "G21\nG17 G40 G80 G90 G94\n(CUTSIGHT T1 D1)\nT1 M6\nG0 G54 X0 Y0 S1000 M3\nG43 H1 Z50.\n";

    private static Toolpath Run(string program) => Interpreter.Run(Head + program + "\nM30\n", new InterpreterOptions { Dialect = Dialect.Haas });

    private static void At(double x, double y, double z, Vec3 p) => Assert.True(Vec3.Distance(new Vec3(x, y, z), p) < 1e-9, $"{p} instead of {new Vec3(x, y, z)}");

    private static void NoWarnings(Toolpath path) =>
        Assert.Empty(path.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning && !d.Message.Contains("not mirrored")).Select(d => $"{d.Line}: {d.Message}"));

    /// <summary>The strokes at the depth, without what goes down to them.</summary>
    private static List<Move> Cuts(Toolpath path) => [.. path.Moves.Where(m => !m.IsRapid && m.Start.Z == m.End.Z)];

    [Fact]
    public void A_letter_stands_at_its_place_with_its_height_depth_and_feeds()
    {
        // L: down the side and along the foot, 12 high.
        var path = Run("G47 P0 (L) X20. Y30. J12. R2. Z-0.5 F300. E90.\nG0 Z50.");
        NoWarnings(path);
        var moves = path.Moves.TakeLast(7).ToList();
        Assert.Equal([MoveKind.Rapid, MoveKind.Rapid, MoveKind.Rapid, MoveKind.Linear, MoveKind.Linear, MoveKind.Linear, MoveKind.Rapid], path.Moves.TakeLast(8).Take(7).Select(m => m.Kind));
        At(20, 30, 2, moves[0].End);
        At(20, 42, 2, moves[1].End);
        At(20, 42, -0.5, moves[2].End);
        At(20, 30, -0.5, moves[3].End);
        Assert.Equal((90, 300), (moves[2].Feed, moves[3].Feed));
        Assert.Contains(path.Diagnostics, d => d.Message.Contains("width of the text is not exact"));
    }

    [Theory]
    [InlineData(45)]
    [InlineData(-90)]
    [InlineData(180)]
    public void The_text_turns_about_its_start(double angle)
    {
        var straight = Cuts(Run("G47 P0 (Part 7) X5. Y6. J4. R1. Z-0.2 F100."));
        var turned = Cuts(Run(FormattableString.Invariant($"G47 P0 (Part 7) X5. Y6. I{angle:0.0} J4. R1. Z-0.2 F100.")));
        Assert.Equal(straight.Count, turned.Count);
        var (sin, cos) = Math.SinCos(angle * Math.PI / 180);
        foreach (var (a, b) in straight.Zip(turned))
        {
            var d = a.End - new Vec3(5, 6, 0);
            Assert.True(Vec3.Distance(new Vec3(5 + d.X * cos - d.Y * sin, 6 + d.X * sin + d.Y * cos, -0.2), b.End) < 1e-9);
        }
    }

    [Fact]
    public void A_serial_number_goes_up_by_one_each_time()
    {
        // The strokes of 0041 and then of 0042 are those of the same texts written out.
        List<Vec3> Ends(string code) => [.. Cuts(Run(code)).Select(m => m.End)];
        Assert.Equal(Ends("G47 P0 (S/N 0041) X0 Y0 J5. R1. Z-0.1 F100.\nG47 P0 (0042) X0 Y10. J5. R1. Z-0.1"),
            Ends("G47 P1 (0041)\nG47 P1 (S/N ####) X0 Y0 J5. R1. Z-0.1 F100.\nG47 P1 (####) X0 Y10. J5. R1. Z-0.1"));
        Assert.Equal(Ends("G47 P0 (07) X0 Y0 J5. R1. Z-0.1 F100."), Ends("#599=7\nG47 P1 (##) X0 Y0 J5. R1. Z-0.1 F100."));
    }

    [Fact]
    public void One_character_by_its_number()
    {
        List<Vec3> Ends(string code) => [.. Cuts(Run(code)).Select(m => m.End)];
        Assert.Equal(Ends("G47 P0 (A) X0 Y0 J5. R1. Z-0.1 F100."), Ends("G47 P65 X0 Y0 J5. R1. Z-0.1 F100."));
        Assert.NotEmpty(Ends("G47 P40 X0 Y0 J5. R1. Z-0.1 F100."));
        Assert.NotEmpty(Ends("G47 P2 X0 Y0 J5. R1. Z-0.1 F100."));
    }

    [Fact]
    public void Every_character_of_the_control_has_strokes_inside_its_box()
    {
        for (char c = '!'; c <= '~'; c++)
        {
            var strokes = SingleLineText.Strokes(c.ToString(), out string left);
            Assert.Equal("", left);
            Assert.NotEmpty(strokes);
            Assert.All(strokes, s => Assert.True(s.Count >= 2));
            Assert.All(strokes.SelectMany(s => s), p => Assert.True(p.X is >= 0 and <= 4 && p.Y is >= -2 and <= 7, $"{c}: {p}"));
        }
        Assert.Equal(6 + 1, SingleLineText.Strokes("IL", out _)[^1].Min(p => p.X) + 1); // the second letter stands one place on
    }

    [Theory]
    [InlineData("G47 P0 X0 Y0 Z-0.1 R1. F100.", DiagnosticSeverity.Error, "without a text")]
    [InlineData("G47 P0 (A) X0 Y0 R1. F100.", DiagnosticSeverity.Error, "without Z")]
    [InlineData("G47 P0 (A) X0 Y0 Z1. R0. F100.", DiagnosticSeverity.Error, "not above the depth")]
    [InlineData("G47 P7 (A) X0 Y0 Z-1. R0. F100.", DiagnosticSeverity.Error, "P is 0 (text)")]
    [InlineData("G47 P0 (Ø) X0 Y0 Z-1. R0. F100.", DiagnosticSeverity.Warning, "does not have the character")]
    [InlineData("G91 G47 P0 (A) X0 Y0 Z-1. R0. F100.\nG90", DiagnosticSeverity.Warning, "G47 with G91")]
    [InlineData("G18 G47 P0 (A) X0 Y0 Z-1. R0. F100.\nG17", DiagnosticSeverity.Error, "G17 (XY) plane only")]
    [InlineData("G47 P0 (A) X0 Y0 Z-1. R0.", DiagnosticSeverity.Error, "without a feed rate")]
    public void What_the_control_would_not_do_is_said(string code, DiagnosticSeverity severity, string text) =>
        Assert.Contains(Run(code).Diagnostics, d => d.Severity == severity && d.Message.Contains(text, StringComparison.Ordinal));

    [Fact]
    public void Text_round_a_bar_with_G107()
    {
        var path = Run("(CUTSIGHT ROTARY Y0 Z-20)\nG0 A0\nG107 A0. Y0. R20.\nG47 P0 (L) X10. Y15.707963 J6. R1. Z-0.5 F100.\nG0 Z20.\nG107");
        NoWarnings(path);
        // The foot of the letter is an eighth of a turn from the top, towards +Y, and runs along the bar.
        var foot = Cuts(path)[^1];
        double s = 19.5 / Math.Sqrt(2);
        var end = path.ProgrammedMoves.Last(m => !m.IsRapid).End;
        Assert.True(Vec3.Distance(new Vec3(14, s, s - 20), end) < 1e-5, end.ToString());
        Assert.Equal(foot.Start.Y, foot.End.Y, 9);
    }
}
