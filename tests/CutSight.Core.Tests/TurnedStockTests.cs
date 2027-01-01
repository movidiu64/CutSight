using CutSight.Core.Analysis;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Remote;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>The bar of a lathe: what each tool leaves of it, and what runs into it.</summary>
public class TurnedStockTests
{
    private static readonly StockBox Bar = StockBox.Cylinder(0, 0, 40, -60, 0);

    private static TurnedRun Run(string program, StockBox? bar = null)
    {
        var path = Interpreter.Run(program, new InterpreterOptions { Dialect = Dialect.FanucLathe });
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return TurnedSimulation.Run(path, bar ?? Bar);
    }

    private static (double Inner, double Outer)[] At(TurnedStock stock, double z) =>
        [.. stock.RingsOf((int)Math.Round((z - stock.Bar.Min.Z) / stock.Step)).Select(r => (Math.Round(r.Inner, 3), Math.Round(r.Outer, 3)))];

    private const string Outside = "(T0101 CNMG120400)\nT0101\nG97 S1000 M3\n";

    [Fact]
    public void Turning_leaves_the_programmed_diameter_and_a_square_shoulder()
    {
        var run = Run(Outside + "G0 X30. Z2.\nG1 Z-20. F0.2\nX44.\nG0 Z2.\n");
        Assert.Equal([(0, 15)], At(run.Result, -10));
        Assert.Equal([(0, 15)], At(run.Result, -19.9));
        Assert.Equal([(0, 20)], At(run.Result, -20.1));
        Assert.Equal(Math.PI * (15 * 15 * 20 + 20 * 20 * 40), run.Result.Volume, 40.0);
        Assert.Empty(run.Collisions);
        Assert.Empty(run.Rubs);
    }

    [Fact]
    public void The_nose_leaves_its_radius_in_a_corner()
    {
        var run = Run("(T0101 CNMG120416)\nT0101\nG97 S1000 M3\nG0 X30. Z2.\nG1 Z-20. F0.2\nX44.\n");
        Assert.Equal(15, At(run.Result, -18.3)[0].Outer, 0.002);
        // Half way round the nose, whose centre is at Z-18.4 and radius 16.6.
        var (_, corner) = Assert.Single(At(run.Result, -20 + 1.6 * (1 - Math.Sqrt(0.5))));
        Assert.Equal(15 + 1.6 * (1 - Math.Sqrt(0.5)), corner, 0.05);
    }

    [Fact]
    public void A_drill_and_a_boring_bar_make_the_hole()
    {
        var run = Run("(T0202 D10 DRILL 118DEG)\n(T0303 ID CCMT060200)\nT0202\nG97 S800 M3\nG0 X0 Z5.\nG1 Z-30. F0.1\nG0 Z5.\nT0303\nG0 X16. Z2.\nG1 Z-20. F0.1\nX8.\nG0 Z5.\n");
        Assert.Equal([(8, 20)], At(run.Result, -10));
        Assert.Equal([(5, 20)], At(run.Result, -25));
        Assert.Equal([(0, 20)], At(run.Result, -31));
        // The point of the drill: 5 mm wide, 3 mm long.
        var (inner, _) = Assert.Single(At(run.Result, -30 + 1.5));
        Assert.Equal(1.5 * Math.Tan(59 * Math.PI / 180), inner, 0.05);
        Assert.Empty(run.Collisions);
    }

    [Fact]
    public void A_groove_is_as_wide_as_its_blade_and_parting_leaves_two_pieces()
    {
        var run = Run("(T0303 GROOVE W3 R0)\nT0303\nG97 S800 M3\nG0 X44. Z-20.\nG1 X30. F0.1\nG0 X44.\nZ-40.\nG1 X-1. F0.05\nG0 X44.\n");
        Assert.Equal([(0, 15)], At(run.Result, -18.5));
        Assert.Equal([(0, 20)], At(run.Result, -16.9));
        Assert.Equal([(0, 20)], At(run.Result, -20.1));
        Assert.Empty(At(run.Result, -38.5));
        Assert.Empty(run.Collisions);
    }

