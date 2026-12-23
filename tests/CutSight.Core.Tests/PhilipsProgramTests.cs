using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// MAHO / Philips 432: milling cycles, patterns, points, polar coordinates, E parameters, repeats, calls,
/// jumps and G11. Rules from the Philips Programming Manual CNC 3460/700, 891025; the parts are made up.
/// </summary>
public class PhilipsProgramTests
{
    /// <summary>T1 is a mill of D8; F is set, the tool starts at X0 Y0 Z20.</summary>
    private static readonly string[] Head = ["%PM5100", "N5100 G17", "N1 (T1 MILL D:8.0)", "N2 T1 M6", "N3 S1000 M3 F400", "N4 G0 X0 Y0 Z20"];

    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", (string[])[.. Head, .. lines, "N9000 M30"]));

    private static Toolpath Clean(params string[] lines)
    {
        var tp = Run(lines);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
        return tp;
    }

    private static List<Move> Cuts(Toolpath tp) => tp.ProgrammedMoves.Where(m => m.Kind != MoveKind.Rapid).ToList();

    private static List<Vec3> Ends(Toolpath tp) => tp.ProgrammedMoves.Where(m => m.Line >= Head.Length).Select(m => m.End).ToList();

    private static void Near(Vec3 expected, Vec3 actual) =>
        Assert.True(expected.ApproximatelyEquals(actual, 1e-6), $"expected {expected}, got {actual}");

    private static void Path(Toolpath tp, params (double X, double Y, double Z)[] expected)
    {
        var ends = Ends(tp);
        Assert.Equal(expected.Length, ends.Count);
        for (int i = 0; i < expected.Length; i++)
            Near(new Vec3(expected[i].X, expected[i].Y, expected[i].Z), ends[i]);
    }

    // ---- G87, G88, G89 (8.2)

    [Fact]
    public void G87_clears_a_pocket_from_the_middle_out()
    {
        var tp = Clean("N10 G87 X40 Y24 Z-6 R6 B2 K4 I50", "N11 G79 X50 Y30 Z0");
        var cuts = Cuts(tp);
        // Layers at Z-4 and Z-6: half feed down, three times the feed back to the centre between them.
        var down = cuts.Where(m => m.End.Z < m.Start.Z - 1e-9).ToList();
        Assert.Equal(new[] { -4.0, -6 }, down.Select(m => m.End.Z));
        Assert.All(down, m => Assert.Equal(200, m.Feed, 6));
        Near(new Vec3(50, 30, 0), down[1].End with { Z = 0 });
        Assert.Equal(1200, cuts[cuts.IndexOf(down[1]) - 1].Feed, 6);
        // The wall: the sizes less the tool on both sides, corners R6 − 4.
        Assert.Equal((34.0, 66.0), (cuts.Min(m => m.End.X), cuts.Max(m => m.End.X)));
        Assert.Equal((22.0, 38.0), (cuts.Min(m => m.End.Y), cuts.Max(m => m.End.Y)));
        var arcs = cuts.Where(m => m.IsArc).ToList();
        Assert.Equal(8, arcs.Count);
        Assert.All(arcs, m => Assert.Equal((MoveKind.ArcCounterClockwise, 2.0), (m.Kind, Math.Round(ArcMath.Radii(m).Item1, 6))));
        // Rings are I50 = 4 mm apart, the first round starts at the lower right.
        Near(new Vec3(62, 26, -4), cuts[1].End);
        Near(new Vec3(62, 34, -4), cuts[2].End);
        // Out to the clearance B.
        Near(new Vec3(64, 24, 2), tp.ProgrammedMoves[^1].End);
    }

    [Theory]
    [InlineData("I75")]
    [InlineData("I60")]
    [InlineData("")]
    public void G87_leaves_nothing_standing(string step)
    {
        var tp = Clean($"N10 G87 X70 Y41 Z-3 R4 B1 {step}", "N11 G79 X0 Y0 Z0 B1=30");
        var (map, _) = CutSight.Core.Machining.MaterialSimulation.RunAll(tp, new(new Vec3(-50, -50, -10), new Vec3(50, 50, 0)), 400);
        for (double x = -34; x <= 34; x += 0.5)
        {
            for (double y = -19.5; y <= 19.5; y += 0.5)
            {
                if (Math.Abs(x) > 30 && Math.Abs(y) > 16)
                    continue; // near a corner a little may stay, as on the machine
                double a = Math.PI / 6;
                double z = map.HeightAt(x * Math.Cos(a) - y * Math.Sin(a), x * Math.Sin(a) + y * Math.Cos(a)) ?? 0;
                Assert.True(z < -2.9, $"material left at {x} {y}: {z}");
            }
        }
    }

