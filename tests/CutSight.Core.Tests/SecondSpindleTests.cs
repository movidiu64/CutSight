using CutSight.Core.Analysis;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Setup;
using CutSight.Core.Toolpaths;
using Xunit;

namespace CutSight.Core.Tests;

/// <summary>
/// The second spindle of a lathe: Haas lathe operator's manual 96-8910 (p. 257–260, 336, 409–411, 436, 452), PUMA MX programming examples
/// (p. 21–24) for a Fanuc one. The geometry is invented; points are (Z, X as a radius) on the part, in the coordinates of the first side.
/// </summary>
public class SecondSpindleTests
{
    private static Toolpath Haas(string program) => Interpreter.Run(program, new InterpreterOptions { Dialect = Dialect.HaasLathe });

    private static Toolpath Fanuc(string program) => Interpreter.Run(program, new InterpreterOptions { Dialect = Dialect.FanucLathe });

    private static (double Z, double R) At(Vec3 p) => (Math.Round(p.Z, 4) + 0.0, Math.Round(p.X, 4) + 0.0);

    private static List<(double Z, double R)> Feeds(Toolpath path, bool second) => path.Moves.Where(m => !m.IsRapid && m.Second is not null == second).Select(m => At(m.End)).ToList();

    private static void Tells(Toolpath path, DiagnosticSeverity severity, string text) =>
        Assert.Contains(path.Diagnostics, d => d.Severity == severity && d.Message.Contains(text, StringComparison.Ordinal));

