using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Heidenhain cycles G254 (round slot), G256 / G257 / G258 (studs), G262–G267 (threads) and the plunge Q366.</summary>
public class HeidenhainStudTests
{
    private const string RoundSlot = "G254 Q215=0 Q219=12 Q368=0.2 Q375=80 Q367=0 Q216=+60 Q217=+50 Q376=+0 Q248=90 Q378=0 Q377=1 Q207=500 Q351=+1 Q201=-8 Q202=4 Q369=0.1 Q206=150 Q338=0 Q200=2 Q203=+0 Q204=50 Q366=1 Q385=400";
    private const string Rectangle = "G256 Q218=60 Q424=74 Q219=40 Q425=60 Q220=5 Q368=0 Q224=+0 Q367=0 Q207=500 Q351=+1 Q201=-10 Q202=5 Q206=150 Q200=2 Q203=+0 Q204=50 Q370=1 Q437=0";
    private const string Circle = "G257 Q223=50 Q222=70 Q368=0 Q207=500 Q351=+1 Q201=-10 Q202=5 Q206=150 Q200=2 Q203=+0 Q204=50 Q370=1 Q376=0";
    private const string Hexagon = "G258 Q573=0 Q571=40 Q222=60 Q572=6 Q224=+0 Q220=+0 Q368=0 Q207=500 Q351=+1 Q201=-10 Q202=5 Q206=150 Q200=2 Q203=+0 Q204=50 Q370=1 Q215=0 Q369=0 Q338=0 Q385=400";
    private const string Thread = "G262 Q335=30 Q239=+1.5 Q201=-12 Q355=0 Q253=750 Q351=+1 Q200=2 Q203=+0 Q204=50 Q207=500 Q512=0";

    private static Toolpath Run(string cycle, string at = "G00 X+60 Y+50 M3", double radius = 5) => Interpreter.Run(
        $"%TEST G71 *\nG99 T1 L+0 R+{radius.ToString(System.Globalization.CultureInfo.InvariantCulture)}*\nT1 G17 S2000*\nG00 G40 G90 Z+100*\n{cycle}*\n{at}*\nG79*\nN99999999 %TEST G71 *",
        new InterpreterOptions { Dialect = Dialect.HeidenhainIso });

    private static void NoProblems(Toolpath tp)
    {
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
        for (int i = 1; i < tp.Moves.Count; i++)
            Assert.True(tp.Moves[i].Start.ApproximatelyEquals(tp.Moves[i - 1].End));
        Assert.All(tp.Moves.Where(m => m.IsArc), m => Assert.Equal(ArcMath.Radii(m).Start, ArcMath.Radii(m).End, 6));
    }

    private static Func<double, double, double> Cut(Toolpath tp, Vec3? min = null, Vec3? max = null)
    {
        var (map, collisions) = MaterialSimulation.RunAll(tp, new StockBox(min ?? new Vec3(0, 0, -30), max ?? new Vec3(120, 100, 0)), 600); // 0.2 mm cells
        Assert.Empty(collisions);
        return (x, y) => Math.Round(map.HeightAt(x, y)!.Value, 3);
    }

    // ---- G254

    [Theory]
    [InlineData("Q351=+1", 0)]
    [InlineData("Q351=-1", 1)]
    [InlineData("Q351=+1", 2)]
    public void A_round_slot_follows_its_circle(string way, int plunge)
    {
        var tp = Run(RoundSlot.Replace("Q351=+1", way).Replace("Q366=1", $"Q366={plunge}"));
        NoProblems(tp);
        var at = Cut(tp);
        for (int degrees = 0; degrees <= 90; degrees += 5)
        {
            double a = degrees * Math.PI / 180;
            foreach (double r in new[] { 34.5, 37, 40, 43, 45.5 })
                Assert.Equal(-8, at(60 + r * Math.Cos(a), 50 + r * Math.Sin(a)));
            foreach (double r in new[] { 33.5, 46.5 })
                Assert.Equal(0, at(60 + r * Math.Cos(a), 50 + r * Math.Sin(a)));
        }
        Assert.Equal((-8, 0, -8, 0), (at(100, 44.5), at(100, 43.5), at(54.5, 90), at(53.5, 90))); // the round ends
        Assert.Equal((60.0, 50.0, 50.0), (tp.Moves[^1].End.X, tp.Moves[^1].End.Y, tp.Moves[^1].End.Z)); // the circle's middle
    }

