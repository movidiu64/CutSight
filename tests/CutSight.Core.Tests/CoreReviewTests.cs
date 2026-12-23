using System.Globalization;
using CutSight.Core.Analysis;
using CutSight.Core.Export;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Measure;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.Core.Tests;

/// <summary>Fixes from the second code review (core).</summary>
public class CoreReviewTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static AnalysisReport Check(params string[] lines) => ProgramAnalyzer.Analyze(Run(lines), lines);

    [Fact]
    public void Heidenhain_formulas_keep_their_parentheses()
    {
        var tp = Run("%P G71", "N10 Q1 = (2 + 3) * 2", "N20 Q2 = INT (7.8)", "N30 Q3 = SQ 3 + NEG 1",
            "N40 G00 G90 X+Q1 Y+Q2 Z+Q3", "N99999999 %P G71");
        var end = tp.Moves[^1].End;
        Assert.Equal(10, end.X, 6);
        Assert.Equal(7, end.Y, 6);
        Assert.Equal(8, end.Z, 6);
    }

    [Fact]
    public void Heidenhain_cycle_parameters_can_take_another_parameter()
    {
        var tp = Run("%P G71", "N10 Q5 = 12", "N20 G00 G90 X+0 Y+0 Z+5 Q30=+Q5 Q31=-Q5", "N30 G01 X+Q30 Y+Q31 F100",
            "N99999999 %P G71");
        var end = tp.Moves[^1].End;
        Assert.Equal(12, end.X, 6);
        Assert.Equal(-12, end.Y, 6);
    }

    [Fact]
    public void A_huge_number_in_a_heidenhain_line_leaves_only_that_line_out()
    {
        var tp = Run("%P G71", "N10 G00 G90 X+0 Y+0 Z+5", "N20 G98 L99999999999999", "N30 G01 X+10 F100", "N99999999 %P G71");
        Assert.Equal(10, tp.Moves[^1].End.X, 6);
        Assert.Contains(tp.Diagnostics, d => d.Line == 2 && d.Kind == DiagnosticKind.NotSimulated);
    }

    [Fact]
    public void A_number_too_large_is_an_error_not_infinity()
    {
        var tp = Run("G90 G0 X0 Y0 Z0", "G1 X1" + new string('9', 400) + " F100");
        Assert.Contains(tp.Diagnostics, d => d.Line == 1 && d.Message.Contains("too large", StringComparison.Ordinal));
        Assert.All(tp.Moves, m => Assert.True(double.IsFinite(m.End.X)));
    }

    [Fact]
    public void G18_arc_centre_is_at_the_height_of_the_plane()
    {
        var tp = Run("G90 G0 X0 Y7 Z0", "G18 G2 X20 Z0 I10 K0 F100");
        var arc = Assert.Single(tp.Moves, m => m.IsArc);
        Assert.Equal(7, arc.Center.Y, 9);
        Assert.Equal(10, arc.Center.X, 9);
    }

    [Fact]
    public void Corner_radius_message_uses_a_decimal_point()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ro-RO");
            var tp = Run([.. WireHeader, "G90 G01 X1 Y0 R2.5;", "X1 Y1;", "M02;"]);
            Assert.Contains(tp.Diagnostics, d => d.Message.Contains("R2.5", StringComparison.Ordinal));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Message_kinds_for_plane_limits_and_programming_mistakes()
    {
        Assert.Equal(DiagnosticKind.NotSimulated, Diagnostic.KindOf("Canned cycles are simulated in the G17 (XY) plane only."));
        Assert.Equal(DiagnosticKind.NotSimulated, Diagnostic.KindOf("Corner rounding (R) is simulated between two straight moves only; this corner stays sharp."));
        Assert.Equal(DiagnosticKind.Assumption, Diagnostic.KindOf("G41 / G42 without an H register: the wire runs on the programmed path."));
        Assert.Equal(DiagnosticKind.Assumption, Diagnostic.KindOf("Cutter radius for D1 is not known, so the programmed path is shown."));
        Assert.Equal(DiagnosticKind.General, Diagnostic.KindOf("Arc has both R and I/J/K; R is used."));
        Assert.Equal(DiagnosticKind.General, Diagnostic.KindOf("G0 and G1 are in the same block: the last one is used."));
    }

    [Fact]
    public void Codes_without_spaces_are_found_by_the_checks()
    {
        // N100M30 ends the program: the move after it is never run.
        var report = Check("(T1 D10)", "T1 M6", "G90 G0 X0 Y0 Z5", "G1 Z-1 F100", "X20", "N100M30", "G1 X40");
        Assert.Contains(report.Findings, d => d.Message.Contains("after the end of the program", StringComparison.Ordinal));
    }

    [Fact]
    public void Tapping_in_and_out_is_not_a_move_straight_back()
    {
        var report = Check("(T1 D10)", "T1 M6", "G90 G0 X0 Y0 Z5", "G1 Z-10 F100", "G1 Z5", "M30");
        Assert.DoesNotContain(report.Findings, d => d.Message.Contains("straight back"));
    }

    [Fact]
    public void Heidenhain_units_are_g70_and_g71()
    {
        var report = Check("%P G71", "N10 G00 G90 X+0 Y+0 Z+5", "N20 G01 X+10 F100", "N99999999 %P G71");
        Assert.DoesNotContain(report.Findings, d => d.Message.Contains("units change", StringComparison.OrdinalIgnoreCase));
    }

    private static readonly string[] WireHeader = ["H000 = +000000.000000;", "TP 0.0;", "TN 10.0;", "G92 X0 Y0;", "T84;", "T91;"];

    [Fact]
    public void Wire_other_face_keeps_contours_apart()
    {
        var tp = Run([.. WireHeader, "G90 G01 G51 A2 X10 Y0;", "X10 Y10;", "X0 Y10;", "G50 A0;", "G00 X50 Y0;",
            "G01 G51 A2 X60 Y0;", "X60 Y10;", "G50 A0;", "M02;"]);
        var face = WireGeometry.OtherFace(tp);
        Assert.NotNull(face);
        var contours = WireGeometry.Contours(tp);
        Assert.Equal(contours.Sum(c => c.Moves.Count), face!.Count);
    }

    [Fact]
    public void Dxf_entities_are_flat()
    {
        var tp = Run("G90 G0 X0 Y0 Z5", "G1 Z-3 F100", "G2 X20 Y0 I10 J0", "G1 X30 Z-6");
        var text = new StringWriter();
        DxfWriter.Write(text, [new DxfLayer("CUT", tp.ProgrammedMoves.Where(m => !m.IsRapid).ToList())]);
        var lines = text.ToString().Split('\n').Select(l => l.Trim()).ToArray();
        for (int i = 0; i + 1 < lines.Length; i++)
        {
            if (lines[i] is "30" or "31")
                Assert.Equal(0, double.Parse(lines[i + 1], CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public void Back_bored_holes_and_starts_after_a_rapid_can_be_snapped()
    {
        var tp = Run("G90 G0 X5 Y5 Z-10", "G1 Z0 F100", "G0 Z5", "G0 X20 Y0", "G1 Z-1", "X30");
        Assert.Contains(GeometryMeasure.Holes(tp), h => h.Position.ApproximatelyEquals(new Vec3(5, 5, -10), 1e-9));
        // The cut at X20 Y0 starts after a rapid: its start point is a snap point too.
        Assert.Contains(GeometryMeasure.SnapNear(tp, new Vec3(20, 0, 5), 0.5), p => p.Position.ApproximatelyEquals(new Vec3(20, 0, 5), 1e-9));
    }
}
