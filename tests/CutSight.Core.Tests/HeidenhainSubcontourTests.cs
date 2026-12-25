using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Heidenhain SL cycles: contours from subprograms (cycle 14), cycles 20–25, in Klartext and ISO.</summary>
public class HeidenhainSubcontourTests
{
    private static readonly string[] Data = ["CYCL DEF 20 CONTOUR DATA ~", "Q1=-10 ~", "Q2=+1 ~", "Q3=+0 ~", "Q4=+0 ~", "Q5=+0 ~", "Q6=+2 ~", "Q7=+30 ~", "Q8=+0 ~", "Q9=+1"];

    private const string RoughOut = "CYCL DEF 22 ROUGH-OUT Q10=+5 Q11=100 Q12=500 Q18=0 Q19=0 Q208=0";

    private static string Rectangle(int label, int x0, int y0, int x1, int y1, bool pocket) => string.Join("\n",
        $"LBL {label}", $"L X{x0} Y{y0} {(pocket ? "RL" : "RR")}", $"L X{x1}", $"L Y{y1}", $"L X{x0}", $"L Y{y0}", "LBL 0");

    private static string Circle(int label, int x, int y, int r, bool pocket) => string.Join("\n",
        $"LBL {label}", $"L X{x + r} Y{y} {(pocket ? "RR" : "RL")}", $"CC X{x} Y{y}", $"C X{x + r} Y{y} DR-", "LBL 0");

    private static string Program(string labels, string[] data, string tool, string[] cycles, params string[] contours) => string.Join("\n",
    [
        "BEGIN PGM T MM", "BLK FORM 0.1 Z X+0 Y+0 Z-20", "BLK FORM 0.2 X+100 Y+80 Z+0", "CYCL DEF 14.0 CONTOUR", $"CYCL DEF 14.1 CONTOUR LABEL {labels}",
        .. data, $"TOOL CALL \"{tool} FL40 SO60\" Z S2000", "L Z+50 R0 FMAX M3", .. cycles, "L Z+60 R0 FMAX M30", .. contours, "END PGM T MM",
    ]);