    [Theory]
    [InlineData(1, 100, 50, 0)]
    [InlineData(2, 60, 90, 90)]
    [InlineData(3, 20, 50, 180)]
    public void Q367_says_which_point_of_the_round_slot_the_tool_is_at(int position, double x, double y, int angle)
    {
        // Half a circle over the point (60, 50), named by its first arc, its middle and its last arc.
        var tp = Run(RoundSlot.Replace("Q367=0", $"Q367={position}").Replace("Q376=+0", $"Q376=+{angle}").Replace("Q248=90", "Q248=180"), $"G00 X+{x} Y+{y} M3");
        NoProblems(tp);
        var at = Cut(tp);
        Assert.Equal((-8, -8, -8, 0), (at(100, 50), at(60, 90), at(20, 50), at(60, 10)));
        Assert.Equal(50, tp.Moves[^1].End.Z);
    }

    [Fact]
    public void Q377_repeats_the_round_slot_and_a_whole_circle_is_a_ring()
    {
        var three = Run(RoundSlot.Replace("Q248=90", "Q248=30").Replace("Q378=0", "Q378=120").Replace("Q377=1", "Q377=3"));
        NoProblems(three);
        var at = Cut(three);
        foreach (int degrees in new[] { 15, 135, 255 })
        {
            double a = degrees * Math.PI / 180, b = a + Math.PI / 3;
            Assert.Equal((-8, 0), (at(60 + 40 * Math.Cos(a), 50 + 40 * Math.Sin(a)), at(60 + 40 * Math.Cos(b), 50 + 40 * Math.Sin(b))));
        }
        var ring = Run(RoundSlot.Replace("Q248=90", "Q248=360"));
        NoProblems(ring);
        at = Cut(ring);
        for (int degrees = 0; degrees < 360; degrees += 15)
        {
            double a = degrees * Math.PI / 180;
            Assert.Equal((-8, -8, 0), (at(60 + 34.5 * Math.Cos(a), 50 + 34.5 * Math.Sin(a)), at(60 + 45.5 * Math.Cos(a), 50 + 45.5 * Math.Sin(a)), at(60 + 33.4 * Math.Cos(a), 50 + 33.4 * Math.Sin(a))));
        }
    }

    [Theory]
    [InlineData("Q219=12", "Q219=9", "does not fit")]
    [InlineData("Q375=80", "Q375=10", "Q375")]
    [InlineData("Q248=90", "Q248=0", "Q248")]
    [InlineData("Q377=1", "Q377=0", "Q377")]
    public void A_round_slot_that_cannot_be_milled_is_one_error(string given, string changed, string message)
    {
        var tp = Run(RoundSlot.Replace(given, changed));
        Assert.Contains(message, Assert.Single(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error).Message);
        Assert.DoesNotContain(tp.Moves, m => m.End.Z < 0);
    }

    // ---- Q366

    [Theory]
    [InlineData("G251 Q215=1 Q218=60 Q219=40 Q220=8 Q368=0 Q224=+0 Q367=0 Q370=1", 1, true)]
    [InlineData("G251 Q215=1 Q218=60 Q219=40 Q220=8 Q368=0 Q224=+0 Q367=0 Q370=1", 2, false)]
    [InlineData("G252 Q215=1 Q223=50 Q368=0 Q370=1", 1, true)]
    [InlineData("G253 Q215=1 Q218=50 Q219=12 Q368=0 Q374=+30 Q367=0", 1, false)]
    public void Q366_goes_down_at_an_angle(string cycle, int strategy, bool helix)
    {
        string text = cycle + $" Q207=500 Q351=+1 Q201=-4 Q202=4 Q369=0 Q206=150 Q338=0 Q200=2 Q203=+0 Q204=50 Q366={strategy} Q385=400";
        var tp = Run(text);
        NoProblems(tp);
        var down = tp.Moves.Where(m => !m.IsRapid && m.End.Z < m.Start.Z - 1e-9 && m.Start.Z < 1e-9).ToList();
        Assert.True(down.Count > 1);
        Assert.All(down, m => Assert.Equal((helix, 150.0), (m.IsArc, m.Feed)));
        Assert.All(down, m => Assert.True((m.Start.Z - m.End.Z) / ArcOrLine(m) < Math.Tan(3.001 * Math.PI / 180)));
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("ANGLE"));

