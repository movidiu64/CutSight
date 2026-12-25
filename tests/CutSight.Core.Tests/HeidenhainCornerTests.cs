using System.Globalization;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Heidenhain M97, M98 and M120 in cutter compensation (TNC 640 ISO 9/2016, p. 396, 397, 401). The contours are invented, the tool is Ø20.</summary>
public class HeidenhainCornerTests
{
    private const double R = 10;

    private static Toolpath Run(string contour, string start = "X-30 Y0") => Interpreter.Run(
        $"%C G71 *\nN1 T1 G17 S1000 *\nN2 G00 G40 G90 Z-5 M3 *\nN3 G00 {start} *\n{contour}\nN90 M30 *\nN99 %C G71 *\n",
        new InterpreterOptions { Dialect = Dialect.HeidenhainIso, Tools = new Dictionary<int, ToolDefinition> { [1] = new(1, ToolShape.Flat, 2 * R) } });

    private static List<string> Errors(Toolpath path) =>
        [.. path.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Line}: {d.Message}")];

    private static List<Move> Cuts(Toolpath path) => [.. path.Moves.Where(m => !m.IsRapid)];

    private static void At(double x, double y, Move m) => Assert.True(Math.Abs(m.End.X - x) < 1e-6 && Math.Abs(m.End.Y - y) < 1e-6, $"{m.End} instead of {x}, {y}");

    private const string Step = "N10 G01 G41 X0 Y0 F500 *\nN20 X50 {0} *\nN30 Y-0.5 *\nN40 X100 *\nN50 Y0 {0} *\nN60 X150 *\nN70 G40 Y40 *";

    [Fact]
    public void A_step_smaller_than_the_tool_stops_the_control_without_M97() => Assert.NotEmpty(Errors(Run(string.Format(CultureInfo.InvariantCulture, Step, ""))));

    [Fact]
    public void M97_goes_over_the_crossing_of_the_offsets()
    {
        // The picture of the manual: beyond the corner before it goes down, and up again as far before the other one.
        var path = Run(string.Format(CultureInfo.InvariantCulture, Step, "M97"));
        Assert.Empty(Errors(path));
        var cuts = Cuts(path);
        Assert.Equal(7, cuts.Count);
        At(0, 10, cuts[0]);
        At(60, 10, cuts[1]);
        At(60, 9.5, cuts[2]);
        At(90, 9.5, cuts[3]);
        At(90, 10, cuts[4]);
        At(150, 10, cuts[5]);
    }

    [Fact]
    public void M97_is_for_its_own_block_only()
    {
        var cuts = Cuts(Run("N10 G01 G41 X0 Y0 F500 *\nN20 X50 M97 *\nN30 Y-60 *\nN40 X0 *\nN50 G40 Y-90 *"));
        At(60, 10, cuts[1]);
        At(60, -60, cuts[2]);
        Assert.True(cuts[3].IsArc);
    }

    [Fact]
    public void M98_goes_on_to_the_end_of_an_open_side()
    {
        // Down the right side of a block to Y-40, where the floor is open: beside the end of the side, then on along the floor.
        var path = Run("N10 G01 G41 X0 Y0 F500 *\nN20 X20 *\nN30 Y-40 M98 *\nN40 X90 *\nN50 G40 Y30 *");
        Assert.Empty(Errors(path));
        Assert.Contains(path.Diagnostics, d => d.Message.StartsWith("M98", StringComparison.Ordinal));
        var cuts = Cuts(path);
        var down = Assert.Single(cuts, m => m.Line == 6 && !m.IsArc);
        At(30, -40, down);
        var floor = Assert.Single(cuts, m => m.Line == 7);
        Assert.Equal(down.End, floor.Start);
        At(90, -30, floor);
    }

    // ---------------------------------------------------------------- M120

