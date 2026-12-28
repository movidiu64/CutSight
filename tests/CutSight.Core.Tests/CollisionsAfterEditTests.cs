using System.Globalization;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// After an edit the run goes on from an earlier one. The same moves may come from other lines then, such as a loop written out:
/// what is told about them must be what a run from the start tells.
/// </summary>
public class CollisionsAfterEditTests
{
    private static readonly StockBox Block = new(new Vec3(-10, -10, -30), new Vec3(110, 40, 0));

    // Short flutes and a holder close above them: the deeper plunges hit with the shank and the holder too.
    private const string Top = "(CUTSIGHT T1 D6 FL3 SO7 SH5 HOLDER D20 L30)\nG21 G90 G17\nT1 M6\nG0 X0 Y15 Z8\n";

    private static Toolpath Read(string program)
    {
        var (dialect, machine) = ControlCatalog.All["fanuc"];
        var path = Interpreter.Run(program, new InterpreterOptions { Dialect = dialect, Machine = machine });
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return path;
    }

    private static string Text(double value) => value.ToString("0.0##", CultureInfo.InvariantCulture);

    /// <summary>Rapid plunges number first to last, each a little deeper than the one before.</summary>
    private static string Plunges(int first, int last, bool loop)
    {
        if (!loop)
            return string.Concat(Enumerable.Range(first, last - first + 1).Select(n => $"G0 X{Text(n * 11)}\nG0 Z{Text(-n * 1.5)}\nG0 Z8.\n"));
        return $"#1={first}\nWHILE [#1 LE {last}] DO1\nG0 X[#1*11.]\nG0 Z[-#1*1.5]\nG0 Z8.\n#1=#1+1\nEND1\n";
    }

    private static void SameAsFromTheStart(Toolpath before, Toolpath after, bool away, string what = "")
    {
        var runs = new StockRuns();
        runs.Keep("ONE", MaterialSimulation.Run(before, Block, 240));
        if (away)
            runs.SetAside("TWO");
        var again = MaterialSimulation.Run(after, Block, 240, previous: runs.For("ONE"));
        var full = MaterialSimulation.Run(after, Block, 240);
        Assert.NotEmpty(full.AllCollisions);
        Assert.True(full.AllCollisions.SequenceEqual(again.AllCollisions),
            $"{what}\nfrom the start:\n{string.Join("\n", full.AllCollisions)}\nafter the edit:\n{string.Join("\n", again.AllCollisions)}");
        Assert.Equal(full.HitMoves, again.HitMoves);
        Assert.Equal(full.FindContacts().Select(c => (c.MoveIndex, c.From, c.To, c.Part)), again.FindContacts().Select(c => (c.MoveIndex, c.From, c.To, c.Part)));
    }

    [Theory]
    [CombinatorialEdits]
    public void An_edit_tells_the_same_collisions_as_a_run_from_the_start(string edit, bool away)
    {
        string loop = Top + Plunges(1, 5, loop: true), blocks = Top + Plunges(1, 5, loop: false);
        var (before, after) = edit switch
        {
            "loop written out" => (loop, blocks),
            "blocks made a loop" => (blocks, loop),
            "loop with fewer turns" => (loop, Top + Plunges(1, 3, loop: true)),
            "loop with more turns" => (loop, Top + Plunges(1, 7, loop: true)),
            _ => (blocks, "(A NOTE)\n" + blocks),
        };
        SameAsFromTheStart(Read(before), Read(after), away);
    }

    private sealed class CombinatorialEditsAttribute : Xunit.Sdk.DataAttribute
    {
        public override IEnumerable<object[]> GetData(System.Reflection.MethodInfo testMethod) =>
            from edit in new[] { "loop written out", "blocks made a loop", "loop with fewer turns", "loop with more turns", "line on top" }
            from away in new[] { false, true }
            select new object[] { edit, away };
    }

    [Fact]
    public void Each_plunge_written_out_has_its_own_line_and_depth()
    {
        var before = MaterialSimulation.Run(Read(Top + Plunges(1, 2, loop: true)), Block, 240);
        var after = Read(Top + Plunges(1, 2, loop: false));
        var again = MaterialSimulation.Run(after, Block, 240, previous: before);
        Assert.True(again.ReusedMoves > 0);
        Assert.Equal([(5, 1.5), (8, 3.0)], again.Collisions.Where(c => c.Kind == CollisionKind.Rapid).Select(c => (c.Line, Math.Round(c.Depth, 3))));
    }

    /// <summary>The same plunges, cut into loops and blocks one way before the edit and another way after it.</summary>
    [Fact]
    public void Random_edits_tell_the_same_collisions_as_a_run_from_the_start()
    {
        var random = new Random(20261229);
        for (int round = 0; round < 60; round++)
        {
            string before = Any(), after = Any();
            SameAsFromTheStart(Read(before), Read(after), random.Next(2) == 0, $"round {round}\n{before}\n--\n{after}");
        }

        string Any()
        {
            string text = Top;
            int plunges = random.Next(3, 10);
            for (int first = 1; first <= plunges;)
            {
                int last = Math.Min(plunges, first + random.Next(4));
                text += Plunges(first, last, random.Next(2) == 0);
                first = last + 1;
            }
            return text;
        }
    }
}