    [Fact]
    public void J_minus_mills_clockwise()
    {
        var tp = Clean("N10 G87 X40 Y24 Z-6 R6 B2 J-1", "N11 G79 X0 Y0 Z0", "N12 G89 R10 Z-2 B1 J-1", "N13 G79 X50 Y0");
        Assert.All(Cuts(tp).Where(m => m.IsArc), m => Assert.Equal(MoveKind.ArcClockwise, m.Kind));
        Near(new Vec3(-Cuts(tp)[1].End.X, Cuts(tp)[1].End.Y, 0), new Vec3(Math.Abs(Cuts(tp)[1].End.X), Cuts(tp)[1].End.Y, 0));
    }

    [Fact]
    public void G88_goes_to_and_fro_then_mills_the_sides()
    {
        var tp = Clean("N10 G88 X30 Y12 Z-5 B1 K2", "N11 G79 X10 Y10 Z0");
        var cuts = Cuts(tp);
        // B is the centre of the start's round, E 30 − 12 further on.
        Assert.Equal(
            new[] { (10.0, -2.0), (28, -2), (28, -4), (10, -4), (10, -5), (28, -5), (10, -5) },
            cuts.Take(7).Select(m => (Math.Round(m.End.X, 6), Math.Round(m.End.Z, 6))));
        Near(new Vec3(10, 12, -5), cuts[7].End);
        Near(new Vec3(10, 8, -5), cuts[8].End);
        Assert.Equal(MoveKind.ArcCounterClockwise, cuts[8].Kind);
        Near(new Vec3(28, 8, -5), cuts[9].End);
        Near(new Vec3(28, 12, -5), cuts[10].End);
        Near(new Vec3(10, 10, -5), cuts[12].End);
        Near(new Vec3(10, 10, 1), tp.ProgrammedMoves[^1].End);
    }

    [Theory]
    [InlineData("X-30 Y12", -18, 0)]
    [InlineData("X12 Y30", 0, 18)]
    [InlineData("X12 Y-30", 0, -18)]
    public void G88_the_sign_of_the_longer_word_is_the_side(string size, double x, double y)
    {
        var tp = Clean($"N10 G88 {size} Z-2 B1", "N11 G79 X0 Y0 Z0");
        Near(new Vec3(x, y, -2), Cuts(tp)[1].End);
    }

    [Fact]
    public void G89_mills_circles_from_the_middle_out()
    {
        var tp = Clean("N10 G89 Z-4 B1 R15 I50 K4", "N11 G79 X20 Y20 Z0");
        var circles = Cuts(tp).Where(m => m.IsArc).ToList();
        Assert.Equal(new[] { 4.0, 8, 11 }, circles.Select(m => Math.Round(ArcMath.Radii(m).Item1, 6)));
        Assert.All(circles, m => Near(new Vec3(20, 20, -4), m.Center));
    }

