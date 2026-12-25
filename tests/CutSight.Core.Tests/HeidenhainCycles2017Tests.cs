using System.Globalization;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Drilling and face milling cycles after the TNC 640 Cycle Programming manual (10/2017, 3.6 – 3.10, 5.9, 11.9). The sizes are invented.</summary>
public class HeidenhainCycles2017Tests
{
    private static Toolpath Run(string cycle, ToolDefinition? tool = null, string at = "X10 Y20") => Interpreter.Run(
        $"%C G71 *\nN1 T1 G17 S1000 *\nN2 G00 G40 G90 Z100 M3 *\nN3 {cycle} *\nN4 G00 {at} M99 *\nN99 %C G71 *\n",
        new InterpreterOptions { Dialect = Dialect.HeidenhainIso, Tools = new Dictionary<int, ToolDefinition> { [1] = tool ?? new(1, ToolShape.Drill, 10) } });

    private static List<Move> Cycle(Toolpath path)
    {
        Assert.Empty(path.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Line}: {d.Message}"));
        return [.. path.Moves.Where(m => m.Line == 4).Skip(1)];
    }

    /// <summary>The heights of a hole: "R2" rapid to 2, "F-5" at feed to −5.</summary>
    private static string Heights(Toolpath path) => string.Join(" ", Cycle(path).Select(m =>
        (m.IsRapid ? "R" : "F") + Math.Round(m.End.Z, 6).ToString(CultureInfo.InvariantCulture)));

    // ---------------------------------------------------------------- drilling

    [Fact]
    public void G203_goes_out_after_each_peck_without_chip_breaks() => Assert.Equal(
        "R2 F-5 F2 R-3 F-10 F2 R-8 F-12 R50",
        Heights(Run("G203 Q200=2 Q201=-12 Q206=150 Q202=5 Q210=0 Q203=+0 Q204=50 Q212=0 Q213=0 Q205=0 Q211=0 Q208=500 Q256=0.2")));

    [Fact]
    public void G203_with_the_pecks_of_the_manual()
    {
        // The manual's own example: Q202=5, Q212=1, Q205=3 gives 5, 4, 3, 3. Two breaks, then out.
        Assert.Equal("R2 F-5 R-4.8 F-9 R-8.8 F-12 R2 R-11.8 F-15 R-14.8 F-16 R20",
            Heights(Run("G203 Q200=2 Q201=-16 Q206=150 Q202=5 Q210=0 Q203=+0 Q204=20 Q212=1 Q213=2 Q205=3 Q211=0 Q208=99999 Q256=0.2")));
    }

    [Fact]
    public void G205_breaks_chips_and_stops_nearer_at_each_peck()
    {
        // Pecks of 6 in 18: chips broken each 4; the rapid down stops 0.5 above the first, 1 above the second depth.
        Assert.Equal("R2 F-4 R-3.8 F-6 R2 R-5.5 F-10 R-9.8 F-12 R2 R-11 F-16 R-15.8 F-18 F2 R50",
            Heights(Run("G205 Q200=2 Q201=-18 Q206=150 Q202=6 Q203=+0 Q204=50 Q212=0 Q205=0 Q258=0.5 Q259=1 Q257=4 Q256=0.2 Q211=0 Q379=0 Q253=750 Q208=9999")));
    }

    [Theory] // the table of p. 114 (start of drilling) and 116 (chip breaking), with the surface at 0
    [InlineData(2, 2, -1.6, -0.4)]
    [InlineData(2, 5, -4, -3)]
    [InlineData(2, 25, -23, -23)]
    [InlineData(5, 10, -8, -5)]
    [InlineData(5, 100, -95, -95)]
    [InlineData(20, 25, -20, -5)]
    [InlineData(20, 100, -80, -80)]
    public void G241_begins_and_breaks_chips_where_the_manual_says(double clearance, double start, double begin, double back)
    {
        FormattableString cycle = $"G241 Q200={clearance} Q201=-150 Q206=150 Q211=0 Q203=+0 Q204=50 Q379={start} Q253=750 Q208=1000 Q426=3 Q427=25 Q428=500 Q429=8 Q430=9 Q435=0 Q401=100 Q202=30 Q212=0 Q205=0";
        var moves = Cycle(Run(FormattableString.Invariant(cycle)));
        Assert.Equal(clearance, moves[0].End.Z, 9);
        Assert.Equal((begin, 750), (Math.Round(moves[1].End.Z, 9), moves[1].Feed));
        Assert.Equal((-start - 30, 150), (Math.Round(moves[2].End.Z, 9), moves[2].Feed));
        Assert.Equal((back, 1000), (Math.Round(moves[3].End.Z, 9), moves[3].Feed));
        Assert.Equal((-start - 30, 750), (Math.Round(moves[4].End.Z, 9), moves[4].Feed));
    }

