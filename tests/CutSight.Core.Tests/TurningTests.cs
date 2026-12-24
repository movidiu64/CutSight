using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;
using Xunit;

namespace CutSight.Core.Tests;

/// <summary>Turning, after the FANUC 0i-F operator's manual for lathes (B-64604EN-1). The geometry is invented; points are (Z, X as a radius).</summary>
public class TurningTests
{
    private static Toolpath Run(string program, Dialect? dialect = null) => Interpreter.Run(program, new InterpreterOptions { Dialect = dialect ?? Dialect.FanucLathe });

    private static (double Z, double R) At(Vec3 p) => (Math.Round(p.Z, 4) + 0.0, Math.Round(p.X, 4) + 0.0);

    private static List<(double Z, double R)> Ends(Toolpath path) => path.Moves.Select(m => At(m.End)).ToList();

    private static string Kinds(IEnumerable<Move> moves) => string.Concat(moves.Select(m => m.Kind switch
    {
        MoveKind.Rapid => 'R', MoveKind.Linear => 'F', MoveKind.ArcClockwise => 'C', _ => 'A',
    }));

    private static void NoErrors(Toolpath path) =>
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);

    private static void Tells(Toolpath path, DiagnosticSeverity severity, string text) =>
        Assert.Contains(path.Diagnostics, d => d.Severity == severity && d.Message.Contains(text, StringComparison.Ordinal));

    [Fact]
    public void X_and_U_are_diameters_and_arc_centres_radius_values()
    {
        var path = Run("T0101\nG98 G97 S500 M3\nG0 X40. Z2.\nG1 Z-10. F100\nU4.\nW-3.\nG2 X50. Z-16. I3. K0\n");
        NoErrors(path);
        Assert.Equal([(2, 20), (-10, 20), (-10, 22), (-13, 22), (-16, 25)], Ends(path));
        var arc = path.Moves[^1];
        Assert.Equal((-13, 25), At(arc.Center));
        Assert.Equal(Plane.ZX, arc.Plane);
        Assert.Equal(3 * Math.PI / 2, arc.Length, 6);
    }

    [Fact]
    public void Feed_per_revolution_follows_the_diameter_with_G96_up_to_the_limit()
    {
        // 1000 rpm at Ø50 is 157.08 m/min; at Ø10 it would be 5000, over the limit of 2000.
        var path = Run("G50 S2000\nT0101\nG96 S157.0796 M3\nG0 X50. Z2.\nG1 Z-10. F0.2\nG0 X10. Z2.\nG1 Z-10.\nG97 S500\nG1 Z-20.\nG98 G1 Z-30. F120\n");
        NoErrors(path);
        var feeds = path.Moves.Where(m => !m.IsRapid).Select(m => Math.Round(m.Feed, 2));
        Assert.Equal([200, 400, 100, 120], feeds);
        Assert.Equal(157.0796, path.Moves[1].Turning!.SurfaceSpeed);
        Assert.Equal(0, path.Moves[^1].Turning!.SurfaceSpeed);
    }

    [Fact]
    public void A_round_takes_the_time_of_the_diameters_that_it_passes()
    {
        // A quarter from Ø30 to Ø40 about a centre at Ø40: its mean radius is 20 - 5 x 2 / pi, and at 200 m/min and 0.2 mm the feed is 40000 / (2 pi r).
        var path = Run("G50 S5000\nT0101\nG96 S200 M3\nG0 X30. Z2.\nG1 Z-20. F0.2\nG2 X40. Z-25. R5.\n");
        Assert.Equal(40000 / (2 * Math.PI * (20 - 10 / Math.PI)), path.Moves[^1].Feed, 0);
    }

    [Fact]
    public void Facing_takes_the_time_of_a_spindle_that_speeds_up()
    {
        // From Ø40 to the centre at 0.1 mm per turn: 200 turns. The speed is limited to 1000 below Ø20 (62.83 m/min): 100 turns in 0.1 min;
        // above it 1/n grows evenly from 1/1000 to 1/500: 100 turns in 0.15 min.
        var path = Run("G50 S1000\nT0101\nG96 S62.8319 M3\nG0 X40. Z0\nG1 X0 F0.1\n");
        var face = path.Moves[^1];
        Assert.Equal(0.25, face.Length / face.Feed, 3);
    }

    [Fact]
    public void G90_turns_cylinders_and_tapers_while_it_is_in_force()
    {
        var path = Run("T0101\nG97 S500 M3\nG0 X60. Z5.\nG90 X50. Z-30. F0.2\nX46.\nG0 X100.\nX60.\nG90 U-10. W-35. R-2.\n");
        NoErrors(path);
        Assert.Equal(
        [
            (5, 30), (5, 25), (-30, 25), (-30, 30), (5, 30), (5, 23), (-30, 23), (-30, 30), (5, 30),
            (5, 50), (5, 30), (5, 23), (-30, 25), (-30, 30), (5, 30),
        ], Ends(path));
        Assert.Equal("RRFFRRFFRRRRFFR", Kinds(path.Moves));
    }

    [Fact]
    public void G94_faces()
    {
        var path = Run("T0101\nG97 S500 M3\nG0 X60. Z5.\nG94 X20. Z2. F0.2\nZ0\n");
        NoErrors(path);
        Assert.Equal([(5, 30), (2, 30), (2, 10), (5, 10), (5, 30), (0, 30), (0, 10), (5, 10), (5, 30)], Ends(path));
        Assert.Equal("RRFFRRFFR", Kinds(path.Moves));
    }

    [Fact]
    public void G92_cuts_a_thread_that_runs_out_over_its_lead()
    {
        var path = Run("T0101\nG97 S500 M3\nG0 X30. Z5.\nG92 X23. Z-20. F1.5\nX22.4\n");
        Assert.Equal([(5, 15), (5, 11.5), (-18.5, 11.5), (-20, 13), (-20, 15), (5, 15)], Ends(path).Take(6));
        Assert.Equal(11, path.Moves.Count);
        Assert.Equal([1.5, 1.5, 1.5, 1.5], path.Moves.Where(m => m.Turning!.IsThread).Select(m => m.Turning!.Lead));
        Assert.Equal(750, path.Moves[2].Feed, 6); // 500 rpm × 1.5
        Tells(path, DiagnosticSeverity.Info, "5130");
    }

    [Fact]
    public void G76_cuts_equal_chips_down_to_the_height()
    {
        // Height 1.2, first cut 0.4, finishing allowance 0.1 twice: 0.4, 0.5657, 0.6928, 0.8, 0.8944, 0.9798, 1.0583, 1.1 (1.1314), 1.2, 1.2.
        var path = Run("T0101\nG97 S500 M3\nG0 X30. Z5.\nG76 P020060 Q50 R0.1\nG76 X21.6 Z-20. P1200 Q400 F2.\n");
        NoErrors(path);
        var cuts = path.Moves.Where(m => m.Turning!.IsThread).ToList();
        double[] depths = [0.4, 0.5657, 0.6928, 0.8, 0.8944, 0.9798, 1.0583, 1.1, 1.2, 1.2];
        Assert.Equal(depths, cuts.Select(m => Math.Round(12 - m.End.X, 4)));
        Assert.All(cuts, m => Assert.Equal(-20, m.End.Z, 9)); // P..00..: no run-out
        Assert.Equal(5, cuts[^1].Start.Z, 9);
        Assert.Equal(5 + 0.8 * Math.Tan(Math.PI / 6), cuts[0].Start.Z, 9); // along the flank
        Assert.Equal((5, 15), At(path.Moves[^1].End));
    }

    [Theory]
    // Height 1.2, first cut 0.5: equal chips √n × 0.5, the last one ends the thread and is not repeated.
    [InlineData("", new[] { 0.5, 0.7071, 0.866, 1, 1.118, 1.2 }, new[] { -1, -1, -1, -1, -1, 0 })]
    [InlineData("P1", new[] { 0.5, 0.7071, 0.866, 1, 1.118, 1.2 }, new[] { -1, -1, -1, -1, -1, 0 })]
    [InlineData("P2", new[] { 0.5, 0.7071, 0.866, 1, 1.118, 1.2 }, new[] { -1, 1, -1, 1, -1, 0 })]
    [InlineData("P3", new[] { 0.5, 1, 1.2 }, new[] { -1, -1, 0 })]
    [InlineData("P4", new[] { 0.5, 1, 1.2 }, new[] { -1, 1, 0 })]
    public void G76_on_Haas_goes_as_its_P_says(string way, double[] depths, int[] flank)
    {
        var path = Run($"T101\nG97 S500 M3\nG0 X30. Z5.\nG76 X21.6 Z-20. K1.2 D0.5 A60 F2. {way}\n", Dialect.HaasLathe);
        NoErrors(path);
        Tells(path, DiagnosticSeverity.Info, "Setting 289");
        var cuts = path.Moves.Where(m => m.Turning!.IsThread && Math.Abs(m.End.X - m.Start.X) < 1e-9).ToList(); // without the run-outs
        Assert.Equal(depths, cuts.Select(m => Math.Round(12 - m.End.X, 4)));
        Assert.Equal(flank.Zip(depths, (side, depth) => 5 - side * (1.2 - depth) * Math.Tan(Math.PI / 6)), cuts.Select(m => m.Start.Z), (a, b) => Math.Abs(a - b) < 1e-3);
    }

    [Fact]
    public void G76_on_Haas_without_A_goes_straight_in()
    {
        var path = Run("T101\nG97 S500 M3\nG0 X30. Z5.\nG76 X21.6 Z-20. K1.2 D0.5 F2.\n", Dialect.HaasLathe);
        Assert.All(path.Moves.Where(m => m.Turning!.IsThread && Math.Abs(m.End.X - m.Start.X) < 1e-9), m => Assert.Equal(5, m.Start.Z, 9));
    }

    private const string Shaft = "G71 U2. R0.5\nG71 P10 Q20 U1. W0.2 F0.3\nN10 G0 X20.\nG1 Z-10. F0.1\nX30. Z-20.\nN20 X42.\nG0 X80.\n";

    [Fact]
    public void G71_roughs_in_steps_and_then_along_the_figure()
    {
        var path = Run("T0101\nG97 S1000 M3\nG0 X42. Z2.\n" + Shaft);
        NoErrors(path);
        // From X42 (radius 21) with 0.5 left in the radius and 0.2 in Z: cuts at 19.5, 17.5 … 11.5; the next, 9.5, is under the figure (10.5).
        Assert.Equal([(-19.8, 19.5), (-19.8, 17.5), (-19.8, 15.5), (-15.8, 13.5), (-11.8, 11.5)],
            path.Moves.Where(m => m.Kind == MoveKind.Linear && m.Start.Z == 2.2 && Math.Abs(m.Start.X - m.End.X) < 1e-9).Take(5).Select(m => At(m.End)));
        // Each one: in at rapid (G00 in N10), the cut, out at 45° by 0.5 in feed, back at rapid.
        Assert.Equal([(2.2, 21.5), (2.2, 19.5), (-19.8, 19.5), (-19.3, 20), (2.2, 20), (2.2, 17.5)], Ends(path).Skip(1).Take(6));
        Assert.Equal("RRRFFRR", Kinds(path.Moves.Take(7)));
        // Then along the figure with the allowance, back to the start, and on after N20.
        Assert.Equal([(2.2, 10.5), (-9.8, 10.5), (-19.8, 15.5), (-19.8, 21.5), (2, 21), (2, 40)], Ends(path).TakeLast(6));
        Assert.All(path.Moves.Where(m => !m.IsRapid), m => Assert.Equal(300, m.Feed, 6)); // F of the cycle, not the one in the figure
    }

    [Fact]
    public void G70_runs_the_figure_with_its_own_feeds_and_goes_on_after_itself()
    {
        var path = Run("T0101\nG97 S1000 M3\nG0 X42. Z2.\n" + Shaft.Replace("G0 X80.", "G0 X42. Z2.") + "G70 P10 Q20\nG0 X90.\nM30\n");
        NoErrors(path);
        Assert.Equal([(2, 10), (-10, 10), (-20, 15), (-20, 21), (2, 21), (2, 45)], Ends(path).TakeLast(6));
        Assert.Equal(100, path.Moves[^3].Feed, 6);
    }

    [Fact]
    public void G71_bores_when_the_figure_goes_outwards()
    {
        var path = Run("T0101\nG97 S1000 M3\nG0 X20. Z2.\nG71 U1.5 R0.5\nG71 P10 Q20 U-0.4 W0.1 F0.2\nN10 G1 X30.\nZ-15.\nN20 X20.\n");
        NoErrors(path);
        // Radius 10 − 0.2 = 9.8, then 11.3, 12.8, 14.3; the figure is at 14.8.
        Assert.Equal([(-14.9, 11.3), (-14.9, 12.8), (-14.9, 14.3)],
            path.Moves.Where(m => m.Kind == MoveKind.Linear && m.Start.Z == 2.1 && Math.Abs(m.Start.X - m.End.X) < 1e-9).Take(3).Select(m => At(m.End)));
        Assert.Equal([(2.1, 14.8), (-14.9, 14.8), (-14.9, 9.8), (2, 10)], Ends(path).TakeLast(4));
        Assert.Equal('F', Kinds(path.Moves)[2]); // G01 in the first block: into the cut in feed
    }

    [Fact]
    public void G71_with_both_axes_in_its_first_block_cuts_pockets_the_nearest_first()
    {
        const string figure = "N10 G0 X{0}\nG1 Z-10.\nX20. Z-15.\nZ-20.\nX36. Z-25.\nX20. Z-30.\nZ-35.\nX40. Z-40.\nN20 X42.\n";
        const string start = "T0101\nG97 S1000 M3\nG0 X42. Z2.\nG71 U2. R0.5\nG71 P10 Q20 F0.2\n";
        var path = Run(start + figure.Replace("{0}", "30. W0"));
        NoErrors(path);
        var cuts = path.Moves.Where(m => m.Kind == MoveKind.Linear && m.End.Z < m.Start.Z - 1 && Math.Abs(m.Start.X - m.End.X) < 1e-9).Select(m => At(m.End).R).ToList();
        // 19 is over the peak (18) between the two pockets; then the first one down to 11 (15 twice: along the cylinder, then into the pocket), then the second.
        Assert.Equal([19, 17, 15, 15, 13, 11, 17, 15, 13, 11], cuts.Take(10));
        // The tool never goes under the figure.
        Assert.All(path.Moves, m => Assert.True(Math.Min(m.Start.X, m.End.X) >= 10 - 1e-9));

        // Only X in the first block is type I, where the control does not take pockets.
        Tells(Run(start + figure.Replace("{0}", "30.")), DiagnosticSeverity.Error, "PS0329");
    }

    [Fact]
    public void A_cut_at_the_height_where_an_arc_of_the_figure_starts_does_not_go_round_it()
    {
        // Cuts every 1.5 from radius 21.2: the fourth is at 15.2, where the arc starts.
        var path = Run("T0101\nG97 S1000 M3\nG0 X42. Z2.\nG71 U1.5 R0.5\nG71 P10 Q20 U0.4 F0.2\nN10 G0 X30. W0\nG1 Z-10.\nG2 X30. Z-22. R8.\nN20 G1 X42.\n");
        NoErrors(path);
        Assert.All(path.Moves.Where(m => m.IsArc), m => Assert.True(m.Length < 14, $"arc of {m.Length}"));
    }

    [Fact]
    public void G72_cuts_along_X()
    {
        var path = Run("T0101\nG97 S1000 M3\nG0 X50. Z1.\nG72 W2. R0.5\nG72 P10 Q20 U0.4 W0.1 F0.2\nN10 G0 Z-7.\nG1 X30.\nX20. Z-2.\nN20 Z1.\n");
        NoErrors(path);
        // From Z1.1 at radius 25.2: cuts at Z-0.9, -2.9, -4.9 and -6.9 is the figure itself.
        Assert.Equal([(-0.9, 10.2), (-2.9, 11.2), (-4.9, 13.2)],
            path.Moves.Where(m => m.Kind == MoveKind.Linear && m.Start.X == 25.2 && Math.Abs(m.Start.Z - m.End.Z) < 1e-9).Take(3).Select(m => At(m.End)));
        Assert.Equal([(-6.9, 25.2), (-6.9, 15.2), (-1.9, 10.2), (1.1, 10.2), (1, 25)], Ends(path).TakeLast(5));
    }

    [Fact]
    public void G73_repeats_the_figure_nearer_each_time()
    {
        var path = Run("T0101\nG97 S1000 M3\nG0 X50. Z5.\nG73 U4. W2. R3\nG73 P10 Q20 U0.4 W0.1 F0.2\nN10 G0 X20. Z1.\nG1 Z-10.\nN20 G2 X30. Z-15. R5.\n");
        NoErrors(path);
        Assert.Equal(
        [
            (7.1, 29.2), (3.1, 14.2), (-7.9, 14.2), (-12.9, 19.2),
            (6.1, 27.2), (2.1, 12.2), (-8.9, 12.2), (-13.9, 17.2),
            (5.1, 25.2), (1.1, 10.2), (-9.9, 10.2), (-14.9, 15.2), (5, 25),
        ], Ends(path).Skip(1));
    }

    [Fact]
    public void G75_cuts_grooves_and_G74_pecks_a_hole()
    {
        var path = Run("T0101\nG97 S1000 M3\nG0 X34. Z-10.\nG75 R0.5\nG75 X26. Z-14. P2500 Q3000 F0.1\n");
        NoErrors(path);
        Assert.Equal(
        [
            (-10, 14.5), (-10, 15), (-10, 13), (-10, 17),
            (-13, 17), (-13, 14.5), (-13, 15), (-13, 13), (-13, 17),
            (-14, 17), (-14, 14.5), (-14, 15), (-14, 13), (-14, 17), (-10, 17),
        ], Ends(path).Skip(1));

        path = Run("T0101\nG97 S1000 M3\nG0 X0 Z3.\nG74 R1.\nG74 Z-12. Q8000 F0.1\n");
        Assert.Equal([(-5, 0), (-4, 0), (-12, 0), (3, 0)], Ends(path).Skip(1));
    }

    [Fact]
    public void Drilling_cycles_take_R_from_the_start_point_or_as_a_position()
    {
        const string start = "(T0101 DRILL D10)\nT0101\nG97 S1000 M3\nG0 X0 Z10.\n";
        List<(double, double)> peck = [(4, 0), (-4, 0), (-3.5, 0), (-10, 0), (4, 0), (10, 0), (10, 20)];
        var path = Run(start + "G83 Z-10. R-6. Q8000 F0.1\nG80\nG0 X40.\n");
        NoErrors(path);
        Assert.Equal(peck, Ends(path).Skip(1));
        Assert.Equal(peck, Ends(Run(start + "G83 W-14. R-6. Q8000 F0.1\nG0 X40.\n")).Skip(1)); // W from the R level
        // R4 as a distance would go away from the hole: a position, as on Haas.
        path = Run(start + "G83 Z-10. R4. Q8000 F0.1\nG0 X40.\n");
        Assert.Equal(peck, Ends(path).Skip(1));
        Tells(path, DiagnosticSeverity.Info, "read as a position");
        // Along X: X is a diameter, R a radius value.
        Assert.Equal([(-5, 17), (-5, 12), (-5, 17), (-5, 20)], Ends(Run("T0101\nG97 S1000 M3\nG0 X40. Z-5.\nG87 X24. R-3. F0.1\n")).Skip(1));
    }

    [Fact]
    public void Nose_radius_compensation_keeps_the_tip_off_the_programmed_path_only_where_it_has_to()
    {
        // Radius 1, tip 3. On the cylinder and at right angles to it the tip is on the path; along the 45° cone it is r (1 − tan 22.5°) further on.
        var path = Run("G10 P1 X0 Z0 R1. Q3\nT0101\nG97 S1000 M3\nG0 X40. Z5.\nG42 X20. Z2.\nG1 Z-10. F0.2\nX40. Z-20.\nZ-30.\nG40 G0 X60.\n");
        NoErrors(path);
        Assert.Equal([(5, 20), (1, 10), (-10.5858, 10), (-20.2929, 19.7071)], Ends(path).Take(4));
        var ends = Ends(path);
        Assert.Equal((-21, 20), ends[4]);  // round the outside corner
        Assert.Equal((-31, 20), ends[5]);
        Assert.Equal((-30, 30), ends[6]);  // G40: the tip is on the programmed point again
        Assert.Equal(MoveSource.CornerArc, path.Moves[4].Source);
    }

    [Fact]
    public void The_tip_direction_comes_from_the_side_of_the_part_when_nobody_says_it()
    {
        const string start = "(T0101 DNMG110404)\nT0101\nG97 S1000 M3\nG0 X40. Z5.\n";
        var path = Run(start + "G42 X20. Z2.\nG1 Z-10. F0.2\nG40 G0 X60.\n");
        Tells(path, DiagnosticSeverity.Info, "3 is assumed");
        Tells(path, DiagnosticSeverity.Info, "Nose radius 0.4");
        Tells(Run(start + "G41 X50. Z2.\nG1 Z-10. F0.2\nG40 G0 X30.\n"), DiagnosticSeverity.Info, "2 is assumed");
        Tells(Run("T0101\nG97 S1000 M3\nG0 X40. Z5.\nG42 X20. Z2.\nG1 Z-10. F0.2\n"), DiagnosticSeverity.Warning, "nose radius of T01 is not known");
    }

    [Fact]
    public void Roughing_with_compensation_leaves_the_compensated_figure()
    {
        var path = Run("G10 P1 R1. Q3\nT0101\nG97 S1000 M3\nG0 X42. Z2.\nG42\n" + Shaft.Replace("U1. W0.2", "U0 W0") + "G40\n");
        NoErrors(path);
        Assert.Contains((-10.7639, 10), Ends(path)); // the corner before the cone: r (1 − tan 13.28°) further on
        Assert.All(path.Moves.Where(m => m.Start.Z < -10 && !m.IsRapid), m => Assert.True(m.Start.X >= 10 - 1e-9));
    }

    [Fact]
    public void Corners_are_cut_from_the_words_of_the_manual()
    {
        var path = Run("T0101\nG97 S1000 M3\nG0 X20. Z2.\nG1 Z-10. R2. F0.2\nX40. K-1.\nZ-20.,R3.\nX60.,C2.\nZ-40.\n");
        NoErrors(path);
        Assert.Equal(
        [
            (2, 10), (-8, 10), (-10, 12), (-10, 19), (-11, 20), (-17, 20), (-20, 23), (-20, 28), (-22, 30), (-40, 30),
        ], Ends(path));
        Assert.Equal("RFCFFFCFFF", Kinds(path.Moves));
    }

    [Fact]
    public void Each_piece_at_a_corner_has_the_feed_of_its_own_diameter_with_G96()
    {
        var path = Run("G50 S5000\nT0101\nG96 S100 M3\nG0 X20. Z0\nG1 X60. K-2. F0.2\nZ-20.\n");
        NoErrors(path);
        // The chamfer goes from radius 28 to 30: 100 m/min at 29 are 548.8 turns.
        Assert.Equal(0.2 * 100_000 / (2 * Math.PI * 29), path.Moves[^2].Feed, 0.1);
        Assert.Equal(0.2 * 100_000 / (2 * Math.PI * 19), path.Moves[^3].Feed, 0.1); // from 10 to 28
    }

    [Fact]
    public void Lines_can_be_given_by_their_angle()
    {
        var path = Run("T0101\nG97 S1000 M3\nG0 X20. Z0\nG1 X30.,A135. F0.2\n,A180.\nX50. Z-25.,A135.\n");
        NoErrors(path);
        Assert.Equal([(0, 10), (-5, 15), (-15, 15), (-25, 25)], Ends(path));
        Tells(Run("T0101\nG97 S1000 M3\nG0 X20. Z0\nG1 ,A180. F0.2\nX50.\n"), DiagnosticSeverity.Error, ",A");
    }

    [Fact]
    public void Code_system_B_is_told_from_A()
    {
        var path = Run("G92 S2000\nT0101\nG97 S1000 M3\nG90 G0 X40. Z5.\nG95 G1 Z-5. F0.1\nG91 X4. Z-1.\nG90 G77 X30. Z-8.\n");
        NoErrors(path);
        Tells(path, DiagnosticSeverity.Info, "G code system B");
        Assert.Equal([(5, 20), (-5, 20), (-6, 22), (-6, 15), (-8, 15), (-8, 22), (-6, 22)], Ends(path));
        Assert.Equal(100, path.Moves[1].Feed, 6);
        Assert.Equal([(5, 25), (-30, 25)], Ends(Run("T0101\nG97 S500 M3\nG0 X60. Z5.\nG90 X50. Z-30. F0.2\n")).Skip(1).Take(2)); // system A: a cycle
    }

    [Fact]
    public void Home_and_G50_leave_the_part_where_it_is()
    {
        var path = Run("G28 U0 W0\nG50 X200. Z150.\nT0101\nG97 S500 M3\nG0 X30. Z2.\nG1 Z-10. F0.1\nG28 U0 W0\nG50 X180. Z140.\nT0202\nG0 X30. Z2.\nG50 Z22.\nG0 Z20.\n");
        NoErrors(path);
        Assert.Equal([(2, 15), (-10, 15), (200, 125), (2, 15), (0, 15)], Ends(path)); // the last G50 is not at home: the zero moves by 20
        Assert.Equal([1, 1, 1, 2, 2], path.Moves.Select(m => m.Tool));
        Assert.Equal(2, path.Operations.Count);
    }

    [Fact]
    public void Variables_read_the_place_of_the_tool_and_drive_the_program()
    {
        var path = Run("T0101\nG97 S500 M3\nG0 X40. Z5.\n#1=#5001-10.\nG1 X#1 Z[#5002-6.] F0.1\nWHILE[#1GT20.]DO1\n#1=#1-5.\nX#1\nEND1\n");
        NoErrors(path);
        Assert.Equal([(5, 20), (-1, 15), (-1, 12.5), (-1, 10)], Ends(path));
    }

    [Fact]
    public void Missing_figures_and_driven_tools_are_told()
    {
        Tells(Run("T0101\nG0 X42. Z2.\nG71 U2. R0.5\nG71 P10 Q30 F0.2\nN10 G0 X20.\nN20 G1 Z-5.\n"), DiagnosticSeverity.Error, "N10 to N30");
        Tells(Run("T0101\nG0 X42. Z2.\nG0 C90.\n"), DiagnosticSeverity.Warning, "driven tools");
        Tells(Run("T0101\nG97 S500 M3\nG0 X30. Z5.\nG76 X21.6 Z-20. F2.\n"), DiagnosticSeverity.Error, "G76 needs");
    }

    [Theory]
    [InlineData("O1\nT0101\nG0 X40. Z2.\nG1 Z-5. F0.1\nM30\n", "Fanuc lathe")]
    [InlineData("O1\nG50 S2000\nG96 S150 M3\nG0 X40. Z2.\nM30\n", "Fanuc lathe")]
    [InlineData("O1\nT101\nG0 X40. Z2.\nG71 P10 Q20 D2. U0.5 F0.2\nN10 G0 X20.\nN20 G1 Z-5.\nM30\n", "Haas lathe")]
    [InlineData("O1\nT0101 M6\nG0 X40. Z2.\nG1 Z-5. F100\nM30\n", "Generic ISO / Fanuc")] // a mill
    [InlineData("O1\nT0101\nG0 X40. Y2.\nG1 Z-5. F100\nM30\n", "Generic ISO / Fanuc")]
    [InlineData("O1\nT1 M6\nG0 G54 X10. Z20.\nG73 Z-5. R2. Q1. F100\nM30\n", "Generic ISO / Fanuc")]
    public void Lathe_programs_are_told_from_the_others(string program, string dialect) =>
        Assert.Equal(dialect, Dialect.Detect(program.Split('\n')).Name);

    [Theory]
    [InlineData("OD ROUGH RIGHT - CNMG120408", TurningToolKind.Insert, 0.8, 80.0, null)]
    [InlineData("CNMG-432", TurningToolKind.Insert, 0.79375, 80.0, null)]
    [InlineData("VBMT 160404 R0.2 TIP8", TurningToolKind.Insert, 0.2, 35.0, 8)]
    [InlineData("BORING BAR DCMT11T304", TurningToolKind.Insert, 0.4, 55.0, 2)]
    [InlineData("OD GROOVE W3. R0.2", TurningToolKind.Groove, 0.2, null, null)]
    [InlineData("THREAD 60DEG", TurningToolKind.Thread, null, 60.0, null)]
    public void Inserts_are_read_from_comments(string comment, TurningToolKind kind, double? nose, double? angle, int? tip)
    {
        var tool = TurningTool.FromComment(comment);
        Assert.Equal((kind, nose, angle, tip), (tool!.Kind, tool.NoseRadius, tool.Angle, tool.Tip));
    }

    [Fact]
    public void Other_comments_are_no_inserts()
    {
        Assert.Null(TurningTool.FromComment("FACE AND TURN"));
        Assert.Null(TurningTool.FromComment("PROGRAM 120408"));
        Assert.Equal(ToolShape.Drill, ToolDefinition.FromTurningComment(5, "DRILL D8")!.Shape);
    }

    [Theory]
    [InlineData("CNMG120408", 3)]
    [InlineData("DNMG150604", 3)]
    [InlineData("VNMG160404 TIP4", 4)]
    [InlineData("BORING CCMT09T304", 2)]
    [InlineData("SNMG120408", 3)]
    [InlineData("RCMT0803M0", 3)]
    [InlineData("DCMT11T304 TIP8", 8)]
    [InlineData("DCMT11T304 TIP7", 7)]
    [InlineData("INSERT 35DEG R0.4 TIP1", 1)]
    [InlineData("GROOVE W3 R0.2", 3)]
    [InlineData("GROOVE W3", 3)]
    [InlineData("ID GROOVE W2 R0.1", 2)]
    [InlineData("FACE GROOVE W4 R0.4", 3)]
    [InlineData("THREAD 60DEG", 8)]
    [InlineData("THREAD 55DEG ID R0.1", 6)]
    public void The_outline_of_an_insert_is_convex_and_touches_the_lines_through_the_tip(string comment, int tip)
    {
        var tool = TurningTool.FromComment(comment)!;
        Assert.Equal(tip, tool.Tip ?? TurningOutline.DefaultTip(tool));
        var shape = TurningOutline.Insert(tool);
        // Convex: every corner turns the same way.
        var turns = shape.Select((p, i) =>
        {
            var (q, r) = (shape[(i + 1) % shape.Count], shape[(i + 2) % shape.Count]);
            return (q.Z - p.Z) * (r.R - q.R) - (q.R - p.R) * (r.Z - q.Z);
        }).Where(t => Math.Abs(t) > 1e-9).Select(Math.Sign).Distinct();
        Assert.Single(turns);
        double left = shape.Min(p => p.Z), right = shape.Max(p => p.Z), low = shape.Min(p => p.R), high = shape.Max(p => p.R);
        if (tip is 1 or 2 or 6)
            Assert.Equal(0, high, 2);
        if (tip is 3 or 4 or 8)
            Assert.Equal(0, low, 2);
        if (tip is 2 or 3 or 7 && tool.Angle != 90) // a square insert leans over its nose
            Assert.Equal(0, left, 2);
        if (tip is 1 or 4)
            Assert.Equal(0, right, 2);
        // Written as a comment it is read again as the same tool.
        Assert.Equal(tool, TurningTool.FromComment(tool.ToComment(v => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture))));
    }

    [Fact]
    public void Tools_come_from_CUTSIGHT_comments_and_what_is_missing_is_told()
    {
        var path = Run("(CUTSIGHT T1 CNMG120408)\n(CUTSIGHT T2 GROOVE W4 R0.2)\nT0101\nG97 S500 M3\nG0 X40. Z2.\nG1 Z-20. F0.2\nG0 X50.\nT0202\nG0 X42. Z-15.\nG1 X30. F0.1\nG0 X50.\n"
            + "T0303\nG0 X0 Z5.\nG1 Z-10. F0.1\nG0 Z5.\nT0404\nG0 X30. Z2.\nG1 Z-5. F0.1\n");
        Assert.Equal((0.8, 80.0), (path.Tools[1].Turning!.NoseRadius, path.Tools[1].Turning!.Angle));
        Assert.Equal(4, path.Tools[2].Turning!.Width);
        Assert.Equal(ToolShape.Drill, path.Tools[3].Shape);
        Tells(path, DiagnosticSeverity.Warning, "T03 works on the axis");
        Tells(path, DiagnosticSeverity.Info, "insert of T04 is not known");
        Tells(Run("(CUTSIGHT T1 SHARP)\nT0101\nG0 X40. Z2.\nG1 Z-5. F0.1\n"), DiagnosticSeverity.Warning, "a lathe tool needs its insert");
    }

    [Fact]
    public void The_tools_and_offsets_of_the_mill_are_not_those_of_a_lathe()
    {
        var options = new InterpreterOptions { Tools = new Dictionary<int, ToolDefinition> { [1] = ToolDefinition.Default(1, 20) }, WorkOffsets = new Dictionary<int, Vec3> { [54] = new(100, 50, 10) } };
        var path = Interpreter.Run("(T0101 CNMG120408)\nG54\nT0101\nG97 S500 M3\nG0 X40. Z2.\nG1 Z-20. F0.2\n", options);
        Assert.Equal((-20, 20), At(path.Moves[^1].End));
        Assert.Equal(ToolShape.Turning, path.Tools[1].Shape);
    }

    [Fact]
    public void G66_calls_its_macro_after_every_block_that_moves()
    {
        const string program = "O1\nT0101\nG97 S1000 M3\nG0 X50. Z2.\nG66 P2 A3. F0.1\nG0 Z-10.\nZ-20.\nG67\nG0 Z-30.\nM30\nO2\nG1 U-#1 F#9\nG0 U#1\nM99\n";
        var path = Run(program);
        Assert.Equal([(-10, 25), (-10, 23.5), (-10, 25), (-20, 25), (-20, 23.5), (-20, 25), (-30, 25)], path.Moves.Skip(path.Moves.Count - 7).Select(m => At(m.End)));
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning && d.Text.English.Contains("G66"));
    }

    [Fact]
    public void A_work_offset_in_a_comment_has_X_as_a_diameter()
    {
        const string program = "(CUTSIGHT G55 X4 Z-50)\n(T0101 CNMG120408)\nG54\nT0101\nG97 S500 M3\nG0 X40. Z2.\nG55\nG1 X40. Z-20. F0.2\n";
        var path = Run(program);
        Assert.Equal((-70, 22), At(path.Moves[^1].End));
        Assert.Contains(Editing.SettingsComments.All(path.Settings!, inch: false), c => c.Text == "G55 X4 Z-50");
        Tells(Run(program.Replace("X4 Z", "X4 Y0 Z")), DiagnosticSeverity.Warning, "takes X (a diameter) and Z");
    }

    [Fact]
    public void New_block_numbers_keep_the_figure_of_a_cycle()
    {
        string program = "T0101\nG97 S1000 M3\nG0 X42. Z2.\n" + Shaft + "G70 P10 Q20\nM30\n";
        var options = new InterpreterOptions { Dialect = Dialect.FanucLathe };
        var edit = Editing.Renumber.Run(program, new Editing.RenumberOptions(Start: 100, Step: 5), options);
        Assert.Null(edit.Refusal);
        string after = edit.Apply();
        Assert.Contains("G71 P125 Q140 U1. W0.2", after, StringComparison.Ordinal);
        Assert.Contains("G70 P125 Q140", after, StringComparison.Ordinal);
        Assert.NotNull(Editing.UnitForm.ToInch(program, options).Refusal);
        Assert.NotNull(Editing.PathTransform.Mirror(program, true, options).Refusal);
        Assert.NotNull(Editing.OriginShift.Run(program, new Vec3(0, 0, 5), options).Refusal);
        Assert.NotNull(Editing.ArcForm.ToRadius(program, options).Refusal);
    }

    [Fact]
    public void Haas_pecks_get_smaller_and_its_R_is_a_position()
    {
        var path = Run("(T101 DRILL D8)\nT101\nG97 S1000 M3\nG0 X0 Z10.\nG83 Z-12. R2. I6. J2. K3. F0.1\n", Dialect.HaasLathe);
        NoErrors(path);
        // From Z2: 6 deep, then 4, then 3 (not 2), then the rest.
        Assert.Equal([-4, -8, -11, -12], path.Moves.Where(m => m.Kind == MoveKind.Linear).Select(m => At(m.End).Z));
        Assert.Equal([10, 2, -4, 2, -3.5, -8, 2, -7.5, -11, 2, -10.5, -12, 2, 10], Ends(path).Select(e => e.Z));
    }

    [Fact]
    public void Nose_compensation_inside_the_figure_is_for_roughing_only_on_Haas()
    {
        const string figure = "G0 X42. Z2.\nG71 {0}\nN1 G0 G42 X13.\nG1 X20. Z-1.5 F0.1\nZ-20.\nX40. Z-30.\nZ-35.\nN2 G40 X42.\n";
        var fanuc = Run("G10 P1 R0.8 Q3\nT0101\nG97 S1000 M3\n" + figure.Replace("{0}", "U2. R0.5\nG71 P1 Q2 U0.4 W0.1 F0.2"));
        Assert.DoesNotContain(fanuc.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Tells(fanuc, DiagnosticSeverity.Warning, "PS0325");
        Assert.DoesNotContain(fanuc.Moves, m => m.End.Z < -35.0001);

        // The tip goes back to the programmed point with G40: not a figure that turns back.
        var haas = Run("T101 (CNMG120408)\nG97 S1000 M3\n" + figure.Replace("{0}", "P1 Q2 U0.4 W0.1 D2. F0.2"), Dialect.HaasLathe);
        NoErrors(haas);
        Assert.Contains(haas.Moves, m => m.End.Z < -35.5);
    }

    [Theory]
    [InlineData("", "FFR")] // in, along to the run-out and out of the thread
    [InlineData("M24\n", "FR")]
    public void M24_leaves_out_the_run_out_of_threads_on_Haas(string code, string kinds)
    {
        var path = Run("(T101 THREAD 60DEG)\nT101\nG97 S1000 M3\n" + code + "G0 X24. Z5.\nG92 X19. Z-20. F1.5\nG0 X50.\n", Dialect.HaasLathe);
        NoErrors(path);
        Assert.Contains(kinds, Kinds(path.Moves));
        Assert.Equal(code.Length == 0, path.Diagnostics.Any(d => d.Message.Contains("settings 95 and 96")));
    }
}
