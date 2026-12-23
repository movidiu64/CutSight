using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

public class SimulationRegressionTests
{
    private const string Wire = "TP 0\nTN 20\nH001 = +0.15\nH001\n";

    [Theory]
    [InlineData("G17 G0 X10 Y0\nG03 I-10 J0")]
    [InlineData("G18 G0 X10 Z0\nG02 I-10 K0")]
    [InlineData("G19 G0 Y10 Z0\nG02 J-10 K0")]
    [InlineData("G17 G0 X10 Y0\nG03 I-10")]
    public void Full_circle_needs_no_endpoint(string code)
    {
        var path = Interpreter.Run(code + " F100\nM30");
        var arc = Assert.Single(path.Moves, m => m.IsArc);
        Assert.Equal(arc.Start, arc.End);
        Assert.Equal(20 * Math.PI, arc.Length, 8);
        Assert.Empty(path.Diagnostics);
    }

    [Fact]
    public void A_modal_circle_does_not_repeat_on_a_feed_change()
    {
        var path = Interpreter.Run("G0 X10\nG3 I-10 F100\nI-10\nF200\nM30");
        Assert.Equal(2, path.Moves.Count(m => m.IsArc));
    }

    [Theory]
    [InlineData("G68 X0 Y0 R90", false)]
    [InlineData("G26 RA90", true)]
    public void Rotation_preserves_the_physical_start_of_the_next_arc(string rotation, bool wire)
    {
        // After the frame turns, physical (10,0) is program (0,-10).
        string start = wire ? Wire + "G92 X0 Y0\n" : "";
        var path = Interpreter.Run(start + $"G0 X10 Y0\n{rotation}\nG3 X10 Y0 I0 J10 F100\nM02");
        var arc = Assert.Single(path.Moves, m => m.IsArc);
        Assert.True(path.Moves[0].End.ApproximatelyEquals(arc.Start));
        Assert.True(new Vec3(0, 10, 0).ApproximatelyEquals(arc.End));
        Assert.True(Vec3.Zero.ApproximatelyEquals(arc.Center));
        Assert.Equal(5 * Math.PI, arc.Length, 8);
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("(T91)\nG1 X10", 0)]
    [InlineData(";T91\nG1 X10", 0)]
    [InlineData("G00X10\nN10T91\nG01X20", 20)]
    [InlineData("G00X10\nN10 T91\nG01X20", 20)]
    public void Only_executable_thread_commands_affect_stock(string body, double height)
    {
        var path = Interpreter.Run(Wire + body + "\nM02");
        var map = MaterialSimulation.RunAll(path, StockBox.Auto(path)!, 400).Result;
        Assert.Equal(height, map.HeightAt(5, 0)!.Value, 6);
    }

    [Fact]
    public void Mill_tool_numbers_are_not_wire_commands()
    {
        var path = Interpreter.Run("G21 G90\nT90 M6 (D10)\nG0 Z10\nG1 X10 F200\nT91 M6 (D6)\nG1 X20\nM30");
        Assert.False(path.IsWireEdm);
        Assert.Equal(90, path.Moves[0].Tool);
        Assert.Equal(91, path.Moves[^1].Tool);
    }

    [Theory]
    [InlineData("(G200 Q200=2)")]
    [InlineData(";G200 Q200=2")]
    public void Comments_do_not_change_arc_centre_mode(string comment)
    {
        var path = Interpreter.Run(comment + "\nG0 X10 Y0\nG03 X0 Y10 I-10 J0 F100\nM30");
        Assert.Equal(5 * Math.PI, path.Statistics.FeedLength, 8);
        Assert.Empty(path.Diagnostics);
    }

    [Theory]
    [InlineData("H001 = +.")]
    [InlineData("TP .")]
    [InlineData("TN 1..2")]
    [InlineData("FLAG7D -.")]
    [InlineData("G26 RA.")]
    [InlineData("C9999999999999 = 1")]
    [InlineData("H9999999999999 = 1")]
    public void Malformed_wire_fields_report_the_source_line(string field)
    {
        var path = Interpreter.Run("TP 0\n" + field + "\nM02");
        Assert.Contains(path.Diagnostics, d => d.Line == 1 && d.Severity != DiagnosticSeverity.Info);
    }