    [Fact]
    public void G241_goes_slower_below_the_dwell_depth()
    {
        var moves = Cycle(Run("G241 Q200=2 Q201=-50 Q206=200 Q211=0 Q203=+10 Q204=20 Q379=0 Q253=750 Q208=0 Q435=45 Q401=40 Q202=99 Q212=0 Q205=0"));
        Assert.Equal([(12, 0), (-35, 200), (-40, 80), (12, 200), (30, 0)], moves.Select(m => (Math.Round(m.End.Z, 9), m.IsRapid ? 0 : m.Feed)));
    }

    [Theory]
    [InlineData("G200 Q200=2 Q201=-20 Q206=100 Q202=20 Q210=0 Q203=+0 Q204=2 Q211=0")]
    [InlineData("G203 Q200=2 Q201=-20 Q206=100 Q202=20 Q210=0 Q203=+0 Q204=2 Q212=0 Q213=0 Q205=0 Q211=0 Q208=0 Q256=0.2")]
    [InlineData("G205 Q200=2 Q201=-20 Q206=100 Q202=20 Q203=+0 Q204=2 Q212=0 Q205=0 Q258=0.5 Q259=1 Q257=0 Q256=0.2 Q211=0 Q379=0 Q253=750 Q208=0")]
    public void Q395_drills_the_full_diameter_to_the_depth(string cycle)
    {
        // Ø10 with a point of 90°: 5 mm of point.
        var drill = new ToolDefinition(1, ToolShape.Drill, 10, PointAngle: 90);
        Assert.Equal(-20, Cycle(Run(cycle + " Q395=0", drill)).Min(m => m.End.Z), 9);
        Assert.Equal(-25, Cycle(Run(cycle + " Q395=1", drill)).Min(m => m.End.Z), 9);
        var unknown = Run(cycle + " Q395=1", new ToolDefinition(1, ToolShape.Flat, 10));
        Assert.Contains(unknown.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.StartsWith("Q395=1", StringComparison.Ordinal));
    }

    [Fact]
    public void Q395_of_another_cycle_does_not_stay()
    {
        var path = Interpreter.Run("%C G71 *\nN1 T1 G17 S1000 *\nN2 G00 G40 G90 Z100 M3 *\n"
            + "N3 G200 Q200=2 Q201=-20 Q206=100 Q202=20 Q210=0 Q203=+0 Q204=2 Q211=0 Q395=1 *\nN4 G200 Q200=2 Q201=-8 Q206=100 Q202=20 Q210=0 Q203=+0 Q204=2 Q211=0 *\nN5 G00 X0 Y0 M99 *\nN99 %C G71 *\n",
            new InterpreterOptions { Dialect = Dialect.HeidenhainIso, Tools = new Dictionary<int, ToolDefinition> { [1] = new(1, ToolShape.Drill, 10) } });
        Assert.Equal(-8, path.Moves.Min(m => m.End.Z), 9);
    }

    [Fact]
    public void G204_bores_from_below()
    {
        // The part is 20 thick with its top at 20, so its underside is at 0; the edge is 15 above the underside of the bar.
        var path = Run("G204 Q200=2 Q249=+5 Q250=20 Q251=3.5 Q252=15 Q253=750 Q254=200 Q255=0 Q203=+20 Q204=50 Q214=1 Q336=0", new ToolDefinition(1, ToolShape.Flat, 12));
        var moves = Cycle(path);
        Assert.Equal(
        [
            (10, 20, 22), (6.5, 20, 22), (6.5, 20, -17), (10, 20, -17), (10, 20, -10), // the edge 5 above the underside
            (10, 20, -17), (6.5, 20, -17), (6.5, 20, 22), (6.5, 20, 70), (10, 20, 70),
        ], moves.Select(m => (m.End.X, m.End.Y, Math.Round(m.End.Z, 9))));
        Assert.Equal((750, 200), (moves[2].Feed, moves[4].Feed));
        Assert.Contains(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.StartsWith("G204", StringComparison.Ordinal));
    }

