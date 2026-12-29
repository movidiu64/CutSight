using System.Globalization;
using System.Text;
using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// What runs into the stock by less than a cell of its grid is told wherever the cells lie, and what is just clear is not.
/// </summary>
public class BetweenCellsTests
{
    private static Toolpath Read(string program, string control = "fanuc")
    {
        var (dialect, machine) = ControlCatalog.All[control];
        var path = Interpreter.Run(program, new InterpreterOptions { Dialect = dialect, Machine = machine });
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return path;
    }

    private static string N(double value) => value.ToString("0.0###", CultureInfo.InvariantCulture);

    private static IReadOnlyList<Collision> Hits(Toolpath path, int cells) => MaterialSimulation.Run(path, StockBox.Automatic(path)!, cells).Collisions;

    [Theory]
    [InlineData("D12", 0, false)]
    [InlineData("D12", 0.015, false)]
    [InlineData("D12", 0.03, true)]
    [InlineData("D12", 0.1, true)]
    [InlineData("D12", 0.4, true)]
    [InlineData("BALL D12", 0, false)]
    [InlineData("BALL D12", 0.1, true)]
    [InlineData("BULL D12 R2", 0, false)]
    [InlineData("BULL D12 R2", 0.1, true)]
    public void A_rapid_back_into_a_slot_is_told_when_it_is_beside_it(string tool, double beside, bool told)
    {
        foreach (int cells in new[] { 200, 330, 800 })
        {
            for (int k = 0; k < 10; k++)
            {
                double y = 30 + 160.0 / cells * k / 10;
                var path = Read($"(CUTSIGHT STOCK X0 Y0 Z-20 X160 Y60 Z0)\n(CUTSIGHT T1 {tool} FL20 SO40)\nG21 G90 G17\nT1 M6\nG0 X20. Y{N(y)} Z5.\nG1 Z-9. F300\nG1 X140.\nG0 Z5.\n"
                    + $"G0 X80. Y{N(y + beside)}\nG0 Z-8.\nG0 Z5.\nM30\n");
                var hits = Hits(path, cells);
                Assert.True(told ? hits is [{ Line: 9, Kind: CollisionKind.Rapid, Depth: > 1 and < 8.01 }] : hits.Count == 0, $"{cells} cells, Y{N(y)}: {string.Join("; ", hits)}");
            }
        }
    }

    [Fact]
    public void A_drill_thinner_than_a_cell_is_told_in_the_full_block_and_not_in_its_own_hole()
    {
        for (int k = 0; k < 12; k++)
        {
            string at = $"X{N(100 + k * 0.17)} Y{N(40 + k * 0.29)}";
            string program = $"(CUTSIGHT STOCK X0 Y0 Z-20 X800 Y100 Z0)\n(CUTSIGHT T1 D0.5 DRILL FL6 SO12)\nG21 G90 G17\nT1 M6\nG0 {at} Z5.\nG0 Z1.\nG1 Z-3. F50\nG0 Z1.\nG0 Z-2.9\nG0 Z1.\nM30\n";
            Assert.Empty(Hits(Read(program), 800));
            var hit = Assert.Single(Hits(Read(program.Replace("G0 Z1.\nG1", "G0 Z-1.\nG1")), 800));
            Assert.Equal((5, CollisionKind.Rapid), (hit.Line, hit.Kind));
            Assert.Equal(1, hit.Depth, 0.2);
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0.1, true)]
    public void A_holder_beside_a_wall_is_told_too(double beside, bool told)
    {
        for (int k = 0; k < 10; k++)
        {
            double y = 30 + k * 0.05;
            var path = Read("(CUTSIGHT STOCK X0 Y0 Z-20 X160 Y60 Z0)\n(CUTSIGHT T1 D20 FL20 SO40)\n(CUTSIGHT T2 D6 FL6 SO8 SH5 HOLDER D20 L40)\nG21 G90 G17\nT1 M6\n"
                + $"G0 X20. Y{N(y)} Z5.\nG1 Z-9. F300\nG1 X140.\nG0 Z20.\nT2 M6\nG0 X50. Y{N(y + beside)} Z5.\nG1 Z-11. F300\nG1 X100.\nG0 Z20.\nM30\n");
            var run = MaterialSimulation.Run(path, StockBox.Automatic(path)!, 320);
            Assert.Equal(told ? [(11, CollisionKind.Holder), (12, CollisionKind.Holder), (13, CollisionKind.Holder)] : [], run.Collisions.Select(c => (c.Line, c.Kind)));
            Assert.All(run.Collisions, c => Assert.Equal(3, c.Depth, 0.01));
            // It is marked on the path as well, from where the holder comes down to the block.
            if (told)
                Assert.Contains(run.FindContacts(), c => path.Moves[c.MoveIndex].Line == 11 && c.Part == ToolPart.Holder && c.From is > 0.7 and < 0.9 && c.To == 1);
        }
    }

