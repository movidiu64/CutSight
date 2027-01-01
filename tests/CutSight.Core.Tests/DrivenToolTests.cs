using CutSight.Core.Export;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machines;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using Xunit;

namespace CutSight.Core.Tests;

/// <summary>Driven tools of a lathe, with C and Y: the path lies on the part, which stands still while the tool goes round it. The geometry is invented.</summary>
public class DrivenToolTests
{
    private static Toolpath Run(string program, Dialect? dialect = null) => Interpreter.Run(program, new InterpreterOptions { Dialect = dialect ?? Dialect.FanucLathe });

    private static void NoErrors(Toolpath path) =>
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);

    private static void Tells(Toolpath path, DiagnosticSeverity severity, string text) =>
        Assert.Contains(path.Diagnostics, d => d.Severity == severity && d.Message.Contains(text, StringComparison.Ordinal));

    private static void At(double x, double y, double z, Vec3 p) => Assert.True(Vec3.Distance(new Vec3(x, y, z), p) < 1e-6, $"{p} instead of {new Vec3(x, y, z)}");

    /// <summary>The deepest points of the feed moves, one for each hole.</summary>
    private static List<Vec3> Holes(Toolpath path) =>
        [.. path.Moves.Where((m, i) => m.Kind == MoveKind.Linear && (i + 1 == path.Moves.Count || path.Moves[i + 1].IsRapid)).Select(m => m.End)];

    [Fact]
    public void Holes_in_the_face_go_round_with_C()
    {
        var path = Run("(CUTSIGHT T5 D6 DRILL)\nT0505\nG98 G97 S1500\nG0 X30. Z5. C0\nG83 Z-12. R-3. F120\nC90.\nC180.\nH45.\nG80\nG0 Z50.\n");
        NoErrors(path);
        var holes = Holes(path);
        Assert.Equal(4, holes.Count);
        At(15, 0, -12, holes[0]);
        At(0, 15, -12, holes[1]);
        At(-15, 0, -12, holes[2]);
        double d = 15 / Math.Sqrt(2);
        At(-d, -d, -12, holes[3]);
        Assert.All(path.Moves.Where(m => !m.IsRapid), m => Assert.True(m.Driven is { Radial: false } && m.Frame is null));
        // On the way from one hole to the next the tool stays outside the part.
        Assert.All(path.Moves.Where(m => m.IsRapid && Math.Abs(m.Start.Y - m.End.Y) > 1e-6), m => Assert.True(m.Start.Z >= 2 && m.End.Z >= 2));
    }

    [Fact]
    public void Holes_in_the_side_stand_across_the_axis()
    {
        var path = Run("(CUTSIGHT T7 D5 DRILL)\nT0707\nG98 G97 S1500\nG0 X54. Z-20. C0\nG87 X30. R-1. F100\nC120.\nZ-30.\nG80\n");
        NoErrors(path);
        var cuts = path.Moves.Where(m => m.Kind == MoveKind.Linear).ToList();
        Assert.Equal(3, cuts.Count);
        At(26, 0, -20, cuts[0].Start);
        At(15, 0, -20, cuts[0].End);
        At(15 * Math.Cos(2 * Math.PI / 3), 15 * Math.Sin(2 * Math.PI / 3), -20, cuts[1].End);
        At(15 * Math.Cos(2 * Math.PI / 3), 15 * Math.Sin(2 * Math.PI / 3), -30, cuts[2].End);
        Assert.All(cuts, c => Assert.True(c.Driven!.Radial));
        At(1, 0, 0, cuts[0].Frame!.Z);
        At(Math.Cos(2 * Math.PI / 3), Math.Sin(2 * Math.PI / 3), 0, cuts[1].Frame!.Z);
    }

    [Fact]
    public void K_repeats_with_H_make_a_circle_of_holes()
    {
        var path = Run("(CUTSIGHT T5 D6 DRILL)\nT0505\nG98 G97 S1500\nG0 X30. Z5. C0\nG83 Z-12. H60. K6 F120\nG80\n");
        NoErrors(path);
        Assert.Equal([60, 120, 180, 240, 300, 360], Holes(path).Select(h => Math.Round((Math.Atan2(h.Y, h.X) * 180 / Math.PI + 359.999) % 360 + 0.001, 3)));
    }

    [Fact]
    public void The_face_is_milled_with_G12_1_as_on_a_mill()
    {
        // A square of 20 with rounds of 4, X as a radius: the only way the quarters come out right.
        const string shape = "G1 X10. F200\nC6.\nG3 X6. C10. R4.\nG1 X-6.\nG3 X-10. C6. I0 J-4.\nG1 C-6.\nG3 X-6. C-10. I4. J0\nG1 X6.\nG3 X10. C-6. R4.\nG1 C0\n";
        var path = Run("(CUTSIGHT T9 D8)\nT0909\nG98 G97 S2000\nG0 X60. C0 Z5.\nG1 Z-3. F500\nG12.1\n" + shape + "X30.\nG13.1\nG0 Z20.\n");
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Tells(path, DiagnosticSeverity.Info, "X is read as a radius");
        var arcs = path.Moves.Where(m => m.IsArc).ToList();
        Assert.Equal(4, arcs.Count);
        Assert.All(arcs, a => Assert.Equal(4 * Math.PI / 2, a.Length, 6));
        At(6, 10, -3, arcs[0].End);
        At(-10, 6, -3, arcs[1].End);
        Assert.Equal(Plane.XY, arcs[0].Plane);

        // The same with X as a diameter.
        string doubled = System.Text.RegularExpressions.Regex.Replace(shape, @"X(-?\d+)\.", m => $"X{2 * int.Parse(m.Groups[1].Value)}.");
        var other = Run("(CUTSIGHT T9 D8)\nT0909\nG98 G97 S2000\nG0 X60. C0 Z5.\nG1 Z-3. F500\nG12.1\n" + doubled + "X60.\nG13.1\nG0 Z20.\n");
        Tells(other, DiagnosticSeverity.Info, "X is read as a diameter");
        Assert.Equal(path.Moves.Select(m => m.End), other.Moves.Select(m => m.End));
    }

    [Fact]
    public void Without_arcs_the_face_asks_how_X_is_written()
    {
        const string program = "T0909\nG98 G97 S2000\nG0 X60. C0 Z5.\nG12.1\nG1 X20. F200\nC8.\nG13.1\n";
        var path = Run("(CUTSIGHT T9 D8)\n" + program);
        Tells(path, DiagnosticSeverity.Warning, "CUTSIGHT POLAR DIAMETER");
        At(20, 8, 5, path.Moves[^1].End);
        path = Run("(CUTSIGHT T9 D8)\n(CUTSIGHT POLAR DIAMETER)\n" + program);
        NoErrors(path);
        At(10, 8, 5, path.Moves[^1].End);
    }

    [Fact]
    public void G42_on_the_face_keeps_the_cutter_off_the_shape()
    {
        var path = Run("(CUTSIGHT T9 D8)\n(CUTSIGHT POLAR RADIUS)\nT0909\nG98 G97 S2000\nG0 X60. C0 Z5.\nG12.1\nG41 G1 X10. F200\nC10.\nX-10.\nC-10.\nX10.\nC0\nG40 X30.\nG13.1\n");
        NoErrors(path);
        // The left of a path that goes round counter-clockwise is its inside.
        Assert.Contains(path.Moves, m => Vec3.Distance(m.End, new Vec3(6, 6, 5)) < 1e-6);
        path = Run("(CUTSIGHT T9 D8)\n(CUTSIGHT POLAR RADIUS)\nT0909\nG98 G97 S2000\nG0 X60. C0 Z5.\nG12.1\nG42 G1 X10. F200\nC10.\nX-10.\nC-10.\nX10.\nC0\nG40 X30.\nG13.1\n");
        NoErrors(path);
        Assert.Contains(path.Moves, m => Vec3.Distance(m.End, new Vec3(14, 10, 5)) < 1e-6);
        Assert.Contains(path.Moves, m => m.IsArc && Math.Abs(m.Length - 2 * Math.PI) < 1e-6);
    }

    [Fact]
    public void A_groove_round_the_side_is_programmed_flat_with_G07_1()
    {
        // On a cylinder of radius 180 / pi a degree is a millimetre.
        string r = (180 / Math.PI).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
        var path = Run($"(CUTSIGHT T3 D4)\nT0303\nG98 G97 S2000\nG0 X120. Z-10. C0\nG1 G18 W0 H0 F500\nG7.1 C{r}\nG1 X110. F100\nZ-20. C30.\nG3 Z-40. C50. R20.\nG1 C90.\nX120.\nG7.1 C0\nG0 X200.\n");
        NoErrors(path);
        double Around(Vec3 p) => Math.Atan2(p.Y, p.X) * 180 / Math.PI;
        var arc = path.Moves.Where(m => m.Line == 8).ToList();
        Assert.True(arc.Count > 4);
        Assert.All(arc, m => Assert.True(Math.Abs(Math.Sqrt(m.End.X * m.End.X + m.End.Y * m.End.Y) - 55) < 1e-6 && m.Driven!.Radial));
        // Seen with Z first and C second G03 goes counter-clockwise: about Z-40 C30.
        Assert.All(arc, m => Assert.Equal(20, Math.Sqrt(Math.Pow(m.End.Z + 40, 2) + Math.Pow(Around(m.End) - 30, 2)), 2));
        Assert.Equal(90, Around(path.Moves[^1].End), 6);
        Assert.Equal(100, path.Moves[^1].End.X * 0 + Math.Sqrt(path.Moves[^1].End.X * path.Moves[^1].End.X + path.Moves[^1].End.Y * path.Moves[^1].End.Y), 6);
        // F is the speed on the cylinder that the program is written on.
        Assert.Equal(40 / 100.0, path.Moves.Where(m => m.Line == 9).Sum(m => m.Length / m.Feed), 3);
    }

    [Fact]
    public void Turning_the_part_at_feed_takes_degrees_per_minute()
    {
        var path = Run("(CUTSIGHT T3 D4 RADIAL)\nT0303\nG98 G97 S2000\nG0 X52. Z-10. C0\nG1 X46. F100\nC180. F360\nG0 X60.\n");
        NoErrors(path);
        var round = path.Moves.Where(m => m.Line == 5).ToList();
        Assert.Equal(0.5, round.Sum(m => m.Length / m.Feed), 6);
        Assert.True(Math.Abs(Math.PI * 23 - round.Sum(m => m.Length)) < 0.05);
        At(-23, 0, -10, round[^1].End);
    }

    [Fact]
    public void A_flat_is_milled_with_Y()
    {
        var path = Run("(CUTSIGHT T3 D10)\nT0303\nG98 G97 S2000\nG0 X60. Z-10. C90. Y-30.\nG19\nG1 X40. F200\nY30.\nG0 X60.\nY0\n");
        NoErrors(path);
        var cut = path.Moves.Single(m => m.Line == 6);
        At(30, 20, -10, cut.Start);
        At(-30, 20, -10, cut.End);
        Assert.True(cut.Driven!.Radial);
    }

    [Fact]
    public void An_insert_after_C_turns_as_before()
    {
        var path = Run("(CUTSIGHT T1 CNMG120408)\nT0101\nG99 G97 S800 M3\nG28 H0\nG0 C0\nG0 X42. Z2.\nG1 X40. C1. F0.2\nZ-20.\n");
        Assert.All(path.Moves, m => Assert.True(m.Driven is null && m.Start.Y == 0 && m.End.Y == 0));
        var plain = Run("(CUTSIGHT T1 CNMG120408)\nT0101\nG99 G97 S800 M3\nG28 U0 W0\nG0 X42. Z2.\nG1 X40. C1. F0.2\nZ-20.\n");
        Assert.Equal(plain.Moves.Select(m => m.End), path.Moves.Select(m => m.End));
    }

    [Fact]
    public void A_driven_tool_that_nothing_describes_is_assumed_and_told()
    {
        var path = Run("T0505\nG98 G97 S1500\nG0 X30. Z5. C0\nG83 Z-12. F120\nC90.\nG80\n");
        Tells(path, DiagnosticSeverity.Warning, "T05 is a driven tool");
        Assert.Equal(ToolShape.Drill, path.Tools[5].Shape);
        path = Run("(CUTSIGHT T3 D4)\nT0303\nG98 G97 S2000\nG0 X52. Z-10. C0\nG1 X46. F100\nC180. F360\nG0 X60.\n");
        Tells(path, DiagnosticSeverity.Info, "RADIAL or AXIAL");
        Assert.All(path.Moves.Skip(1), m => Assert.True(m.Driven!.Radial));
    }

    [Fact]
    public void Haas_keeps_the_pecks_for_the_next_holes_and_Fanuc_does_not()
    {
        const string program = "(CUTSIGHT T8 D5 DRILL AXIAL)\nT0808\nG98 G97 S2000\nG0 X40. Z5. C0.\nG83 Z-12. R2. Q5. F120.\nC90.\nG80\nG0 Z20.\n";
        int Feeds(Toolpath path) => path.Moves.Count(m => m.Line == 5 && m.Kind == MoveKind.Linear);
        Assert.Equal(3, Feeds(Run(program, Dialect.HaasLathe)));
        Assert.Equal(1, Feeds(Run(program.Replace("R2.", "R-3.").Replace("Q5.", "Q5000"))));
    }

    [Fact]
    public void The_list_of_moves_says_how_the_tool_stands_and_where_C_is()
    {
        var path = Run("(CUTSIGHT T7 D6 RADIAL)\nT0707\nG98 G97 S1500\nG0 X60. Z-20. C90.\nG1 X40. F100\nG0 X60.\n");
        Assert.Contains("driven radial C90", MoveList.Text(path.ProgrammedMoves[1]));
        using var text = new StringWriter();
        MoveList.WriteCsv(text, path);
        var rows = text.ToString().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.EndsWith("driven,c0,c1", rows[0]);
        Assert.EndsWith("radial,90,90", rows[2]);
        Assert.All(rows, r => Assert.Equal(rows[0].Split(',').Length, r.Split(',').Length));
    }

    [Fact]
    public void The_travels_are_those_of_the_slides_not_of_the_drawn_path()
    {
        // Round the part the tool is drawn from -30 to 30 in Y; the machine only turns C, and Y goes to 12.
        var machine = new MachineProfile { Name = "X", Lathe = true, X = new AxisTravel(200), Y = new AxisTravel(20), Z = new AxisTravel(400) };
        const string program = "(CUTSIGHT T7 D6 RADIAL)\nT0707\nG98 G97 S1500\nG0 X60. Z-20. C90.\nG1 X40. F100\nG0 X60.\nC270.\nG1 X40. F100\nG0 X60.\nY12.\n";
        MachineFit Fit(string text) => MachineCheck.Find(Interpreter.Run(text, new InterpreterOptions { Dialect = Dialect.FanucLathe, TurningMachine = machine }))!;
        var use = Fit(program);
        Assert.False(use.Tilted);
        Assert.Equal(12, use.Axes.Single(a => a.Axis == 'Y').Needs, 6);
        Assert.Equal(10, use.Axes.Single(a => a.Axis == 'X').Needs, 6);
        Assert.Contains(Fit(program.Replace("Y12.", "Y32.")).Travel, m => m.Text.English.StartsWith("Y needs"));
    }

    [Fact]
    public void A_driven_tool_is_checked_against_the_chuck()
    {
        var fixture = SimpleFixture.None with { Chuck = new Chuck(160, -40, 20, 60) };
        var bar = StockBox.Cylinder(0, 0, 50, -80, 0);
        FixtureRun Check(string z) => LatheFixtureCheck.Run(Run($"(CUTSIGHT T7 D10 SO30 RADIAL)\nT0707\nG98 G97 S1500\nG0 X60. Z{z} C120.\nG1 X44. F100\nG0 X60.\n"), fixture, bar);
        Assert.Empty(Check("-20.").Hits); // its holder is wide, but 30 out
        Assert.Contains(Check("-37.").Hits, h => h.Part == ToolPart.Cutter && Math.Abs(h.Depth - 2) < 0.01); // half of it is over the jaws
    }

    [Fact]
    public void The_bar_is_worked_out_from_the_turning_alone()
    {
        const string turning = "(CUTSIGHT T1 CNMG120408)\nT0101\nG99 G97 S800 M3\nG0 X54. Z2.\nG1 X46. F0.2\nZ-40.\nG0 X54.\nZ20.\n";
        var one = TurnedStock.Automatic(Run(turning))!;
        var both = TurnedStock.Automatic(Run(turning + "(CUTSIGHT T7 D6 RADIAL)\nT0707\nG98 G97 S1500\nG0 X80. Z-20. C90.\nG1 X40. F100\nG0 X80.\n"))!;
        Assert.Equal((one.Diameter, one.Max.Z, one.Min.Z), (both.Diameter, both.Max.Z, both.Min.Z));
    }

    [Fact]
    public void Haas_mills_the_face_with_G112_in_radius_values()
    {
        var path = Run("(CUTSIGHT T1 D10)\nT101\nG00 G18 G40 G80 G97 G99\nG17\nG98\nP1500 M133\nG0 G54 X60. C0. Z3.\nG112\nG0 X-20. Y12.\nG1 Z0 F250.\nX11.\nG2 X12. Y11. R1.\nG1 Y-11.\nG0 Z3.\nG113\nM135\nG18\nG0 G53 X0\n", Dialect.HaasLathe);
        NoErrors(path);
        var arc = path.Moves.Single(m => m.IsArc);
        At(12, 11, 0, arc.End);
        At(11, 11, 0, arc.Center);
        Assert.Equal(1500, arc.SpindleSpeed);
        Assert.False(arc.Driven!.Radial);
    }

    [Fact]
    public void Haas_wraps_a_slot_round_a_cylinder_with_G107()
    {
        var path = Run("(CUTSIGHT T17 D6)\nT1717\nM133 P500\nG0 X104. Z20.\nZ-60.\nG98\nM15\nG107 Y0 C0 Q100.\nG1 X96. F400.\nG41 Y-25.\nZ-90.\nG3 Z-100. Y-15. J10.\nG1 Y15.\nG40 Y0\nG0 X104.\nG107\nZ20.\n", Dialect.HaasLathe);
        NoErrors(path);
        var round = path.Moves.Where(m => m.Line == 12).ToList();
        Assert.All(round, m => Assert.True(Math.Abs(Math.Sqrt(m.End.X * m.End.X + m.End.Y * m.End.Y) - 48) < 1e-6));
        Assert.Equal(-97, round[^1].End.Z, 6); // the cutter is on the left of the path, inside the slot
        Assert.Equal(15.0 / 50, Math.Atan2(round[^1].End.Y, round[^1].End.X), 6);
    }

    [Fact]
    public void Haas_drills_and_taps_the_side_and_the_face_with_driven_tools()
    {
        var path = Run("(CUTSIGHT T1 D6 DRILL)\nT101\nG98\nG0 G54 X125. Z-20.\nP1500 M133\nG241 X52. Y3. Z-33. C35. R100. F500.\nX46. Y-6. Z-22. C-75.\nG0 Z25.\nM135\n", Dialect.HaasLathe);
        NoErrors(path);
        var cuts = path.Moves.Where(m => m.Kind == MoveKind.Linear).ToList();
        Assert.Equal(2, cuts.Count);
        static Vec3 On(double x, double y, double z, double c) => Lathe.Turned(new Vec3(x, y, z), c);
        Assert.True(Vec3.Distance(On(50, 3, -33, 35), cuts[0].Start) < 1e-6);
        Assert.True(Vec3.Distance(On(26, 3, -33, 35), cuts[0].End) < 1e-6);
        Assert.True(Vec3.Distance(On(23, -6, -22, -75), cuts[1].End) < 1e-6);

        path = Run("(CUTSIGHT T1 D6)\nT101\nG18 G99\nG0 G54 X38. C0. Z12.\nS500\nG95 C45. Z-12. R12. F1.\nC135.\nG0 G53 X0\n", Dialect.HaasLathe);
        NoErrors(path);
        cuts = path.Moves.Where(m => m.Kind == MoveKind.Linear && m.End.Z < 0).ToList();
        Assert.True(Vec3.Distance(On(19, 0, -12, 135), cuts[1].End) < 1e-6);
        Assert.Equal(500, cuts[0].Feed, 6);
    }

    [Fact]
    public void The_end_of_a_cylinder_may_have_a_block_number()
    {
        const string program = "G21 G18 G40 G99\nT404\nG0 X70. Z-20. C0.\nM133 P2400\nG107 C0. Q32.\nG98 G1 X58. F120.\nG1 Z-28. Y12. F240.\nN5 G107\nG0 X80.\nM30\n";
        Assert.DoesNotContain(Interpreter.Run(program, new InterpreterOptions { Dialect = Dialect.HaasLathe }).Diagnostics, d => d.Message.Contains("G107 needs R"));
        Assert.Contains(Interpreter.Run(program.Replace("N5 G107", "N5 G107 C0."), new InterpreterOptions { Dialect = Dialect.HaasLathe }).Diagnostics, d => d.Message.Contains("G107 needs R"));
    }
}
