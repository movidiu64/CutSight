using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>G41 / G42 in G18 (ZX) and G19 (YZ): the same as in G17, in the plane's own axes.</summary>
public class CompensationPlaneTests
{
    private const double Tol = 1e-6;

    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static void Near(double expected, double actual, string what) =>
        Assert.True(Math.Abs(expected - actual) < Tol, $"{what}: expected {expected}, got {actual}");

    [Fact]
    public void The_square_of_the_xy_test_in_g18_is_offset_the_same_in_z_and_x()
    {
        // G18: Z plays X and X plays Y (Z × X = Y, the axis left and right are seen from).
        var tp = Run(
            "G90 G18 G0 Y7 Z-10 X-10",
            "G10 L12 P1 R5.",
            "G41 D1 G1 Z0 X0 F500",
            "X30",
            "Z40",
            "X0",
            "Z0",
            "G40 Z-10 X-10");

        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.True(tp.HasCompensation);
        var c = tp.Moves.Where(m => m.Line >= 2).ToList();
        Assert.Equal(9, c.Count);
        Near(-5, c[0].End.Z, "start-up Z");
        Near(0, c[0].End.X, "start-up X");
        Near(-5, c[1].End.Z, "first side Z");
        Near(30, c[1].End.X, "first side X");
        Assert.Equal(MoveSource.CornerArc, c[2].Source);
        Assert.Equal(MoveKind.ArcClockwise, c[2].Kind);
        Assert.Equal(Plane.ZX, c[2].Plane);
        Near(0, c[2].Center.Z, "corner centre Z");
        Near(30, c[2].Center.X, "corner centre X");
        Near(35, c[2].End.X, "after the corner X");
        Assert.All(c, m => Near(7, m.End.Y, "Y stays"));
        Assert.All(c, m => Assert.True(m.ProgramIndex < tp.ProgrammedMoves.Count));
    }

    [Fact]
    public void G19_offsets_in_y_and_z()
    {
        // G19: Y plays X and Z plays Y. A straight move along +Y with G41 (left) is offset to +Z.
        var tp = Run(
            "G90 G19 G0 X3 Y-10 Z0",
            "G10 L12 P1 R2.",
            "G41 D1 G1 Y0 Z0 F500",
            "Y20",
            "G40 Y30");
        var along = tp.Moves.First(m => m.Line == 3);
        Near(2, along.Start.Z, "left of +Y in G19 is +Z");
        Near(2, along.End.Z, "end");
        Near(3, along.End.X, "X stays");
    }

    [Fact]
    public void Changing_the_plane_with_compensation_on_is_warned()
    {
        var tp = Run("G90 G17 G0 X0 Y0", "G10 L12 P1 R2.", "G41 D1 G1 X10 F100", "G18", "G40 X20");
        Assert.Contains(tp.Diagnostics, d => d.Line == 3 && d.Message.Contains("plane changes", StringComparison.Ordinal));
    }

    [Fact]
    public void Programs_in_g17_are_compensated_as_before()
    {
        var tp = Run("G90 G17 G0 X-10 Y-10", "G10 L12 P1 R5.", "G41 D1 G1 X0 Y0 F500", "Y30", "G40 X-10 Y40");
        Assert.Equal(-5, tp.Moves.First(m => m.Line == 3).End.X, 6);
    }
}
