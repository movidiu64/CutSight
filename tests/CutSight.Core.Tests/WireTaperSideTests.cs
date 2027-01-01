using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Taper: sides with other angles in one contour, and corners that close up on the other face.</summary>
public class WireTaperSideTests
{
    private static readonly double Lean = 20 * Math.Tan(Math.PI / 180); // 1 degree over 20 mm

    private static Toolpath Run(string program, string control = "sodick-wire")
    {
        var (dialect, machine) = ControlCatalog.All[control];
        return Interpreter.Run(program.Replace("; ", ";\n"), new InterpreterOptions { Dialect = dialect, Machine = machine, WireDiameter = 0.25 });
    }

    private static List<Move> Other(Toolpath path) => Assert.IsAssignableFrom<IReadOnlyList<Move>>(path.TaperPath).ToList();

    private static void HasSide(Toolpath path, double x0, double y0, double x1, double y1) =>
        Assert.True(Other(path).Exists(m => !m.IsArc && m.Start.ApproximatelyEquals(new Vec3(x0, y0, m.Start.Z), 1e-4) && m.End.ApproximatelyEquals(new Vec3(x1, y1, m.End.Z), 1e-4)),
            $"({x0:0.####}, {y0:0.####}) - ({x1:0.####}, {y1:0.####}) not in " + string.Join(" ", Other(path).Select(m => $"({m.Start.X:0.####}, {m.Start.Y:0.####})-({m.End.X:0.####}, {m.End.Y:0.####})")));

    private static List<Diagnostic> Said(Toolpath path) => [.. path.Diagnostics.Where(d => d.Severity != DiagnosticSeverity.Info)];

    [Fact]
    public void An_upright_side_between_leaning_ones_stays_upright()
    {
        var path = Run("H001 = 0.; TP 0.; TN 20.; G92 X0 Y0; G41 H001 G51 A0; G01 X10. Y0; A1.; Y10.; A0.; X-10.; A1.; Y-10.; A0.; X10.; A1.; Y0; G40 G50 X0; M02;");
        double x = 10 - Lean;
        HasSide(path, x, 0, x, 10);
        HasSide(path, x, 10, -x, 10);
        HasSide(path, -x, 10, -x, -10);
        HasSide(path, -x, -10, x, -10);
        HasSide(path, x, -10, x, 0);
        HasSide(path, x, 0, 0, 0);
        Assert.Empty(Said(path));
    }

    [Fact]
    public void Sides_with_four_angles_meet_in_their_corners()
    {
        var path = Run("H001 = 0.1; TP 0.; TN 20.; G92 X0 Y0; G41 H001 G51 A1.; G01 X10. Y0; Y10.; A3.; X-10.; A0.; Y-10.; A2.; X10.; A1.; Y0; G40 G50 X0; M02;");
        double Side(double angle) => 9.9 - 20 * Math.Tan(angle * Math.PI / 180);
        HasSide(path, Side(1), Side(3), -Side(0), Side(3));
        HasSide(path, -Side(0), Side(3), -Side(0), -Side(2));
        HasSide(path, -Side(0), -Side(2), Side(1), -Side(2));
        Assert.Empty(Said(path));
    }

    [Fact]
    public void An_upright_side_that_meets_a_leaning_one_at_an_angle_is_not_twisted()
    {
        var path = Run("H001 = 0.; TP 0.; TN 20.; G92 X0 Y0; G41 H001 G51 A0.; G01 X10. Y0; Y10.; A3.; X0 Y20.; X-10. Y10.; G40 G50 X0 Y0; M02;");
        // The line from (10, 10) to (0, 20), moved 20·tan 3° to the left, crosses X10.
        double y = 10 - Math.Sqrt(2) * 20 * Math.Tan(3 * Math.PI / 180);
        HasSide(path, 10, 0, 10, y);
        Assert.Contains(Other(path), m => m.Start.ApproximatelyEquals(new Vec3(10, y, 20), 1e-4));
    }

    [Fact]
    public void Round_the_corner_of_a_punch_the_wire_keeps_its_distance_where_one_side_is_upright()
    {
        // A punch 20 x 20, clockwise with the wire on its left: the sides at X5 and X25 lean, the others stand upright.
        var path = Run("H001 = 0.2; TP 0.; TN 20.; G92 X0 Y0; G41 H001 G51 A1.; G01 X5. Y0; Y10.; A0.; X25.; A1.; Y-10.; A0.; X5.; A1.; Y0; G40 G50 X0; M02;");
        double x0 = 5 - Lean, x1 = 25 + Lean;
        HasSide(path, x0, 10.2, x1, 10.2);
        HasSide(path, x1 + 0.2, 10, x1 + 0.2, -10);
        HasSide(path, x1, -10.2, x0, -10.2);
        Assert.All(Other(path).Where(m => m.IsArc), m => Assert.Equal(0.2, ArcMath.Radii(m).Start, 6));
        Assert.Equal(4, Other(path).Count(m => m.IsArc));
        Assert.Empty(Said(path));
    }

    [Fact]
    public void A_side_with_T0_on_Fanuc_stays_upright()
    {
        var path = Run("G92 X0 Y0 I20. J0; M60; G51 G01 X10. T1.; Y10. T0; X0. T2.; Y0; G50 X5.; M50; M02;", "fanuc-wire");
        double two = 20 * Math.Tan(2 * Math.PI / 180);
        HasSide(path, 10, 0, 10, 10 - two);
    }

    [Theory]
    [InlineData("G01 X20. Y0; Y10.; G03 X18. Y12. I-2. J0; G01 X-18.; Y-12.; X20.; Y0", new[] { 8 })] // an arc of R2 against a lean of 2.62
    [InlineData("G01 X20. Y0; Y10.; X19.; Y11.; X-18.; Y-12.; X20.; Y0", new[] { 8, 9 })] // a step that is shorter than the lean
    public void A_corner_that_closes_up_on_the_other_face_is_an_error(string contour, int[] lines)
    {
        var path = Run($"H001 = 0.15; TP 0.; TN 50.; G92 X0 Y0; G41 H001; G51 A3.; {contour}; G40 G50 X0 Y0; M02;");
        var errors = Said(path);
        Assert.Equal(lines, errors.Select(d => d.Line).Order());
        Assert.All(errors, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.All(errors, d => Assert.StartsWith("Other face of the part: the taper of 3° over 50 mm does not fit", d.Message));
    }

    [Fact]
    public void An_arc_that_is_larger_than_the_lean_is_fine()
    {
        var path = Run("H001 = 0.15; TP 0.; TN 50.; G92 X0 Y0; G41 H001; G51 A3.; G01 X20. Y0; Y9.; G03 X17. Y12. I-3. J0; G01 X-18.; Y-12.; X20.; Y0; G40 G50 X0 Y0; M02;");
        Assert.Empty(Said(path));
    }
}