    [Theory]
    [InlineData("G04 P2.0")]
    [InlineData("G04 P2000")]
    [InlineData("G04 X2.")]
    public void Dwell_holds_the_endpoint_without_changing_feed(string dwell)
    {
        var path = Interpreter.Run($"G1 X10 F600\n{dwell}\nG1 X20\nM30");
        var timeline = new ToolpathTimeline(path);
        Assert.Equal(2, path.Moves.Count);
        Assert.Equal(4, path.Statistics.EstimatedTime.TotalSeconds, 6);
        Assert.Equal(4, timeline.TotalSeconds, 6);
        Assert.Equal(5, timeline.Locate(0.5).Position.X, 6);
        Assert.Equal(10, timeline.Locate(2).Position.X, 6);
        Assert.Equal(15, timeline.Locate(3.5).Position.X, 6);
    }

    [Fact]
    public void Leading_and_trailing_dwells_include_consecutive_pauses()
    {
        var path = Interpreter.Run("G4 P1000\nG1 X10 F600\nG4 P500\nG4 P500");
        var timeline = new ToolpathTimeline(path);
        Assert.Equal(3, timeline.TotalSeconds, 6);
        Assert.Equal(0, timeline.Locate(0.5).Position.X, 6);
        Assert.Equal(5, timeline.Locate(1.5).Position.X, 6);
        Assert.Equal(10, timeline.Locate(2.5).Position.X, 6);
    }

    [Fact]
    public void Wire_kerf_is_independent_of_H_when_diameter_is_known()
    {
        var options = new InterpreterOptions { WireDiameter = 0.20, WireGap = 0.01 };
        string code = Wire + "G41 H001\nG1 X5\nY5\nG40 X10\nM02";
        var path = Interpreter.Run(code, options);
        var tool = path.Tools[1];
        Assert.Equal(0.20, tool.Diameter, 8);
        Assert.Equal(0.11, tool.CuttingRadius, 8);
        Assert.Equal(0.15, tool.WireOffset!.Value, 8);
        Assert.Contains(path.Moves, m => Math.Abs(m.End.X - 4.85) < 1e-8);
        var map = MaterialSimulation.RunAll(path, StockBox.Auto(path)!, 1200).Result;
        Assert.Equal(0, map.HeightAt(4.94, 2.5)!.Value, 6);
        Assert.Equal(20, map.HeightAt(4.98, 2.5)!.Value, 6);
    }

    [Fact]
    public void Wire_estimate_uses_setup_only_until_an_explicit_feed()
    {
        var path = Interpreter.Run(Wire + "G1 X10\nX20 F12\nM02", new InterpreterOptions { WireFeedRate = 6 });
        Assert.Equal(6, path.Moves[0].Feed);
        Assert.Equal(12, path.Moves[1].Feed);
        Assert.Equal(150, path.Statistics.EstimatedTime.TotalSeconds, 6);
    }

    [Fact]
    public void Long_jobs_show_total_hours() =>
        Assert.Equal("25:01:02", ToolpathTimeline.FormatDuration(new TimeSpan(1, 1, 1, 2)));

    private const string FlatCircle = "\nG0 X10 Y0\nG03 I-10 J0 F100\nM30";

    [Fact]
    public void Flat_circle_has_no_artificial_depth_or_rapid_collision()
    {
        var path = Interpreter.Run(FlatCircle);
        var stock = StockBox.Auto(path)!;
        Assert.True(stock.IsValid);
        Assert.Equal(0, stock.Max.Z, 8);
        var (map, hits) = MaterialSimulation.RunAll(path, stock, 400);
        Assert.Empty(hits);
        Assert.Equal(0, map.HeightAt(0, 0)!.Value, 8);
        Assert.Equal(0, map.HeightAt(10, 0)!.Value, 8);
        var index = Assert.Single(path.ProgrammedMovesOnLine(2));
        Assert.Equal(20 * Math.PI, path.ProgrammedMoves[index].Length, 8);
    }