    private static Toolpath Run(string program, bool clean = true)
    {
        var tp = Interpreter.Run(program);
        if (clean)
            Assert.DoesNotContain(tp.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
        return tp;
    }

    /// <summary>The height left at a point.</summary>
    private static Func<double, double, double> Cut(Toolpath tp)
    {
        var (map, collisions) = MaterialSimulation.RunAll(tp, StockBox.Automatic(tp)!, 500);
        Assert.Empty(collisions);
        return (x, y) => map[(int)(x / map.Cell), (int)(y / map.Cell)];
    }

    [Fact]
    public void A_pocket_with_an_island_is_roughed_out()
    {
        var tp = Run(Program("1/2", Data, "D8 MILL", [RoughOut, "CYCL CALL"], Rectangle(1, 10, 10, 90, 70, true), Circle(2, 50, 40, 12, false)));
        var z = Cut(tp);
        Assert.Equal(-10, z(20, 20), 6);
        Assert.Equal(-10, z(11, 40), 6);
        Assert.Equal(-10, z(36, 40), 6); // beside the island
        Assert.Equal(0, z(50, 40), 6); // the island
        Assert.Equal(0, z(9, 40), 6);
        Assert.Equal(0, z(10.3, 10.3), 6); // the tool leaves its radius in the corner
        // Never nearer to a wall than the radius, and never over the island below the surface.
        Assert.All(tp.Moves.Where(m => m.End.Z < 0 && !m.IsRapid), m =>
        {
            Assert.InRange(m.End.X, 14 - 1e-6, 86 + 1e-6);
            Assert.InRange(m.End.Y, 14 - 1e-6, 66 + 1e-6);
            Assert.True(Math.Sqrt(Math.Pow(m.End.X - 50, 2) + Math.Pow(m.End.Y - 40, 2)) > 16 - 1e-6);
        });
        Assert.Equal([-5, -10], tp.Moves.Where(m => m.End.Z < 0 && !m.IsRapid).Select(m => m.End.Z).Distinct().OrderDescending());
        Assert.Equal(60, tp.Moves[^1].End.Z, 6);
    }

    [Fact]
    public void Allowances_stay_until_the_floor_and_the_sides_are_finished()
    {
        string[] data = [.. Data.Select(l => l.Replace("Q3=+0", "Q3=+0.5").Replace("Q4=+0", "Q4=+1"))];
        string[] contours = [Rectangle(1, 10, 10, 90, 70, true)];
        var rough = Cut(Run(Program("1", data, "D8 MILL", [RoughOut, "CYCL CALL"], contours)));
        Assert.Equal(-9, rough(50, 40), 6);
        Assert.Equal(0, rough(10.2, 40), 6);
        string floor = "CYCL DEF 23 FLOOR FINISHING Q11=100 Q12=300 Q208=0", sides = "CYCL DEF 24 SIDE FINISHING Q9=+1 Q10=+10 Q11=100 Q12=300 Q14=+0";
        var floorDone = Cut(Run(Program("1", data, "D8 MILL", [RoughOut, "CYCL CALL", floor, "CYCL CALL"], contours)));
        Assert.Equal(-10, floorDone(50, 40), 6);
        Assert.Equal(0, floorDone(10.2, 40), 6);
        var done = Cut(Run(Program("1", data, "D8 MILL", [RoughOut, "CYCL CALL", floor, "CYCL CALL", sides, "CYCL CALL"], contours)));
        Assert.Equal(-10, done(10.2, 40), 6);
        Assert.Equal(-10, done(50, 69.7), 6);
        Assert.Equal(0, done(9.7, 40), 6);
    }

    [Theory]
    [InlineData("+1", MoveKind.ArcCounterClockwise)] // climb: round the inside of a pocket counter-clockwise
    [InlineData("-1", MoveKind.ArcClockwise)]
    public void Side_finishing_goes_on_and_off_the_wall_on_an_arc(string direction, MoveKind kind)
    {
        var tp = Run(Program("1", Data, "D10 MILL", [$"CYCL DEF 24 SIDE FINISHING Q9={direction} Q10=+10 Q11=100 Q12=300 Q14=+0.2", "CYCL CALL"], Circle(1, 50, 40, 25, true)));
        var milled = tp.Moves.Where(m => m.IsArc).ToList();
        Assert.All(milled, m => Assert.Equal(kind, m.Kind));
        Assert.Equal(5, ArcMath.Radii(milled[0]).Start, 6);
        Assert.Equal(5, ArcMath.Radii(milled[^1]).Start, 6);
        Assert.Equal(2 * Math.PI, milled.Skip(1).SkipLast(1).Sum(m => Math.Abs(ArcMath.Sweep(m))), 6);
        Assert.All(milled.Skip(1).SkipLast(1), m => Assert.Equal(19.8, ArcMath.Radii(m).Start, 6)); // Q14 stays on
    }

    [Fact]
    public void Overlapping_pockets_are_one_and_common_ground_is_what_is_left_when_the_first_starts_in_the_second()
    {
        string right = Circle(2, 60, 40, 20, true);
        // Starts at X20, outside the second.
        string left = string.Join("\n", "LBL 1", "L X20 Y40 RR", "CC X40 Y40", "C X20 Y40 DR-", "LBL 0");
        var both = Cut(Run(Program("1/2", Data, "D6 MILL", [RoughOut, "CYCL CALL"], left, right)));
        Assert.Equal(-10, both(24, 40), 6);
        Assert.Equal(-10, both(50, 40), 6);
        Assert.Equal(-10, both(76, 40), 6);
        // Starts at X60, in the middle of the second.
        var common = Cut(Run(Program("1/2", Data, "D6 MILL", [RoughOut, "CYCL CALL"], Circle(1, 40, 40, 20, true), right)));
        Assert.Equal(0, common(24, 40), 6);
        Assert.Equal(-10, common(50, 40), 6);
        Assert.Equal(0, common(76, 40), 6);
    }

    [Fact]
    public void A_stud_is_finished_from_outside_without_a_pocket()
    {
        var tp = Run(Program("1", Data, "D10 MILL", ["CYCL DEF 24 SIDE FINISHING Q9=+1 Q10=+5 Q11=100 Q12=300 Q14=+0", "CYCL CALL"], Rectangle(1, 30, 30, 70, 50, false)));
        var z = Cut(tp);
        Assert.Equal(0, z(50, 40), 6);
        Assert.Equal(0, z(30.3, 40), 6);
        Assert.Equal(-10, z(29.7, 40), 6);
        Assert.Equal(-10, z(50, 50.3), 6);
        var refused = Run(Program("1", Data, "D10 MILL", [RoughOut, "CYCL CALL"], Rectangle(1, 30, 30, 70, 50, false)), clean: false);
        Assert.Contains(refused.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("islands only"));
    }

    [Fact]
    public void Pilot_holes_are_where_the_rough_out_tool_goes_down()
    {
        string[] cycles =
        [
            "CYCL DEF 21 PILOT DRILLING Q10=+4 Q11=100 QS13=\"D8 MILL FL40 SO60\"", "CYCL CALL", "L Z+50 R0 FMAX",
            "TOOL CALL \"D8 MILL FL40 SO60\" Z S2000", RoughOut, "CYCL CALL",
        ];
        // The drill comes before the rough-out tool is known by its call: the control takes it from its tool table.
        var unknown = Run(Program("1", Data, "D9 DRILL", cycles, Rectangle(1, 10, 10, 90, 70, true)), clean: false);
        Assert.Contains(unknown.Diagnostics, d => d.Message.Contains("rough-out tool"));
        var tp = Interpreter.Run(Program("1", Data, "D9 DRILL", cycles, Rectangle(1, 10, 10, 90, 70, true)),
            new InterpreterOptions { Tools = new Dictionary<int, ToolDefinition> { [1000] = new(1000, ToolShape.Drill, 9), [1001] = new(1001, ToolShape.Flat, 8, FluteLength: 40) } });
        int drill = tp.Moves[0].Tool;
        var down = tp.Moves.Where(m => m.Tool == drill && !m.IsRapid && m.End.Z < 0).ToList();
        Assert.Equal([-4, -8, -10], down.Select(m => m.End.Z));
        var mill = tp.Moves.First(m => m.Tool != drill && m.End.Z < 0);
        Assert.Equal(0, PlanarDistance(mill.End, down[0].End), 6);
    }

    private static double PlanarDistance(Vec3 a, Vec3 b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    [Theory]
    [InlineData("RL", "+1", 24, 10)] // the tool above the contour, as it is written
    [InlineData("RR", "+1", 16, 90)] // below; climb milling goes the other way
    [InlineData("RL", "-1", 24, 90)]
    [InlineData("R0", "+1", 20, 10)]
    public void An_open_contour_is_followed_beside_it(string side, string climb, double y, double fromX)
    {
        string contour = string.Join("\n", "LBL 1", $"L X10 Y20 {side}", "L X90 Y20", "LBL 0");
        var tp = Run(Program("1", [], "D8 MILL",
            [$"CYCL DEF 25 CONTOUR TRAIN Q1=-6 Q3=+0 Q5=+0 Q7=+20 Q10=+3 Q11=100 Q12=500 Q15={climb}", "CYCL CALL"], contour));
        var cuts = tp.Moves.Where(m => !m.IsRapid && Math.Abs(m.End.X - m.Start.X) > 1).ToList();
        Assert.Equal([-3, -6], cuts.Select(m => m.End.Z));
        Assert.All(cuts, m => Assert.Equal((fromX, y, y), (m.Start.X, Math.Round(m.Start.Y, 6), Math.Round(m.End.Y, 6))));
    }

    [Fact]
    public void Q15_0_goes_to_and_fro_and_corners_are_rounded_or_cut_short()
    {
        string contour = string.Join("\n", "LBL 1", "L X10 Y20 RL", "L X50 Y20", "L X50 Y40", "L X80 Y40", "LBL 0");
        var tp = Run(Program("1", [], "D8 MILL",
            ["CYCL DEF 25 CONTOUR TRAIN Q1=-6 Q3=+0 Q5=+0 Q7=+20 Q10=+3 Q11=100 Q12=500 Q15=0", "CYCL CALL"], contour));
        var cuts = tp.Moves.Where(m => !m.IsRapid && m.Start.Z == m.End.Z).ToList();
        // To the inside corner at X46, up the wall, round the outside corner, along the top; the second depth backwards.
        Assert.Equal(8, cuts.Count);
        Assert.Equal((46, 24), (Math.Round(cuts[0].End.X, 6), Math.Round(cuts[0].End.Y, 6)));
        Assert.Equal(MoveKind.ArcClockwise, cuts[2].Kind);
        Assert.Equal(MoveKind.ArcCounterClockwise, cuts[5].Kind);
        Assert.Equal(0, Vec3.Distance(cuts[^1].End with { Z = 0 }, cuts[0].Start with { Z = 0 }), 6);
        Assert.Single(tp.Moves, m => m.IsRapid && m.Start.Z < 0 && m.End.Z > 0 && m.Line == cuts[0].Line); // up only at the end
    }

    [Fact]
    public void Iso_programs_have_the_same_cycles()
    {
        var tp = Run("""
            %T G71 *
            N10 G30 G17 X+0 Y+0 Z-20*
            N20 G31 G90 X+100 Y+80 Z+0*
            N30 G99 T1 L+0 R+4*
            N40 T1 G17 S2000*
            N50 G00 G40 G90 Z+50 M3*
            N60 G37 P01 1 P02 2*
            N70 G120 Q1=-10 Q2=1 Q3=+0 Q4=+0 Q5=+0 Q6=2 Q7=+30 Q8=0 Q9=+1*
            N80 G122 Q10=+10 Q11=100 Q12=500 Q18=0 Q19=0*
            N90 G79*
            N100 G00 Z+60 M2*
            N110 G98 L1*
            N120 G01 G42 X+10 Y+10*
            N130 Y+70*
            N140 X+90*
            N150 Y+10*
            N160 X+10*
            N170 G98 L0*
            N180 G98 L2*
            N190 I+50 J+40*
            N200 G01 G41 X+38 Y+40*
            N210 G02 X+38*
            N220 G98 L0*
            N99999999 %T G71 *
            """);
        var z = Cut(tp);
        Assert.Equal(-10, z(20, 20), 6);
        Assert.Equal(0, z(50, 40), 6);
        Assert.Equal(-10, z(36, 40), 6);
    }

    [Fact]
    public void A_datum_shift_and_a_mirror_move_the_contour_and_the_program_goes_on_as_before()
    {
        string pocket = Rectangle(1, 0, 0, 30, 20, true);
        var shifted = Run(Program("1", Data, "D8 MILL", ["CYCL DEF 7.0 DATUM SHIFT", "CYCL DEF 7.1 X+50", "CYCL DEF 7.2 Y+30", RoughOut, "CYCL CALL", "CYCL DEF 7.0 DATUM SHIFT", "CYCL DEF 7.1 X+0", "CYCL DEF 7.2 Y+0", "L X+5 Y+5 R0 FMAX"], pocket));
        var z = Cut(shifted);
        Assert.Equal(-10, z(65, 40), 6);
        Assert.Equal(0, z(45, 40), 6);
        Assert.Contains(shifted.Moves, m => m.End.X == 5 && m.End.Y == 5);
        // The shift in the subprogram does not outlive the cycle.
        var inside = Run(Program("1", Data, "D8 MILL", [RoughOut, "CYCL CALL", "L X+5 Y+5 R0 FMAX"],
            pocket.Replace("LBL 1", "LBL 1\nCYCL DEF 7.0 DATUM SHIFT\nCYCL DEF 7.1 X+50\nCYCL DEF 7.2 Y+30")));
        Assert.Equal(-10, Cut(inside)(65, 40), 6);
        Assert.Contains(inside.Moves, m => m.End.X == 5 && m.End.Y == 5);
        var mirrored = Run(Program("1", Data, "D8 MILL", ["CYCL DEF 7.0 DATUM SHIFT", "CYCL DEF 7.1 X+50", "CYCL DEF 7.2 Y+30", "CYCL DEF 8.0 MIRROR IMAGE", "CYCL DEF 8.1 X", RoughOut, "CYCL CALL"], pocket));
        Assert.Equal(-10, Cut(mirrored)(35, 40), 6);
        Assert.Equal(0, Cut(mirrored)(65, 40), 6);
    }

    [Fact]
    public void A_wide_overlap_leaves_nothing_in_the_middle()
    {
        string[] data = [.. Data.Select(l => l.Replace("Q2=+1", "Q2=+1.8"))];
        var z = Cut(Run(Program("1", data, "D10 MILL", [RoughOut, "CYCL CALL"], Circle(1, 50, 40, 24, true))));
        for (double x = 28; x < 72; x += 0.5)
            Assert.Equal(-10, z(x, 40), 6);
    }

    [Fact]
    public void Q19_goes_down_along_the_first_path_and_Q8_rounds_inside_corners()
    {
        string[] data = [.. Data.Select(l => l.Replace("Q8=+0", "Q8=+3"))];
        var tp = Run(Program("1", data, "D8 MILL", [RoughOut.Replace("Q19=0", "Q19=200"), "CYCL CALL"], Rectangle(1, 10, 10, 90, 70, true)));
        Cut(tp);
        Assert.DoesNotContain(tp.Moves, m => !m.IsRapid && m.End.Z is not (0 or -5) && PlanarDistance(m.Start, m.End) < 1e-6);
        var corners = tp.Moves.Where(m => m.IsArc).ToList();
        Assert.Equal(8, corners.Count); // four a depth
        Assert.All(corners, m => Assert.Equal(3, ArcMath.Radii(m).Start, 6));
    }

    [Theory]
    [InlineData("1/7", "LBL 7")] // no such subprogram
    [InlineData("2", "both coordinates")] // its first block has X only
    [InlineData("3", "does not fit")]
    public void A_contour_that_cannot_be_read_is_an_error(string labels, string says)
    {
        var tp = Run(Program(labels, Data, "D8 MILL", [RoughOut, "CYCL CALL", "L X+5 Y+5 R0 FMAX"], Rectangle(1, 10, 10, 90, 70, true),
            "LBL 2\nL X10 RL\nL X20\nL Y30\nL X10 Y10\nLBL 0", Rectangle(3, 10, 10, 17, 70, true)), clean: false);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains(says));
        Assert.DoesNotContain(tp.Moves, m => m.End.Z < 0 || m.End.X > 1000);
        Assert.Contains(tp.Moves, m => m.End.X == 5 && m.End.Y == 5);
    }

    [Fact]
    public void Without_a_contour_or_an_end_of_the_subprogram_nothing_is_machined()
    {
        var none = Run(string.Join("\n", ["BEGIN PGM T MM", .. Data, "TOOL CALL \"D8 MILL\" Z S2000", RoughOut, "CYCL CALL", "END PGM T MM"]), clean: false);
        Assert.Contains(none.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("cycle 14"));
        var open = Run(Program("1", Data, "D8 MILL", [RoughOut, "CYCL CALL"], Rectangle(1, 10, 10, 90, 70, true).Replace("LBL 0", "")), clean: false);
        Assert.Contains(open.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("does not come back"));
        Assert.DoesNotContain(open.Moves, m => m.End.Z < 0 || m.End.X > 1000);
    }

    [Fact]
    public void A_contour_that_turns_back_on_itself_does_not_let_the_tool_out()
    {
        // The rounding runs into a wall that comes back over it: a sharp cusp of the pocket with nothing beyond.
        var tp = Run(Program("1", Data, "D8 MILL", [RoughOut, "CYCL CALL"],
            "LBL 1\nL X+90 Y+40 RR\nL Y+10\nL X+40\nL Y+70\nRND R10\nL X+90\nL X+10\nL Y+40\nL X+90\nLBL 0"));
        Assert.Contains(tp.Moves, m => m.End.Z == -10);
        Assert.All(tp.Moves.Where(m => m.End.Z < 0), m => Assert.True(m.End.X is > 13.99 and < 86.01 && m.End.Y is > 13.99 and < 66.01, $"{m.End}"));
    }
}
