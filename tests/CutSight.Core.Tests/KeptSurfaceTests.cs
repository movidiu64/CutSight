using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using Xunit;

namespace CutSight.Core.Tests;

/// <summary>The surface that is kept while a part with driven tools is cut, against one made from nothing. The geometry is invented.</summary>
public class KeptSurfaceTests
{
    private const string Program = """
        (CUTSIGHT T1 CNMG120408)
        (CUTSIGHT T3 D10 AXIAL)
        (CUTSIGHT T5 D6 DRILL AXIAL)
        (CUTSIGHT T7 D6 RADIAL)
        T0101
        G97 S1500 M3
        G98
        G0 X44. Z2.
        G1 Z-20. F300
        G0 X60. Z5.
        T0303
        G0 X60. C0 Z3.
        G1 Z-4. F300
        X30.
        C100. F600
        G0 Z5.
        T0505
        G0 X30. Z5. C0
        G83 Z-12. R-3. F200 K1
        H120. K2
        G80
        G0 Z50.
        T0707
        G0 X60. Z-12. C45.
        G1 X34. F200
        Z-24. C200.
        G0 X60.
        T0101
        G0 X40. Z2.
        G1 Z-10. F300
        G0 X60. Z5.
        """;

    private static readonly StockBox Bar = StockBox.Cylinder(0, 0, 50, -40, 0);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Kept_surface_is_the_one_made_from_nothing(bool cutAway)
    {
        var path = Interpreter.Run(Program, new InterpreterOptions { Dialect = Dialect.FanucLathe });
        var time = new ToolpathTimeline(path);
        var simulation = new TurnedSimulation(path, Bar);
        MilledSurface? kept = null;
        int compared = 0, taken = 0;
        var before = new HashSet<SurfacePiece>(ReferenceEqualityComparer.Instance);

        // Forward, back to before the last cuts, and on again from there another way.
        double all = time.TotalSeconds;
        foreach (var (from, to) in new[] { (0.0, 1.0), (0.45, 0.7), (0.65, 0.9), (0.95, 1.0) })
        {
            for (int i = 0; i <= 25; i++)
            {
                var at = time.Locate(all * (from + (to - from) * i / 25));
                simulation.AdvanceTo(at.MoveIndex, at.Fraction);
                if (simulation.Current.Milled is null)
                    continue;
                var round = new TurnedSurface(simulation.Current);
                kept ??= new MilledSurface(simulation.Current, path, cutAway);
                kept.Update(round.Faces, round.Bands);
                var made = new MilledSurface(simulation.Current, path, round.Faces, round.Bands, cutAway);

                Assert.Equal(made.Whole, kept.Whole);
                Assert.Equal(made.SectionX, kept.SectionX);
                Assert.Equal(made.SectionY, kept.SectionY);
                Assert.Equal(made.Patches.Count, kept.Patches.Count);
                Assert.True(made.Patches.ToHashSet().SetEquals(kept.Patches), $"{at.MoveIndex} {at.Fraction}");
                compared++;
                taken += kept.Pieces.Count(before.Contains);
                before = new HashSet<SurfacePiece>(kept.Pieces, ReferenceEqualityComparer.Instance);
            }
        }
        Assert.True(compared > 60, $"{compared}");
        Assert.True(taken > 0);
    }

    [Fact]
    public void A_cut_leaves_the_pieces_away_from_it_as_they_are()
    {
        var path = Interpreter.Run("(CUTSIGHT T5 D6 DRILL AXIAL)\nT0505\nG98 G97 S1500 M3\nG0 X30. Z5. C0\nG1 Z-20. F200\nG0 Z5.\nC180.\nG1 Z-20.\nG0 Z5.\n",
            new InterpreterOptions { Dialect = Dialect.FanucLathe });
        var simulation = new TurnedSimulation(path, Bar);
        var second = path.Moves.Where(m => !m.IsRapid).Last().Index;
        simulation.AdvanceTo(second, 0);
        var surface = new MilledSurface(simulation.Current, path, cutAway: false);
        Update();
        // The first hole and what is round it.
        var first = surface.Pieces.Where(p => p.Patches.All(q => q.A.At.X > 5)).ToList();
        Assert.NotEmpty(first);
        simulation.AdvanceTo(second, 0.8);
        Update();
        Assert.All(first, p => Assert.Contains(p, surface.Pieces));
        Assert.Contains(surface.Pieces, p => p.Patches.Any(q => q.By == second));

        void Update()
        {
            var round = new TurnedSurface(simulation.Current);
            surface.Update(round.Faces, round.Bands);
        }
    }

    [Fact]
    public void Several_spans_along_one_ray_are_kept_in_order_and_joined()
    {
        // Three slots of the same width across one ray, the one in the middle last; then one over all of them.
        string Slot(double x) => FormattableString.Invariant($"G0 X{x} Z2.\nG1 Z-5. F200\nG0 Z2.\n");
        var path = Interpreter.Run("(CUTSIGHT T3 D4 AXIAL)\nT0303\nG98 G97 S1500 M3\nG0 X40. Z2. C0\n" + Slot(40) + Slot(12) + Slot(26) + "G1 Z-5.\nX12.\nG0 Z2.\n",
            new InterpreterOptions { Dialect = Dialect.FanucLathe });
        var feeds = path.Moves.Where(m => !m.IsRapid).Select(m => m.Index).ToList();
        var simulation = new TurnedSimulation(path, Bar);

        simulation.AdvanceTo(feeds[2], 1);
        var spans = Spans();
        Assert.Equal([4, 11, 18], spans.Select(s => Math.Round(s.Low, 2)));
        Assert.Equal([8, 15, 22], spans.Select(s => Math.Round(s.High, 2)));

        simulation.AdvanceTo(feeds[^1], 1);
        spans = Spans();
        Assert.Equal([4, 18], spans.Select(s => Math.Round(s.Low, 2)));
        Assert.Equal([15, 22], spans.Select(s => Math.Round(s.High, 2)));

        // Back again: the state saved before is not touched by what came after it.
        simulation.AdvanceTo(feeds[1], 1);
        Assert.Equal([4, 18], Spans().Select(s => Math.Round(s.Low, 2)));

        IReadOnlyList<MilledSpan> Spans()
        {
            var gone = simulation.Current.Milled!;
            return gone.SpansOf(gone.SliceAt(-2), 0);
        }
    }
}