    private static void NoErrors(Toolpath path) =>
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);

    private const string Blanks = "(CUTSIGHT STOCK D50 Z-130 Z1)\n(CUTSIGHT T1 CNMG120408)\n(CUTSIGHT T3 GROOVE W3)\n";

    private const string FirstSide = "G54\nG50 S2500\nT101\nG97 S800 M03\nG00 X54. Z0.\nG01 X-1.6 F0.15\nG00 X46. Z2.\nG01 Z-60. F0.25\nX52.\n";

    /// <summary>The second spindle holds the part, both turn together, and the blade cuts it off at Z-80: it is 3 mm wide, its left corner at Z-83.</summary>
    private const string Transfer = "G53 G00 X0. Z0. M05\nM111\nG00 B-400.\nG01 B-420. F500.\nM110\nG04 P1.\nM03\nG199\n";

    private const string CutOff = "T303\nG97 S800\nG00 Z-83.\nG00 X54.\nG01 X-0.4 F0.08\nG00 X54.\nG00 B-380.\nG198\nM05\nG53 G00 B0.\nG53 G00 X0. Z0.\n";

    private const string OtherSide = "T101\nG50 S2500\nG97 S900 M03\nG00 X54. Z2.\nG00 Z0.\nG01 X-1.6 F0.15\nG00 X44. Z2.\nG01 Z-20. F0.2\nG02 X50. Z-23. R3.\n";

    private const string Whole = Blanks + FirstSide + Transfer + CutOff + "G55\nG14\n" + OtherSide + "G53 G00 X0. Z0.\nG15\nM111\nM30\n";

    [Fact]
    public void Haas_G14_works_on_the_other_end_of_the_part_seen_in_a_mirror()
    {
        var path = Haas(Whole);
        NoErrors(path);
        Assert.Equal([(0, -0.8), (-60, 23), (-60, 26), (-83, -0.2)], Feeds(path, false));
        // Its zero is where the blade left the part, Z-80; what the program has at Z-20 is 20 mm further into the part.
        Assert.Equal([(-80, -0.8), (-60, 22), (-57, 25)], Feeds(path, true));
        var arc = path.Moves.Last(m => m.IsArc);
        Assert.Equal(MoveKind.ArcCounterClockwise, arc.Kind); // G02 in the mirror
        Assert.Equal((-60, 25), At(arc.Center));
        Assert.Equal(3 * Math.PI / 2, arc.Length, 6);
        Assert.Equal(new SecondSide(-80, true), arc.Second);
        Assert.Equal(-23, arc.Second!.InProgram(arc.End.Z), 9);
        Tells(path, DiagnosticSeverity.Info, "assumed where the part is cut off, at Z-80");
        Assert.Equal(-80, path.WorkPlaces[55].Z);
        // The tool goes round the part in one way, without a gap.
        for (int i = 1; i < path.Moves.Count; i++)
            Assert.True(path.Moves[i].Start.ApproximatelyEquals(path.Moves[i - 1].End), $"gap before move {i}");
    }

    [Fact]
    public void The_finished_part_is_in_the_second_chuck()
    {
        // Though that opens at the end of the program.
        var path = Haas(Whole);
        Assert.True(path.LastStage is { Main: false, Second: true });
        Assert.Null(Haas(Blanks + FirstSide + "M30\n").LastStage);
    }

    [Fact]
    public void The_chucks_hold_the_part_one_after_the_other()
    {
        var path = Haas(Whole);
        var stages = path.Stages;
        // Closed by both, taken away to B-380 and home, its side in the view that stays with the part, and back.
        Assert.Equal([(true, false), (true, true), (false, true), (false, true), (false, true), (false, false)], stages.Select(s => (s.Main, s.Second)));
        Assert.Equal(-80, stages[2].CutAt);
        Assert.Equal([(0, 0), (0, 0), (0, 40), (0, 420), (-420, 0), (0, 420)], stages.Select(s => (s.MainMoved, s.SecondMoved)));
        int Line(int stage) => stages[stage].FromMove < path.Moves.Count ? path.Moves[stages[stage].FromMove].Line : -1;
        string[] lines = Whole.Split('\n');
        Assert.Equal("G01 B-420. F500.", lines[Line(1)]); // it comes to the part, and M110 closes it there
        Assert.Equal("G00 B-380.", lines[Line(2)]);
        Assert.Equal("G53 G00 B0.", lines[Line(3)]);
        Assert.True(path.Moves[stages[4].FromMove].Carried);
        Assert.Equal(-1, Line(5)); // opened after the last move
        // Corners that the control puts between the moves do not shift that.
        path = Haas(Whole.Replace("G01 Z-60. F0.25\nX52.\n", "G01 Z-60. F0.25 ,R1.\nX52.\n"));
        Assert.Contains(path.Moves, m => m.IsArc && m.Second is null);
        Assert.Equal("G01 B-420. F500.", lines[path.Moves[path.Stages[1].FromMove].Line]);
    }

    [Fact]
    public void The_second_chuck_goes_away_with_the_part_while_the_tool_stands()
    {
        var path = Haas(Whole);
        int away = path.Stages[2].FromMove, home = path.Stages[3].FromMove, over = path.Stages[4].FromMove;
        var move = path.Moves[away];
        Assert.True(move is { Slides: 40, Length: 0, Carried: false, IsRapid: true });
        Assert.Equal((-83, 27), At(move.Start));
        Assert.Equal((0.0, 10.0), path.PlacesAt(away, 0.25));
        Assert.Equal((0.0, 40.0), path.PlacesAt(away + 1, 0));
        Assert.Equal((0.0, 230.0), path.PlacesAt(home, 0.5));
        Assert.Equal(380, path.Moves[home].Slides);
        // Over to the second side the view goes to the part: the two stay as far from each other as they are.
        foreach (double t in new[] { 0, 0.3, 1 })
        {
            var (main, second) = path.PlacesAt(over, t);
            Assert.Equal(420, second - main, 9);
        }
        Assert.Equal((-420.0, 0.0), path.PlacesAt(path.Moves.Count - 1, 1));
        // It takes the time of its way.
        var time = new ToolpathTimeline(path, 6000);
        Assert.Equal(0.4, time.StartOf(away + 1) - time.StartOf(away), 6);
        Assert.Equal((away, 0.5), time.Locate(time.StartOf(away) + 0.2) is var at ? (at.MoveIndex, Math.Round(at.Fraction, 6)) : default);
        Tells(path, DiagnosticSeverity.Info, "it goes 420 mm away with the part");
    }

    [Theory]
    [InlineData("G00 B-380.\nG198\nM05\nG53 G00 B0.\n", false)] // away as it should
    [InlineData("G00 B-418.\nG198\nM05\n", true)] // 2 mm: the tool goes home through the chuck
    [InlineData("G198\nM05\n", true)] // not at all
    [InlineData("G00 B-300.\nG00 B-420.\nG198\nM05\n", true)] // away and back again
    public void A_tool_that_retreats_through_the_second_chuck_is_told(string away, bool hits)
    {
        string program = "(CUTSIGHT CHUCK D165 Z-90 L30 J100)\n(CUTSIGHT CHUCK2 D165 Z-45 L30 J95)\n" + Whole.Replace("G00 B-380.\nG198\nM05\nG53 G00 B0.\nG53 G00 X0. Z0.\n", away + "G53 G00 X0. Z0.\nG53 G00 B0.\n");
        var path = Haas(program);
        var run = LatheFixtureCheck.Run(path, path.Settings!.Fixture, path.Settings.Stock);
        Assert.Equal(hits, run.Hits.Any(h => h is { SecondChuck: true, Tool: 3, IfEachAxis: false }));
        if (!hits)
        {
            Assert.Empty(run.Hits);
            return;
        }
        var hit = run.Hits.First(h => h.SecondChuck);
        Assert.Equal("G53 G00 X0. Z0.", program.Split('\n')[hit.Line]);
        Assert.Contains(run.Contacts, c => c.MoveIndex == hit.MoveIndex);
    }

    [Theory]
    [InlineData("turn-two-spindles-haas.nc", "G00 B-300.", "G00 B-422.\nG00 Z40.", "G00 Z40.")] // its way home is over the chuck
    [InlineData("turn-two-spindles-fanuc.nc", "G00 A-300.", "G00 A-428.", "G28 U0 W0")]
    public void A_sample_whose_second_spindle_stays_at_the_cut_off_has_an_error(string name, string away, string near, string home)
    {
        string program = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", name)).Replace(away, near);
        var path = Interpreter.Run(program);
        var hit = LatheFixtureCheck.Run(path, path.Settings!.Fixture, path.Settings.Stock).Hits.First(h => !h.IfEachAxis);
        Assert.True(hit is { SecondChuck: true, Tool: 3 });
        Assert.StartsWith(home, program.Split('\n')[hit.Line]);
    }

    [Fact]
    public void The_tools_are_checked_against_the_part_and_the_bar_where_they_are()
    {
        IReadOnlyList<Collision> Hits(string change) => Haas(Whole.Replace("G00 B-380.\n", change)) is var path ? TurnedSimulation.Run(path, path.Settings!.Stock!).Collisions : [];
        string[] lines = Whole.Replace("G00 B-380.\n", "G00 B-380.\nG00 X20.\nG00 Z-60.\n").Split('\n');
        // The part is 40 mm further: between it and the bar there is room for the blade.
        Assert.Empty(Hits("G00 B-380.\nG00 X20.\nG00 X54.\n"));
        var hit = Hits("G00 B-380.\nG00 X20.\nG00 Z-60.\nG00 X54.\n");
        Assert.Empty(hit); // up to Z-40 of the first side
        hit = Hits("G00 B-380.\nG00 X20.\nG00 Z-30.\nG00 X54.\n");
        Assert.Contains(hit, c => c.Kind == CollisionKind.Rapid && lines[c.Line].StartsWith("G00 Z", StringComparison.Ordinal));
        // The bar in the main chuck is still where it was.
        Assert.NotEmpty(Hits("G00 B-380.\nG00 X60.\nG00 Z-100.\nG00 X20.\nG00 X60.\n"));
        // It goes away while the blade is still in the cut: that is clear; back onto it is not.
        Assert.Empty(Hits("G00 X20.\nG00 B-380.\nG00 X54.\n"));
        Assert.NotEmpty(Hits("G00 B-380.\nG00 X20.\nG00 B-425.\nG00 X54.\nG00 B-380.\n"));
    }

    [Fact]
    public void A_second_spindle_that_stays_near_leaves_no_room_for_the_tools_of_its_side()
    {
        const string chucks = "(CUTSIGHT CHUCK D165 Z-90 L30 J100)\n(CUTSIGHT CHUCK2 D165 Z-25 L30 J95)\n";
        var path = Haas(chucks + Whole.Replace("G53 G00 B0.\n", "").Replace("G00 X54. Z2.\nG00 Z0.", "G00 X54. Z45.\nG00 Z0."));
        Assert.Equal((-40.0, 0.0), path.PlacesAt(path.Moves.Count - 1, 1));
        Assert.Contains(LatheFixtureCheck.Run(path, path.Settings!.Fixture, path.Settings.Stock).Hits, h => !h.SecondChuck && path.Moves[h.MoveIndex].Second is not null);
        // Not told at all: it is said, and taken as if it did.
        path = Haas(chucks + Whole.Replace("G00 B-380.\n", "").Replace("G53 G00 B0.\n", "").Replace("G00 X54. Z2.\nG00 Z0.", "G00 X54. Z45.\nG00 Z0."));
        Tells(path, DiagnosticSeverity.Warning, "is not told to move away with the part");
        Assert.DoesNotContain(LatheFixtureCheck.Run(path, path.Settings!.Fixture, path.Settings.Stock).Hits, h => path.Moves[h.MoveIndex].Second is not null);
    }

    [Fact]
    public void What_is_left_of_the_cut_stays_in_the_main_spindle()
    {
        var path = Haas(Whole);
        var bar = path.Settings!.Stock!;
        var simulation = new TurnedSimulation(path, bar);
        int cut = path.Moves.ToList().FindIndex(m => Math.Abs(m.End.Z + 83) < 1e-6 && !m.IsRapid);
        simulation.AdvanceTo(cut, 1);
        Assert.True(simulation.Current.SolidAt(-100, 20));
        Assert.False(simulation.Current.SolidAt(-81.5, 5));
        Assert.Null(simulation.Rest);
        var run = TurnedSimulation.Run(path, bar);
        Assert.Empty(run.Collisions);
        Assert.False(run.Result.SolidAt(-100, 20));
        Assert.True(run.Result.SolidAt(-79.9, 20));
        // Ø44 on 20 mm from the new end, Ø46 on 60 from the old one, Ø50 between them.
        Assert.True(run.Result.SolidAt(-70, 21.95) && !run.Result.SolidAt(-70, 22.05));
        Assert.True(run.Result.SolidAt(-30, 22.95) && !run.Result.SolidAt(-30, 23.05));
        // Back before the cut the bar is whole again.
        simulation.AdvanceTo(path.Moves.Count, 0);
        Assert.False(simulation.Current.SolidAt(-100, 20));
        Assert.True(simulation.Rest!.SolidAt(-100, 20) && !simulation.Rest.SolidAt(-81.5, 5) && !simulation.Rest.SolidAt(-70, 5));
        simulation.AdvanceTo(cut - 1, 0);
        Assert.True(simulation.Current.SolidAt(-100, 20) && simulation.Current.SolidAt(-81.5, 5));
        Assert.Null(simulation.Rest);
    }

    [Fact]
    public void A_comment_says_where_the_second_zero_is()
    {
        // 0.5 mm is left on the face for the second side.
        var path = Haas("(CUTSIGHT G55 Z-79.5)\n" + Whole);
        NoErrors(path);
        Assert.Equal([(-79.5, -0.8), (-59.5, 22), (-56.5, 25)], Feeds(path, true));
        Assert.DoesNotContain(path.Diagnostics, d => d.Message.Contains("zero of the second side", StringComparison.Ordinal));
    }

    [Fact]
    public void The_same_program_gives_the_same_part_at_both_spindles()
    {
        // Compensation, arcs, a roughing cycle, a groove, a thread, a drill and a boring bar: at the second spindle all of it is the mirror image.
        const string body = "G50 S3000\nT101\nG97 S900 M03\nG00 X54. Z0.\nG01 X-1.6 F0.15\nG00 X54. Z2.\nG71 P10 Q20 U0.4 W0.1 D2. F0.3\n" +
            "N10 G00 X20.\nG01 Z0. F0.12\nX26. Z-3.\nZ-18.\nG02 X34. Z-22. R4.\nG01 X40.\nG03 X46. Z-25. R3.\nN20 G01 Z-34.\nG53 G00 X0. Z0.\n" +
            "T505\nG00 X54. Z2.\nG42 X20.\nG70 P10 Q20\nG40 G00 X54.\nG53 G00 X0. Z0.\nT303\nG00 X30. Z-16.\nG01 X22. F0.08\nG00 X30.\nG53 G00 X0. Z0.\n" +
            "T404\nG00 X30. Z4.\nG92 X25.4 Z-12. F1.5\nX25.\nX24.8\nG53 G00 X0. Z0.\nT606\nG00 X0. Z3.\nG83 Z-28. Q6. R2. F0.1\nG80\nG53 G00 X0. Z0.\n" +
            "T707\nG00 X10. Z2.\nG01 X14. F0.1\nZ-20.\nG00 X9.\nZ2.\nG53 G00 X0. Z0.\n";
        const string tools = "(CUTSIGHT T1 CNMG120408)\n(CUTSIGHT T5 DNMG110404 TIP3)\n(CUTSIGHT T3 GROOVE W3 R0.2)\n(CUTSIGHT T4 THREAD 60DEG)\n(CUTSIGHT T6 D10 DRILL)\n(CUTSIGHT T7 CCMT060204 BORING BAR SH8)\n";
        var first = Haas("(CUTSIGHT STOCK D50 Z-70 Z1)\n" + tools + body + "M30\n");
        var second = Haas("(CUTSIGHT STOCK D50 Z-31 Z40)\n(CUTSIGHT G55 Z-30)\n" + tools + "G55 G14\n" + body + "G15\nM30\n");
        NoErrors(first);
        NoErrors(second);
        Assert.Equal(first.Moves.Count, second.Moves.Count);
        for (int i = 0; i < first.Moves.Count; i++)
        {
            var (a, b) = (first.Moves[i], second.Moves[i]);
            Assert.Equal(-30 - a.End.Z, b.End.Z, 4);
            if (a.End.X < 50) // home is drawn further out where there is a second chuck
                Assert.Equal(a.End.X, b.End.X, 4);
            Assert.Equal(a.IsArc, b.IsArc);
            if (a.IsArc)
                Assert.True(a.Kind != b.Kind && Math.Abs(a.Length - b.Length) < 1e-9);
            Assert.Equal(a.Feed, b.Feed, 6);
        }
        var (one, two) = (TurnedSimulation.Run(first, first.Settings!.Stock!), TurnedSimulation.Run(second, second.Settings!.Stock!));
        Assert.Equal(one.Collisions.Count, two.Collisions.Count);
        Assert.Equal(one.Rubs.Count, two.Rubs.Count);
        Assert.Equal(one.Result.Volume, two.Result.Volume, 0);
        for (double z = 0.05; z > -40; z -= 0.37)
        {
            for (double r = 0.3; r < 25; r += 0.41)
                Assert.True(one.Result.SolidAt(z, r) == two.Result.SolidAt(-30 - z, r) || Near(one.Result, z, r), $"Z{z} R{r}");
        }

        static bool Near(TurnedStock stock, double z, double r) =>
            new[] { (0.03, 0.0), (-0.03, 0.0), (0.0, 0.03), (0.0, -0.03) }.Select(d => stock.SolidAt(z + d.Item1, r + d.Item2)).Distinct().Count() > 1;
    }

    [Fact]
    public void Fanuc_second_side_begins_with_its_work_offset_and_goes_into_the_part_with_plus_Z()
    {
        const string first = Blanks + "(CUTSIGHT T5 CNMG120408 TIP4)\nG54 G99\nT0101\nG97 S800 M03\nG00 X46. Z2.\nG01 Z-60. F0.25\nX52.\nG28 U0 W0\nM05\nM169\nG00 A-400.\n" +
            "G98 G31 P99 A-420. F500.\nM168\nG04 U1.\nT0303\nG99 S800 M203\nG00 X54. Z-83.\nG01 X-0.4 F0.08\nG00 X54.\nG00 A-380.\nG28 A0\nG28 U0 W0\nM205\nM206\n";
        const string second = "G55\nT0505\nS900 M103\nG00 X54. Z-2.\nG00 Z0.\nG01 X-1.6 F0.15\nG00 X44. Z-2.\nG01 Z20. F0.2\nG03 X50. Z23. R3.\nG28 U0 W0\nM169\nG54\nM30\n";
        var path = Fanuc(first + second);
        NoErrors(path);
        Assert.Equal([(-60, 23), (-60, 26), (-83, -0.2)], Feeds(path, false));
        Assert.Equal([(-80, -0.8), (-60, 22), (-57, 25)], Feeds(path, true));
        Assert.Equal(MoveKind.ArcCounterClockwise, path.Moves.Last(m => m.IsArc).Kind); // no mirror: G03 it is
        Assert.False(path.Moves[^1].Second!.Mirrored);
        Tells(path, DiagnosticSeverity.Info, "as on lathes of DN Solutions / Doosan");
        Tells(path, DiagnosticSeverity.Info, "G55: from here on the program works on the second side");

        // The same part, on a machine whose control mirrors the second side by itself: its cuts go towards Z-.
        string mirrored = second.Replace("Z-2.", "Z2.").Replace("Z20.", "Z-20.").Replace("G03 X50. Z23.", "G02 X50. Z-23.").Replace("T0505", "T0101");
        var other = Fanuc(first + mirrored);
        NoErrors(other);
        Assert.Equal(Feeds(path, true), Feeds(other, true));
        Assert.True(other.Moves[^1].Second!.Mirrored);
        Tells(other, DiagnosticSeverity.Info, "Z− into the part");

        // And with the mirror in the program itself.
        var by = Fanuc(first + mirrored.Replace("G55\n", "G55\nG51.1 Z0\n").Replace("M169\nG54", "G50.1 Z0\nM169\nG54"));
        NoErrors(by);
        Assert.Equal(Feeds(path, true), Feeds(by, true));
    }

    [Fact]
    public void A_comment_tells_the_second_side_where_the_codes_of_the_builder_are_not_known()
    {
        var path = Fanuc(Blanks + "(CUTSIGHT T5 CNMG120408 TIP4)\nT0101\nG97 S800 M03\nG00 X46. Z2.\nG01 Z-60. F0.25\nX52.\nG28 U0 W0\nM321\nT0303\nG00 X54. Z-83.\nG01 X-0.4 F0.08\nG00 X54.\nM322\nG28 U0 W0\n" +
            "(CUTSIGHT SPINDLE 2)\nT0505\nG00 X44. Z-2.\nG01 Z20. F0.2\nX52.\nG28 U0 W0\n(CUTSIGHT SPINDLE 1)\nM30\n");
        NoErrors(path);
        Assert.Equal([(-60, 22), (-60, 26)], Feeds(path, true));
        Assert.Equal(-80, path.Stages.Single(s => s.CutAt is not null).CutAt);
    }

    [Fact]
    public void A_piece_that_was_cut_before_goes_over_as_a_whole()
    {
        // 90 mm long; the main chuck opens instead of a cut-off.
        const string start = "(CUTSIGHT STOCK D50 Z-90 Z0)\n(CUTSIGHT T1 CNMG120408)\n";
        const string rest = "G53 G00 X0. Z0. M05\nM111\nG00 B-400.\nM110\nM11\nG04 P1.\nG00 B0.\nM10\nG55\nG14\n" + OtherSide + "G53 G00 X0. Z0.\nG15\nM30\n";
        var path = Haas(start + FirstSide + rest);
        NoErrors(path);
        Assert.Equal((-90, -0.8), Feeds(path, true)[0]);
        Tells(path, DiagnosticSeverity.Info, "assumed at the end of the stock, at Z-90");
        var run = TurnedSimulation.Run(path, path.Settings!.Stock!);
        Assert.True(run.Result.SolidAt(-89.9, 20) && !run.Result.SolidAt(-80, 22.1));

        // Without the stock nobody says how long it is.
        var unknown = Haas("(CUTSIGHT T1 CNMG120408)\n" + FirstSide + rest);
        Tells(unknown, DiagnosticSeverity.Warning, "Nothing says how long the part is: Z-83 is assumed");
        Assert.Equal((-83, -0.8), Feeds(unknown, true)[0]);
        Assert.Equal(-83, TurnedStock.Automatic(unknown)!.Min.Z, 6);
    }

    [Fact]
    public void The_second_spindle_pulls_the_bar_out_of_the_main_chuck()
    {
        // Pulled by 50 mm: the blade at Z-33 of the program cuts at Z-83 of the part.
        var path = Haas(Blanks + FirstSide.Replace("Z-60.", "Z-20.") + "G53 G00 X0. Z0. M05\nM111\nG00 B-400.\nM110\nM11\nG01 B-350. F1000.\nM10\nM03\nG199\n" + CutOff.Replace("Z-83.", "Z-33.") +
            "G55\nG14\n" + OtherSide + "G15\nM30\n");
        NoErrors(path);
        Tells(path, DiagnosticSeverity.Info, "pulled the bar 50 mm out of the main chuck");
        Assert.Equal((-83, -0.2), Feeds(path, false)[^1]);
        Assert.Equal((-80, -0.8), Feeds(path, true)[0]);
        Assert.Contains(path.Stages, s => s is { Main: true, Second: true, MainMoved: -50 });
    }

    [Fact]
    public void The_tools_run_into_the_chuck_that_holds_the_part()
    {
        // The jaws of the second chuck end at Z-25; those of the main one at Z-88, 5 mm beside the blade.
        const string chucks = "(CUTSIGHT CHUCK D165 Z-88 L30 J100)\n(CUTSIGHT CHUCK2 D165 Z-25 L30 J95)\n";
        FixtureRun Check(string program)
        {
            var path = Haas(chucks + program);
            return LatheFixtureCheck.Run(path, path.Settings!.Fixture, path.Settings.Stock);
        }
        Assert.Empty(Check(Whole).Hits);
        // On the second side the main chuck is not there any more: a tool may go where it was. Up to the second one it may not.
        var far = Check(Whole.Replace("G02 X50. Z-23. R3.", "G02 X50. Z-23. R3.\nG01 Z-60."));
        var hit = far.Hits[0];
        Assert.True(hit.SecondChuck);
        Assert.Equal("G01 Z-60.", (chucks + Whole.Replace("G02 X50. Z-23. R3.", "G02 X50. Z-23. R3.\nG01 Z-60.")).Split('\n')[hit.Line]);
        // Before it closes on the part the second chuck is away, and the first side is cut as far as the main one.
        Assert.NotEmpty(Check(Whole.Replace("T303\nG97 S800\n", "T303\nG97 S800\nG00 Z-30.\nG00 X46.\nG01 Z-22. F0.1\nG00 X270.\n")).Hits);
        Assert.NotEmpty(Check(Whole.Replace("Z-83.", "Z-90.")).Hits);
    }

    [Fact]
    public void The_second_chuck_is_written_into_the_program_and_read_again()
    {
        var chuck = new Chuck(165, -25, 30, 95) { AtRight = true, Body = 55 };
        var draft = SetupDraft.Of(StockSource.Round, StockBox.Cylinder(0, 0, 50, -130, 1), SimpleFixture.None with { Chuck = new Chuck(165, -88), SecondChuck = chuck });
        string before = "O1\n(CUTSIGHT T1 CNMG120408)\nG0 X50. Z2.\n(CUTSIGHT SPINDLE 2)\nG1 Z-20. F0.2\nM30\n";
        string after = SettingsComments.Set(before, Dialect.FanucLathe, draft.FixtureTexts(false, false)).Apply();
        Assert.Equal(before.Replace("(CUTSIGHT T1", "(CUTSIGHT CHUCK D165 Z-88)\n(CUTSIGHT CHUCK2 D165 Z-25 L30 J95 W55)\n(CUTSIGHT T1"), after);
        var read = Fanuc(after).Settings!;
        Assert.Equal(chuck, read.Fixture.SecondChuck);
        Assert.Equal(new Dictionary<int, int> { [5] = 2 }, read.Spindles);
        // Where the program goes to the other spindle is no setting: it stays there, and goes into no template.
        Assert.DoesNotContain("SPINDLE", SettingsComments.Template(after, false));
        Assert.Contains("CHUCK2", SettingsComments.Template(after, false));
        Assert.NotNull(SettingsComments.Wrong("SPINDLE 2"));
        Assert.Null(SettingsComments.Wrong("CHUCK2 D165 Z-25"));
        // Another fixture takes both chucks away.
        Assert.Equal(before.Replace("(CUTSIGHT T1", "(CUTSIGHT TAILSTOCK D60 Z0 L35)\n(CUTSIGHT T1"),
            SettingsComments.Insert(after, Dialect.FanucLathe, false, "(CUTSIGHT TAILSTOCK D60 Z0 L35)", new HashSet<SettingsKind> { SettingsKind.Fixture }).Apply());
        Assert.Equal("CHUCK2 D6.4961 Z-0.9843 L1.1811 J3.7402 W2.1654", SettingsComments.For(draft.Fixture, true)[1].Text);
    }

    [Fact]
    public void The_setup_tells_what_runs_into_the_second_chuck_and_makes_room()
    {
        var path = Haas(Whole.Replace("G02 X50. Z-23. R3.", "G02 X50. Z-23. R3.\nG01 Z-53."));
        var bar = path.Settings!.Stock!;
        var draft = SetupDraft.Of(StockSource.Round, bar, SimpleFixture.None with { SecondChuck = new Chuck(165, -40, 30, 95) { AtRight = true } });
        var review = SetupReview.Find(path, draft, false);
        var note = Assert.Single(review.FixtureNotes, n => n.State == NoteState.Error);
        Assert.Contains("the chuck of the second spindle", note.Text.English);
        var better = note.Repair!.Find(CancellationToken.None)!;
        // The tool goes to Z-27 of the first side.
        Assert.InRange(better.SecondChuck!.Face, -27, -22);
        Assert.DoesNotContain(SetupReview.Find(path, better, false).FixtureNotes, n => n.State == NoteState.Error);
        // The one to begin with holds the part, and leaves the usual program alone.
        var first = SetupDraft.NewSecondChuck(bar, path);
        Assert.True(first is { IsValid: true, AtRight: true, Face: < -10 and >= -32 });
    }

    [Fact]
    public void Holes_from_both_ends_are_two_holes()
    {
        var path = Haas("(CUTSIGHT T6 D10 DRILL)\n" + Whole.Replace("G53 G00 X0. Z0. M05\n", "G53 G00 X0. Z0.\nT606\nG00 X0. Z3.\nG83 Z-20. Q6. R2. F0.1\nG80\nG53 G00 X0. Z0. M05\n")
            .Replace("G53 G00 X0. Z0.\nG15", "G53 G00 X0. Z0.\nT606\nG00 X0. Z3.\nG83 Z-15. Q6. R2. F0.1\nG80\nG53 G00 X0. Z0.\nG15"));
        Assert.Equal([-20, -65], CutSight.Core.Measure.GeometryMeasure.Holes(path).Select(h => Math.Round(h.Position.Z, 6)));
        var holes = CutSight.Core.Remote.Measurements.Holes(path)["holes"]!.AsArray();
        Assert.Equal([-20, -65], holes.Select(h => (double)h!["tools"]![0]!["bottomZ"]!));
        Assert.Contains("second_mirrored", Csv(path));

        static string Csv(Toolpath path)
        {
            using var text = new StringWriter();
            CutSight.Core.Export.MoveList.WriteCsv(text, path);
            string[] lines = text.ToString().TrimEnd().Split(text.NewLine);
            Assert.Single(lines.Select(l => l.Split(',').Length).Distinct());
            return lines[0];
        }
    }

    [Theory]
    [InlineData("turn-two-spindles-haas.nc", -70, 20, -53, 10, -60, 19.9)]
    [InlineData("turn-two-spindles-fanuc.nc", -65, 14, -45, 4.25, -55, 13.9)]
    public void The_samples_make_their_part_and_run_into_nothing(string name, double zero, double step, double boredTo, double bore, double stepTo, double radius)
    {
        var path = Interpreter.Run(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", name)));
        NoErrors(path);
        var bar = path.Settings!.Stock!;
        var run = TurnedSimulation.Run(path, bar);
        Assert.Empty(run.Collisions);
        Assert.Empty(run.Rubs);
        Assert.Empty(LatheFixtureCheck.Run(path, path.Settings.Fixture, bar).Hits);
        Assert.Empty(TurningCheck.Spindle(run));
        // The bar behind the cut-off is gone, the second side is faced to its zero, stepped and bored.
        Assert.False(run.Result.SolidAt(zero - 0.1, radius));
        Assert.True(run.Result.SolidAt(stepTo, step - 0.1) && !run.Result.SolidAt(stepTo, step + 0.1));
        Assert.True(!run.Result.SolidAt(boredTo, bore - 0.4) && run.Result.SolidAt(boredTo, bore + 0.4));
        Assert.True(run.Result.SolidAt(-10, 9));
    }

    [Fact]
    public void What_would_break_the_machine_is_told()
    {
        // Nothing has cut the part off and the main chuck holds it.
        Tells(Haas(Whole.Replace("G01 X-0.4 F0.08\n", "G01 X20. F0.08\n")), DiagnosticSeverity.Error, "while the main chuck still holds it");
        // The part is cut off before the second chuck closes.
        Tells(Haas(Blanks + FirstSide + "T303\nG00 X54. Z-83.\nG01 X-0.4 F0.08\nG00 X54.\nG53 G00 X0. Z0.\n" + "M110\nG55\nG14\n" + OtherSide + "G15\nM30\n"), DiagnosticSeverity.Error, "before the second chuck holds it");
        // Only one of the two spindles turns.
        Tells(Haas(Whole.Replace("G199\n", "")), DiagnosticSeverity.Warning, "G199 couples the two");
        Tells(Haas(Whole.Replace("G53 G00 X0. Z0. M05\nM111", "G53 G00 X0. Z0.\nM111")), DiagnosticSeverity.Warning, "its own spindle stands");
        // The codes of the second spindle stop the control under G14.
        Tells(Haas(Whole.Replace("G97 S900 M03", "G97 S900\nM143 P900")), DiagnosticSeverity.Error, "M143 while G14 is on");
    }

    [Fact]
    public void The_next_part_in_the_main_spindle_cuts_nothing_of_this_one()
    {
        var path = Haas(Whole.Replace("M111\nM30", "M111\nG54\nT101\nM03\nG00 X30. Z2.\nG01 Z-50. F0.2\nM30"));
        Tells(path, DiagnosticSeverity.Warning, "that is the next part");
        Assert.True(path.Moves[^1].NotCutting);
        Assert.Equal((-50, 15), At(path.Moves[^1].End));
        Assert.True(TurnedSimulation.Run(path, path.Settings!.Stock!).Result.SolidAt(-30, 20));
    }

    [Fact]
    public void A_second_side_at_the_start_is_drawn_on_the_part_that_follows()
    {
        var path = Haas(Blanks + "G55\nG14\n" + OtherSide + "G53 G00 X0. Z0.\nG15\nG54\n" + FirstSide + Transfer + CutOff + "M30\n");
        NoErrors(path);
        Tells(path, DiagnosticSeverity.Info, "The second side comes first in the program");
        Assert.Equal([(-80, -0.8), (-60, 22), (-57, 25)], Feeds(path, true));
        Assert.Empty(TurnedSimulation.Run(path, path.Settings!.Stock!).Collisions);
    }

    [Fact]
    public void Driven_tools_drill_from_the_other_end_too()
    {
        // A hole of Ø6 along Z at Ø30 and C90, and one across at Z-15 of the second side.
        var path = Haas("(CUTSIGHT T8 D6 DRILL)\n(CUTSIGHT T9 D5 DRILL RADIAL)\n(CUTSIGHT G55 Z-80)\n" + Whole.Replace("G53 G00 X0. Z0.\nG15", "G53 G00 X0. Z0.\n" +
            "T808\nM133 P1500\nG98\nG00 X30. Z2. C90.\nG01 Z-10. F100.\nG00 Z2.\nG53 G00 X0. Z0.\nT909\nG00 X54. Z-15. C180.\nG01 X30. F100.\nG00 X54.\nM135\nG53 G00 X0. Z0.\nG15"));
        Tells(path, DiagnosticSeverity.Warning, "Driven tools on the second side");
        var bored = path.Moves.Last(m => m.Tool == 8 && !m.IsRapid);
        Assert.True(bored.End.ApproximatelyEquals(new Vec3(0, 15, -70)), bored.End.ToString());
        var across = path.Moves.Last(m => m.Tool == 9 && !m.IsRapid);
        Assert.True(across.End.ApproximatelyEquals(new Vec3(-15, 0, -65)), across.End.ToString());
        var frame = across.Frame!;
        Assert.Equal(1, frame.ToPlane(new Vec3(-1, 0, 0)).Z, 9); // the tool stands across, at C180
        var x = new Vec3(frame.X.Y * frame.Y.Z - frame.X.Z * frame.Y.Y, frame.X.Z * frame.Y.X - frame.X.X * frame.Y.Z, frame.X.X * frame.Y.Y - frame.X.Y * frame.Y.X);
        Assert.True(x.ApproximatelyEquals(frame.Z)); // right-handed
        var part = TurnedSimulation.Run(path, path.Settings!.Stock!).Result;
        Assert.False(part.SolidAt(new Vec3(0, 15, -72)));
        Assert.True(part.SolidAt(new Vec3(0, 15, -65)) && part.SolidAt(new Vec3(0, -15, -72)));
        Assert.False(part.SolidAt(new Vec3(-18, 0, -65)));
        Assert.True(part.SolidAt(new Vec3(18, 0, -65)));
    }

    [Fact]
    public void Properties_have_the_furthest_Z_of_each_side_as_the_program_has_it()
    {
        var path = Haas(Whole);
        string Furthest(bool second) => OperationFacts.Find(path, path.Operations.Last(o => o.Tool == 1 && path.Moves[o.LastMove].Second is not null == second))
            .Cut.Single(f => f.Name.English == "Furthest Z").Value.English;
        Assert.Equal("Z-60", Furthest(false));
        Assert.Equal("Z-23", Furthest(true));
    }

    /// <summary>Two sides on a Fanuc with the codes of Doosan; the chuck closes on a part that stands.</summary>
    private static string Doosan(string cutOff = "M203", string second = "M103", string close = "M168", string open = "M169") =>
        Blanks + $"(CUTSIGHT T5 CNMG120408 TIP4)\nG54 G99\nT0101\nG97 S800 M03\nG00 X46. Z2.\nG01 Z-60. F0.25\nX52.\nG28 U0 W0\nM05\n{open}\nG00 A-400.\nG98 G31 P99 A-420. F500.\n{close}\n" +
        $"T0303\nG99 {cutOff}\nG00 X54. Z-83.\nG01 X-0.4 F0.08\nG00 X54.\nG28 A0\nG28 U0 W0\nM205\nM206\nG55\nT0505\nS900 {second}\nG00 X44. Z-2.\nG01 Z20. F0.2\nX52.\nG28 U0 W0\nM105\n{open}\nM30\n";

    [Fact]
    public void The_second_spindle_is_started_with_the_codes_of_the_builder()
    {
        List<string> Said(string program)
        {
            var path = Fanuc(program);
            return [.. path.Diagnostics.Where(d => d.Severity != DiagnosticSeverity.Info).Select(d => d.Message),
                .. TurningCheck.Spindle(TurnedSimulation.Run(path, path.Settings!.Stock!)).Select(d => d.Message)];
        }
        Assert.Empty(Said(Doosan()));
        Assert.Equal("M103", Turns(Doosan()));
        Assert.Empty(Said(Doosan(second: "M104")));
        // M03 is always the other spindle, and M05 stops only that one.
        Assert.Equal(["T5 cuts with the second spindle stopped: there is no M103 / M104 before it, or M105 came after that."], Said(Doosan(second: "M03")));
        Assert.Empty(Said(Doosan(second: "M103\nM05")));
        Assert.Contains("second spindle stopped", Assert.Single(Said(Doosan(second: "M103\nM105"))));
        Assert.Contains("M203 couples the two", Assert.Single(Said(Doosan(cutOff: "M03"))));
        Assert.Empty(Said(Doosan(cutOff: "M03 M103")));

        // Those of another builder are not known: that is said, and nothing is made of it.
        var other = Fanuc(Doosan(cutOff: "M03", second: "M399", close: "M210", open: "M211"));
        Assert.Contains("is not checked", Assert.Single(TurningCheck.Spindle(TurnedSimulation.Run(other, other.Settings!.Stock!))).Message);
        Assert.Equal("", other.Modes[other.ProgrammedMoves.Count - 1].SpindleName);

        static string Turns(string program)
        {
            var path = Fanuc(program);
            return path.Modes[path.Moves.Last(m => m.Second is not null && !m.IsRapid).ProgramIndex].SpindleName;
        }
    }

    [Fact]
    public void The_jaws_of_the_second_spindle_close_on_the_turned_part()
    {
        // The end is turned to 46, with a step of 30 as far as Z-20: the bar was 50.
        var path = Haas(Whole.Replace("G01 Z-60. F0.25\nX52.\n", "G01 Z-60. F0.25\nX52.\nG00 Z2.\nX30.\nG01 Z-20.\nX52.\n"));
        var bar = path.Settings!.Stock!;
        double? Holds(double face, double jaws) => (SimpleFixture.None with { SecondChuck = new Chuck(165, face, jaws, 95) }).On(path, bar).SecondChuck!.Holds;
        Assert.Equal(30, Holds(-15, 30)!.Value, 3);
        Assert.Equal(46, Holds(-25, 40)!.Value, 3); // on the larger one of the two
        Assert.Equal(46, Holds(-25, 3)!.Value, 3);
        Assert.Null(Holds(5, 30)); // on air
        Assert.Null((SimpleFixture.None with { SecondChuck = new Chuck(165, -15, 30, 95) }).On(Haas(Blanks + FirstSide + "M30\n"), bar).SecondChuck!.Holds);

        // They are drawn there.
        var fixture = SimpleFixture.None with { SecondChuck = new Chuck(165, -15, 30, 95) };
        var mesh = fixture.On(path, bar).Mesh(bar)!;
        Assert.Equal(15, mesh.Triangles.SelectMany(t => new[] { t.Item1, t.Item2, t.Item3 }).Min(p => Math.Sqrt(p.X * p.X + p.Y * p.Y)), 2);
    }
}
