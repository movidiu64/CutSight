using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;
using Xunit;

namespace CutSight.Core.Tests;

/// <summary>
/// Charmilles 4-axis cutting between the reference plane (W) and the secondary plane (R): twist mode (G32 with
/// C, K, X, Y) and U / V in normal mode (G27). Manual 4 939 420/F, definitions of C, K, R, U, V, X, Y. Invented parts.
/// </summary>
public class CharmillesPlanesTests
{
    private static Toolpath Run(params string[] lines) =>
        Interpreter.Run(string.Join("\n", lines), new InterpreterOptions { Dialect = Dialect.CharmillesRobofil });

    private static void NoProblems(Toolpath tp) =>
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);

    private static void At(double x, double y, Vec3 point) =>
        Assert.True(Math.Abs(point.X - x) < 1e-6 && Math.Abs(point.Y - y) < 1e-6, $"expected {x}, {y}; got {point}");

    /// <summary>The programmed moves from the start hole on.</summary>
    private static List<Move> Cut(Toolpath tp) => tp.ProgrammedMoves.SkipWhile(m => m.IsRapid).ToList();

    /// <summary>A 20 x 20 square about the program zero, cut from the outside.</summary>
    private static Toolpath Square(string twist, string origin = "G92X0.Y0.W0.H20.") => Run(
        origin, "G00X0.Y-20.", "M06", twist, "G01X0.Y-10.", "X10.Y-10.", "X10.Y10.", "X-10.Y10.", "X-10.Y-10.", "X0.Y-10.", "G27", "X0.Y-20.", "M02");

    [Fact]
    public void Twist_turns_the_shape_counter_clockwise_about_the_program_zero()
    {
        var tp = Square("G32C90.R20.");
        NoProblems(tp);
        var moves = Cut(tp);
        At(0, -20, moves[0].Other!.Start); // upright until the first move
        At(10, 0, moves[0].Other!.End);
        At(10, 10, moves[1].Other!.End);
        At(-10, 10, moves[2].Other!.End);
        At(0, -20, moves[^1].Other!.End); // G27: upright again
    }

    [Fact]
    public void Scale_and_shift_apply_on_the_secondary_plane()
    {
        var tp = Square("G32K0.5X1.Y2.R20.");
        NoProblems(tp);
        At(6, -3, Cut(tp)[1].Other!.End);
        At(6, 7, Cut(tp)[2].Other!.End);
    }

    [Theory]
    [InlineData("G92X0.Y0.W0.H20.", "R40.", 7.5)] // the part's upper face is half way to the secondary plane
    [InlineData("G92X0.Y0.W0.H20.R40.", "", 7.5)] // R in the G92 block
    [InlineData("G92X0.Y0.W0.H20.", "R10.", 0)] // beyond the secondary plane
    [InlineData("G92X0.Y0.W20.H20.", "R-20.", 5)] // the reference plane on the upper face
    [InlineData("G92X0.Y0.W20.H20.", "R20.", 15)] // the secondary plane above the part: the lower face goes the other way
    public void The_other_face_is_on_the_line_through_both_planes(string origin, string r, double x)
    {
        var tp = Square("G32K0.5" + r, origin);
        NoProblems(tp);
        At(x, -x, Cut(tp)[1].Other!.End);
    }

    [Fact]
    public void Numbers_without_a_point_are_thousandths_for_C_K_and_R_too()
    {
        var tp = Run("G92X0Y0W0H20000", "G00X0Y-20000", "M06", "G32C90000K500X1000R20000", "G01X0Y-10000", "X10000Y-10000", "M02");
        NoProblems(tp);
        At(6, 5, Cut(tp)[1].Other!.End);
    }

    [Fact]
    public void Arcs_stay_arcs()
    {
        // A circle of radius 10 below, half as large above; both are full circles about the program zero.
        var tp = Run("G92X0.Y0.W0.H20.", "G00X0.Y-20.", "M06", "G32K0.5C30.R20.", "G01X0.Y-10.", "G03X0.Y-10.I0.J0.", "M02");
        NoProblems(tp);
        var arc = Cut(tp)[1];
        Assert.Equal(MoveKind.ArcCounterClockwise, arc.Other!.Kind);
        At(0, 0, arc.Other.Center);
        Assert.Equal(5, Vec3.Distance(arc.Other.Start with { Z = 0 }, new Vec3(0, 0, 0)), 6);

        // Scaled to nothing: a cone with its tip on the upper face.
        var cone = Run("G92X0.Y0.W0.H20.", "G00X0.Y-20.", "M06", "G32K0.R20.", "G01X0.Y-10.", "G03X0.Y-10.I0.J0.", "M02");
        NoProblems(cone);
        At(0, 0, Cut(cone)[1].Other!.End);
        Assert.Equal(MoveKind.Linear, Cut(cone)[1].Other!.Kind);
    }

    [Fact]
    public void The_offset_applies_to_both_shapes()
    {
        var tp = Run("G92X0.Y0.W0.H20.", "G00X0.Y-20.", "M06", "G32K0.5R20.", "G42D1", "G01X0.Y-10.", "X10.Y-10.", "X10.Y10.", "X-10.Y10.", "X-10.Y-10.", "X0.Y-10.", "G40G27", "X0.Y-20.", "M02");
        NoProblems(tp);
        // Ø0.25 wire: 0.125 outside the square below and outside the smaller one above.
        Assert.Equal(10.125, tp.Moves.Max(m => m.End.X), 6);
        Assert.Equal(5.125, tp.TaperPath!.Max(m => m.End.X), 6);
        var profiles = WireGeometry.Profiles(tp)!;
        Assert.NotEmpty(profiles.Other.Contours);
    }

    [Fact]
    public void U_and_V_lean_the_wire_from_upright_and_stay()
    {
        var tp = Run("G92X0.Y0.W0.H20.", "G27R40.", "G01X10.Y0.U2.", "X20.Y0.", "X20.Y10.V4.", "U0.V0.", "X30.Y10.", "M02");
        NoProblems(tp);
        var moves = Cut(tp);
        At(11, 0, moves[0].Other!.End); // H is half way to the secondary plane: 1 of the 2 mm
        At(21, 0, moves[1].Other!.End);
        At(21, 12, moves[2].Other!.End);
        At(20, 10, moves[3].End); // U / V alone: only the other end moves
        At(20, 10, moves[3].Other!.End);
        Assert.Null(moves[4].Other);
    }

    [Fact]
    public void U_and_V_are_increments_in_G91()
    {
        var tp = Run("G92X0.Y0.W0.H20.R20.", "G91", "G01X10.U1.", "X10.U1.", "X10.", "M02");
        NoProblems(tp);
        At(11, 0, Cut(tp)[0].Other!.End);
        At(32, 0, Cut(tp)[2].Other!.End);
    }

    [Fact]
    public void U_and_V_with_an_arc_or_in_twist_mode_are_refused()
    {
        var arc = Run("G92X0.Y0.W0.H20.R20.", "G03X0.Y10.I0.J5.U1.", "M02");
        Assert.Contains(arc.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("G00 / G01", StringComparison.Ordinal));
        Assert.All(arc.ProgrammedMoves, m => Assert.Null(m.Other));

        var twist = Run("G92X0.Y0.W0.H20.R20.", "G32C5.", "G01X10.Y0.U1.", "M02");
        Assert.Contains(twist.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("G27", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_the_part_height_only_the_reference_plane_is_shown()
    {
        var tp = Square("G32C90.R20.", "G92X0.Y0.W0.");
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("part height H", StringComparison.Ordinal));
        Assert.All(tp.ProgrammedMoves, m => Assert.Null(m.Other));
    }

    [Fact]
    public void Without_R_the_other_face_is_the_secondary_plane()
    {
        var tp = Square("G32K0.5");
        NoProblems(tp);
        At(5, -5, Cut(tp)[1].Other!.End);
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("without R", StringComparison.Ordinal));
    }

    [Fact]
    public void A_taper_mode_ends_the_twist()
    {
        var tp = Run("G92X0.Y0.W0.H20.R20.", "G32X2.", "G01X10.Y0.", "G29", "G01X20.Y0.A2.", "G01X30.Y0.", "M02");
        // The angle in the same cut is read, but on the other face that cut keeps the shape of the twist: that is told.
        Assert.Contains("the two together are not simulated", Assert.Single(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info).Message);
        At(12, 0, Cut(tp)[0].Other!.End);
        At(20, 0, Cut(tp)[1].Other!.End);
        Assert.NotEqual(0, Cut(tp)[2].Taper);
    }

    [Fact]
    public void The_cut_leans_in_the_stock()
    {
        // The square turned by 45° on the way up: at each height a square, smaller half way and turned by part of it.
        var tp = Square("G32C45.R20.");
        var stock = new StockBox(new Vec3(-20, -21, 0), new Vec3(20, 20, 20));
        var (map, collisions) = MaterialSimulation.RunAll(tp, stock, 400);
        Assert.Empty(collisions);
        var frame = map.CellAt(-19, 19)!.Value;
        Assert.True(map.RemovePiece(frame.I, frame.J) > 0);
        Assert.True(WireTaperCut.Apply(map, tp));
        int wrong = 0, seen = 0;
        foreach (double z in new[] { 1.0, 7, 10, 19 })
        {
            double t = z / 20, a = 1 + t * (Math.Sqrt(0.5) - 1), b = t * Math.Sqrt(0.5), size = Math.Sqrt(a * a + b * b);
            for (int j = 0; j < map.Ny; j += 5)
            {
                for (int i = 0; i < map.Nx; i += 5)
                {
                    double x = map.CellX(i), y = map.CellY(j);
                    double u = (a * x + b * y) / size, v = (a * y - b * x) / size; // turned back
                    double beside = Math.Max(Math.Abs(u), Math.Abs(v)) - 10 * size;
                    if (Math.Abs(beside) < 0.3 || (y < -6 && x > -2 && x < 10))
                        continue; // on the wall, or in the lead-in
                    seen++;
                    if (map.SolidAt(i, j, z) != beside < 0)
                        wrong++;
                }
            }
        }
        Assert.True(seen > 10000, $"{seen}");
        Assert.Equal(0, wrong);
    }
}
