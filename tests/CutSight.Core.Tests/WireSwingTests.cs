using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.Core.Tests;

/// <summary>
/// A corner that is sharp on one face of a tapered cut and round on the other: the wire stands in the sharp one
/// and swings round the other, which takes its time in the simulation.
/// </summary>
public class WireSwingTests
{
    private const double Angle = 8, Height = 40;
    private static readonly double Lean = Height * Math.Tan(Angle * Math.PI / 180);

    /// <summary>A 30 × 24 opening, sharp on top (TP), 40 mm high, wider below by the taper.</summary>
    private static Toolpath Opening(string corner = "", string lean = "G51", string feed = "F2.", string heights = "TP 40.;\nTN 0.;", InterpreterOptions? options = null) =>
        Interpreter.Run($"""
            H000 = +000000.145000;
            {heights}
            G92 X0 Y0;
            G41 H000;
            {lean} A0.;
            G01 X15. {feed};
            A{Angle}.;
            Y12.{corner};
            X-15.{corner};
            Y-12.{corner};
            X15.{corner};
            Y0.;
            G50 A0.;
            G40 H000;
            G01 X0.;
            M02;
            """, options);

    private static IEnumerable<(TimelinePosition At, Vec3 Other)> Play(Toolpath path, int steps)
    {
        var timeline = new ToolpathTimeline(path);
        for (int k = 0; k <= steps; k++)
        {
            var at = timeline.Locate(timeline.TotalSeconds * k / steps);
            yield return (at, path.OtherEnd(at.MoveIndex, at.Fraction, at.Swing) ?? at.Position);
        }
    }

    private static double Across(Vec3 a, Vec3 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    [Theory]
    [InlineData("", "G51", "TP 40.;\nTN 0.;")]    // sharp on the program plane, round below
    [InlineData("", "G51", "TP 0.;\nTN 40.;")]    // sharp on both
    [InlineData("", "G52", "TP 0.;\nTN 40.;")]    // sharp on the program plane, round above
    [InlineData(" R4.", "G51", "TP 40.;\nTN 0.;")]
    [InlineData(" R4.", "G52", "TP 40.;\nTN 0.;")]
    public void Neither_end_of_the_wire_ever_jumps(string corner, string lean, string heights)
    {
        var path = Opening(corner, lean, heights: heights);
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        const int steps = 5000;
        double step = 2 * new ToolpathTimeline(path).TotalSeconds / 60 / steps; // mm at F2
        TimelinePosition? before = null;
        var other = Vec3.Zero;
        foreach (var (at, end) in Play(path, steps))
        {
            if (before is { } last)
            {
                Assert.InRange(Across(last.Position, at.Position), 0, 1.01 * step);
                // The other end may be faster (a wider contour, twice the pace round a corner of its own), but it does not skip.
                Assert.InRange(Across(other, end), 0, 3 * step);
            }
            (before, other) = (at, end);
        }
    }

    [Fact]
    public void In_a_sharp_corner_the_wire_stands_and_swings_round_the_arc_on_the_other_face()
    {
        var path = Opening();
        int index = path.Moves.First(m => Math.Abs(m.End.Y - m.Start.Y) > 11 && m.End.Y > 11).Index;
        var corner = path.Moves[index].End;
        var arc = Assert.Single(path.Swings(index));
        Assert.True(arc.IsArc);

        var timeline = new ToolpathTimeline(path);
        double run = path.Moves[index].Length / 2 * 60, swing = Math.PI / 2 * Lean / 2 / 2 * 60, start = timeline.StartOf(index);
        Assert.Equal(run + swing, timeline.StartOf(index + 1) - start, 6);
        Assert.Equal(0, timeline.Locate(start + run / 2).Swing);

        var middle = timeline.Locate(start + run + swing / 2);
        Assert.Equal((index, 1.0), (middle.MoveIndex, middle.Fraction));
        Assert.False(middle.IsDone);
        Assert.Equal(0.5, middle.Swing, 6);
        Assert.Equal(0, Across(corner, middle.Position), 9);
        var below = path.OtherEnd(index, 1, middle.Swing)!.Value;
        Assert.Equal(corner.X + Lean / Math.Sqrt(2), below.X, 6);
        Assert.Equal(corner.Y + Lean / Math.Sqrt(2), below.Y, 6);
        Assert.Equal(Angle, WireLean.Find(path)!.Angle.Value, 6);
    }

    [Fact]
    public void The_estimated_time_has_the_swings_and_is_the_length_of_the_simulation()
    {
        var path = Opening();
        double corners = Enumerable.Range(0, path.Moves.Count).Sum(i => path.Swings(i).Sum(m => m.Length));
        Assert.True(corners > 4 * Math.PI / 2 * Lean - 1e-6);
        Assert.Equal((path.Statistics.FeedLength + corners / 2) / 2, path.Statistics.EstimatedTime.TotalMinutes, 6);
        Assert.Equal(path.Statistics.EstimatedTime.TotalSeconds, new ToolpathTimeline(path).TotalSeconds, 3);
    }

    [Fact]
    public void An_average_speed_already_has_the_corners_in_it()
    {
        var path = Opening(feed: "", options: new InterpreterOptions { WireFeedRate = 2, WireFeedIsAverage = true });
        var shape = Assert.Single(WirePasses.Find(path));
        Assert.Equal(shape.Passes.Sum(p => p.Length) / 2, WireRates.Minutes(path, shape)!.Value, 6);
    }

    [Fact]
    public void The_cut_follows_the_wire_round_the_corner()
    {
        var path = Opening();
        var stock = new StockBox(new Vec3(-25, -22, 0), new Vec3(25, 22, 40));
        int index = path.Moves.First(m => m.End.Y > 11).Index;
        var corner = path.Moves[index].End;
        var playback = new MaterialSimulation(path, stock, 500);

        playback.AdvanceTo(index, 1, 0);
        Assert.True(Solid(45));
        playback.AdvanceTo(index, 1, 0.4);
        Assert.False(Solid(20));
        Assert.True(Solid(70));
        Assert.True(new StockProbe(path, playback.Current, index, 1, 0.4).IsMaterial(Below(70)));
        Assert.False(new StockProbe(path, playback.Current, index, 1, 0.4).IsMaterial(Below(20)));
        playback.AdvanceTo(index, 1);
        Assert.False(Solid(70));

        // Back in time and on again: the same as in one go.
        playback.AdvanceTo(index, 1, 0.4);
        Assert.True(Solid(70));
        playback.AdvanceTo(path.Moves.Count, 1);
        var (whole, _) = MaterialSimulation.RunAll(path, stock, 500);
        for (int j = 0; j < whole.Ny; j += 3)
        {
            for (int i = 0; i < whole.Nx; i += 3)
                Assert.Equal(whole.SolidAt(i, j, 1), playback.Current.SolidAt(i, j, 1));
        }

        // On the arc of the lower face, this far round it.
        Vec3 Below(double degrees) => new(corner.X + Lean * Math.Cos(degrees * Math.PI / 180), corner.Y + Lean * Math.Sin(degrees * Math.PI / 180), 0.02);
        bool Solid(double degrees)
        {
            var (i, j) = playback.Current.CellAt(Below(degrees).X, Below(degrees).Y)!.Value;
            return playback.Current.SolidAt(i, j, 0.05);
        }
    }
}
