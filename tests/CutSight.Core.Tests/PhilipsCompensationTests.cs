using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Philips 432: how G41 / G42 begins and G40 ends (manual 6.2.3 and 6.2.4, p. 6-12 – 6-15). The contours are invented, the tool is Ø10.</summary>
public class PhilipsCompensationTests
{
    private static List<Move> Path(string program, string start = "X0 Y0")
    {
        var tp = Interpreter.Run($"%PM9001\nN9001\nN1 G17 T1 M6\n(T1 MILL D:10.)\nN2 G90\nN3 S1000 M3\nN4 G0 {start} Z-5.\nF200\n{program}\nN900 M30\n", new InterpreterOptions { Dialect = Dialect.Philips432 });
        Assert.Empty(tp.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).Select(d => $"{d.Line}: {d.Message}"));
        return [.. tp.Moves.Where(m => !m.IsRapid)];
    }

    private static void At(double x, double y, Move m) => Assert.True(Math.Abs(m.End.X - x) < 1e-6 && Math.Abs(m.End.Y - y) < 1e-6, $"{m.End} instead of {x}, {y}");

    [Fact]
    public void Inside_a_corner_the_tool_starts_where_both_offsets_meet()
    {
        // To (40, 0), then up, with the tool on the left: beside both lines.
        var path = Path("G41\nG1 X40\nY50\nG40");
        At(35, 5, path[0]);
        At(35, 50, path[1]);
    }

    [Fact]
    public void Outside_a_corner_it_starts_beyond_it()
    {
        var path = Path("G42\nG1 X40\nY50\nG40");
        At(45, -5, path[0]);
        At(45, 50, path[1]);
    }

    [Fact]
    public void Outside_a_sharp_corner_it_goes_round_on_an_arc()
    {
        // Back by 135°: to beside the end of the first move, round the corner, along the second one.
        var path = Path("G42\nG1 X40\nX20 Y20\nG40");
        double s = 5 / Math.Sqrt(2);
        At(40, -5, path[0]);
        Assert.True(path[1].IsArc);
        At(40 + s, s, path[1]);
        At(20 + s, 20 + s, path[2]);
    }

    [Fact]
    public void Straight_on_it_starts_beside_the_point()
    {
        var path = Path("G41\nG1 X10\nX40\nG40");
        At(10, 5, path[0]);
        At(40, 5, path[1]);
    }

    [Theory]
    [InlineData("G41", 15.0, true)]  // beside a circle of 20 its path has 15 inside
    [InlineData("G42", 25.0, false)] // and 25 outside
    public void The_first_contour_move_can_be_an_arc(string side, double radius, bool inside)
    {
        // Fig. 6.2.3-2: up to (0, 20), then round the origin to the left: the parallel of the first line is at X∓5.
        var path = Path($"{side}\nG1 X0 Y20\nG3 X-20 Y0 I0 J0\nG40", "X0 Y-10");
        double x = inside ? -5 : 5;
        At(x, Math.Sqrt(radius * radius - 25), path[0]);
        Assert.True(path[1].IsArc);
        At(-radius, 0, path[1]);
    }

    [Fact]
    public void It_can_start_on_an_arc()
    {
        // Fig. 6.2.3-3: a quarter from (0, 0) to (20, 20) and straight on; the tool, outside, ends it at Y25.
        var path = Path("G41\nG2 X20 Y20 I20 J0\nG1 X60\nG40");
        Assert.True(path[0].IsArc);
        At(20, 25, path[0]);
        // Its centre stays above X20, as far from (0, 0) as from (20, 25): 20² + y² = (25 - y)².
        Assert.Equal((20, 4.5), (Math.Round(path[0].Center.X, 6), Math.Round(path[0].Center.Y, 6)));
        At(60, 25, path[1]);
    }

    [Fact]
    public void G40_alone_ends_at_right_angles_and_with_a_move_at_the_corner()
    {
        var alone = Path("G41\nG1 X10\nX40\nG40\nG1 X50 Y30");
        At(40, 5, alone[1]);
        At(50, 30, alone[2]);

        // Up from (40, 0): the corner is on the left, so the tool stops 5 earlier.
        var inside = Path("G41\nG1 X10\nX40\nG40 Y30");
        At(35, 5, inside[1]);
        At(40, 30, inside[2]);

        // Down from (40, 0): outside, it goes on by 5.
        var outside = Path("G41\nG1 X10\nX40\nG40 Y-30");
        At(45, 5, outside[1]);
        At(40, -30, outside[2]);

        // Fig. 6.2.4-3: back under the contour: round the corner on an arc, then to the point.
        var sharp = Path("G41\nG1 X10\nX40\nG40 X10 Y-30");
        At(40, 5, sharp[1]);
        Assert.True(sharp[2].IsArc);
        At(40 + 5 / Math.Sqrt(2), -5 / Math.Sqrt(2), sharp[2]);
        At(10, -30, sharp[3]);
    }

    [Fact]
    public void After_G43_the_tool_starts_from_the_approach()
    {
        // As the example on p. 6-13: TO the line first, then along it.
        var path = Path("G1\nG43 Y20\nG42 X35\nY60\nG40", "X0 Y0");
        At(0, 15, path[0]);
        At(40, 15, path[1]); // outside the corner, where the offsets meet
        At(40, 60, path[2]);
    }
}