        var straight = Run(text.Replace($"Q366={strategy}", "Q366=0"));
        var (a, b) = (Cut(tp), Cut(straight));
        for (double x = 25; x < 96; x += 3)
        {
            for (double y = 25; y < 76; y += 3)
                Assert.Equal(b(x, y), a(x, y));
        }

        static double ArcOrLine(Move m) => m.IsArc
            ? Math.Abs(ArcMath.Sweep(m)) * ArcMath.Radii(m).Start
            : Math.Sqrt(Math.Pow(m.End.X - m.Start.X, 2) + Math.Pow(m.End.Y - m.Start.Y, 2));
    }

    [Fact]
    public void Q374_turns_the_slot_and_a_q224_from_an_older_cycle_does_not()
    {
        var tp = Run("G251 Q224=+45*\nG253 Q215=0 Q218=50 Q219=12 Q368=0 Q374=+90 Q367=0 Q207=500 Q351=+1 Q201=-4 Q202=4 Q369=0 Q206=150 Q338=0 Q200=2 Q203=+0 Q204=50 Q366=0 Q385=400");
        NoProblems(tp);
        var at = Cut(tp);
        Assert.Equal((-4, -4, 0), (at(60, 74.5), at(65.5, 50), at(80, 50)));
    }

    // ---- G256, G257, G258

    [Theory]
    [InlineData("Q437=0", "Q351=+1")]
    [InlineData("Q437=1", "Q351=+1")]
    [InlineData("Q437=2", "Q351=-1")]
    [InlineData("Q437=3", "Q351=-1")]
    [InlineData("Q437=4", "Q351=+1")]
    public void A_rectangular_stud_stands_and_its_blank_is_gone(string approach, string way)
    {
        var tp = Run(Rectangle.Replace("Q437=0", approach).Replace("Q351=+1", way));
        NoProblems(tp);
        var at = Cut(tp, new Vec3(23, 20, -30), new Vec3(97, 80, 0)); // the blank itself
        for (double x = 24; x < 97; x += 2)
        {
            for (double y = 21; y < 80; y += 2)
            {
                double dx = Math.Max(Math.Abs(x - 60) - 25, 0), dy = Math.Max(Math.Abs(y - 50) - 15, 0), d = Math.Sqrt(dx * dx + dy * dy) - 5;
                if (Math.Abs(d) > 0.4)
                    Assert.Equal(d < 0 ? 0 : -10, at(x, y));
            }
        }
        var arcs = tp.Moves.Where(m => m.IsArc && Math.Abs(ArcMath.Radii(m).Start - 10) < 1e-6).ToList(); // round the finished corners
        Assert.NotEmpty(arcs);
        Assert.All(arcs, m => Assert.Equal(way == "Q351=+1" ? MoveKind.ArcClockwise : MoveKind.ArcCounterClockwise, m.Kind));
        // Down beside the blank, at the side or corner asked for.
        var down = tp.Moves.First(m => m.End.Z < 0).End;
        (int X, int Y) side = approach[^1] switch { '1' => (-1, -1), '2' => (1, -1), '3' => (1, 1), '4' => (-1, 1), _ => (1, 0) };
        Assert.Equal(side, (Math.Sign(Math.Round(down.X - 60, 6)), Math.Sign(Math.Round(down.Y - 50, 6))));
    }

    [Fact]
    public void Q367_and_q224_place_the_rectangular_stud()
    {
        var tp = Run(Rectangle.Replace("Q367=0", "Q367=1").Replace("Q224=+0", "Q224=+90"), "G00 X+80 Y+20 M3"); // the lower left corner here, 60 upwards
        NoProblems(tp);
        var at = Cut(tp);
        Assert.Equal((0, 0, -10, -10), (at(60, 21), at(60, 79), at(60, 19), at(81, 50)));
    }

    [Theory]
    [InlineData("Q376=0", 1, 0)]
    [InlineData("Q376=90", 0, 1)]
    public void A_round_stud_stands_and_its_blank_is_gone(string start, int x, int y)
    {
        var tp = Run(Circle.Replace("Q376=0", start));
        NoProblems(tp);
        var at = Cut(tp);
        for (int degrees = 0; degrees < 360; degrees += 10)
        {
            double a = degrees * Math.PI / 180;
            Assert.Equal((0, -10, -10, -10), (at(60 + 24.6 * Math.Cos(a), 50 + 24.6 * Math.Sin(a)), at(60 + 25.4 * Math.Cos(a), 50 + 25.4 * Math.Sin(a)),
                at(60 + 30 * Math.Cos(a), 50 + 30 * Math.Sin(a)), at(60 + 35 * Math.Cos(a), 50 + 35 * Math.Sin(a))));
        }
        var down = tp.Moves.First(m => m.End.Z < 0).End; // 2 mm between the tool and the blank
        Assert.Equal((60 + 42.0 * x, 50 + 42.0 * y), (Math.Round(down.X, 6), Math.Round(down.Y, 6)));
    }

    [Fact]
    public void The_allowance_stays_on_unless_the_cycle_has_a_finishing_pass()
    {
        double Wall(string cycle)
        {
            var tp = Run(cycle);
            NoProblems(tp);
            return tp.Moves.Where(m => m.IsArc && m.End.Z < 0 && m.Start.ApproximatelyEquals(m.End)).Min(m => ArcMath.Radii(m).Start);
        }
        Assert.Equal(31, Wall(Circle.Replace("Q368=0", "Q368=1")), 6);
        Assert.Equal(30, Wall(Circle.Replace("Q368=0", "Q368=1") + " Q215=0 Q369=0.5 Q338=0 Q385=300"), 6);
        Assert.Equal(31, Wall(Circle.Replace("Q368=0", "Q368=1") + " Q215=1 Q369=0.5 Q338=0 Q385=300"), 6);
    }

    [Theory]
    [InlineData("Q573=0", "Q220=+0")]
    [InlineData("Q573=1", "Q220=+0")]
    [InlineData("Q573=0", "Q220=+4")]
    [InlineData("Q573=0", "Q220=-4")]
    public void A_hexagon_has_its_first_corner_at_q224(string circle, string corners)
    {
        var tp = Run(Hexagon.Replace("Q573=0", circle).Replace("Q220=+0", corners));
        NoProblems(tp);
        var at = Cut(tp);
        double inner = circle == "Q573=0" ? 20 : 20 * Math.Cos(Math.PI / 6), outer = inner / Math.Cos(Math.PI / 6);
        double tip = corners switch { "Q220=+4" => (inner - 4) / Math.Cos(Math.PI / 6) + 4, "Q220=-4" => outer - 2 * Math.Tan(Math.PI / 6), _ => outer };
        for (int i = 0; i < 6; i++)
        {
            double a = i * Math.PI / 3, b = a + Math.PI / 6;
            Assert.Equal((0, -10), (at(60 + (tip - 0.6) * Math.Cos(a), 50 + (tip - 0.6) * Math.Sin(a)), at(60 + (tip + 0.4) * Math.Cos(a), 50 + (tip + 0.4) * Math.Sin(a))));
            Assert.Equal((0, -10, -10), (at(60 + (inner - 0.4) * Math.Cos(b), 50 + (inner - 0.4) * Math.Sin(b)), at(60 + (inner + 0.4) * Math.Cos(b), 50 + (inner + 0.4) * Math.Sin(b)),
                at(60 + 29.9 * Math.Cos(b), 50 + 29.9 * Math.Sin(b))));
        }
    }

    [Theory]
    [InlineData("G256", "Q202=5", "Q202=0", "Q202")]
    [InlineData("G256", "Q218=60", "Q218=0", "Q218")]
    [InlineData("G257", "Q223=50", "Q223=0", "Q223")]
    [InlineData("G257", "Q222=70", "Q222=9999999", "too many passes")]
    [InlineData("G258", "Q572=6", "Q572=2", "Q572")]
    public void A_stud_that_cannot_be_milled_is_an_error(string cycle, string given, string changed, string message)
    {
        var tp = Run((cycle switch { "G256" => Rectangle, "G257" => Circle, _ => Hexagon }).Replace(given, changed));
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains(message));
        Assert.DoesNotContain(tp.Moves, m => m.End.Z < 0);
    }

    // ---- G262–G267

    /// <summary>The turns on the thread: from where to where, and which way.</summary>
    private static List<(double From, double To, bool CounterClockwise)> Turns(Toolpath tp, double radius) => tp.Moves
        .Where(m => m.IsArc && Math.Abs(ArcMath.Radii(m).Start - radius) < 1e-6 && Math.Abs(ArcMath.Sweep(m)) > 6)
        .Select(m => (Math.Round(m.Start.Z, 6), Math.Round(m.End.Z, 6), m.Kind == MoveKind.ArcCounterClockwise)).ToList();

    [Theory]
    [InlineData("Q239=+1.5", "Q351=+1", -12, -10.5, true)] // a right-hand thread rises counter-clockwise
    [InlineData("Q239=+1.5", "Q351=-1", -10.5, -12, false)]
    [InlineData("Q239=-1.5", "Q351=+1", -10.5, -12, true)]
    [InlineData("Q239=-1.5", "Q351=-1", -12, -10.5, false)]
    public void G262_goes_round_once_in_the_thread_s_own_hand(string pitch, string way, double from, double to, bool counterClockwise)
    {
        var tp = Run(Thread.Replace("Q239=+1.5", pitch).Replace("Q351=+1", way));
        NoProblems(tp);
        Assert.Equal([(from, to, counterClockwise)], Turns(tp, 10));
        Assert.Equal((60.0, 50.0, 50.0), (tp.Moves[^1].End.X, tp.Moves[^1].End.Y, tp.Moves[^1].End.Z));
        Assert.All(tp.Moves.Where(m => m.IsArc), m => Assert.Equal(500, m.Feed));
    }

    [Fact]
    public void Q355_makes_one_long_helix_or_single_turns_apart()
    {
        var one = Turns(Run(Thread.Replace("Q355=0", "Q355=1")), 10);
        Assert.Equal((8, -12.0, 0.0), (one.Count, one[0].From, one[^1].To));
        Assert.Equal([(-12.0, -10.5, true), (-7.5, -6, true), (-3, -1.5, true)], Turns(Run(Thread.Replace("Q355=0", "Q355=3")), 10));
        Assert.Equal([(-1.5, -3.0, false), (-6, -7.5, false), (-10.5, -12, false)], Turns(Run(Thread.Replace("Q355=0", "Q355=3").Replace("Q351=+1", "Q351=-1")), 10));
    }

    [Fact]
    public void G263_countersinks_and_g264_drills_first()
    {
        var sink = Run(Thread.Replace("G262", "G263") + " Q356=-13 Q357=0.2 Q358=-2 Q359=+4 Q254=150");
        NoProblems(sink);
        Assert.Equal(-13, sink.Moves.Where(m => m.Feed == 150 && !m.IsArc).Min(m => m.End.Z));
        Assert.Single(Turns(sink, 10));
        Assert.Equal([(-2.0, -2.0, true)], Turns(sink, 4)); // the front, 4 mm off the middle

        var drill = Run(Thread.Replace("G262", "G264") + " Q356=-14 Q202=5 Q258=0.2 Q257=0 Q256=0.2 Q358=+0 Q359=+0 Q206=120");
        NoProblems(drill);
        Assert.Equal([-5.0, -10, -14], drill.Moves.Where(m => m.Feed == 120 && m.End.Z < 0).Select(m => m.End.Z));
        Assert.Single(Turns(drill, 10));
        Assert.Contains(Run(Thread.Replace("G262", "G264") + " Q356=-12 Q202=5 Q206=120").Diagnostics, d => d.Message.Contains("a third of the pitch"));
    }

    [Theory]
    [InlineData("Q239=+1.5", false)]
    [InlineData("Q239=-1.5", true)]
    public void G265_goes_down_from_the_surface(string pitch, bool counterClockwise)
    {
        var tp = Run(Thread.Replace("G262", "G265").Replace("Q239=+1.5", pitch) + " Q358=-1 Q359=+3 Q360=1 Q254=150");
        NoProblems(tp);
        var turns = Turns(tp, 10);
        Assert.Equal((8, 0.0, -12.0), (turns.Count, turns[0].From, turns[^1].To));
        Assert.All(turns, t => Assert.Equal(counterClockwise, t.CounterClockwise));
        var chamfer = tp.Moves.ToList().FindIndex(m => m.IsArc && Math.Abs(ArcMath.Radii(m).Start - 3) < 1e-6);
        Assert.True(chamfer > tp.Moves.ToList().FindLastIndex(m => m.IsArc && Math.Abs(ArcMath.Radii(m).Start - 10) < 1e-6)); // Q360 = 1: after the thread
    }

    [Fact]
    public void G267_mills_a_thread_on_a_stud()
    {
        var tp = Run(Thread.Replace("G262", "G267") + " Q358=+0 Q359=+0 Q254=150");
        NoProblems(tp);
        Assert.Equal([(-10.5, -12.0, false)], Turns(tp, 20)); // climb: clockwise round the outside, so downwards
        var at = Cut(tp, new Vec3(43, 33, -30), new Vec3(77, 67, 0)); // the stud, 2 mm larger all round at the most
        Assert.Equal((0, 0), (at(60, 50), at(74.4, 50)));
        Assert.True(at(75.6, 50) < -10);
    }

    [Theory]
    [InlineData("Q335=30", "Q335=9", "not smaller")]
    [InlineData("Q239=+1.5", "Q239=+0", "Q239")]
    [InlineData("Q201=-12", "Q201=+12", "positive")]
    public void A_thread_that_cannot_be_milled_is_an_error(string given, string changed, string message)
    {
        var tp = Run(Thread.Replace(given, changed));
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains(message));
        Assert.DoesNotContain(tp.Moves, m => m.End.Z < 0);
    }

    [Fact]
    public void Feeds_by_name_are_read()
    {
        var tp = Run(Thread.Replace("Q253=750", "Q253=FMAX").Replace("Q207=500", "Q207=FAUTO"), "G00 X+60 Y+50 F300 M3");
        NoProblems(tp);
        Assert.All(tp.Moves, m => Assert.Equal(m.IsArc, !m.IsRapid));
        Assert.All(tp.Moves.Where(m => m.IsArc), m => Assert.Equal(300, m.Feed));
        Assert.Contains(Run(Thread.Replace("Q200=2", "Q200=PREDEF")).Diagnostics, d => d.Message.Contains("GLOBAL DEF"));
    }

    [Fact]
    public void The_cycles_are_read_from_klartext_and_repeated_by_a_pattern()
    {
        var klartext = Interpreter.Run("""
            BEGIN PGM STUD MM
            TOOL CALL "D10 END MILL" Z S2000 F400
            L Z+100 R0 FMAX
            CYCL DEF 257 CIRCULAR STUD ~
              Q223=20 ;FINISHED PART DIA. ~
              Q222=24 ;WORKPIECE BLANK DIA. ~
              Q368=0 ~
              Q207= FAUTO ~
              Q351=+1 ~
              Q201=-10 ~
              Q202=5 ~
              Q206=FMAX ~
              Q200=2 ~
              Q203=+0 ~
              Q204=20 ~
              Q370=1 ~
              Q376=0
            L X+60 Y+50 R0 FMAX M3 M99
            END PGM STUD MM
            """);
        NoProblems(klartext);
        Assert.Equal(15, klartext.Moves.Where(m => m.IsArc).Max(m => ArcMath.Radii(m).Start), 6);

        var pattern = Run(Circle.Replace("Q223=50", "Q223=10").Replace("Q222=70", "Q222=14") + "*\nG221 Q225=+30 Q226=+50 Q237=+60 Q238=+0 Q242=2 Q243=1 Q224=+0 Q200=2 Q203=+0 Q204=50", "G00 Z+100");
        Assert.Equal([30.0, 90], pattern.Moves.Where(m => m.IsArc && m.Start.ApproximatelyEquals(m.End)).Select(m => Math.Round(m.Center.X, 6)).Distinct().Take(2));
    }
}
