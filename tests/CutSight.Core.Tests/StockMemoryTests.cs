using System.Runtime.CompilerServices;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>What is kept of the stock of the programs that were open stays within its memory, however many there were.</summary>
public class StockMemoryTests
{
    private static readonly StockBox Block = new(new Vec3(0, 0, -20), new Vec3(100, 100, 0));

    /// <summary>Slots with a leaning tool: columns with layers, which take far more memory than the grid had at the start.</summary>
    private static Toolpath Slots(double depth)
    {
        var lines = new List<string> { "0 BEGIN PGM T MM", "1 TOOL CALL 1 Z S3000 ; D10 FL40 SO60", "2 CYCL DEF 7.0 DATUM SHIFT", "3 CYCL DEF 7.1 X+50",
            "4 PLANE SPATIAL SPA+0 SPB+40 SPC+0 STAY", "5 L X+0 Y+0 Z+90 R0 FMAX M3" };
        for (int pass = 0; pass < 60; pass++)
            lines.AddRange([FormattableString.Invariant($"L X{0.1 * pass:+0.0;-0.0} Y+0 R0 FMAX"), FormattableString.Invariant($"L Z{-depth} R0 F500"), "L Y+100", "L Z+90 R0 FMAX"]);
        lines.Add("END PGM T MM");
        return Interpreter.Run(string.Join("\n", lines));
    }

    [Fact]
    public void States_along_a_program_fit_their_memory_also_when_layers_make_them_large()
    {
        var run = MaterialSimulation.Run(Slots(10), Block, 1500);
        var empty = new Heightmap(Block, 1500);
        Assert.True(run.Result.Bytes > 1.5 * empty.Bytes, "no layers");
        long states = SavedStates.Bytes(run.Saved.Values.Select(s => s.State));
        Assert.InRange(states, 1, SavedStates.Most);
        Assert.True(run.Saved.Count >= 2);
    }

    [Fact]
    public void Programs_that_are_not_in_front_share_a_fixed_memory()
    {
        var runs = new StockRuns();
        var run = MaterialSimulation.Run(Slots(10), Block, 1500);
        for (int i = 0; i < 40; i++)
            runs.Keep($"PROGRAM {i}", run);
        Assert.True(runs.Bytes <= StockRuns.MostBytes + run.Bytes, $"{runs.Bytes >> 20} MB");
        Assert.Same(run, runs.For("PROGRAM 39")); // the one in front has all its states
        Assert.NotNull(runs.For("PROGRAM 38"));
        Assert.Null(runs.For("PROGRAM 0"));

        runs.SetAside("ANOTHER");
        Assert.True(runs.Bytes <= StockRuns.MostBytes, $"{runs.Bytes >> 20} MB");
        for (int i = 0; i < 40; i++)
            runs.Forget($"PROGRAM {i}");
        Assert.Equal(0, runs.Bytes);
    }

    /// <summary>A long program takes many times the memory of its stock, and was held with it.</summary>
    [Fact]
    public void Program_that_is_not_in_front_is_let_go()
    {
        var runs = new StockRuns();
        var path = KeepOne(runs);
        runs.SetAside("ANOTHER");
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(path.IsAlive);
        Assert.NotNull(runs.For("ONE"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)] // or a debug build holds the program to the end of the test
    private static WeakReference KeepOne(StockRuns runs)
    {
        var path = Slots(10);
        runs.Keep("ONE", MaterialSimulation.Run(path, Block, 200));
        return new WeakReference(path);
    }

    [Fact]
    public void Playing_back_and_forth_is_right_with_the_states_thinned_out()
    {
        var path = Slots(10);
        var played = new MaterialSimulation(path, Block, 1500);
        played.AdvanceTo(path.Moves.Count - 1, 1);
        played.AdvanceTo(path.Moves.Count / 3, 0.5);
        var fresh = new MaterialSimulation(path, Block, 1500);
        fresh.AdvanceTo(path.Moves.Count / 3, 0.5);
        for (int j = 0; j < fresh.Current.Ny; j += 7)
        {
            for (int i = 0; i < fresh.Current.Nx; i += 7)
            {
                Assert.Equal(fresh.Current[i, j], played.Current[i, j]);
                Assert.Equal(fresh.Current.LayersOf(i, j, out _, out _), played.Current.LayersOf(i, j, out _, out _));
            }
        }
    }
}