    [Fact]
    public void A_groove_in_the_face_leaves_rings()
    {
        var run = Run("(T0303 FACE GROOVE W3 R0)\nT0303\nG97 S800 M3\nG0 X20. Z2.\nG1 Z-5. F0.1\nG0 Z2.\n");
        var rings = At(run.Result, -2);
        Assert.Equal(2, rings.Length);
        Assert.Equal(3, rings[1].Inner - rings[0].Outer, 1e-3);
        var surface = new TurnedSurface(run.Result);
        Assert.Contains(surface.Faces, f => f.Out.Z == 1 && f.By >= 0 && Math.Abs(f.From.Z + 5) < 0.02); // the bottom of the groove
    }

    [Fact]
    public void A_thread_has_one_ring_a_turn()
    {
        var run = Run("(T0404 THREAD 60DEG)\nT0404\nG97 S800 M3\nG0 X44. Z4.\nX38.\nG32 Z-20. F2.\nG0 X44.\nZ4.\n");
        var at = Enumerable.Range(0, 10).Select(k => At(run.Result, -2.0 * k)[0].Outer).ToList();
        Assert.All(at, r => Assert.Equal(19, r, 0.03)); // the roots, one lead apart from the start at Z4
        Assert.Equal(20, At(run.Result, -3)[0].Outer, 1e-3); // between them the bar
    }

    /// <summary>Where the roots of a thread cut down to Ø38 stand.</summary>
    private static double[] Roots(TurnedStock stock) => [.. Enumerable.Range(1, stock.Slices - 2)
        .Where(i => stock.RingsOf(i)[0].Outer < 19.3 && stock.RingsOf(i)[0].Outer <= stock.RingsOf(i - 1)[0].Outer && stock.RingsOf(i)[0].Outer < stock.RingsOf(i + 1)[0].Outer)
        .Select(i => Math.Round(stock.ZOf(i), 1))];

    [Theory]
    [InlineData("G32 Z-20. F4. Q180000\n", false)]
    [InlineData("X44.\nG92 X38. Z-20. F4. Q180000\n", false)]
    [InlineData("G32 Z-20. F4. Q180.\n", true)] // an alarm on the control
    public void A_thread_with_two_starts_has_the_second_between_the_first(string second, bool told)
    {
        const string first = "(T0404 THREAD 60DEG)\nT0404\nG97 S800 M3\nG0 X44. Z4.\nX38.\nG32 Z-20. F4.\nG0 X44.\nZ4.\n";
        var one = Run(first);
        Assert.Equal([-16, -12, -8, -4], Roots(one.Result).Where(z => z > -19));
        var both = Run(first + "X38.\n" + second);
        Assert.Equal([-14, -12, -10, -8, -6, -4, -2], Roots(both.Result).Where(z => z > -15)); // G92 goes out from Z-16 on
        Assert.Equal(told, both.Toolpath.Diagnostics.Any(d => d.Text.English.Contains("thousandths of a degree")));
    }

    [Fact]
    public void The_lead_of_G34_grows_with_every_turn()
    {
        const string program = "(T0404 THREAD 60DEG)\nT0404\nG97 S800 M3\nG0 X44. Z4.\nX38.\nG34 Z-20. F4. K0.4\nG0 X44.\n";
        // After n turns 4 n + 0.2 n² from Z4.
        var run = Run(program);
        Assert.Equal([-15.2, -9.8, -4.8, -0.2], Roots(run.Result).Where(z => z > -19));
        double turns = (Math.Sqrt(16 + 2 * 0.4 * 24) - 4) / 0.4;
        Assert.Equal(800 * 24 / turns, run.Toolpath.Moves.Single(m => m.Turning is { IsThread: true }).Feed, 1e-6);
        Assert.Contains(Interpreter.Run(program.Replace("K0.4", "K-0.4"), new InterpreterOptions { Dialect = Dialect.FanucLathe }).Diagnostics, d => d.Text.English.Contains("PS0313"));
    }

