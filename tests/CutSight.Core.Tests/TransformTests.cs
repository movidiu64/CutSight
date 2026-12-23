using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Rotation (G68), scaling (G51), mirror (G51.1, Haas G101), polar coordinates (G16) and the wire's G05 / G06 / G08 / G26.</summary>
public class TransformTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static void Near(Vec3 expected, Vec3 actual) =>
        Assert.True(expected.ApproximatelyEquals(actual, 1e-6), $"expected {expected}, got {actual}");

    [Fact]
    public void G68_rotates_about_its_centre_and_G69_cancels()
    {
        var tp = Run("G90 G17 G0 X0 Y0 Z0", "G68 X10. Y0 R90.", "G1 X20. Y0 F100", "G69", "G1 X30. Y0");
        var feeds = tp.Moves.Where(m => !m.IsRapid).ToList(); // the rapid comes down from home
        Near(new Vec3(10, 10, 0), feeds[0].End);   // (20,0) turned 90° about (10,0)
        Near(new Vec3(30, 0, 0), feeds[1].End);    // from where the tool is, to the unrotated point
        Near(feeds[0].End, feeds[1].Start);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
    }

    [Fact]
    public void G91_G68_adds_to_the_angle()
    {
        var tp = Run("G0 X0 Y0", "G68 X0 Y0 R45.", "G91 G68 X0 Y0 R45.", "G90 G1 X10. F100");
        Near(new Vec3(0, 10, 0), tp.Moves[^1].End);
    }

    [Fact]
    public void Mirror_turns_arcs_the_other_way()
    {
        var tp = Run("G0 X0 Y0", "G51.1 X0.", "G0 X10. Y0", "G2 X0 Y-10. I-10. J0 F100", "G50.1 X0", "G1 X5. Y5.");
        Near(new Vec3(-10, 0, 0), tp.Moves[0].End);
        var arc = tp.Moves[1];
        Assert.Equal(MoveKind.ArcCounterClockwise, arc.Kind);
        Near(new Vec3(0, -10, 0), arc.End);
        Near(Vec3.Zero, arc.Center);
        Near(new Vec3(5, 5, 0), tp.Moves[^1].End);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Haas_G101_mirrors_and_G100_cancels()
    {
        var tp = Run("G0 X0 Y0", "G101 Y0.", "G1 X10. Y5. F100", "G100", "G1 X10. Y5.");
        Near(new Vec3(10, -5, 0), tp.Moves[0].End);
        Near(new Vec3(10, 5, 0), tp.Moves[1].End);
    }

    [Theory]
    [InlineData("P2.")]
    [InlineData("P2000")]    // 0.001 steps (No. 5400 SCR = 1)
    [InlineData("P200000")]  // 0.00001 steps (SCR = 0), B-64604EN-2 §6.11
    public void G51_scales_about_its_centre(string factor)
    {
        var tp = Run("G0 X0 Y0 Z0", $"G51 X10. Y10. Z0 {factor}", "G1 X20. Y15. F100", "G50", "G1 X0 Y0");
        Near(new Vec3(30, 20, 0), tp.Moves.First(m => !m.IsRapid).End);
        Near(Vec3.Zero, tp.Moves[^1].End);
    }

    [Fact]
    public void Polar_radius_and_angle_start_at_zero_and_g91_measures_from_the_tool()
    {
        // Fanuc 0i-F, B-64604EN-2, 4.1 (PCC = 0): after G16 the radius and angle are 0, so Y60. alone
        // goes to X0 Y0; a radius with G91 is measured from the current position.
        var tp = Run("G90 G17 G0 X50. Y50. Z10.", "G16", "Y60.", "G15", "G0 X10. Y0", "G16", "G91 X20. Y0", "G90 G15");
        Near(new Vec3(0, 0, 10), tp.Moves.Last(m => m.Line == 2).End);
        Near(new Vec3(30, 0, 10), tp.Moves.Last(m => m.Line == 6).End);
    }

    [Fact]
    public void Polar_coordinates_place_a_bolt_circle()
    {
        var tp = Run("G90 G17 G0 X0 Y0 Z10.", "G16", "G81 X50. Y0 Z-5. R2. F100", "Y90.", "G91 Y90.", "G90 G80", "G15", "G0 X0 Y0");
        var bottoms = tp.Moves.Where(m => m.Kind == MoveKind.Linear).Select(m => m.End).ToList();
        Assert.Equal(3, bottoms.Count);
        Near(new Vec3(50, 0, -5), bottoms[0]);
        Near(new Vec3(0, 50, -5), bottoms[1]);
        Near(new Vec3(-50, 0, -5), bottoms[2]);
        Assert.Equal(0, tp.Moves[^1].End.X, 6);
        Assert.Equal(0, tp.Moves[^1].End.Y, 6);
    }

    private static readonly string[] WireHeader =
    [
        "H000 = + 00000.00039 (Aprch.)                      ;",
        "H001 = + 00000.00863 ( 1ST )                      ;",
        "TP 0.0000 ;",
        "TN 0.5000 ;",
    ];

    [Fact]
    public void Wire_X_mirror_keeps_the_offset_inside()
    {
        var tp = Run([.. WireHeader, "G05", "G92X0Y0", "G41H001", "G01X.1", "Y.1", "X0", "G40Y0", "G09", "M02"]);
        double o = 0.00863;
        Assert.Contains(tp.Moves, m => m.End.ApproximatelyEquals(new Vec3(-0.1 + o, 0.1 - o, 0), 1e-6));
    }

    [Fact]
    public void Wire_G26_RA_adds_up_about_the_G92_point()
    {
        var tp = Run([.. WireHeader, "G26 RA90.0", "G90", "G92 X4. Y2.", "G01 X5. Y2.", "G26 RA90.0", "G01 X5. Y2.", "G27", "G01 X5. Y2.", "M02"]);
        // G92 X4. Y2. at the start point: the moves come out relative to that point (G92 shifts the program).
        var g92 = new Vec3(4, 2, 0);
        Near(new Vec3(4, 3, 0) - g92, tp.Moves[0].End);   // 90° about (4,2)
        Near(new Vec3(3, 2, 0) - g92, tp.Moves[1].End);   // 180°
        Near(new Vec3(5, 2, 0) - g92, tp.Moves[2].End);   // cancelled
        Assert.DoesNotContain(tp.Diagnostics, d => d.Message.Contains("rotation"));
    }

    [Fact]
    public void Wire_axis_exchange_swaps_X_and_Y()
    {
        var tp = Run([.. WireHeader, "G08", "G92X0Y0", "G01X3.Y1.", "G09", "M02"]);
        Near(new Vec3(1, 3, 0), tp.Moves[0].End);
    }

    [Fact]
    public void Affine_composition_applies_in_order()
    {
        var t = Affine3.Scaling(new Vec3(-1, 1, 1), Vec3.Zero).Then(Affine3.Rotation(90, Vec3.Zero, Plane.XY));
        Near(new Vec3(0, -1, 0), t.Apply(new Vec3(1, 0, 0))); // mirrored to (-1,0), then turned to (0,-1)
        Assert.True(t.PlaneDeterminant(Plane.XY) < 0);
        Assert.True(t.IsConformalIn(Plane.XY));
    }

    [Fact]
    public void Fanuc_order_rules_for_mirror_scaling_rotation_get_warnings()
    {
        // B-64604EN §15.1: the mirror before scaling / rotation; B-64604EN-2 §6.12: no plane change under G68;
        // §6.11: the factor without a decimal point.
        var options = new InterpreterOptions { Dialect = Dialect.Fanuc };
        var mirror = Interpreter.Run("G0 X0 Y0 Z0\nG68 X0 Y0 R30.\nG51.1 X0\nG1 X10. F100\nG50.1 X0\nG69\nM30", options);
        Assert.Contains(mirror.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("G51.1", StringComparison.Ordinal));
        var plane = Interpreter.Run("G17 G0 X0 Y0 Z0\nG68 X0 Y0 R30.\nG18\nG69\nM30", options);
        Assert.Contains(plane.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("G68", StringComparison.Ordinal));
        var point = Interpreter.Run("G0 X0 Y0 Z0\nG51 X0 Y0 P2.\nG50\nM30", options);
        Assert.Contains(point.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("PS0007", StringComparison.Ordinal));
    }
}
