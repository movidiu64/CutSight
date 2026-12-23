using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.Core.Tests;

/// <summary>Sodick 4-axis cutting: G74 with U / V, and two shapes in one block with G141 / G142.</summary>
public class WireFourAxisTests
{
    private const double C = 10.6066; // 15·cos 45°

    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n",
        ["H001 = +000000.150000;", "H002 = +000000.000000;", "TP 0.;", "TN 20.;", "G92 X0 Y0;", .. lines, "M02;"]));

    /// <summary>A punch: 30 × 30 square on the program plane, Ø30 circle on the other face, from a start point below it.</summary>
    private static Toolpath SquareToCircle(string offset = "G142 H001;") => Run(
        "G00 X0. Y-25.;", "T91;", offset,
        "G01 X0. Y-15. : G01 X0. Y-15.;",
        $"G01 X15. Y-15. : G03 X{C} Y-{C} I0. J15.;",
        $"G01 X15. Y15. : G03 X{C} Y{C} I-{C} J{C};",
        $"G01 X-15. Y15. : G03 X-{C} Y{C} I-{C} J-{C};",
        $"G01 X-15. Y-15. : G03 X-{C} Y-{C} I{C} J-{C};",
        $"G01 X0. Y-15. : G03 X0. Y-15. I{C} J{C};",
        "G140;", "G01 X0. Y-25.;", "T90;");

    private static void NoProblems(Toolpath tp) =>
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);

    [Fact]
    public void Two_shapes_in_one_program_give_two_profiles()
    {
        var tp = SquareToCircle();
        NoProblems(tp);
        var profiles = WireGeometry.Profiles(tp)!;
        Assert.False(profiles.ProgramIsUpper);
        Assert.Equal(20, profiles.Upper.Z);
        Assert.Equal(120 + 20, profiles.Lower.Length, 3);
        Assert.Equal(30 * Math.PI + 20, profiles.Upper.Length, 3);
        Assert.Equal(5, profiles.Upper.Contours.Single().Moves.Count(m => m.IsArc && Math.Abs(ArcMath.Radii(m).Start - 15) < 1e-3));
        Assert.All(profiles.Upper.Contours.Single().Moves, m => Assert.Equal(20, m.Start.Z));
        // The wire back upright at the start hole, and both ends run with the same move.
        Assert.True(profiles.Upper.Contours.Single().Closed);
        Assert.All(profiles.Upper.Contours.Single().Moves, m => Assert.Equal(m.Line, tp.ProgrammedMoves[m.SourceIndex].Line));
    }

    [Fact]
    public void The_wire_offset_goes_on_both_shapes()
    {
        var tp = SquareToCircle();
        // A punch cut with the wire outside: the circle's wire path has R 15.15, the square's lies 0.15 outside.
        Assert.All(tp.TaperPath!.Where(m => m.IsArc && m.Source == MoveSource.Compensated), m => Assert.Equal(15.15, ArcMath.Radii(m).Start, 3));
        Assert.Equal(15.15, tp.Moves.Where(m => !m.NotCutting).Max(m => Math.Max(m.End.X, m.Start.X)), 6);
        // Round the square's corner the wire turns below only: its upper end waits.
        var corner = tp.Moves.First(m => m.Source == MoveSource.CornerArc);
        var waits = tp.OtherEnd(corner.Index, 0)!.Value;
        Assert.True(waits.ApproximatelyEquals(tp.OtherEnd(corner.Index, 1)!.Value, 1e-9));
        Assert.Equal(15.15 / Math.Sqrt(2), waits.X, 3);
    }

    [Fact]
    public void U_and_V_are_the_distance_of_the_other_face_from_X_and_Y()
    {
        // A 20 × 20 square below, 16 × 16 above it.
        var tp = Run("G00 Y-20.;", "T91;", "G74;", "G42 H002;",
            "G01 X0. Y-10. U0. V2.;", "X10. Y-10. U-2. V2.;", "X10. Y10. U-2. V-2.;", "X-10. U2.;", "Y-10. V2.;", "X0. U0.;",
            "G40 G01 X0. Y-20. U0. V0.;", "G75;", "T90;");
        NoProblems(tp);
        var upper = WireGeometry.Profiles(tp)!.Upper.Contours.Single().Moves;
        Assert.Equal([(0.0, -8.0), (8.0, -8.0), (8.0, 8.0), (-8.0, 8.0), (-8.0, -8.0), (0.0, -8.0), (0.0, -20.0)],
            upper.Select(m => (Math.Round(m.End.X, 6), Math.Round(m.End.Y, 6))));
        Assert.True(tp.ProgrammedMoves[^1].Other!.End.ApproximatelyEquals(tp.ProgrammedMoves[^1].End));
    }

    [Fact]
    public void A_block_that_moves_only_the_other_end_makes_a_cone()
    {
        // The upper end goes round while the lower one stands: moves of no length on the program plane.
        var tp = Run("T91;", "G00 X0. Y0.;", "G141 H002;", "G01 X0. Y0. : G01 X5. Y0.;", "G01 X0. Y0. : G03 X-5. Y0. I-5. J0.;",
            "G01 X0. Y0. : G03 X5. Y0. I5. J0.;", "G140;", "T90;");
        NoProblems(tp);
        var profiles = WireGeometry.Profiles(tp)!;
        Assert.Equal(5 + 10 * Math.PI, profiles.Upper.Length, 6);
        Assert.Equal(0, profiles.Lower.Length, 6);
        // In the stock the cone's wall is open half way up at half the radius.
        tp = Interpreter.Run(string.Join("\n", "TP 0.;", "TN 20.;", "G92 X0 Y0;", "T91;", "G141;", "G01 X0. Y0. : G01 X5. Y0.;",
            "G01 X0. Y0. : G03 X-5. Y0. I-5. J0.;", "G01 X0. Y0. : G03 X5. Y0. I5. J0.;", "M02;"), new InterpreterOptions { WireDiameter = 0.25 });
        var (map, _) = MaterialSimulation.RunAll(tp, new StockBox(new Vec3(-8, -8, 0), new Vec3(8, 8, 20)), 320);
        bool Cut(double x, double y, double z) => map.CellAt(x, y) is (int i, int j) && !map.SolidAt(i, j, z);
        Assert.True(Cut(0, 2.5, 10));
        Assert.True(Cut(-2.5 / Math.Sqrt(2), -2.5 / Math.Sqrt(2), 10));
        Assert.False(Cut(0, 2.5, 5));
        Assert.False(Cut(0, 2.5, 15));
    }

    [Fact]
    public void Without_a_second_part_both_ends_take_the_same_words()
    {
        var tp = Run("T91;", "G141 H002;", "G01 X10. Y0. : G01 X10. Y5.;", "G01 X20. Y0.;", "G140;", "G01 X30.;", "Y0.;", "G01 X0. Y0.;", "T90;");
        Assert.Equal([(10.0, 5.0), (20.0, 0.0), (30.0, 0.0), (0.0, 0.0)],
            tp.ProgrammedMoves.Select(m => (m.Other?.End ?? m.End)).Select(p => (p.X, p.Y)));
        Assert.Null(tp.ProgrammedMoves[^1].Other); // upright again after G140
    }

    [Fact]
    public void Incremental_coordinates_and_R_arcs_count_from_the_other_ends_own_place()
    {
        var tp = Run("T91;", "G91;", "G141 H002;", "G01 X10. Y0. : G01 X10. Y5.;", "G01 X10. : G02 X10. R5.;", "G140;", "T90;");
        var arc = tp.ProgrammedMoves[1].Other!;
        Assert.Equal(MoveKind.ArcClockwise, arc.Kind);
        Assert.True(arc.Start.ApproximatelyEquals(new Vec3(10, 5, arc.Start.Z)));
        Assert.True(arc.End.ApproximatelyEquals(new Vec3(20, 5, arc.End.Z)));
        Assert.Equal(15, arc.Center.X, 6);
        Assert.Equal(5, arc.Center.Y, 6);
    }

    [Fact]
    public void Corners_with_R_have_their_own_radius_on_each_face()
    {
        var tp = Run("T91;", "G141 H002;", "G01 X20. Y0. R4. : G01 X20. Y0. R1.;", "G01 X20. Y20. R2. : G01 X20. Y20.;", "G01 X0. Y20. : G01 X0. Y20.;", "G140;", "T90;");
        NoProblems(tp);
        var first = tp.ProgrammedMoves.Single(m => m.IsArc && Math.Abs(ArcMath.Radii(m).Start - 4) < 1e-6);
        Assert.Equal(1, ArcMath.Radii(first.Other!.On(first)).Start, 6);
        var second = tp.ProgrammedMoves.Single(m => m.IsArc && Math.Abs(ArcMath.Radii(m).Start - 2) < 1e-6);
        Assert.Equal(MoveKind.Linear, second.Other!.Kind); // a sharp edge above: the upper end waits in it
        Assert.True(second.Other.Start.ApproximatelyEquals(new Vec3(20, 20, second.Other.Start.Z)));
        // No gap on either face.
        for (int i = 1; i < tp.ProgrammedMoves.Count; i++)
        {
            Assert.True(tp.ProgrammedMoves[i - 1].End.ApproximatelyEquals(tp.ProgrammedMoves[i].Start, 1e-9));
            Assert.True((tp.ProgrammedMoves[i - 1].Other?.End ?? tp.ProgrammedMoves[i].Start).ApproximatelyEquals(tp.ProgrammedMoves[i].Other?.Start ?? tp.ProgrammedMoves[i].Start, 1e-9));
        }
    }

    [Fact]
    public void Mirror_and_rotation_take_both_shapes()
    {
        var tp = Run("T91;", "G05;", "G74;", "G01 X10. Y0. U1. V2.;", "X10. Y10.;", "G75;", "G09;", "T90;");
        var other = tp.ProgrammedMoves[0].Other!;
        Assert.True(other.End.ApproximatelyEquals(new Vec3(-11, 2, other.End.Z)));
        var turned = Run("T91;", "G26 RA90.;", "G141 H002;", "G01 X10. Y0. : G03 X10. Y0. I5. J0.;", "G140;", "G27;", "T90;").ProgrammedMoves[0].Other!;
        Assert.True(turned.End.ApproximatelyEquals(new Vec3(0, 10, turned.End.Z)));
        Assert.True(turned.Center.ApproximatelyEquals(new Vec3(0, 5, turned.Center.Z)));
        Assert.Equal(MoveKind.ArcCounterClockwise, turned.Kind);
    }

    [Fact]
    public void Without_the_two_planes_it_says_so()
    {
        var tp = Interpreter.Run("H001 = +0.1;\nG92 X0 Y0;\nT91;\nG74;\nG01 X5. U1.;\nG75;\nT90;\nM02;");
        Assert.Contains(tp.Diagnostics, d => d.Line == 3 && d.Message.Contains("TN", StringComparison.Ordinal));
        Assert.Null(tp.TaperPath);
        var parts = Run("T91;", "G01 X5. : G01 X6.;", "T90;"); // ':' without G141
        Assert.Contains(parts.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("':'", StringComparison.Ordinal));
        Assert.All(parts.ProgrammedMoves, m => Assert.Null(m.Other));
    }

    /// <summary>The part's outline at a height t between the two faces: the square's points going over to the circle's.</summary>
    private static List<(double X, double Y)> Outline(double t)
    {
        var outline = new List<(double, double)>();
        (double, double)[] square = [(0, -15), (15, -15), (15, 15), (-15, 15), (-15, -15), (0, -15)];
        double[] angle = [-90, -45, 45, 135, 225, 270];
        for (int side = 0; side < 5; side++)
        {
            for (int k = 0; k < 200; k++)
            {
                double s = k / 200.0, a = (angle[side] + (angle[side + 1] - angle[side]) * s) * Math.PI / 180;
                double x = square[side].Item1 + (square[side + 1].Item1 - square[side].Item1) * s;
                double y = square[side].Item2 + (square[side + 1].Item2 - square[side].Item2) * s;
                outline.Add((x + (15 * Math.Cos(a) - x) * t, y + (15 * Math.Sin(a) - y) * t));
            }
        }
        return outline;
    }

    private static bool Contains(List<(double X, double Y)> outline, double x, double y)
    {
        bool inside = false;
        for (int i = 0, j = outline.Count - 1; i < outline.Count; j = i++)
        {
            var (a, b) = (outline[i], outline[j]);
            if ((a.Y > y) != (b.Y > y) && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X)
                inside = !inside;
        }
        return inside;
    }

    private static double Beside(List<(double X, double Y)> outline, double x, double y) =>
        outline.Min(p => Math.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y)));

    [Theory]
    [InlineData(true)]  // the frame out: the punch stays
    [InlineData(false)] // the slug out: the frame stays
    public void The_wall_left_runs_from_one_shape_to_the_other(bool punch)
    {
        var tp = SquareToCircle(punch ? "G142 H001;" : "G141 H001;");
        var stock = new StockBox(new Vec3(-25, -30, 0), new Vec3(25, 25, 20));
        var (map, collisions) = MaterialSimulation.RunAll(tp, stock, 500);
        Assert.Empty(collisions);
        var at = punch ? map.CellAt(-24, 24)!.Value : map.CellAt(1, 1)!.Value;
        Assert.True(map.RemovePiece(at.I, at.J) > 0);
        Assert.True(WireTaperCut.Apply(map, tp));
        var probe = StockProbe.ForAll(tp, map);
        int wrong = 0, seen = 0, wrongProbe = 0;
        foreach (double z in new[] { 0.5, 5, 10, 15, 19.5 })
        {
            var outline = Outline(z / 20);
            for (int j = 0; j < map.Ny; j += 7)
            {
                for (int i = 0; i < map.Nx; i += 7)
                {
                    double x = map.CellX(i), y = map.CellY(j);
                    if (Beside(outline, x, y) < 1.5 * map.Cell || (Math.Abs(x) < 0.5 && y < -14))
                        continue; // on the wall itself, or in the lead-in
                    seen++;
                    bool part = Contains(outline, x, y) == punch;
                    if (map.SolidAt(i, j, z) != part)
                        wrong++;
                    if (Math.Abs(x) < 20 && Math.Abs(y) < 20 && (i + j) % 3 == 0 && probe.IsMaterial(new Vec3(x, y, z)) != part)
                        wrongProbe++;
                }
            }
        }
        Assert.True(seen > 10000);
        Assert.Equal(0, wrong);
        Assert.Equal(0, wrongProbe);
        // Measured half way up: 7.5 mm of the square's half side and half the circle's radius at the middle of a side.
        var across = probe.Extent(new Vec3(0, 0.0, 10), 1, 0);
        Assert.Equal(punch, across.Material);
        Assert.Equal(30, across.B!.Value.X - across.A!.Value.X, 2);
    }

    [Fact]
    public void Playing_to_the_end_cuts_the_same_and_an_edit_above_cuts_again()
    {
        var tp = SquareToCircle();
        var stock = new StockBox(new Vec3(-25, -30, 0), new Vec3(25, 25, 20));
        var (map, _) = MaterialSimulation.RunAll(tp, stock, 200);
        var playback = new MaterialSimulation(tp, stock, 200);
        for (int i = 0; i < tp.Moves.Count; i++)
        {
            playback.AdvanceTo(i, 0.37);
            playback.AdvanceTo(i, 1);
        }
        int different = 0;
        for (int j = 0; j < map.Ny; j++)
        {
            for (int i = 0; i < map.Nx; i++)
            {
                foreach (double z in new[] { 1.0, 10, 19 })
                    different += map.SolidAt(i, j, z) != playback.Current.SolidAt(i, j, z) ? 1 : 0;
            }
        }
        Assert.Equal(0, different);
    }
}