    [Fact]
    public void Blocks_of_one_thread_go_on_where_the_spindle_is()
    {
        var run = Run("(T0404 THREAD 60DEG)\nT0404\nG97 S800 M3\nG0 X44. Z4.\nX38.\nG32 Z-7. F2.\nZ-20. F3.\nG0 X44.\n");
        // Half a turn is left at Z-7: the first root of the longer lead stands 1.5 mm further.
        Assert.Equal([-17.5, -14.5, -11.5, -8.5, -6, -4, -2], Roots(run.Result).Where(z => z > -19));
    }

    [Fact]
    public void Rapids_through_the_material_are_told_and_those_along_it_are_not()
    {
        var run = Run(Outside + "G0 X30. Z2.\nG1 Z-20. F0.2\nG0 Z2.\nX24.\nG0 Z-5.\nX44.\n");
        var hit = Assert.Single(run.Collisions, c => c.Line == 7);
        Assert.Equal(CollisionKind.Rapid, hit.Kind);
        Assert.Equal(3, hit.Depth, 0.05);
        Assert.DoesNotContain(run.Collisions, c => c.Line == 5);
        var contact = Assert.Single(run.Contacts, c => run.Toolpath.Moves[c.MoveIndex].Line == 7);
        Assert.Equal(2.0 / 7, contact.From, 0.05); // from Z0 on
        Assert.Equal(1, contact.To, 1e-9);
    }

    [Theory]
    [InlineData("CNMG120408", 10, true)] // its back edge goes down 5°
    [InlineData("DNMG150408", 25, false)] // 32°
    [InlineData("DNMG150408", 40, true)]
    [InlineData("VNMG160408", 40, false)] // 52°
    [InlineData("VNMG160408", 60, true)]
    public void The_back_edge_rubs_where_the_path_goes_down_too_steeply(string insert, double degrees, bool rubs)
    {
        double down = 10 * Math.Tan(degrees * Math.PI / 180);
        string end = (2 * (19 - Math.Min(down, 12))).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        string z = (-10 - 10 * Math.Min(1, 12 / down)).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        var run = Run($"(T0101 {insert})\nT0101\nG97 S1000 M3\nG0 X38. Z2.\nG1 Z-10. F0.2\nX{end} Z{z}\nX44.\n");
        Assert.Equal(rubs, run.Rubs.Count > 0);
        if (rubs)
            Assert.Equal((5, degrees), (run.Rubs[0].Line, Math.Round(run.Rubs[0].Way)));
    }

    [Fact]
    public void Going_back_gives_the_stock_as_it_was()
    {
        var path = Interpreter.Run(Outside + "G0 X44. Z2.\nG71 U2. R0.5\nG71 P1 Q2 U0.4 W0.1 F0.2\nN1 G0 X16.\nG1 Z-20.\nX36. Z-40.\nN2 X44.\nG70 P1 Q2\n", new InterpreterOptions { Dialect = Dialect.FanucLathe });
        var there = new TurnedSimulation(path, Bar);
        there.AdvanceTo(12, 0.4);
        double volume = there.Current.Volume;
        there.AdvanceTo(path.Moves.Count, 1);
        Assert.Equal(TurnedSimulation.Run(path, Bar).Result.Volume, there.Current.Volume, 1e-6);
        there.AdvanceTo(12, 0.4);
        Assert.Equal(volume, there.Current.Volume, 1e-6);
    }

    [Fact]
    public void The_outline_is_closed_and_knows_who_cut_it()
    {
        var run = Run(Outside + "G0 X30. Z2.\nG1 Z-20. F0.2\nX40. Z-30.\nG0 Z2.\n");
        var faces = new TurnedSurface(run.Result).Faces;
        // The volume from the outline is that of the slices: nothing is open.
        double volume = faces.Sum(f => f.Out.R * Math.PI * (f.From.R * f.From.R + f.From.R * f.To.R + f.To.R * f.To.R) / 3 * Length(f));
        Assert.Equal(run.Result.Volume, volume, run.Result.Volume * 1e-3);
        var turned = Assert.Single(faces, f => Math.Abs(f.From.R - 15) < 1e-3 && Math.Abs(f.To.R - 15) < 1e-3);
        Assert.Equal(4, run.Toolpath.Moves[turned.By].Line);
        Assert.Equal((-20, 0), (Math.Round(turned.From.Z, 1), Math.Round(turned.To.Z, 1)));
        Assert.True(faces.Count < 20);

        static double Length(TurnedFace f) => Math.Sqrt((f.To.Z - f.From.Z) * (f.To.Z - f.From.Z) + (f.To.R - f.From.R) * (f.To.R - f.From.R));
    }

