using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Core.Tests;

public class IncrementalStockTests
{
    private static readonly StockBox Block = new(new Vec3(0, 0, -20), new Vec3(100, 100, 0));

    // A long pocketing program: many passes, so that a change near the end leaves most of it as it was.
    private static string Program(double lastDepth, string top = "")
    {
        var lines = new List<string> { top, "T1 M6 (D10 FLAT)", "G0 X10 Y10 Z5" };
        for (int pass = 0; pass < 40; pass++)
        {
            double y = 10 + pass * 2;
            lines.Add($"G1 Z-2 F500");
            lines.Add($"G1 X90 Y{y.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            lines.Add("G0 Z5");
            lines.Add("G0 X10");
        }
        lines.Add($"G1 Z{lastDepth.ToString(System.Globalization.CultureInfo.InvariantCulture)} F100");
        lines.Add("G0 X50 Y50 Z-1"); // a rapid into the material: a collision to carry over
        lines.Add("G0 Z5");
        return string.Join("\n", lines);
    }

    private static void SameStock(Heightmap a, Heightmap b)
    {
        Assert.Equal(a.Nx, b.Nx);
        for (int j = 0; j < a.Ny; j++)
            for (int i = 0; i < a.Nx; i++)
                Assert.Equal(a[i, j], b[i, j]);
    }

    [Fact]
    public void A_change_at_the_end_is_cut_again_only_from_there_and_gives_the_same_stock()
    {
        var before = Interpreter.Run(Program(-3));
        var first = MaterialSimulation.Run(before, Block, 300);

        var after = Interpreter.Run(Program(-6));
        var again = MaterialSimulation.Run(after, Block, 300, previous: first);
        var full = MaterialSimulation.Run(after, Block, 300);

        Assert.True(again.ReusedMoves > after.Moves.Count / 2, $"{again.ReusedMoves} of {after.Moves.Count}");
        Assert.Equal(0, full.ReusedMoves);
        SameStock(full.Result, again.Result);
        Assert.Equal(full.Collisions, again.Collisions);
    }

    [Fact]
    public void A_line_added_at_the_top_keeps_the_cut_and_moves_the_line_numbers()
    {
        var before = Interpreter.Run(Program(-3));
        var first = MaterialSimulation.Run(before, Block, 300);
        var after = Interpreter.Run(Program(-3, "(A NEW COMMENT)\n(AND ANOTHER)"));
        var again = MaterialSimulation.Run(after, Block, 300, previous: first);
        var full = MaterialSimulation.Run(after, Block, 300);

        Assert.True(again.ReusedMoves > 0);
        SameStock(full.Result, again.Result);
        Assert.Equal(full.Collisions, again.Collisions); // with the new line numbers
        Assert.Contains(again.Collisions, c => c.Kind == CollisionKind.Rapid);
    }

    [Fact]
    public void Another_stock_starts_again()
    {
        var tp = Interpreter.Run(Program(-3));
        var first = MaterialSimulation.Run(tp, Block, 300);
        var other = MaterialSimulation.Run(tp, Block with { Max = new Vec3(100, 100, 1) }, 300, previous: first);
        Assert.Equal(0, other.ReusedMoves);
    }

    [Fact]
    public void Going_back_to_a_program_needs_no_cutting()
    {
        var runs = new StockRuns();
        var one = Interpreter.Run(Program(-3));
        var two = Interpreter.Run(Program(-2));
        var first = MaterialSimulation.Run(one, Block, 300);
        runs.Keep("ONE", first);
        runs.Keep("TWO", MaterialSimulation.Run(two, Block, 300, previous: runs.For("TWO")));

        var again = MaterialSimulation.Run(Interpreter.Run(Program(-3)), Block, 300, previous: runs.For("ONE"));
        Assert.Equal(one.Moves.Count, again.ReusedMoves);
        SameStock(first.Result, again.Result);
        Assert.Equal(first.Collisions, again.Collisions);
        Assert.Equal(first.FindContacts().Count, again.FindContacts().Count);

        // Changed in the meantime: cut again, as nothing on its way was kept.
        var changed = Interpreter.Run(Program(-4));
        var full = MaterialSimulation.Run(changed, Block, 300);
        SameStock(full.Result, MaterialSimulation.Run(changed, Block, 300, previous: runs.For("ONE")).Result);
    }
}

public class IncrementalPlaybackTests
{
    private static readonly StockBox Block = new(new Vec3(0, 0, -20), new Vec3(100, 100, 0));

    private static string Program(double lastDepth)
    {
        var lines = new List<string> { "T1 M6 (D10 FLAT)", "G0 X10 Y10 Z5" };
        for (int pass = 0; pass < 60; pass++)
            lines.AddRange(["G1 Z-2 F500", $"G1 X90 Y{10 + pass}", "G0 Z5", "G0 X10"]);
        lines.Add($"G1 Z{lastDepth.ToString(System.Globalization.CultureInfo.InvariantCulture)} F100");
        return string.Join("\n", lines);
    }

    [Fact]
    public void Playback_after_an_edit_starts_from_the_states_saved_before_it()
    {
        var before = Interpreter.Run(Program(-3));
        var first = new MaterialSimulation(before, Block, 200);
        first.AdvanceTo(before.Moves.Count - 1, 1);

        var after = Interpreter.Run(Program(-6));
        var again = new MaterialSimulation(after, Block, 200, first);
        Assert.True(again.ReusedStates > 10, again.ReusedStates.ToString());

        // Played to the middle and to the end, it cuts as a simulation started from nothing.
        var fresh = new MaterialSimulation(after, Block, 200);
        foreach (int target in new[] { after.Moves.Count / 2, after.Moves.Count - 1 })
        {
            again.AdvanceTo(target, 1);
            fresh.AdvanceTo(target, 1);
            for (int j = 0; j < fresh.Current.Ny; j++)
                for (int i = 0; i < fresh.Current.Nx; i++)
                    Assert.Equal(fresh.Current[i, j], again.Current[i, j]);
        }
    }
}
