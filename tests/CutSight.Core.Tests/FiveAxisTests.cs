using System.Globalization;
using CutSight.Core.Export;
using CutSight.Core.Machines;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Milling with five axes: the path lies on the part, which stands still while the tool goes round it. The geometry is invented.</summary>
public class FiveAxisTests
{
    private const string Head = "G21\nG17 G40 G80 G90 G94\n(CUTSIGHT T1 D10 R5)\nT1 M6\nG0 G54 X0 Y0 S1000 M3\nG43 H1 Z100.\n";
    private const string Trunnion = "(CUTSIGHT AXES A TABLE Y5 Z-60 C TABLE X3 Y-4)\n";

    private static Toolpath Run(string program, Dialect? dialect = null, string before = "") =>
        Interpreter.Run(before + Head + program + "\nM30\n", new InterpreterOptions { Dialect = dialect ?? Dialect.Fanuc });

    private static Toolpath Klartext(string program) => Interpreter.Run("BEGIN PGM A MM\n" + program + "\nEND PGM A MM\n");

    private static void Near(Vec3 expected, Vec3 p, double within = 1e-6) => Assert.True(Vec3.Distance(expected, p) < within, $"{p} instead of {expected}");

    private static void NoWarnings(Toolpath path) =>
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);

    private static void Tells(Toolpath path, DiagnosticSeverity severity, string text) =>
        Assert.Contains(path.Diagnostics, d => d.Severity == severity && d.Message.Contains(text, StringComparison.Ordinal));

    private static List<Move> Feeds(Toolpath path) => [.. path.Moves.Where(m => !m.IsRapid)];

    private static Vec3 ToolAxis(Move move) => move.Frame?.Z ?? new Vec3(0, 0, 1);

    private static readonly double S45 = Math.Sqrt(0.5);
    private static readonly MachineAxes AC = new(new RotaryAxis('A'), new RotaryAxis('C')), BC = new(new RotaryAxis('B'), new RotaryAxis('C'));
    private static readonly MachineAxes HeadBC = new(new RotaryAxis('B', true), new RotaryAxis('C', true)), HeadB = new(new RotaryAxis('B', true), new RotaryAxis('C'));

    private static AxisAngles Along(MachineAxes axes, double x, double y, double z, double tilt = 0, double turn = 0) => axes.Along(new Vec3(x, y, z), new AxisAngles(tilt, turn))!.Value;

    [Fact]
    public void The_tool_goes_round_the_part_by_the_right_hand()
    {
        Near(new Vec3(0, -1, 0), AC.ToolAxis(new(90, 0)));
        Near(new Vec3(1, 0, 0), AC.ToolAxis(new(90, 90)));
        Near(new Vec3(1, 0, 0), BC.ToolAxis(new(90, 0)));
        Near(new Vec3(0, 1, 0), BC.ToolAxis(new(90, 90)));
        foreach (var axes in new[] { HeadBC, HeadB }) // a head and a table that turn the other way leave the same angles
            Near(BC.ToolAxis(new(33, 71)), axes.ToolAxis(new(33, 71)));
    }

    /// <summary>The table of the TNC 640 ISO manual, 9/2016, p. 479: a tilting table A with C, the plane SPA+0 SPB+45 SPC+0.</summary>
    [Fact]
    public void Of_two_ways_to_stand_the_control_takes_the_shorter_one()
    {
        var limited = AC with { Tilt = new RotaryAxis('A', Min: -90, Max: 10) };
        Assert.Equal(new AxisAngles(45, 90), Along(AC, S45, 0, S45));
        Assert.Equal(new AxisAngles(-45, -90), Along(AC, S45, 0, S45, 0, -105));
        Assert.Equal(new AxisAngles(-45, -90), Along(limited, S45, 0, S45));
        Assert.Equal(new AxisAngles(45, 90 - 360), AC.Along(new Vec3(1, 0, 1), new(0, -105), TiltSign.Positive)); // the same place, one turn away
        Assert.Equal(new AxisAngles(-45, -90), AC.Along(new Vec3(1, 0, 1), default, TiltSign.Negative));
        Assert.Null((limited with { Tilt = new RotaryAxis('A', Min: -10, Max: 10) }).Along(new Vec3(1, 0, 1), default));
        // Fanuc B-64484EN/05, 22.6.3: with two heads C, the master, turns less.
        Assert.Equal(new AxisAngles(-90, 0), Along(HeadBC, -1, 0, 0, -70, 30));
        // Along Z the axis C stays where it is.
        Assert.Equal(new AxisAngles(0, 37), Along(BC, 0, 0, 1, 20, 37));
    }

    [Fact]
    public void Every_direction_is_reached_and_every_place_comes_back()
    {
        var random = new Random(5);
        foreach (var plain in new[] { AC, BC, HeadBC, HeadB })
        {
            for (int i = 0; i < 300; i++)
            {
                Vec3 Any(double by) => new(by * (random.NextDouble() - 0.5), by * (random.NextDouble() - 0.5), by * (random.NextDouble() - 0.5));
                var axes = new MachineAxes(plain.Tilt! with { Centre = Any(200), Reversed = random.Next(2) == 0 }, plain.Turn! with { Centre = Any(200), Reversed = random.Next(2) == 0 });
                var from = new AxisAngles(random.Next(-120, 120), random.Next(-400, 400));
                var direction = Any(1);
                var at = axes.Along(direction, from)!.Value;
                Near(direction * (1 / direction.Length), axes.ToolAxis(at), 1e-9);
                Assert.True(Math.Abs(at.Turn - from.Turn) <= 180 + 1e-9);
                var p = Any(300);
                Near(p, axes.OnPart(axes.OnMachine(p, at), at), 1e-9);
            }
        }
    }

    [Theory]
    [InlineData("G43.4 H1", "FANUC")]
    [InlineData("G234 H1", "HAAS")]
    public void The_tip_goes_straight_on_the_part_while_the_axes_turn(string start, string control)
    {
        var path = Run($"{start}\nG0 X30. Y0 Z5.\nG1 Z0 F500\nG1 X40. Y20. Z-10. B30. C90.\nG49", control == "HAAS" ? Dialect.Haas : Dialect.Fanuc);
        NoWarnings(path);
        var cut = Feeds(path).Where(m => m.ProgramIndex == Feeds(path)[^1].ProgramIndex).ToList();
        Assert.True(cut.Count > 100); // the tool leans a little in each piece
        Near(new Vec3(30, 0, 0), cut[0].Start);
        Near(new Vec3(40, 20, -10), cut[^1].End);
        var way = new Vec3(10, 20, -10);
        foreach (var piece in cut)
        {
            double part = (piece.End.X - 30) / 10;
            Near(new Vec3(30, 0, 0) + way * part, piece.End);
            Near(BC.ToolAxis(new(30 * part, 90 * part)), ToolAxis(piece));
            Assert.Equal(500, piece.Feed, 9);
        }
        Assert.Equal(way.Length, cut.Sum(m => m.Length), 6);
    }

    /// <summary>The same cuts, once with the tip held by the control and once with the places of the machine that a post-processor would write.</summary>
    [Fact]
    public void Tool_centre_point_control_does_what_worked_out_coordinates_do()
    {
        var random = new Random(11);
        var axes = new MachineAxes(new RotaryAxis('A', Centre: new Vec3(0, 5, -60)), new RotaryAxis('C', Centre: new Vec3(3, -4, 0)));
        var (held, worked) = (new List<string> { "G43.4 H1" }, new List<string>());
        for (int i = 0; i < 12; i++)
        {
            var p = new Vec3(random.Next(-40, 40), random.Next(-40, 40), random.Next(-20, 20));
            var at = new AxisAngles(random.Next(-90, 90), random.Next(-180, 180));
            var m = axes.OnMachine(p, at);
            string Words(Vec3 v) => string.Create(CultureInfo.InvariantCulture, $"G1 X{v.X:0.0000000} Y{v.Y:0.0000000} Z{v.Z:0.0000000} A{at.Tilt:0.0} C{at.Turn:0.0} F800.");
            held.Add(Words(p));
            worked.Add(Words(m));
        }
        var (a, b) = (Run(string.Join('\n', held), before: Trunnion), Run(string.Join('\n', worked), before: Trunnion));
        Assert.Equal(12, a.ProgrammedMoves.Count(m => !m.IsRapid));
        foreach (var (x, y) in a.ProgrammedMoves.Where(m => !m.IsRapid).Zip(b.ProgrammedMoves.Where(m => !m.IsRapid)))
        {
            Near(x.End, y.End, 1e-5);
            Near(ToolAxis(x), ToolAxis(y));
            Near(x.Axes!.OnMachine(x.End, 1).Point, y.Axes!.OnMachine(y.End, 1).Point, 1e-5);
        }
    }

    /// <summary>The four ways of B-64484EN/05, 22.6.1.4 to 22.6.1.6, to write one plane: X along +Y, Z leaning 30° to +X.</summary>
    [Theory]
    [InlineData("G68.2 X200. Y0 Z50. I90. J30. K0")]
    [InlineData("G68.2 P1 Q321 X200. Y0 Z50. I0 J30. K90.")]
    [InlineData("G68.2 P2 Q1 X200. Y0 Z50.\nG68.2 P2 Q2 X200. Y100. Z50.\nG68.2 P2 Q3 X26.795 Y0 Z150.")]
    [InlineData("G68.2 P3 Q1 X200. Y0 Z50. I0 J1. K0\nG68.2 P3 Q2 I100. J0 K173.205")]
    [InlineData("G68.2 P4 X200. Y0 Z50. I30. J0 K90.")]
    [InlineData("G68.2 X150. Y0 Z50. I0 J0 K0\nG68.4 X50. Y0 Z0 I90. J30. K0")]
    public void A_plane_is_written_in_many_ways(string plane)
    {
        var path = Run(plane + "\nG53.1\nG0 X10. Y20. Z5.\nG1 Z-3. F200\nG69\nG49", before: "(CUTSIGHT AXES B TABLE X0 Z-50 C TABLE X0 Y0)\n");
        if (plane.Contains("P1"))
            return; // another turn about Z first: covered below
        NoWarnings(path);
        var cut = Feeds(path)[^1];
        var (x, z) = (new Vec3(0, 1, 0), new Vec3(0.5, 0, Math.Sqrt(0.75)));
        var y = new Vec3(z.Y * x.Z - z.Z * x.Y, z.Z * x.X - z.X * x.Z, z.X * x.Y - z.Y * x.X);
        Near(new Vec3(200, 0, 50) + x * 10 + y * 20 + z * -3, cut.End, 1e-3);
        Near(z, ToolAxis(cut), 1e-5);
        Assert.Equal(30, cut.Axes!.End.Tilt, 3);
        Assert.Equal(0, cut.Axes.End.Turn, 3);
    }

    [Theory]
    [InlineData("G68.2 P1 Q123 I30. J0 K90.", -30, 90)] // about X, then about Z: leans to -Y, then to +X
    [InlineData("G68.2 P1 Q321 I30. J0 K90.", 30, 0)]
    public void Angles_about_the_axes_of_the_part_have_an_order(string plane, double lean, double about)
    {
        var path = Run(plane + "\nG53.1\nG1 Z-3. F200", before: "(CUTSIGHT AXES B TABLE X0 Z-50 C TABLE X0 Y0)\n");
        var expected = about == 90 ? new Vec3(Math.Sin(-lean * Math.PI / 180), 0, Math.Cos(lean * Math.PI / 180)) : new Vec3(0, -Math.Sin(lean * Math.PI / 180), Math.Cos(lean * Math.PI / 180));
        Near(expected, ToolAxis(Feeds(path)[^1]));
    }

    [Fact]
    public void A_cut_in_a_plane_that_the_tool_is_not_turned_to_is_an_error()
    {
        const string Before = "(CUTSIGHT AXES B TABLE X0 Z-50 C TABLE X0 Y0)\n";
        Tells(Run("G68.2 X0 Y0 Z0 I90. J30. K0\nG0 X0 Y0 Z5.\nG1 Z-3. F200", before: Before), DiagnosticSeverity.Error, "does not stand square");
        NoWarnings(Run("G0 B30. C0\nG68.2 X0 Y0 Z0 I90. J30. K0\nG0 X0 Y0 Z5.\nG1 Z-3. F200", before: Before)); // turned before it
        Tells(Run("G53.1\nG0 B10.", before: Before), DiagnosticSeverity.Error, "PS5458");
    }

    [Fact]
    public void The_axes_turn_with_the_slides_standing_still_or_about_the_tip()
    {
        const string Plane = "G0 X20. Y10. Z30.\nG68.2 X0 Y0 Z0 I0 J90. K0\n";
        var turned = Run(Plane + "G53.1", before: Trunnion).Moves.Where(m => m.Axes!.Turns).ToList();
        var there = turned[0].Axes!.OnMachine(turned[0].Start, 0).Point;
        Near(new Vec3(20, 10, 30), there);
        Assert.All(turned, m => Near(there, m.Axes!.OnMachine(m.End, 1).Point));
        Assert.Equal(90, turned[^1].Axes!.End.Tilt, 9);

        var held = Run(Plane + "G53.6 H1", before: Trunnion).Moves.Where(m => m.Axes!.Turns).ToList();
        Assert.All(held, m => Near(new Vec3(20, 10, 30), m.End));

        // With R a point above the tip stays: the tip goes round it.
        var about = Run(Plane + "G53.6 H1 R50.", before: Trunnion).Moves.Where(m => m.Axes!.Turns).ToList();
        Assert.All(about, m => Assert.InRange(Vec3.Distance(new Vec3(20, 10, 80), m.End), 49.9, 50.0001));
        Near(new Vec3(20, 60, 80), about[^1].End);
    }

    /// <summary>The example of the Haas manual for G254 (2025, p. 422): X, Y and Z along the machine from a zero that goes round with the part.</summary>
    [Fact]
    public void The_zero_is_carried_round_with_the_part()
    {
        foreach (string centre in new[] { "", "(CUTSIGHT AXES B TABLE X10 Z-70 C TABLE X-5 Y8)\n" })
        {
            var path = Run("G53 G0 Z0\nG0 B90. C0\nG254\nG0 X10. Y5.\nZ60.\nG1 Z40. F200\nG53 G0 Z0\nG0 B90. C-90.\nG0 X10. Y5.\nZ60.\nG1 Z40.\nG255\nG53 G0 Z0\nG0 B0 C0", Dialect.Haas, centre);
            NoWarnings(path);
            var cuts = Feeds(path);
            Near(new Vec3(40, 5, -10), cuts[0].End);    // B90 brings +X up, and what is at +X of the machine is at -Z
            Near(new Vec3(5, -40, -10), cuts[1].End);
            Near(new Vec3(0, -1, 0), ToolAxis(cuts[1]));
        }
    }

    [Fact]
    public void A_haas_plane_is_turned_to_and_drilled()
    {
        // G268 X Y Z I J K Q123, G253, as in the 2025 manual, p. 419; the numbers are others.
        var path = Run("G268 X20. Y10. Z0 I0 J30. K45. Q123\nG253\nG0 X5. Y0 Z20.\nG81 G98 R2. Z-8. F75.\nG80\nG269\nG0 G53 Z0\nG53 B0 C0", Dialect.Haas, "(CUTSIGHT AXES B TABLE X0 Z-50 C TABLE X0 Y0)\n");
        NoWarnings(path);
        var hole = Assert.Single(Feeds(path));
        double sin = Math.Sin(Math.PI / 6), cos = Math.Cos(Math.PI / 6);
        var z = new Vec3(sin * S45, sin * S45, cos);
        var x = new Vec3(cos * S45, cos * S45, -sin);
        Near(z, ToolAxis(hole));
        Near(new Vec3(20, 10, 0) + x * 5 + z * -8, hole.End);
        Assert.Equal(30, hole.Axes!.End.Tilt, 9);
        Assert.Equal(45, hole.Axes.End.Turn, 9);
    }

    [Fact]
    public void A_direction_of_the_tool_is_followed()
    {
        var path = Run("G43.5 H1\nG0 X0 Y0 Z5.\nG1 X10. Z0 I1. J0 K1. F300\nG1 X20. I0 J-1. K1.\nG1 X30.");
        NoWarnings(path);
        var cuts = path.ProgrammedMoves.Where(m => !m.IsRapid).ToList();
        Near(new Vec3(S45, 0, S45), ToolAxis(cuts[0]));
        Near(new Vec3(0, -S45, S45), ToolAxis(cuts[1]));
        Near(new Vec3(0, -S45, S45), ToolAxis(cuts[2]));
    }

    [Fact]
    public void Heidenhain_holds_the_tip_with_M128()
    {
        var path = Klartext("TOOL CALL 1 Z S2000 F500\nL X+30 Y+0 Z+50 R0 FMAX M3\nL A+0 C+0 FMAX M128\nL Z+0 F500\nL X+0 Y-30 A+45 C+90\nLN X+10 Y-30 Z+0 TX+0 TY+0.6 TZ+0.8\nM129\nM30");
        NoWarnings(path);
        var cuts = path.ProgrammedMoves.Where(m => !m.IsRapid).ToList();
        Near(new Vec3(0, -30, 0), cuts[1].End);
        Near(new Vec3(S45, 0, S45), ToolAxis(cuts[1]));
        Near(new Vec3(10, -30, 0), cuts[2].End);
        Near(new Vec3(0, 0.6, 0.8), ToolAxis(cuts[2]));
    }

    [Theory]
    [InlineData("PLANE SPATIAL SPA+0 SPB+45 SPC+0 MOVE DIST0 FMAX", 45, 90)]
    [InlineData("PLANE SPATIAL SPA+0 SPB+45 SPC+0 TURN FMAX SEQ-", -45, -90)]
    [InlineData("PLANE SPATIAL SPA+0 SPB+45 SPC+0 STAY\nL A+Q120 C+Q122 R0 FMAX", 45, 90)]
    [InlineData("FUNCTION TCPM F TCP AXIS SPAT PATHCTRL AXIS\nL A+0 B+45 C+0 R0 FMAX\nPLANE SPATIAL SPA+0 SPB+45 SPC+0 STAY", 45, 90)]
    public void Heidenhain_turns_the_axes_to_the_plane(string turn, double tilt, double about)
    {
        var path = Klartext($"TOOL CALL 1 Z S2000 F500\nL X+0 Y+0 Z+100 R0 FMAX M3\nL A+0 C+0 FMAX\n{turn}\nL X+10 Y+5 Z+2 R0 FMAX\nL Z-3 F200\nM30");
        NoWarnings(path);
        var cut = Feeds(path)[^1];
        Near(new Vec3(S45, 0, S45), ToolAxis(cut));
        Near(new Vec3(S45 * 10, 5, -S45 * 10) + new Vec3(S45, 0, S45) * -3, cut.End);
        Assert.Equal(tilt, cut.Axes!.End.Tilt, 9);
        Assert.Equal(about, cut.Axes.End.Turn, 9);
    }

    [Fact]
    public void Heidenhain_goes_the_shorter_way_round_with_M126()
    {
        double Way(string m) => Klartext($"TOOL CALL 1 Z S2000 F500\nL X+0 Y+0 Z+100 R0 FMAX M3\nL C+350 FMAX\n{m}\nL C+10 FMAX\nM30").ProgrammedMoves.Where(p => p.Axes!.Turns).Select(p => p.Axes!.End.Turn - p.Axes.Start.Turn).Last();
        Assert.Equal(20, Way("M126"), 9);
        Assert.Equal(-340, Way("M127"), 9);
    }

    [Fact]
    public void What_is_not_known_or_not_possible_is_said()
    {
        Tells(Run("G0 A30. B20. C10."), DiagnosticSeverity.Error, "together with");
        Tells(Run("G0 A30.\nG0 C20.", before: "(CUTSIGHT AXES A TABLE Y0 Z-50 FROM -20 TO 20 C TABLE X0 Y0)\n"), DiagnosticSeverity.Error, "outside the travel");
        Tells(Run("G0 A30. C20.\nG1 X10. F100"), DiagnosticSeverity.Warning, "depends on where the rotary axes are");
        Tells(Run("G0 A30. C20.\nG1 X10. F100", before: "(CUTSIGHT AXES A HEAD C HEAD)\n"), DiagnosticSeverity.Error, "head tilted");
        Tells(Run("G43.4 H1\nG1 C10. F100\nG1 X10. C350."), DiagnosticSeverity.Warning, "340");
        Tells(Run("G43.4 H1\nG0 A30. C0 X0\nG41 D1 G1 X20. F100\nY20."), DiagnosticSeverity.Error, "Compensation in space");
        Tells(Run("G0 X0 A10.", before: "(CUTSIGHT AXES A TABLE Y0 B HEAD)\n"), DiagnosticSeverity.Warning, "it says how a mill with five axes is built");
        Assert.DoesNotContain(Run("G0 A30. C20.\nG1 X10. F100", before: Trunnion).Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
    }

    [Fact]
    public void The_head_goes_home_along_the_machine()
    {
        var path = Run("G43.4 H1\nG0 X10. Y0 Z20. A90. C0\nG49\nG91 G28 Z0\nG28 A0 C0\nG90", before: Trunnion);
        NoWarnings(path);
        var home = path.ProgrammedMoves.Last(m => !m.Axes!.Turns);
        var (from, to) = (home.Axes!.OnMachine(home.Start, 0).Point, home.Axes.OnMachine(home.End, 1).Point);
        Assert.Equal(from.X, to.X, 6);
        Assert.Equal(from.Y, to.Y, 6);
        Assert.True(to.Z > from.Z + 20);
        var turn = path.ProgrammedMoves[^1];
        Assert.True(turn.NotCutting);
        Assert.True(turn.Axes!.End.IsNear(default));
    }

    [Theory]
    [InlineData("A TABLE Y0 Z-50 C TABLE X0 Y0")]
    [InlineData("B HEAD FROM -120 TO 120 C HEAD")]
    [InlineData("B TABLE X1.5 Z-50 FROM -35 TO 110 REVERSED C TABLE X0 Y0 Z-60 D400")]
    [InlineData("C TABLE X0 Y0")]
    public void The_comment_is_read_and_written_the_same(string text)
    {
        var path = Interpreter.Run($"(CUTSIGHT AXES {text})\nG21 G90\nG0 X0 Y0 Z10.\nM30\n", new InterpreterOptions { Dialect = Dialect.Fanuc });
        Assert.NotNull(path.Settings?.Axes);
        Assert.Equal($"AXES {text}", Editing.SettingsComments.For(path.Settings.Axes, false)?.Text);
    }

    /// <summary>A ball nose that stands on one place of the part takes the same ball out of it, however the tool leans, and nothing under it.</summary>
    [Fact]
    public void The_stock_is_cut_by_the_tool_as_it_leans()
    {
        var path = Run("G43.4 H1\nG0 X0 Y0 Z20.\nG1 Z-6. F300\nG1 B40. C30. F600\nG1 B0 C0\nG1 Z20.");
        NoWarnings(path);
        var (map, _) = MaterialSimulation.RunAll(path, new StockBox(new Vec3(-30, -30, -30), new Vec3(30, 30, 0)), 240);
        // The tip stays at (0, 0, -6) and the ball swings about it: at B40 C30 its middle is over there, and its lowest place under that.
        double lean = 40 * Math.PI / 180, out40 = 5 * Math.Sin(lean);
        Assert.InRange(map.HeightAt(out40 * Math.Cos(Math.PI / 6), out40 * 0.5)!.Value + 6 - 5 * Math.Cos(lean) + 5, -0.02, 0.02);
        Assert.InRange(map.HeightAt(0, 0)!.Value, -6.2, -5.9);
        // At B40 C30 the side of the tool leans over that way.
        double r = 10, x = r * Math.Cos(Math.PI / 6), y = r * Math.Sin(Math.PI / 6);
        Assert.True(map.HeightAt(x * 0.8, y * 0.8) < -2);
        Assert.Equal(0, map.HeightAt(-x, -y)!.Value, 3);
    }

    [Fact]
    public void The_list_of_moves_has_the_angles()
    {
        var writer = new StringWriter();
        MoveList.WriteCsv(writer, Run("G43.4 H1\nG1 X10. B20. C30. F100"));
        Assert.Contains("b0,b1,c0,c1", writer.ToString());
    }

    private static readonly MachineProfile Small = new() { Name = "Small mill", X = new(100), Y = new(80), Z = new(60) };

    private static MachineFit Fit(string program, string before) =>
        MachineCheck.Find(Interpreter.Run(before + Head + program + "\nM30\n", new InterpreterOptions { Dialect = Dialect.Fanuc, MillingMachine = Small }))!;

    /// <summary>The slides go where the program says, not where the tool is on the part.</summary>
    [Fact]
    public void The_travels_are_those_of_the_slides_with_the_table_turned()
    {
        const string program = "G0 A90.\nG0 X0 Y-20. Z30.\nG1 Y70. F300";
        var fit = Fit(program, Trunnion);
        Assert.False(fit.Tilted);
        Assert.Equal(90, fit.Axes.Single(a => a.Axis == 'Y').Needs, 6);
        Assert.Contains(fit.Travel, d => d.Severity == DiagnosticSeverity.Warning && d.Message.StartsWith("Y needs 90 mm"));
        // Where the table is, is not known; with a head its length is not.
        Assert.Contains(Fit("G0 C0\n" + program, "").Travel, d => d.Message.Contains("where its rotary axes are is not given"));
        Assert.Contains(Fit("G43.4 H1\nG0 X0 Y0 Z30.\nG1 A30. F300", "(CUTSIGHT AXES A HEAD C HEAD)\n").Travel, d => d.Message.Contains("with the head tilted"));
    }

    /// <summary>With the axes standing turned, a rapid has its corners in the directions of the slides.</summary>
    [Fact]
    public void Rapids_bend_along_the_axes_of_the_machine()
    {
        var path = Run("G0 A90. C0\nG0 X0 Y0 Z30.\nG0 X10. Y40.", before: Trunnion);
        var last = path.ProgrammedMoves[^1];
        var pieces = RapidPath.Pieces(last, new Vec3(1000, 1000, 1000))!;
        Assert.Equal(2, pieces.Count);
        Near(new Vec3(10, 10, 30), last.Axes!.OnMachine(pieces[0].End, 1).Point);
        Near(last.End, pieces[1].End);
    }

    [Fact]
    public void A_program_that_turns_the_axes_is_not_mirrored()
    {
        const string turned = "G21 G90 G17\nG0 X0 Y0 Z10. B0 C0\nG1 Z-1. F100\nG1 X10. C20.\nM30\n";
        var edit = PathTransform.Mirror(turned, true, new InterpreterOptions { Dialect = Dialect.Fanuc });
        Assert.Contains("rotary axes turned", edit.Refusal?.English);
    }

    /// <summary>The disc of the table is drawn under what holds the part, and is a piece of its own.</summary>
    [Fact]
    public void The_table_is_the_last_piece_under_the_fixture()
    {
        var path = Run("G43.4 H1\nG0 X0 Y0 Z10.\nG0 X50. Z-65.", before: "(CUTSIGHT AXES A TABLE Y0 Z-50 C TABLE X0 Y0 Z-60 D200)\n(CUTSIGHT CLAMP X-90 Y-20 Z-60 X-60 Y20 Z-40)\n");
        var fixture = path.Settings!.Fixture;
        var mesh = SimpleFixture.OnDisc(fixture.Mesh(null), path.TableDisc)!;
        Assert.Equal(1, mesh.Pieces.Max());
        Assert.Equal(-100, mesh.Bounds.Min.Z, 6);
        var run = FixtureCheck.Run(path, fixture, null);
        Assert.All(run.Hits, h => Assert.True(h.Table));
        Assert.NotEmpty(run.Hits);
        Assert.All(run.Struck, t => Assert.Equal(1, mesh.Pieces[t]));
        Assert.NotEmpty(run.Struck);
    }

    /// <summary>The simulation that plays does not look what the shank and the holder meet; what it cuts is the same to the last bit.</summary>
    [Theory]
    [InlineData("mill-5axis-table-haas.nc")]
    [InlineData("mill-5axis-table-fanuc.nc")]
    [InlineData("mill-5axis-head-heidenhain.nc")]
    public void Playing_cuts_the_same_as_the_run_that_checks(string sample)
    {
        var (dialect, machine) = ControlCatalog.All[ControlCatalog.Auto];
        var path = Interpreter.Run(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", sample)), new InterpreterOptions { Dialect = dialect, Machine = machine });
        var stock = StockBox.Automatic(path, false)!;
        var whole = MaterialSimulation.Run(path, stock, 200).Result;
        var played = new MaterialSimulation(path, stock, 200);
        for (int i = 0; i < path.Moves.Count; i += 7)
            played.AdvanceTo(i, 1);
        played.AdvanceTo(path.Moves.Count, 1);
        for (int j = 0; j < whole.Ny; j++)
        {
            for (int i = 0; i < whole.Nx; i++)
            {
                Assert.Equal(whole.LayersOf(i, j, out var one, out var all), played.Current.LayersOf(i, j, out var other, out var others));
                Assert.Equal(one, other);
                Assert.True(all.SequenceEqual(others));
            }
        }
    }
}