    [Fact]
    public void Same_circle_reports_a_real_rapid_collision_in_manual_stock()
    {
        var path = Interpreter.Run(FlatCircle);
        var stock = new StockBox(new Vec3(-17, -17, -2), new Vec3(17, 17, 0.5));
        var (_, hits) = MaterialSimulation.RunAll(path, stock, 400);
        var hit = Assert.Single(hits);
        Assert.Equal(CollisionKind.Rapid, hit.Kind);
        Assert.Equal(1, hit.Line);
        Assert.Equal(0.5, hit.Depth, 6);
    }

    [Theory]
    [InlineData(0.05)]
    [InlineData(0.1)]
    [InlineData(0.4)]
    public void Shallow_milling_keeps_the_programmed_depth(double depth)
    {
        var path = Interpreter.Run(FormattableString.Invariant($"G0 X10 Y0\nG1 Z-{depth} F100\nG3 I-10 J0\nM30"));
        var stock = StockBox.Auto(path)!;
        Assert.Equal(0, stock.Max.Z, 8);
        var (map, hits) = MaterialSimulation.RunAll(path, stock, 400);
        Assert.Empty(hits);
        Assert.Equal(-depth, map.HeightAt(10, 0)!.Value, 6);
        Assert.Equal(0, map.HeightAt(0, 0)!.Value, 6);
    }

    [Fact]
    public void Rapid_below_zero_still_reports_the_correct_depth()
    {
        var path = Interpreter.Run("G0 X10 Y0\nG0 Z-0.25\nG3 I-10 J0 F100");
        var (_, hits) = MaterialSimulation.RunAll(path, StockBox.Auto(path)!, 400);
        var hit = Assert.Single(hits);
        Assert.Equal(1, hit.Line);
        Assert.Equal(0.25, hit.Depth, 6);
    }

    [Fact]
    public void Wire_heights_and_probe_follow_the_actual_cut_in_thin_stock()
    {
        var path = Interpreter.Run("TP 0\nTN 0.3\nH001 = +0.15\nH001\nG1 X10\nT91\nG1 X20\nM02");
        var stock = StockBox.Auto(path)!;
        Assert.Equal(0.3, stock.Size.Z, 8);
        Assert.True(stock.Min.X > 0);
        var map = MaterialSimulation.RunAll(path, stock, 400).Result;
        var probe = StockProbe.ForAll(path, map);
        Assert.Equal(0.3, probe.SurfaceAt(8, 0)!.Value, 6);
        Assert.Equal(0, probe.SurfaceAt(15, 0)!.Value, 6);
        Assert.Equal(map.HeightAt(8, 0)!.Value, probe.SurfaceAt(8, 0)!.Value, 6);
    }

    [Fact]
    public void Small_reversal_reports_the_offset_and_the_lengths()
    {
        var path = Interpreter.Run("G10 L12 P1 R5\nG0 X-10 Y0\nG41 D1 G1 X0 Y0 F100\nX20\nY4.9952\nX40\nG40 X50 Y10");
        var error = Assert.Single(path.Diagnostics, d => d.Line == 4 && d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("backwards by 0.0048 mm", error.Message);
        Assert.Contains("length in the plane 4.9952 mm", error.Message);
        Assert.Contains("offset 5 mm", error.Message);
    }

    [Theory]
    [InlineData("G20 G0 X1\nG3 X0 Y1.0002 I-1 F10", "1.0002 in", "0.00508 mm")]
    [InlineData("G21 G0 X1\nG3 X0 Y1.0051 I-1 F10", "1.0051 mm", "0.0051 mm")]
    public void Arc_error_shows_block_units_and_the_metric_limit(string program, string radius, string difference)
    {
        var path = Interpreter.Run(program);
        var error = Assert.Single(path.Diagnostics, d => d.Line == 1 && d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(radius, error.Message);
        Assert.Contains(difference + " exceeds 0.005 mm", error.Message);
    }

    [Fact]
    public void Cancelled_live_parse_stops()
    {
        var options = new InterpreterOptions { CancellationToken = new CancellationToken(true) };
        Assert.Throws<OperationCanceledException>(() => Interpreter.Run("G0 X1", options));
    }
}