    [Fact]
    public void G204_needs_a_direction() => Assert.Contains(
        Run("G204 Q200=2 Q249=+5 Q250=20 Q251=3.5 Q252=15 Q253=750 Q254=200 Q255=0 Q203=+20 Q204=50 Q214=0 Q336=0").Diagnostics,
        d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Q214"));

    // ---------------------------------------------------------------- face milling

    private static readonly ToolDefinition Cutter = new(1, ToolShape.Flat, 40);

    private static string Face232(int strategy, string more = "") =>
        $"G232 Q389={strategy} Q225=+10 Q226=+5 Q227=+3 Q386=+0 Q218=100 Q219=60 Q202=2 Q369=0 Q370=1 Q207=500 Q385=300 Q253=2000 Q200=2 Q357=3 Q204=10 {more}";

    private static List<(double X, double Y, double Z, string Kind)> Ends(List<Move> moves) =>
        [.. moves.Select(m => (Math.Round(m.End.X, 6), Math.Round(m.End.Y, 6), Math.Round(m.End.Z, 6), m.IsRapid ? "R" : m.IsArc ? "A" : m.Feed.ToString(CultureInfo.InvariantCulture)))];

    [Fact]
    public void G232_to_and_fro_outside_the_part()
    {
        // 60 wide with steps of 20: passes 20 apart, the first on the edge. In X over the ends by 20 + 3. Two depths of 1.5; the second one backwards.
        var moves = Ends(Cycle(Run(Face232(0), Cutter)));
        Assert.Equal(
        [
            (-13, 5, 100, "R"), (-13, 5, 1.5, "2000"),
            (133, 5, 1.5, "500"), (133, 25, 1.5, "2000"), (-13, 25, 1.5, "500"), (-13, 45, 1.5, "2000"), (133, 45, 1.5, "500"),
            (133, 45, 0, "2000"),
            (-13, 45, 0, "500"), (-13, 25, 0, "2000"), (133, 25, 0, "500"), (133, 5, 0, "2000"), (-13, 5, 0, "500"),
            (-13, 5, 13, "R"),
        ], moves);
    }

    [Fact]
    public void G232_turns_on_the_edge_of_the_part()
    {
        // Q389 = 1: the tool turns with its edge on that of the surface, at the milling feed; it comes down outside.
        var moves = Ends(Cycle(Run(Face232(1).Replace("Q227=+3", "Q227=+2"), Cutter)));
        Assert.Equal([(-13, 5, 0, "2000"), (90, 5, 0, "500"), (90, 25, 0, "500"), (30, 25, 0, "500"), (30, 45, 0, "500"), (90, 45, 0, "500")], moves.Skip(1).SkipLast(1));
    }

    [Fact]
    public void G232_line_by_line_with_the_allowance_last()
    {
        // 2.5 rough in two depths, then 0.5 at the finishing feed; up by Q200 between the lines.
        var moves = Ends(Cycle(Run(Face232(2).Replace("Q369=0", "Q369=0.5"), Cutter)));
        Assert.Equal([(-13, 5, 1.75, "2000"), (133, 5, 1.75, "500"), (133, 5, 3.75, "R"), (-13, 25, 3.75, "2000"), (-13, 25, 1.75, "2000"), (133, 25, 1.75, "500")], moves.Skip(1).Take(6));
        Assert.Equal([1.75, 0.5, 0], moves.Where(m => m.Kind is "500" or "300").Select(m => m.Z).Distinct());
        Assert.All(moves.Where(m => m.Kind == "300"), m => Assert.Equal(0, m.Z));
        Assert.Equal(3, moves.Count(m => m.Kind == "300"));
    }

    [Fact]
    public void G232_mills_to_the_negative_side_of_its_start()
    {
        var moves = Ends(Cycle(Run(Face232(0).Replace("Q218=100", "Q218=-100").Replace("Q219=60", "Q219=-60").Replace("Q202=2", "Q202=5"), Cutter)));
        Assert.Equal([(33, 5, 0, "2000"), (-113, 5, 0, "500"), (-113, -15, 0, "2000"), (33, -15, 0, "500")], moves.Skip(1).Take(4));
    }

    private static string Face233(int strategy, string more = "") =>
        $"G233 Q215=0 Q389={strategy} Q350=1 Q218=100 Q219=60 Q227=+2 Q386=+0 Q369=0 Q202=2 Q370=1 Q207=500 Q385=300 Q253=2000 Q357=3 Q200=2 Q204=10 "
        + (more.Length > 0 ? more : "Q347=0 Q348=0 Q349=0 Q220=0 Q368=0 Q338=0");

    [Fact]
    public void G233_begins_where_the_tool_is()
    {
        var moves = Ends(Cycle(Run(Face233(3), Cutter)));
        Assert.Equal(
        [
            (-13, 20, 100, "R"), (-13, 20, 4, "R"), (-13, 20, 0, "500"),
            (113, 20, 0, "500"), (113, 20, 2, "R"), (-13, 40, 2, "R"), (-13, 40, 0, "2000"), (113, 40, 0, "500"), // on the edge: Q357 beyond it
        ], moves.Take(8));
        Assert.Equal((-13, 20, 12, "R"), moves[^1]);
    }

    [Fact]
    public void G233_along_Y()
    {
        // 60 long in Y now, 100 wide in X: five passes 20 apart.
        var moves = Ends(Cycle(Run(Face233(0).Replace("Q350=1", "Q350=2"), Cutter)));
        Assert.Equal([(10, -3, 0, "500"), (10, 103, 0, "500"), (30, 103, 0, "2000"), (30, -3, 0, "500")], moves.Skip(2).Take(4));
        Assert.Equal(5, moves.Where(m => m.Z == 0).Select(m => m.X).Distinct().Count());
    }

    [Fact]
    public void G233_goes_round_from_the_outside_in()
    {
        // Half of 60 in two steps of 15: the corners of the way at −5, then at 10. In on an arc that ends going up along the left edge.
        var path = Run(Face233(4), Cutter);
        var moves = Ends(Cycle(path));
        Assert.Equal(
        [
            (-13, -3, 0, "500"), (5, 15, 0, "A"), (5, 85, 0, "500"), (115, 85, 0, "500"), (115, 15, 0, "500"), (20, 15, 0, "500"),
            (20, 30, 0, "500"), (20, 70, 0, "500"), (100, 70, 0, "500"), (100, 30, 0, "500"), (20, 30, 0, "500"),
        ], moves.Skip(2).Take(11));
        Assert.Equal(MoveKind.ArcCounterClockwise, Cycle(path)[3].Kind);
        Assert.Equal((-13, 15), (Cycle(path)[3].Center.X, Cycle(path)[3].Center.Y));
    }

    [Theory]
    [InlineData(1, 1, 0)]
    [InlineData(-1, 1, 1)]
    [InlineData(1, -1, 2)]
    [InlineData(-1, -1, 3)]
    public void G233_keeps_off_its_side_walls(int signX, int signY, int seed)
    {
        // Walls on two or three sides with a rounded corner: the tool never gets nearer than the radius, the allowance is left and then finished.
        var random = new Random(seed);
        for (int round = 0; round < 60; round++)
        {
            int[] sides = [.. new[] { -1, 1, -2, 2 }.OrderBy(_ => random.Next()).Take(random.Next(1, 4))];
            double length = random.Next(60, 140), width = random.Next(60, 140), corner = random.Next(0, 30), allowance = random.Next(0, 3) * 0.25;
            int strategy = random.Next(0, 4), direction = random.Next(1, 3);
            var c = CultureInfo.InvariantCulture;
            string cycle = string.Create(c, $"G233 Q215=0 Q389={strategy} Q350={direction} Q218={signX * length} Q219={signY * width} Q227=+4 Q386=+0 Q369=0 Q202=2 Q370=1.2 Q207=500 Q385=300 Q253=2000 Q357=3 Q200=2 Q204=10 ")
                + string.Create(c, $"Q347={sides[0]} Q348={(sides.Length > 1 ? sides[1] : 0)} Q349={(sides.Length > 2 ? sides[2] : 0)} Q220={corner} Q368={allowance} Q338=0");
            var tool = new ToolDefinition(1, ToolShape.Flat, 20);
            var moves = Cycle(Run(cycle, tool, "X0 Y0"));
            double x0 = Math.Min(0, signX * length), x1 = Math.Max(0, signX * length), y0 = Math.Min(0, signY * width), y1 = Math.Max(0, signY * width);
            var nearest = new Dictionary<int, double>();
            foreach (var m in moves.Where(m => m.End.Z < 4 - 1e-9 || m.Start.Z < 4 - 1e-9))
            {
                foreach (var p in ArcMath.Tessellate(m).Concat([(m.Start + m.End) * 0.5]).Where(_ => true))
                {
                    if (m.IsArc && p == (m.Start + m.End) * 0.5)
                        continue;
                    foreach (int side in sides)
                    {
                        double away = side switch { -1 => p.X - x0, 1 => x1 - p.X, -2 => p.Y - y0, _ => y1 - p.Y };
                        Assert.True(away > 10 - 1e-6, $"{cycle}: {p} is {away} from side {side}");
                        nearest[side] = Math.Min(nearest.GetValueOrDefault(side, 1e9), away);
                    }
                    if (corner <= 10)
                        continue;
                    foreach (int sx in sides.Where(v => Math.Abs(v) == 1))
                    {
                        foreach (int sy in sides.Where(v => Math.Abs(v) == 2))
                        {
                            double u = sx < 0 ? p.X - x0 : x1 - p.X, v = sy < 0 ? p.Y - y0 : y1 - p.Y;
                            if (u < corner && v < corner)
                                Assert.True(Math.Sqrt((corner - u) * (corner - u) + (corner - v) * (corner - v)) < corner - 10 + 1e-3, $"{cycle}: {p} cuts the rounded corner");
                        }
                    }
                }
            }
            if (allowance > 0)
                Assert.All(sides, side => Assert.Equal(10, nearest[side], 6));
            // Climb milling with M3: along the wall with the part's wall on the right.
            foreach (var m in allowance > 0 ? moves.Where(m => m.Feed == 300 && !m.IsRapid && !m.IsArc && Math.Abs(m.End.Z) < 1e-9) : [])
            {
                var way = m.End - m.Start;
                int side = Math.Abs(way.X) > Math.Abs(way.Y) ? (m.Start.Y - y0 < y1 - m.Start.Y ? -2 : 2) : m.Start.X - x0 < x1 - m.Start.X ? -1 : 1;
                Assert.True(side switch { -2 => way.X > 0, 2 => way.X < 0, 1 => way.Y > 0, _ => way.Y < 0 }, $"{cycle}: {m.Start} to {m.End} at side {side}");
            }
        }
    }

    [Theory]
    [InlineData("Q227=+0", "equal")]
    [InlineData("Q227=-1", "above")]
    [InlineData("Q202=0", "Q202")]
    public void Face_milling_that_the_control_does_not_do(string change, string said)
    {
        string number = change[..change.IndexOf('=')];
        var path = Run(System.Text.RegularExpressions.Regex.Replace(Face232(0), number + @"=\S+", change), Cutter);
        Assert.Contains(path.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning && d.Message.Contains(said));
        Assert.DoesNotContain(path.Moves, m => m.Line == 4 && !m.IsRapid);
    }

    [Fact]
    public void In_Klartext_too()
    {
        var path = Interpreter.Run("0 BEGIN PGM C MM\n1 TOOL CALL 1 Z S1000\n2 L Z+100 R0 FMAX M3\n3 CYCL DEF 232 FACE MILLING ~\nQ389=+2 ;STRATEGY ~\nQ225=+0 ;START ~\nQ226=+0 ;START ~\nQ227=+2 ;START ~\nQ386=+0 ;END ~\nQ218=+100 ;SIDE ~\nQ219=+60 ;SIDE ~\nQ202=+2 ;DEPTH ~\nQ369=+0 ;FLOOR ~\nQ370=+1 ;OVERLAP ~\nQ207=+500 ;F ~\nQ385=+500 ;F ~\nQ253=FMAX ;F ~\nQ200=+2 ;CLEARANCE ~\nQ357=+3 ;SIDE ~\nQ204=+50 ;2ND\n4 CYCL CALL\n5 END PGM C MM\n",
            new InterpreterOptions { Dialect = Dialect.HeidenhainIso, Tools = new Dictionary<int, ToolDefinition> { [1] = Cutter } });
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(3, path.Moves.Count(m => !m.IsRapid && m.End.X == 123));
        Assert.Equal(3, path.Moves.Count(m => !m.IsRapid)); // FMAX between the lines is a rapid
    }

    // ---------------------------------------------------------------- contour train with its data

    /// <summary>G125 along a line from (0, 0) to (50, 0), the tool Ø10; the end points of the moves below the clearance height.</summary>
    private static (List<Move> Moves, Toolpath Path) Train(string data, string train = "Q15=+1", string mirror = "")
    {
        var path = Interpreter.Run("%C G71 *\nN1 T1 G17 S1000 *\nN2 G00 G40 G90 Z50 M3 *\nN3 G37 P01 1 *\n" + data
            + $"\nN4 G125 Q1=-6 Q3=+0 Q5=+0 Q7=+20 Q10=3 Q11=100 Q12=350 {train} *\n{mirror}\nN5 G79 *\nN6 G00 Z50 M2 *\nN7 G98 L1 *\nN8 G01 X+0 Y+0 *\nN9 X+50 *\nN10 G98 L0 *\nN99 %C G71 *\n",
            new InterpreterOptions { Dialect = Dialect.HeidenhainIso, Tools = new Dictionary<int, ToolDefinition> { [1] = new(1, ToolShape.Flat, 10) } });
        Assert.Empty(path.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Line}: {d.Message}"));
        return ([.. path.Moves.Where(m => m.Start.Z < 0 && m.End.Z < 0 && (m.End.X != m.Start.X || m.End.Y != m.Start.Y))], path);
    }

    private static (double, double) Round(Vec3 p) => (Math.Round(p.X, 6), Math.Round(p.Y, 6));

    [Theory]
    [InlineData("Q391=1", 5, false)]
    [InlineData("Q391=2", -5, false)]
    [InlineData("Q391=1", 5, true)]
    public void G270_on_an_arc(string side, double y, bool upCut)
    {
        // A quarter of radius 8 on the tool's side of the line, away from the contour.
        var (moves, _) = Train($"N3 G270 Q390=1 {side} Q392=8 Q393=+90 Q394=+2 *", upCut ? "Q15=-1" : "Q15=+1");
        Assert.Equal(6, moves.Count); // two depths
        double away = y + Math.Sign(y) * 8;
        // Climb milling has the part on the right: left of the line forward, right of it backward.
        bool forward = y > 0 != upCut;
        (double Start, double End) x = forward ? (0, 50) : (50, 0);
        int d = forward ? 1 : -1;
        Assert.Equal((x.Start - 8 * d, away), Round(moves[0].Start));
        Assert.True(moves[0].IsArc);
        Assert.Equal((x.Start, y), Round(moves[0].End));
        Assert.Equal((x.End, y), Round(moves[1].End));
        Assert.True(moves[2].IsArc);
        Assert.Equal((x.End + 8 * d, away), Round(moves[2].End));
        Assert.All(moves.Where(m => m.IsArc), m => Assert.Equal(8 * Math.PI / 2, m.Length, 6));
    }

    [Theory]
    [InlineData(2, "0")] // straight on
    [InlineData(3, "1")] // at right angles
    public void G270_on_a_line(int approach, string right)
    {
        var (moves, _) = Train($"N3 G270 Q390={approach} Q391=1 Q392=8 Q393=+90 Q394=+4 *");
        Assert.Equal(right == "1" ? (0, 9) : (-4, 5), Round(moves[0].Start));
        Assert.Equal((0, 5), Round(moves[0].End));
        Assert.Equal((50, 5), Round(moves[1].End));
        Assert.Equal(right == "1" ? (50, 9) : (54, 5), Round(moves[2].End));
    }

    [Fact]
    public void G270_to_and_fro_comes_and_leaves_once()
    {
        var (moves, _) = Train("N3 G270 Q390=2 Q391=0 Q392=0 Q393=0 Q394=+4 *", "Q15=0");
        Assert.Equal([(0, 0), (50, 0), (0, 0), (-4, 0)], moves.Select(m => Round(m.End)));
        Assert.Equal([-3, -3, -6, -6], moves.Select(m => m.End.Z));
    }

    [Fact]
    public void G125_longer_at_both_ends()
    {
        var (moves, _) = Train("", "Q15=+1 Q18=0 Q446=+0.01 Q447=+10 Q448=+2");
        Assert.Equal((-2, 0), Round(moves[0].Start));
        Assert.Equal((52, 0), Round(moves[2].End));
    }

    [Fact]
    public void G125_after_a_coarse_tool_says_so() => Assert.Contains(Train("", "Q15=+1 Q18=2").Path.Diagnostics,
        d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("Q18"));
}
