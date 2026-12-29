using System.Text;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// The part that comes from the clamping before is cut by a shorter way (see Heightmap.Earlier): here it is held against the long one, where
/// each move is swept over the turned part.
/// </summary>
public class EarlierGridTests
{
    private static readonly string[] Tools = ["D10 FL40 SO50", "D8 R4 FL40 SO50", "D12 R2 FL40 SO50", "D9 A118 DRILL FL40 SO50", "D3 FL40 SO50"];

    public static TheoryData<int, string> Ways
    {
        get
        {
            var all = new TheoryData<int, string>();
            string[] ways = ["UP TOP TURN 90", "UP BOTTOM", "UP BOTTOM TURN 270", "UP FRONT", "UP BACK TURN 90", "UP LEFT", "UP RIGHT TURN 180", "UP LEFT TURN 90"];
            for (int seed = 0; seed < 24; seed++)
                all.Add(seed, ways[seed % ways.Length]);
            return all;
        }
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public void It_is_the_same_as_when_each_move_is_swept(int seed, string way)
    {
        var random = new Random(seed);
        string first = Program(random, "STOCK X0 Y0 Z-20 X60 Y40 Z0"), second = Program(random, "STOCK FROM OP1 UP BACK ZERO LEFT FRONT");
        var one = Read("OP1", first, null);
        var program = seed % 2 == 0 ? one : Read("OP2", second, one);
        var stock = program.Placed(PartPlace.Read($"FROM OP1 {way} ZERO LEFT FRONT", 1)!)!;
        const int cells = 240;
        var quick = new Heightmap(stock, cells);
        var part = stock.Part!;
        var slow = new Heightmap(stock with { Shape = StockShape.Box, Part = null }, cells);
        foreach (var move in part.Cuts.Moves)
            slow.Cut(move, part.Cuts.ToolFor(move), 0);

        Span<Layer> a = stackalloc Layer[2], b = stackalloc Layer[2];
        double tooMuch = 0, tooLittle = 0;
        for (int j = 0; j < quick.Ny; j++)
        {
            for (int i = 0; i < quick.Nx; i++)
            {
                ReadOnlySpan<Layer> ours = quick.Solid(i, j, a), theirs = slow.Solid(i, j, b);
                tooMuch = Math.Max(tooMuch, MostMissing(ours, theirs));
                tooLittle = Math.Max(tooLittle, MostMissing(theirs, ours));
            }
        }
        Assert.True(tooMuch < 0.0005, $"{tooMuch:0.0000} mm are left that are cut away");
        // A fin between two cuts that is thinner than a cell stands in no grid that looks along the tool.
        Assert.True(tooLittle < quick.Cell, $"{tooLittle:0.0000} mm are gone that should stand");
    }

    /// <summary>The longest stretch of one column that the other has not, mm.</summary>
    private static double MostMissing(ReadOnlySpan<Layer> of, ReadOnlySpan<Layer> other)
    {
        double most = 0;
        foreach (var layer in of)
        {
            double from = layer.Low;
            foreach (var there in other)
            {
                if (there.High <= from || there.Low >= layer.High)
                    continue;
                most = Math.Max(most, there.Low - from);
                from = there.High;
            }
            most = Math.Max(most, layer.High - from);
        }
        return most;
    }

    private static EarlierProgram Read(string name, string text, EarlierProgram? before)
    {
        var path = Interpreter.Run(text, new InterpreterOptions { PartSource = _ => before });
        var program = new EarlierProgram(name, path, StockBox.Automatic(path), false);
        Assert.Null(program.Problem);
        return program;
    }

    /// <summary>Pockets, slopes, arcs, a helix, holes and a rounded surface, wherever they come to lie.</summary>
    private static string Program(Random random, string stock)
    {
        var text = new StringBuilder($"O1\n(CUTSIGHT {stock})\n");
        for (int t = 0; t < Tools.Length; t++)
            text.Append(FormattableString.Invariant($"(CUTSIGHT T{t + 1} {Tools[t]})\n"));
        text.Append("G21 G90 G17\n");
        for (int k = 0; k < 6; k++)
        {
            double x = N(5, 45), y = N(3, 15), z = -N(1, 9);
            text.Append(FormattableString.Invariant($"T{random.Next(Tools.Length) + 1} M6\nS3000 M3\nG0 X{x} Y{y}\nZ5\nG1 Z{z} F500\n"));
            switch (random.Next(5))
            {
                case 0: text.Append(FormattableString.Invariant($"X{x + N(3, 20)}\nY{y + N(3, 9)}\nX{x}\nY{y}\n")); break;
                case 1: text.Append(FormattableString.Invariant($"X{x + N(3, 20)} Y{y + N(-5, 9)} Z{z - N(0.5, 6)}\nX{x} Z{z}\n")); break;
                case 2: text.Append(FormattableString.Invariant($"G2 X{x + 8} Y{y} I4 J0\nG3 X{x} Y{y} Z{z - 2} I-4 J0\n")); break;
                case 3:
                    for (int n = 0; n <= 60; n++)
                        text.Append(FormattableString.Invariant($"X{x + n % 12 * 0.8:0.###} Y{y + n / 12 * 0.6:0.###} Z{z + 1.5 * Math.Sin(n * 0.4):0.###}\n"));
                    break;
                default: text.Append(FormattableString.Invariant($"G0 Z5\nG18 G2 X{x + 6} Z5 I3 K0\nG17 G1 Z{z - 1}\n")); break;
            }
            text.Append("G0 Z50\n");
        }
        return text.Append("M30\n").ToString();

        double N(double from, double to) => Math.Round(from + (to - from) * random.NextDouble(), 3);
    }
}
