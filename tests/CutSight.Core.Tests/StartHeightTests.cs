using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// A program that moves in X / Y before its first Z (straight after M6): the head is up at that
/// point, so the move must not go through the part.
/// </summary>
public class StartHeightTests
{
    // Ø10 tool, Z0 at the bottom of the cut, a pin of radius 2 left in the middle.
    private const string Pin = """
        %
        O0002
        ( T1 MILL D:10.0 R:0 ZMIN:+0.0 )
        N10 G0 G90
        N13 M6 T1
        N16 S2000 M3
        N19 G0 X-15. Y0. M8
        N22 G43 Z120. H1
        N25 Z3.
        N28 G1 Z1. F500.
        N31 G1 G41 X-2. D1
        N34 G2 X-2. Y0. I2. J0.
        N37 G1 G40 X-15.
        N40 G1 Z.5
        N43 G1 G41 X-2. D1
        N46 G2 X-2. Y0. I2. J0.
        N49 G1 G40 X-15.
        N52 G1 Z0.
        N55 G1 G41 X-2. D1
        N58 G2 X-2. Y0. I2. J0.
        N61 G1 G40 X-15.
        N64 G0 Z123.
        N67 M30
        %
        """;

    [Fact]
    public void Moves_before_the_first_Z_are_at_machine_home()
    {
        var path = Interpreter.Run(Pin);
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
        var first = path.Moves[0];
        Assert.Equal(MoveKind.Rapid, first.Kind);
        Assert.True(first.Start.Z > 123 && first.End.Z > 123, $"first move at Z{first.Start.Z} → Z{first.End.Z}");
        Assert.Equal(-15, first.End.X, 9);
    }

    [Fact]
    public void The_pin_is_left_and_nothing_is_cut_before_the_first_feed()
    {
        var path = Interpreter.Run(Pin);
        var stock = StockBox.Auto(path)!;
        Assert.Equal(1, stock.Max.Z, 9);

        var (map, hits) = MaterialSimulation.RunAll(path, stock, 400);
        Assert.Empty(hits);
        Assert.Equal(1, map.HeightAt(0, 0)!.Value, 6);    // the pin (radius 2)
        Assert.Equal(0, map.HeightAt(-5, 0)!.Value, 6);   // the ring around it (radius 2 … 12)
        Assert.Equal(0, map.HeightAt(0, 9)!.Value, 6);

        // Played back to the first feed move: still the whole block.
        int firstFeed = path.Moves.ToList().FindIndex(m => !m.IsRapid);
        var playback = new MaterialSimulation(path, stock, 400);
        playback.AdvanceTo(firstFeed, 0);
        foreach (var (x, y) in new[] { (0.0, 0.0), (-5.0, 0.0), (-10.0, 0.0), (-14.0, 0.0) })
            Assert.Equal(1, playback.Current.HeightAt(x, y)!.Value, 6);
    }

    [Fact]
    public void A_tool_change_takes_the_head_up_before_the_next_X_Y_move()
    {
        // The first tool ends down at Z0 without a retract; the second starts with X / Y only.
        var path = Interpreter.Run("""
            (T1 D10)
            (T2 D6)
            T1 M6
            G0 X-20 Y0
            G43 Z5 H1
            G1 Z0 F300
            G1 X20
            T2 M6
            G0 X0 Y-20
            G43 Z5 H2
            M30
            """);
        var stock = new StockBox(new Vec3(-30, -30, -5), new Vec3(30, 30, 1));
        var (_, hits) = MaterialSimulation.RunAll(path, stock, 300);
        Assert.DoesNotContain(hits, h => h.Kind == CollisionKind.Rapid);
        var toSecond = path.Moves.First(m => m.Tool == 2 && m.IsRapid && Math.Abs(m.End.Y + 20) < 1e-9);
        Assert.True(toSecond.Start.Z > 5, $"the X / Y move after M6 runs at Z{toSecond.Start.Z}");
    }

    [Fact]
    public void An_explicit_start_position_is_kept()
    {
        var path = Interpreter.Run("G0 X10 Y0\nM30", new InterpreterOptions { InitialPosition = new Vec3(0, 0, 50) });
        Assert.Equal(50, path.Moves[0].Start.Z, 9);
    }
}
