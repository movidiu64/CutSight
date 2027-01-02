using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// G41 / G42 along a contour that the tool is too large for: what the path then is, and what each control does about it.
/// The contours are invented, the tool is Ø10 and on the left.
/// </summary>
public class RadiusTooSmallTests
{
    private static Toolpath Philips(string contour) => Interpreter.Run(
        $"%PM9001\nN9001\nN1 G17 T1 M6\n(T1 MILL D:10.)\nN2 G90\nN3 S1000 M3\nN4 G0 X-20 Y15 Z-5.\nF200\nG43 Y0\nG41\n{contour}\nG40\nN900 M30\n",
        new InterpreterOptions { Dialect = Dialect.Philips432 });

    private static Toolpath Fanuc(string contour, Dialect? dialect = null, OutsideCorners corners = OutsideCorners.Arc) => Interpreter.Run(
        $"G90 G17 G10 L12 P1 R5.\nG0 X-20 Y15\nG1 Z-5 F200\nG41 D1 X-10 Y0\n{contour}\nG40 G1 Y60\nM30\n",
        new InterpreterOptions { Dialect = dialect ?? Dialect.Fanuc, OutsideCorners = corners });

    private static Diagnostic Error(Toolpath tp) => Assert.Single(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

    private static List<Diagnostic> Narrow(Toolpath tp) => [.. tp.Diagnostics.Where(d => d.Message.Contains("does not fit between", StringComparison.Ordinal))];

    private static void At(double x, double y, Move m) =>
        Assert.True(Math.Abs(m.End.X - x) < 1e-3 && Math.Abs(m.End.Y - y) < 1e-3, $"{m.End} instead of {x}, {y}");

    // A slot of 6 mm, 20 deep, in a side along X; its bottom is given by each test.
    private const string Before = "G1 X20 Y0\nY-20\n", After = "\nG1 Y0\nX50";

    // ---------------------------------------------------------------- Philips 432, manual 6.2.7, p. 6-21

    [Fact]
    public void Philips_runs_a_straight_bottom_backwards_and_says_that_it_does_not_stop()
    {
        // Fig. 6.2.7-1: the walls are at X20 and X26, so the tool goes down at X25, back to X21, and up.
        var tp = Philips(Before + "X26" + After);
        var error = Error(tp);
        Assert.Contains("The control does not stop", error.Message);
        var bottom = Assert.Single(tp.Moves, m => m.Line == error.Line);
        Assert.Equal((25, -15), (Math.Round(bottom.Start.X, 6), Math.Round(bottom.Start.Y, 6)));
        At(21, -15, bottom);
    }

    [Fact]
    public void Philips_goes_round_nearly_the_whole_circle_when_the_bottom_is_an_arc()
    {
        // Fig. 6.2.7-2: the bottom is an arc of R8 that stands up into the slot, round (23, -20 - √55). Beside it the tool is on R13,
        // from X25 to X21 in the programmed direction: 360° - 2 asin(2 / 13) = 342.3°, 13 mm below the centre at the deepest.
        double middle = -20 - Math.Sqrt(55);
        var tp = Philips(Before + FormattableString.Invariant($"G2 X26 I23 J{middle:0.####}") + After);
        var error = Error(tp);
        Assert.Contains("does not stop", error.Message);
        Assert.Contains("342°", error.Message);
        var arc = Assert.Single(tp.Moves, m => m.Line == error.Line);
        Assert.Equal(MoveKind.ArcClockwise, arc.Kind);
        At(21, middle + Math.Sqrt(165), arc);
        Assert.Equal(342.3, Math.Abs(ArcMath.Sweep(arc)) * 180 / Math.PI, 1);
        Assert.Equal(middle - 13, Enumerable.Range(0, 2001).Min(k => ArcMath.PointAt(arc, k / 2000.0).Y), 3);
    }

    [Fact]
    public void Philips_stops_at_an_inside_arc_smaller_than_the_tool()
    {
        var error = Error(Philips("G1 X30 Y0\nG3 X33 Y3 I30 J3\nG1 Y40"));
        Assert.Contains("shows an error and stops", error.Message);
        Assert.Contains("arc radius 3", error.Message);
    }

    [Fact]
    public void Philips_takes_an_inside_arc_as_large_as_the_tool()
    {
        // Only a tool larger than the arc is an error there. The tool stands in the corner, at (25, 5).
        var tp = Philips("G1 X25 Y0\nG3 X30 Y5 I25 J5\nG1 Y40");
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        At(25, 5, tp.Moves.Last(m => m.Line == 10));
        At(25, 40, tp.Moves.Last(m => m.Line == 12));
    }

    [Fact]
    public void Philips_outside_a_corner_goes_to_where_the_offsets_meet_so_a_small_step_is_cut_right()
    {
        // P. 6-10. In (30, 0), up by 2 and on: the tool stops at X25 and goes up to Y7, never below Y5.
        var tp = Philips("G1 X30 Y0\nY2\nX60");
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var path = tp.Moves.Where(m => m.Line is >= 10 and <= 12).ToList();
        Assert.Equal(3, path.Count);
        At(25, 5, path[0]);
        At(25, 7, path[1]);
        At(60, 7, path[2]);
    }

    // ---------------------------------------------------------------- the other controls

    [Fact]
    public void Each_control_has_its_own_words()
    {
        const string contour = "G1 X30 Y0\nG3 X33 Y3 I0 J3\nG1 Y40";
        Assert.Contains("PS0041", Error(Fanuc(contour)).Message);
        Assert.Contains("PS0041", Error(Fanuc(contour, Dialect.Haas)).Message);
        var iso = Interpreter.Run("%T G71 *\nN10 G99 T1 L+0 R+5*\nN20 T1 G17 S3000*\nN30 G00 G40 G90 X-20 Y+15 Z-5 M3*\nN40 G01 G41 X-10 Y+0 F200*\n"
            + "N50 X+30*\nN60 I+30 J+3 G03 X+33 Y+3*\nN70 G01 Y+40*\nN80 G40 X+0*\nN99999999 %T G71 *\n", new InterpreterOptions { Dialect = Dialect.HeidenhainIso });
        Assert.Contains("Tool radius too large", Error(iso).Message);
    }

    [Fact]
    public void Fanuc_with_straight_corners_cuts_a_small_step_without_an_alarm()
    {
        // B-64604EN-2, p. 252: no alarm at a straight step. It was drawn back to (25, 2), 3 mm into the floor, with an error.
        var tp = Fanuc("X30\nY2\nX60", corners: OutsideCorners.Straight);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var path = tp.Moves.Where(m => m.Line is >= 4 and <= 6).ToList();
        At(25, 5, path[0]);
        At(25, 7, path[1]);
        Assert.Equal(5, path.Min(m => Math.Min(m.Start.Y, m.End.Y)), 6);

        // With arcs the tool has to come beside the end of the step first.
        Assert.Contains("PS0041", Error(Fanuc("X30\nY2\nX60")).Message);
    }

    // ---------------------------------------------------------------- narrow places made of several moves

    // A pocket behind a neck from X20 to X26 and from Y0 to Y-5; each of its moves has room on its own.
    private static string Neck(string right) => $"G1 X20 Y0\nY-5\nX10\nY-25\nX46\nY-5\nX{right}\nY0\nX60";

    [Theory]
    [InlineData("26", 4.0)]
    [InlineData("29.9", 0.1)]
    [InlineData("22", 8.0)] // the tool's centre is beyond the other side
    public void A_neck_thinner_than_the_tool_is_told(string right, double depth)
    {
        foreach (var tp in new[] { Philips(Neck(right)), Fanuc(Neck(right)), Fanuc(Neck(right), Dialect.Haas), Fanuc(Neck(right), corners: OutsideCorners.Straight) })
        {
            var found = Assert.Single(Narrow(tp));
            Assert.Equal(DiagnosticSeverity.Warning, found.Severity);
            Assert.Contains(FormattableString.Invariant($"up to {depth:0.##} mm"), found.Message);
        }
    }

    [Theory]
    [InlineData("30")]
    [InlineData("30.5")]
    [InlineData("35")]
    public void A_neck_with_room_is_not(string right) => Assert.Empty(Narrow(Fanuc(Neck(right))).Concat(Narrow(Philips(Neck(right)))));

    [Fact]
    public void A_neck_of_short_lines_is_told_once()
    {
        // Two sides that come nearer to each other, as CAM writes a curve: 6 mm at the narrowest, in the middle.
        static double Half(int k) => 3 + (k - 20) * (k - 20) * 0.02;
        var down = Enumerable.Range(0, 41).Select(k => FormattableString.Invariant($"X{20 - Half(k):0.####} Y{-k * 0.5:0.####}"));
        var up = Enumerable.Range(0, 41).Reverse().Select(k => FormattableString.Invariant($"X{20 + Half(k):0.####} Y{-k * 0.5:0.####}"));
        var tp = Fanuc("G1 X0 Y0\n" + string.Join("\n", down) + "\nY-40\nX40\n" + string.Join("\n", up) + "\nX60");
        Assert.Contains("up to 4 mm", Assert.Single(Narrow(tp)).Message);
    }

    [Fact]
    public void A_slot_that_is_told_at_its_bottom_is_not_told_again() => Assert.Empty(Narrow(Fanuc(Before + "X26" + After)));

    [Theory]
    // Straight in and straight out of a pocket, past the same place by 3 mm.
    [InlineData("G1 X20 Y20\nY0\nX60\nY40\nX-10\nY0\nX23\nY20")]
    // Past an outside corner of 45° on the way in and out: the lines cross.
    [InlineData("G1 X0 Y-20\nY50\nX50 Y0\nX-20")]
    // Roughing from the inside out: each pass goes over the line of the one before.
    [InlineData("G1 X30 Y20\nX40\nY30\nX20\nY20\nX30\nX30 Y16\nX44\nY34\nX16\nY16\nX30\nX30 Y12\nX48\nY38\nX12\nY12\nX30")]
    // Two sides 6 mm apart, but at different depths.
    [InlineData("G1 X20 Y0\nY-20\nX60\nZ5\nX100\nZ-20\nY0\nX26\nY-20\nX70")]
    public void Ways_in_and_out_and_passes_are_no_narrow_places(string contour) => Assert.Empty(Narrow(Fanuc(contour)));
}