    [Fact]
    public void M120_leaves_a_small_step_out()
    {
        var path = Run(Step.Replace("G41", "G41 M120 LA5").Replace("{0}", ""));
        Assert.Empty(Errors(path));
        // Round the corner at 50 to where the arc is 9.5 over the corner's height less 0: y = 9.5 at x = 50 + √(10² − 9.5²).
        double x = Math.Sqrt(100 - 9.5 * 9.5);
        var cuts = Cuts(path);
        At(50, 10, cuts[1]);
        Assert.True(cuts[2].IsArc);
        At(50 + x, 9.5, cuts[2]);
        At(100 - x, 9.5, cuts[3]);
        Assert.True(cuts[4].IsArc);
        At(100, 10, cuts[4]);
        At(150, 10, cuts[5]);
        Assert.Equal(2, path.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning && d.Message.StartsWith("M120", StringComparison.Ordinal)));
    }

    [Fact]
    public void M120_passes_over_a_groove_that_is_too_narrow()
    {
        // A groove 12 wide and 30 deep: the tool dips between its two edges, where the arcs round them cross.
        var path = Run("N10 G01 G41 X0 Y0 F500 M120 LA6 *\nN20 X40 *\nN30 Y-30 *\nN40 X52 *\nN50 Y0 *\nN60 X100 *\nN70 G40 Y40 *");
        Assert.Empty(Errors(path));
        var cuts = Cuts(path);
        At(40, 10, cuts[1]);
        At(46, 8, cuts[2]);
        At(52, 10, cuts[3]);
        At(100, 10, cuts[4]);
        var said = Assert.Single(path.Diagnostics, d => d.Message.StartsWith("M120", StringComparison.Ordinal));
        Assert.Contains("lines 7 to 9", said.Message);
    }

    [Fact]
    public void M120_that_looks_too_few_blocks_ahead_does_not_see_the_other_side()
    {
        // The same groove, 1 block ahead: its two sides are 2 blocks apart.
        Assert.NotEmpty(Errors(Run("N10 G01 G41 X0 Y0 F500 M120 LA1 *\nN20 X40 *\nN30 Y-30 *\nN40 X52 *\nN50 Y0 *\nN60 X100 *\nN70 G40 Y40 *")));
    }

    [Fact]
    public void M120_ends_with_G40_and_without_LA()
    {
        string step = Step.Replace("{0}", "");
        Assert.NotEmpty(Errors(Run("N5 G01 G41 X-20 Y0 F500 M120 LA5 *\nN6 X-10 *\nN7 G40 X-30 Y30 *\n" + step)));
        Assert.NotEmpty(Errors(Run(step.Replace("G41", "G41 M120 LA0"))));
        Assert.NotEmpty(Errors(Run(step.Replace("G41", "G41 M120"))));
    }

    [Fact]
    public void M120_leaves_out_an_arc_smaller_than_the_tool()
    {
        // A round notch of radius 6 in a straight side.
        var path = Run("N10 G01 G41 X0 Y0 F500 M120 LA4 *\nN20 X40 *\nN30 G03 X52 Y0 R+6 *\nN40 G01 X100 *\nN50 G40 Y40 *");
        Assert.Empty(Errors(path));
        var cuts = Cuts(path);
        At(46, 8, cuts[2]);
        At(100, 10, cuts[4]);
    }

    [Fact]
    public void M120_in_Klartext()
    {
        var path = Interpreter.Run("0 BEGIN PGM C MM\n1 TOOL CALL 1 Z S1000\n2 L Z-5 R0 FMAX M3\n3 L X-30 Y+0 FMAX\n4 L X+0 Y+0 RL F500 M120 LA6\n5 L X+40\n6 L Y-30\n7 L X+52\n8 L Y+0\n9 L X+100\n10 L Y+40 R0\n11 END PGM C MM\n",
            new InterpreterOptions { Dialect = Dialect.HeidenhainIso, Tools = new Dictionary<int, ToolDefinition> { [1] = new(1, ToolShape.Flat, 2 * R) } });
        Assert.Empty(Errors(path));
        At(46, 8, Cuts(path)[2]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void M120_changes_nothing_where_the_tool_fits(int seed)
    {
        // Closed outlines round a centre, with sides longer than the tool is wide, in both directions and on both sides.
        var random = new Random(seed);
        for (int round = 0; round < 40; round++)
        {
            int corners = random.Next(4, 12);
            var points = Enumerable.Range(0, corners).Select(k =>
            {
                double angle = 2 * Math.PI * (k + 0.3 * random.NextDouble()) / corners, far = 150 + 60 * random.NextDouble();
                return new Vec3(Math.Round(far * Math.Cos(angle), 3), Math.Round(far * Math.Sin(angle), 3), 0);
            }).ToList();
            if (random.Next(2) == 0)
                points.Reverse();
            var c = CultureInfo.InvariantCulture;
            var middle = (points[0] + points[1]) * 0.5;
            string Point(Vec3 p) => string.Create(c, $"X{p.X:0.###} Y{p.Y:0.###}");
            string side = random.Next(2) == 0 ? "G41" : "G42";
            string contour = $"N10 G01 {side} {Point(middle)} F500 LOOK *\n" + string.Concat(points.Skip(1).Append(points[0]).Select(p => $"N20 {Point(p)} *\n"))
                + $"N30 {Point(middle)} *\nN40 G40 X0 Y0 *";
            var plain = Run(contour.Replace(" LOOK", ""));
            Assert.Empty(Errors(plain));
            var ahead = Run(contour.Replace("LOOK", $"M120 LA{random.Next(1, 4)}"));
            Assert.Equal(plain.Moves.Count, ahead.Moves.Count);
            foreach (var (a, b) in plain.Moves.Zip(ahead.Moves))
            {
                Assert.Equal((a.Kind, a.Line, a.Source, a.SourceIndex), (b.Kind, b.Line, b.Source, b.SourceIndex));
                Assert.True((a.End - b.End).Length < 0.006, $"seed {seed}, outline {round}, line {a.Line}: {a.End} and {b.End}");
            }
            Assert.DoesNotContain(ahead.Diagnostics, d => d.Message.StartsWith("M120", StringComparison.Ordinal));
        }
    }
}