    [Fact]
    public void A_ray_finds_the_surface_and_its_move()
    {
        var run = Run(Outside + "G0 X30. Z2.\nG1 Z-20. F0.2\nX44.\n");
        // From above onto the turned diameter, from the right onto the shoulder, and from the front onto the face of the section.
        var above = TurnedSurface.Raycast(run.Result, new Vec3(100, -0.01, -10), new Vec3(-1, 0, 0), cutAway: true)!.Value;
        Assert.Equal((15.0, 4, false), (Math.Round(above.Point.X, 2), run.Toolpath.Moves[above.By].Line, above.OnSection));
        var shoulder = TurnedSurface.Raycast(run.Result, new Vec3(18, -0.01, 50), new Vec3(0, 0, -1), cutAway: true)!.Value;
        Assert.Equal((-20.0, false), (Math.Round(shoulder.Point.Z, 1), shoulder.OnSection));
        Assert.Contains(run.Toolpath.Moves[shoulder.By].Line, new[] { 4, 5 });
        var front = TurnedSurface.Raycast(run.Result, new Vec3(7, 100, -10), new Vec3(0, -1, 0), cutAway: true)!.Value;
        Assert.True(front.OnSection);
        var blank = TurnedSurface.Raycast(run.Result, new Vec3(-100, 0.01, -40), new Vec3(1, 0, 0), cutAway: true)!.Value;
        Assert.Equal(-1, blank.By);
        Assert.Null(TurnedSurface.Raycast(run.Result, new Vec3(100, 0, 20), new Vec3(0, -1, 0), cutAway: true));
    }

    [Fact]
    public void Without_a_stock_the_bar_lies_between_the_cuts_and_the_way_back()
    {
        var path = Interpreter.Run(Outside + "G0 X54. Z0.\nG1 X-1. F0.1\nG0 X52. Z2.\nG71 U2. R0.5\nG71 P1 Q2 U0.4 W0.1 F0.2\nN1 G0 X16.\nG1 Z-20.\nX36. Z-40.\nN2 X52.\n", new InterpreterOptions { Dialect = Dialect.FanucLathe });
        var bar = StockBox.Automatic(path)!;
        Assert.InRange(bar.Diameter, 48, 52);
        Assert.InRange(bar.Max.Z, 0.5, 2);
        Assert.True(bar.Min.Z < -44);
        Assert.Empty(TurnedSimulation.Run(path, bar).Collisions);
    }

    [Fact]
    public void A_way_back_with_feed_does_not_make_the_bar_larger()
    {
        const string cut = Outside + "G0 X44. Z2.\nG1 X40. F0.2\nZ-30.\n";
        StockBox Bar(string end) => TurnedStock.Automatic(Interpreter.Run(cut + end, new InterpreterOptions { Dialect = Dialect.FanucLathe }))!;
        Assert.Equal(Bar("G0 X90. Z20.\n").Diameter, Bar("G1 X90. Z20. F5.\nG0 Z30.\n").Diameter, 1e-9);
    }

    [Theory]
    [InlineData("STOCK D50 L80", 50, 0, -80, 0)]
    [InlineData("STOCK D50 B20 Z-80 Z1", 50, 20, -80, 1)]
    public void The_bar_and_its_hole_come_from_a_comment(string setting, double diameter, double bore, double back, double face)
    {
        var stock = Interpreter.Run($"(CUTSIGHT {setting})\nT0101\nG0 X60. Z5.\n", new InterpreterOptions { Dialect = Dialect.FanucLathe }).Settings!.Stock!;
        Assert.Equal((diameter, bore, back, face), (stock.Diameter, stock.Bore, stock.Min.Z, stock.Max.Z));
        string written = SettingsComments.For(stock, inch: false)!.Value.Text;
        Assert.Equal(bore > 0 ? setting : "STOCK D50 Z-80 Z0", written);
    }