    [Fact]
    public void In_a_tilted_plane_too()
    {
        for (int k = 0; k < 8; k++)
        {
            string Program(double beside) => $"(CUTSIGHT STOCK X0 Y0 Z-30 X80 Y60 Z0)\n(CUTSIGHT T1 D10 FL20 SO60)\nG21 G90 G17\nT1 M6\nG0 X0 Y0 Z80.\nG68.2 X40. Y{N(20 + k * 0.05)} Z0 I0 J30. K0\nG53.1\nG0 X-20. Y0 Z40.\n"
                + $"G1 Z-6. F300\nG1 X20.\nG0 Z40.\nG0 X0 Y{N(beside)}\nG0 Z-5.\nG0 Z40.\nG69\nM30\n";
            Assert.Empty(Hits(Read(Program(0)), 200));
            Assert.Contains(Hits(Read(Program(0.1)), 200), c => c is { Line: 12, Kind: CollisionKind.Rapid, Depth: > 1 });
        }
    }

    /// <summary>With cells of 0.4 mm no more is told than with much finer ones, and next to nothing less.</summary>
    [Fact]
    public void A_coarse_stock_tells_what_a_fine_one_does()
    {
        int told = 0, missed = 0;
        Parallel.For(0, 24, seed =>
        {
            var path = Read(AtRandom(new Random(seed)));
            var stock = StockBox.Automatic(path)!;
            HashSet<int> Lines(int cells) => [.. MaterialSimulation.Run(path, stock, cells).Collisions.Where(c => c.Kind == CollisionKind.Rapid).Select(c => c.Line)];
            var (coarse, fine) = (Lines(100), Lines(800));
            // What is hit by a few hundredths may be too little for the fine cells: it is measured from the moves themselves.
            foreach (int line in coarse.Except(fine))
                Assert.Contains(line, MaterialSimulation.Run(path, stock, 1600).Collisions.Select(c => c.Line));
            Interlocked.Add(ref told, fine.Count);
            Interlocked.Add(ref missed, fine.Except(coarse).Count());
        });
        Assert.True(told > 100, $"only {told} told");
        Assert.True(missed <= told / 25, $"{missed} of {told} missed"); // slivers thinner than a cell
    }

    private static string AtRandom(Random random)
    {
        double In(double low, double high) => Math.Round(low + random.NextDouble() * (high - low), 2);
        var text = new StringBuilder($"(CUTSIGHT STOCK X0 Y0 Z-10 X40 Y30 Z0)\n(CUTSIGHT T1 {new[] { "", "BALL ", "DRILL " }[random.Next(3)]}D{N(In(3, 9))} FL20 SO40)\nG21 G90 G17\nT1 M6\n");
        for (int k = 0; k < 10; k++)
        {
            double x = In(3, 37), y = In(3, 27), z = -In(1, 8), beside = new[] { 0, 0.1, 0.2, 0.4 }[random.Next(4)];
            text.Append($"G0 X{N(x)} Y{N(y)} Z5.\nG1 Z{N(z)} F300\n");
            if (random.Next(2) == 0)
                text.Append($"G{random.Next(2, 4)} X{N(x)} Y{N(y)} I{N(In(1, 5))} J{N(In(-5, 5))}\n");
            else
                text.Append($"G1 X{N(x = In(3, 37))} Y{N(y = In(3, 27))} Z{N(z = -In(1, 8))}\n");
            text.Append($"G0 Z2.\nG0 X{N(x + beside * (random.Next(3) - 1))} Y{N(y + beside)}\nG0 Z{N(z + In(0.2, 1))}\nG0 Z5.\n");
        }
        return text.Append("M30\n").ToString();
    }
}
