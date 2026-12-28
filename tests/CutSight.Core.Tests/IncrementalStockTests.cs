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

    [Fact]
    public void A_program_that_grew_while_another_was_in_front_is_cut_on_from_its_old_end()
    {
        var runs = new StockRuns();
        var first = Interpreter.Run(Program(-3));
        runs.Keep("ONE", MaterialSimulation.Run(first, Block, 300));
        runs.SetAside("TWO");

        var longer = Interpreter.Run(Program(-3) + "\nG0 X20 Y95\nG1 Z-4 F100\nG1 X80\nG0 Z5");
        var again = MaterialSimulation.Run(longer, Block, 300, previous: runs.For("ONE"));
        var full = MaterialSimulation.Run(longer, Block, 300);
        Assert.Equal(first.Moves.Count, again.ReusedMoves);
        SameStock(full.Result, again.Result);
        Assert.Equal(full.Collisions, again.Collisions);

        // Shorter: the end that was kept is past its own.
        var shorter = Interpreter.Run(string.Join("\n", Program(-3).Split('\n')[..^20]));
        Assert.Equal(0, MaterialSimulation.Run(shorter, Block, 300, previous: runs.For("ONE")).ReusedMoves);
    }

    /// <summary>The program itself is not kept for one that is not in front, only a print of it: whatever cuts otherwise must have another one.</summary>
    [Theory]
    [InlineData("G17", "G17", true)]
    [InlineData("G17", "(ANOTHER COMMENT)", true)]
    [InlineData("F500", "F700", true)]                          // the feed does not change the stock
    [InlineData("D10 FLAT", "D12 FLAT", false)]
    [InlineData("D10 FLAT", "D10 BALL", false)]
    [InlineData("X70 Y30.", "X70 Y30.001", false)]
    [InlineData("G2 X70", "G3 X70", false)]
    [InlineData("I20", "I20.5", false)]
    [InlineData("G0 X5 Y5", "G1 X5 Y5", false)]
    public void Only_a_program_that_cuts_the_same_goes_on_from_the_end_that_was_kept(string from, string to, bool same)
    {
        const string text = "T1 M6 (D10 FLAT)\nG17\nG0 X30 Y30 Z5\nG1 Z-3 F500\nG2 X70 Y30. I20 J0\nG1 Y70\nG0 Z5\nG0 X5 Y5\nT2 M6 (D6 FLAT)\nG0 X50 Y50 Z5\nG1 Z-8\nG0 Z5";
        Assert.Contains(from, text);
        var runs = new StockRuns();
        runs.Keep("ONE", MaterialSimulation.Run(Interpreter.Run(text), Block, 200));
        runs.SetAside("TWO");

        var other = Interpreter.Run(text.Replace(from, to));
        var again = MaterialSimulation.Run(other, Block, 200, previous: runs.For("ONE"));
        Assert.Equal(same ? other.Moves.Count : 0, again.ReusedMoves);
        var full = MaterialSimulation.Run(other, Block, 200);
        SameStock(full.Result, again.Result);
        Assert.Equal(full.Collisions, again.Collisions);
    }

    /// <summary>Each sample: read anew it goes on from its kept end, to the same stock and the same messages.</summary>
    [Theory]
    [MemberData(nameof(Samples))]
    public void Every_sample_is_known_again(string file)
    {
        string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", file));
        var path = Interpreter.Run(text);
        if (path.IsTurning || path.Moves.Count == 0 || StockBox.Automatic(path) is not { } stock)
            return;
        var runs = new StockRuns();
        var first = MaterialSimulation.Run(path, stock, 200);
        runs.Keep(file, first);
        runs.SetAside("ANOTHER");
        var again = MaterialSimulation.Run(Interpreter.Run(text), stock, 200, previous: runs.For(file));
        Assert.Equal(path.Moves.Count, again.ReusedMoves);
        SameStock(first.Result, again.Result);
        Assert.Equal(first.Collisions, again.Collisions);
        Assert.Equal(first.RapidCollisions, again.RapidCollisions);
        Assert.Equal(first.TightShanks, again.TightShanks);
    }

    public static TheoryData<string> Samples => [.. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "samples"), "*.nc").Select(f => Path.GetFileName(f)!)];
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