    [Theory]
    [InlineData("STOCK X0 Y0 Z-20 X100 Y80 Z0")]
    [InlineData("STOCK D50 L80 X10")]
    [InlineData("STOCK D50 B60 L80")]
    public void A_lathe_has_no_other_stock(string setting)
    {
        var path = Interpreter.Run($"(CUTSIGHT {setting})\nT0101\nG0 X60. Z5.\n", new InterpreterOptions { Dialect = Dialect.FanucLathe });
        Assert.Null(path.Settings?.Stock);
        Assert.Contains(path.Diagnostics, d => d.Line == 0 && d.Severity == DiagnosticSeverity.Warning);
    }

    private static Dictionary<string, ProgramCheck> Checks(TurnedRun? run, Toolpath path, bool running = false) =>
        ProgramChecks.Find(path, new CheckInput { Turned = run, StockRunning = running }).ToDictionary(c => c.Name.English);

    [Fact]
    public void The_list_of_checks_says_what_was_seen_on_the_lathe()
    {
        const string rapids = "Rapid moves through the stock", back = "Back edge of the insert against the contour", spindle = "Spindle turning (M03, S)";
        var good = Run(Outside + "G0 X30. Z2.\nG1 Z-20. F0.2\nX44.\nG0 Z2.\n");
        var checks = Checks(good, good.Toolpath);
        Assert.Equal((CheckState.InOrder, CheckState.InOrder, CheckState.InOrder), (checks[rapids].State, checks[back].State, checks[spindle].State));
        Assert.Equal(CheckState.Limited, checks["Shanks, bars and holders against the stock"].State); // no SH
        Assert.Equal(CheckState.NotChecked, checks["Tools against the chuck and the tailstock"].State);

        var bad = Run("(T0101 CNMG120400)\nT0101\nG97 S900\nG0 X30. Z2.\nZ-10.\nG1 X36. F0.2\nG0 Z2.\n");
        checks = Checks(bad, bad.Toolpath);
        Assert.Equal(CheckState.Error, checks[rapids].State);
        Assert.Equal([4], checks[rapids].Lines);
        Assert.Equal(CheckState.Warning, checks[spindle].State);

        Assert.Equal(CheckState.NotChecked, Checks(null, good.Toolpath)[rapids].State);
        Assert.Equal(CheckState.Running, Checks(null, good.Toolpath, running: true)[rapids].State);
        Assert.Equal(CheckState.NotChecked, Checks(bad, good.Toolpath)[rapids].State); // of the program before an edit
    }

    [Fact]
    public void Diameters_across_the_part_are_told_to_the_tools()
    {
        var run = Run(Outside + "G0 X30. Z2.\nG1 Z-20. F0.2\nX44.\nG0 Z2.\n", Bar with { Bore = 10 });
        Assert.Equal("""{"z":-10,"material":[{"fromDiameter":10,"toDiameter":30}]}""", Measurements.Turned(run.Result, -10).ToJsonString());
        Assert.Contains("outside", Measurements.Turned(run.Result, 5).ToJsonString());
    }

    [Fact]
    public void What_an_insert_has_beyond_the_axis_does_not_cut_the_other_wall()
    {
        // The far corner of this insert is 13 mm beyond the axis, in a hole of radius 6.
        var run = Run("(T0202 ID DCMT11T304)\nT0202\nG97 S1000 M3\nG0 X11. Z2.\nZ-20.\nZ2.\n", Bar with { Bore = 12 });
        Assert.DoesNotContain(true, run.Cuts);
        // It does not go into that hole either, as a common bar holds it.
        Assert.All(run.Collisions, c => Assert.True(c is { Kind: CollisionKind.Shank, Assumed: true }));
        Assert.NotEmpty(run.Collisions);
    }
}