    [Fact]
    public void A_tool_too_big_for_the_pocket_is_an_error()
    {
        foreach (string cycle in new[] { "G87 X30 Y7 Z-2 B1", "G88 X30 Y7 Z-2 B1", "G89 R3 Z-2 B1" })
        {
            var tp = Run($"N10 {cycle}", "N11 G79 X0 Y0 Z0");
            Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("does not fit"));
            Assert.Empty(Cuts(tp));
        }
    }

    // ---- G77 (8.1.7) and B1= (8.2.4)

    [Fact]
    public void G77_runs_the_cycle_round_a_circle()
    {
        var tp = Clean("N10 G81 Y1 Z-3", "N11 G77 X50 Y40 Z0 R10 I90 J4", "N12 G77 X0 Y0 Z0 R20 I0 K90 J3", "N13 G77 X0 Y0 Z0 R5 I180 J1");
        var holes = Cuts(tp).Select(m => m.End).ToList();
        var expected = new (double X, double Y)[] { (50, 50), (40, 40), (50, 30), (60, 40), (20, 0), (20 * Math.Sqrt(0.5), 20 * Math.Sqrt(0.5)), (0, 20), (-5, 0) };
        Assert.Equal(expected.Length, holes.Count);
        for (int i = 0; i < holes.Count; i++)
            Near(new Vec3(expected[i].X, expected[i].Y, -3), holes[i]);
    }

    [Fact]
    public void G77_turns_grooves_from_the_radius_with_B1()
    {
        // Left out: parallel to X. 0: along the radius. 90: at right angles to it.
        foreach (var (word, x, y) in new[] { ("", 10.0, 20.0), ("B1=0", 0.0, 30.0), ("B1=90", -10.0, 20.0) })
        {
            var tp = Clean("N10 G88 X18 Y8 Z-2 B1", $"N11 G77 X0 Y0 Z0 R20 I90 J1 {word}");
            Near(new Vec3(x, y, -2), Cuts(tp)[1].End);
        }
    }

    // ---- G78 and polar coordinates (3.3, 3.4)

    [Fact]
    public void Points_run_in_the_order_written()
    {
        var tp = Clean("N10 G78 P1 X10 Y0", "N11 G78 P2 X10 Y10 Z-1", "N12 G78 P3 B2=180 L2=5", "N13 G1 P1 P3 P2", "N14 P1",
            "N15 G81 Y1 Z-3", "N16 G79 P1 P2");
        Path(tp, (10, 0, 20), (-5, 0, 20), (10, 10, -1), (10, 0, -1),
            (10, 0, 0), (10, 0, -4), (10, 0, 0), (10, 10, 0), (10, 10, -4), (10, 10, 0));
    }

    [Fact]
    public void An_undefined_point_leaves_the_block_out()
    {
        var tp = Run("N10 G1 P7", "N11 X5");
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("P7"));
        Path(tp, (5, 0, 20));
    }

    [Fact]
    public void Polar_end_points()
    {
        double r = Math.Sqrt(0.5);
        var tp = Clean("N10 G1 B2=90 L2=20", "N11 B1=0 L1=10", "N12 G91 B1=-45 L1=10", "N13 G90 X30 B1=45", "N14 G91 Y10 B1=135", "N15 G90");
        double x = 10 + 10 * r, y = 20 - 10 * r;
        Path(tp, (0, 20, 20), (10, 20, 20), (x, y, 20), (30, y + 30 - x, 20), (20, y + 40 - x, 20));
    }

    [Fact]
    public void An_arc_by_its_angle_and_a_polar_centre()
    {
        var tp = Clean("N10 G0 X10", "N11 G3 B5=90 I0 J0", "N12 G2 B5=90 B3=90 L3=0", "N13 G2 X0 Y-10 B3=0 L3=0", "N14 G91 G3 B5=180 I0 J10", "N15 G90");
        Path(tp, (10, 0, 20), (0, 10, 20), (10, 0, 20), (0, -10, 20), (0, 10, 20));
    }

    [Fact]
    public void A_helix_by_its_pitch_goes_down()
    {
        var tp = Clean("N10 G1 X10 Z2", "N11 G3 I0 J0 K2 B5=900", "N12 G2 X10 Y0 Z-6 I0 J0 K2");
        var arcs = tp.ProgrammedMoves.Where(m => m.IsArc).ToList();
        Near(new Vec3(-10, 0, -3), arcs[2].End);
        Near(new Vec3(10, 0, -6), arcs[^1].End);
        Assert.Equal(new[] { 0.0, -2, -3 }, arcs.Take(3).Select(m => Math.Round(m.End.Z, 6)));
        Assert.Equal(2, arcs.Count - 3); // 3 mm at 2 mm a turn from the other side: one turn and a half
    }

    // ---- E parameters (9.3, 12)

    [Theory]
    [InlineData("3+4*2", 11)]
    [InlineData("3+7:2-4^2+5*6", 20.5)]
    [InlineData("-3^2", -9)]
    [InlineData("(-3)^2", 9)]
    [InlineData("4^-1", 0.25)]
    [InlineData("2*-3", -6)]
    [InlineData("sqrt(3^2+4^2)", 5)]
    [InlineData("abs(-2.5)+int(1.5e1:4)", 5.5)]
    [InlineData("sin(30)*10", 5)]
    [InlineData("sin(29'59'60)*10", 5)]
    [InlineData("cos(pi:3rad)*10", 5)]
    [InlineData("atan(1)", 45)]
    [InlineData("(2>1)+(2<=1)+(2<>1)", 2)]
    [InlineData("2=2", 1)]
    [InlineData("( 1 + 2 )*2", 6)]
    public void Expressions(string expression, double value)
    {
        var tp = Clean($"N10 E1={expression}", "N11 G1 X=E1");
        Near(new Vec3(value, 0, 20), tp.ProgrammedMoves[^1].End);
    }

    [Fact]
    public void Parameters_in_words_and_beside_moves()
    {
        var tp = Clean("N10 E1=5 E2=E1*2", "N11 G1 X=E2 Y=-E1 E3=7", "N12 X-=E3 Z=E3:2", "N13 G1X=E1Y=E1+1");
        Path(tp, (10, -5, 20), (-7, -5, 3.5), (5, 6, 3.5));
    }

    [Theory]
    [InlineData("N10 G1 X=E9", "E9 has no value")]
    [InlineData("N10 E1=5+", "not complete")]
    [InlineData("N10 E1=sqrt(-1)", "SQRT")]
    [InlineData("N10 X=", "X= has no value")]
    [InlineData("N10 E1=(2", "')' is missing")]
    [InlineData("N10 E1=1:0", "Division by zero")]
    public void What_cannot_be_worked_out_is_an_error_and_moves_nothing(string line, string message)
    {
        var tp = Run(line);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Line == Head.Length && d.Message.Contains(message));
        Assert.Empty(Ends(tp));
    }

    // ---- G14, G22, G23, G29 (9.2, 9.4, 9.5)

    [Fact]
    public void G14_repeats_blocks_also_in_repeats()
    {
        var tp = Clean("N10 G91 G1", "N11 X1", "N12 Y1", "N13 G14 N1=11 J2", "N14 G14 N1=11 N2=13", "N15 G90");
        // X Y, X X; then once more X Y X X
        Near(new Vec3(6, 2, 20), tp.ProgrammedMoves[^1].End);
        Assert.Equal(8, Ends(tp).Count);
    }

    [Fact]
    public void G14_takes_its_count_from_a_parameter()
    {
        var tp = Clean("N10 E4=3 G91 G1", "N11 X1", "N12 G14 N1=11 N2=11 E4", "N13 G90");
        Assert.Equal(4, Ends(tp).Count);
    }

    [Fact]
    public void G29_jumps_while_the_parameter_is_above_zero()
    {
        var tp = Clean("N10 E1=3 G91 G1", "N11 X1", "N12 G29 E1 N=11", "N13 Y1", "N14 G29 E2=1>2 N=11 E2", "N15 G29 E3=1 K0 N=17 E3", "N16 X100", "N17 G90");
        Near(new Vec3(4, 1, 20), tp.ProgrammedMoves[^1].End);
    }

    [Fact]
    public void G29_out_of_a_repeat_ends_it()
    {
        var tp = Clean("N10 E1=1 E2=2 G91 G1", "N11 G29 E1=E2=0 N=20 E1", "N12 X1", "N13 E2=E2-1", "N14 G14 N1=11 N2=13 J5", "N15 X100", "N20 Y1", "N21 G90");
        Near(new Vec3(2, 1, 20), tp.ProgrammedMoves[^1].End);
    }

    private static readonly string[] Macros =
    [
        "%MM", "N9101 G1 X=E1", "N1 Y=E1", "N9102 G22 N=9101", "N1 X0",
        "%PM9200", "N9200 G1 X50", "N1 M30",
    ];

    [Fact]
    public void G22_calls_macros_and_G23_a_program_of_the_same_file()
    {
        string main = string.Join("\n", (string[])[.. Head, "N10 G22 N=9101 E1=5", "N11 G22 N=9102 E1=8", "N12 G23 N=9200", "N13 Y50", "N14 M30"]);
        var expected = new (double, double, double)[] { (5, 0, 20), (5, 5, 20), (8, 5, 20), (8, 8, 20), (0, 8, 20), (50, 8, 20), (50, 50, 20) };
        foreach (string file in new[] { main + "\n" + string.Join("\n", Macros), string.Join("\n", Macros.Take(5)) + "\n" + main + "\n" + string.Join("\n", Macros.Skip(5)) })
        {
            var tp = Interpreter.Run(file);
            Assert.DoesNotContain(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
            var ends = tp.ProgrammedMoves.Select(m => m.End).Skip(tp.ProgrammedMoves.Count - expected.Length).ToList();
            for (int i = 0; i < expected.Length; i++)
                Near(new Vec3(expected[i].Item1, expected[i].Item2, expected[i].Item3), ends[i]);
        }
    }

    [Fact]
    public void G22_reads_a_macro_from_a_file_next_to_the_program()
    {
        var options = new InterpreterOptions { SubprogramSource = n => n == 9300 ? ("%MM9300\nN9300 G1 X=E1\nN1 G14 N1=9300 E2\n", "9300.pm") : null };
        var tp = Interpreter.Run(string.Join("\n", (string[])[.. Head, "N10 G22 N=9300 E1=5 E2=1", "N11 Y3", "N12 G22 N=9301", "N13 Y4"]), options);
        var error = Assert.Single(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("N9301", error.Message);
        Near(new Vec3(5, 4, 20), tp.ProgrammedMoves[^1].End);
        Assert.Contains(tp.ProgrammedMoves, m => m.Line == Head.Length && m.End.X == 5);
    }

    [Fact]
    public void Endless_calls_repeats_and_jumps_are_stopped()
    {
        Assert.Contains(Run("N10 G14 N1=10").Diagnostics, d => d.Message.Contains("4 deep"));
        Assert.Contains(Run("N10 G22 N=9999", "%MM", "N9999 G22 N=9999").Diagnostics, d => d.Message.Contains("8 deep"));
        Assert.Contains(Run("N10 G29 E1=1 K0 N=10 E1").Diagnostics, d => d.Message.Contains("endless loop"));
        Assert.Contains(Run("N10 G29 E1=1 N=77 E1").Diagnostics, d => d.Message.Contains("N77"));
    }

    // ---- G72, G73, G92 / G93 B4= (9.6)

    [Fact]
    public void G73_mirrors_about_the_datum_and_turns_arcs()
    {
        var tp = Clean("N10 G73 X-1", "N11 G1 X10 Y5", "N12 G2 X20 Y15 I20 J5", "N13 G73 X1 Y-1", "N14 G1 X10 Y5", "N15 G72", "N16 G1 X1 Y1");
        var ends = tp.Moves.Where(m => m.Line >= Head.Length).ToList();
        Near(new Vec3(-10, 5, 20), ends[0].End);
        Assert.Equal(MoveKind.ArcCounterClockwise, ends[1].Kind);
        Near(new Vec3(-20, 15, 20), ends[1].End);
        Near(new Vec3(10, -5, 20), ends[2].End);
        Near(new Vec3(1, 1, 20), ends[3].End);
    }

    [Theory]
    [InlineData("A4=.5", 0.5)]
    [InlineData("A4=50", 0.5)]
    [InlineData("A4=2", 2)]
    [InlineData("A4=102.5", 1.025)]
    public void G73_scales_the_plane_as_a_factor_or_a_percentage(string word, double factor)
    {
        var tp = Clean($"N10 G73 {word}", "N11 G92 X10", "N12 G1 X10 Y20 Z-4");
        Near(new Vec3(20 * factor, 20 * factor, -4), tp.Moves[^1].End);
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("percentage"));
    }

    [Fact]
    public void Scaling_makes_a_pocket_bigger_not_the_tool()
    {
        var tp = Clean("N10 G73 A4=2", "N11 G89 R10 Z-2 B1", "N12 G79 X0 Y0 Z0");
        Assert.Equal(16, tp.Moves.Where(m => m.IsArc).Max(m => ArcMath.Radii(m).Item1), 6);
    }

    [Fact]
    public void B4_turns_the_axes_about_the_datum()
    {
        var tp = Clean("N10 G93 X50 Y10 B4=90", "N11 G1 X10 Y0", "N12 G92 B4=-90", "N13 X10 Y0", "N14 G92 B4=180", "N15 X10 Y0", "N16 G93 B4=0", "N17 X10 Y0");
        Assert.Equal(new[] { (50.0, 20.0), (60, 10), (40, 10), (60, 10) },
            tp.Moves.Where(m => m.Line >= Head.Length).Select(m => (Math.Round(m.End.X, 6), Math.Round(m.End.Y, 6))));
    }

    [Fact]
    public void A_datum_shift_in_a_mirrored_part_leaves_the_tool_where_it_is()
    {
        var tp = Clean("N10 G1 X10 Y0", "N11 G73 X-1", "N12 G92 X5", "N13 Y5", "N14 X0", "N15 G93 X20", "N16 X0");
        Assert.Equal(new[] { (10.0, 0.0), (10, 5), (-5, 5), (-20, 5) },
            tp.Moves.Where(m => m.Line >= Head.Length).Select(m => (Math.Round(m.End.X, 6), Math.Round(m.End.Y, 6))));
    }

    // ---- G11 (9.8)

    [Fact]
    public void G11_one_point_with_a_chamfer_or_a_rounding()
    {
        // K is the chamfer's own length: at a square corner its ends are K / √2 from the corner.
        var tp = Clean("N10 G11 X20 Y0 K=sqrt(2)*3", "N11 G11 X20 Y20 R5", "N12 G1 X0 Y20");
        Path(tp, (17, 0, 20), (20, 3, 20), (20, 15, 20), (15, 20, 20), (0, 20, 20));
        Assert.Equal(5, ArcMath.Radii(tp.ProgrammedMoves[^2]).Item1, 6);
    }

    [Fact]
    public void G11_two_points_and_the_corner_to_the_next_block()
    {
        var tp = Clean("N10 G11 X20 Y0 X1=20 Y1=20 R4 R1=5", "N11 G1 X0 Y20", "N12 G91", "N13 G11 B180 L10 B1=-90 L1=20 R2", "N14 G90");
        Path(tp, (16, 0, 20), (20, 4, 20), (20, 15, 20), (15, 20, 20), (0, 20, 20), (-8, 20, 20), (-10, 18, 20), (-10, 0, 20));
    }

    [Fact]
    public void G11_two_lines_by_their_angles()
    {
        var tp = Clean("N10 G11 X30 Y20 B0 B1=90 R5 R1=5", "N11 G1 X0");
        var ends = Ends(tp);
        Near(new Vec3(25, 0, 20), ends[0]);
        Near(new Vec3(30, 5, 20), ends[1]);
        Near(new Vec3(30, 15, 20), ends[2]);
        Near(new Vec3(25, 20, 20), ends[3]);
        Near(new Vec3(0, 20, 20), ends[4]);
        Assert.Contains(Run("N10 G11 X5 Y5 B0 B1=180").Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("parallel"));
    }

    // ---- the vertical head (G18): drawn with the tool along Z

    [Fact]
    public void The_vertical_head_turns_the_new_words_too()
    {
        string[] g18 = ["%PM", "N5200 G18", "N1 (T1 MILL D:8.0)", "N2 T1 M6", "N3 S1000 M3 F400", "N4 G0 X0 Z0 Y20"];
        Toolpath RunHead(params string[] lines) => Interpreter.Run(string.Join("\n", (string[])[.. g18, .. lines, "M30"]));

        // The program's Y is the shown Z, its Z the shown −Y.
        Near(new Vec3(1, 3, 2), RunHead("E1=2 E3=-3", "G1 X1 Y=E1 Z=E3").ProgrammedMoves[^1].End);
        Near(new Vec3(0, 10, 20), RunHead("G1 B2=90 L2=10").ProgrammedMoves[^1].End);
        Near(new Vec3(0, 18, -2), Cuts(RunHead("G88 X12 Y-30 Z-2 B1", "G79 X0 Z0 Y0"))[1].End);
        Near(new Vec3(10, 5, 20), RunHead("G73 Z-1", "G1 X10 Z5").Moves[^1].End);
        Near(new Vec3(0, 10, -3), Cuts(RunHead("G81 Y1 Z-3", "G77 X0 Z0 Y0 R10 I0 K90 J2"))[1].End);
        Near(new Vec3(20, 17, 20), RunHead("G11 X20 Z0 X1=20 Z1=-20 K1=4.242640687", "G1 X0 Z-20").ProgrammedMoves[^3].End);
    }

    [Fact]
    public void A_file_with_only_macros_is_read_as_philips()
    {
        Assert.Same(Dialect.Philips432, Dialect.Detect(["%MM9101", "N9101 G79 X-40 Y0"]));
        Assert.Same(Dialect.Philips432, Dialect.Detect(["%PM9101", "N9101 T1 M6"]));
    }
}
