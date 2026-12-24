using System.Globalization;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// Milled threads of Heidenhain (G262 to G265, G267) at random. All turns have to lie on one and the same screw, whatever way and in however many
/// pieces it is cut, and the tool never comes nearer to the other side of the wall than the thread itself.
/// </summary>
public partial class RandomProgramTests
{
    private const int MilledThreads = 200;

    [Theory]
    [InlineData(262)]
    [InlineData(263)]
    [InlineData(264)]
    [InlineData(265)]
    [InlineData(267)]
    public void Milled_thread_is_one_screw(int cycle)
    {
        for (int number = 0; number < MilledThreads; number++)
        {
            var random = new Random(number * 7 + cycle);
            double Number(double from, double to) => Math.Round(from + random.NextDouble() * (to - from), 3);
            bool outside = cycle == 267, right = random.Next(2) == 0, climb = random.Next(2) == 0;
            double nominal = Number(12, 60), tool = Math.Round(nominal * Number(0.15, 0.35), 3), pitch = Number(0.75, 4), depth = Number(4, 30), surface = Number(-10, 10);
            int pieces = cycle is 262 or 267 ? random.Next(0, 5) : 0;
            var middle = new P2(Number(-40, 40), Number(-40, 40));
            string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
            string more = cycle switch
            {
                263 => F($" Q356=-{depth + pitch:0.0##} Q357=0.2 Q358=+0 Q359=+0 Q254=150"),
                264 => F($" Q356=-{depth + pitch:0.0##} Q202=5 Q258=0.2 Q257=0 Q256=0.2 Q358=+0 Q359=+0 Q206=120"),
                265 => " Q358=+0 Q359=+0 Q360=0 Q254=150",
                267 => " Q358=+0 Q359=+0 Q254=150",
                _ => "",
            };
            string program = string.Join("\n", "%TEST G71 *", F($"G99 T1 L+0 R+{tool}*"), "T1 G17 S2000*", "G00 G40 G90 Z+100*",
                F($"G{cycle} Q335={nominal} Q239={(right ? "+" : "-")}{pitch} Q201=-{depth} Q355={pieces} Q253=750 Q351={(climb ? "+1" : "-1")} Q200=2 Q203={surface} Q204=50 Q207=500 Q512=0{more}*"),
                F($"G00 X{middle.X} Y{middle.Y} M3*"), "G79*", "N99999999 %TEST G71 *");
            var path = Interpreter.Run(program, new InterpreterOptions { Dialect = Dialect.HeidenhainIso });
            string? wrong = WrongMessage(path);

            double radius = outside ? nominal / 2 + tool : nominal / 2 - tool;
            var turns = path.Moves.Where(m => m.IsArc && Math.Abs((Flat(m.Center) - middle).Length) < 1e-6 && Math.Abs((Flat(m.Start) - middle).Length - radius) < 1e-6).ToList();
            double? screw = null;
            double low = double.MaxValue, high = double.MinValue, cut = 0;
            foreach (var turn in turns)
            {
                double sweep = ArcMath.Sweep(turn), rise = turn.End.Z - turn.Start.Z, whole = pitch * sweep / (2 * Math.PI) * (right ? 1 : -1);
                if (Math.Abs(rise - whole) > 1e-3)
                    wrong ??= $"a turn of {Text(sweep * 180 / Math.PI)}° goes {Text(rise)} up, not {Text(whole)}";
                // Where the screw goes through the direction of X: the same for all, but for whole pitches.
                double angle = Math.Atan2(turn.Start.Y - middle.Y, turn.Start.X - middle.X), at = turn.Start.Z - pitch * angle / (2 * Math.PI) * (right ? 1 : -1);
                screw ??= at;
                double off = Math.Abs(Math.IEEERemainder(at - screw.Value, pitch));
                if (off > 1e-3)
                    wrong ??= $"the turn from Z{Text(turn.Start.Z)} is {Text(off)} beside the others";
                // M3: climb milling goes counter-clockwise inside, clockwise outside; G265 goes down in the thread's own hand.
                bool ccw = cycle == 265 ? !right : climb != outside;
                if (sweep > 0 != ccw)
                    wrong ??= "the turns go the wrong way round";
                if (Math.Abs(turn.Feed - 500) > 1e-6)
                    wrong ??= $"a turn has the feed {turn.Feed}";
                (low, high, cut) = (Math.Min(low, Math.Min(turn.Start.Z, turn.End.Z)), Math.Max(high, Math.Max(turn.Start.Z, turn.End.Z)), cut + Math.Abs(rise));
            }
            if (turns.Count == 0)
                wrong ??= "no turns of the thread";
            if (Math.Abs(low - (surface - depth)) > 1e-3)
                wrong ??= $"the thread ends at Z{Text(low)}, not Z{Text(surface - depth)}";
            // One helix as long as the thread, or turns so far apart that the teeth of the tool, one for each pitch, cut all between them.
            bool isLong = cycle == 265 || pieces == 1;
            double between = isLong ? 0 : pieces > 1 ? pieces * pitch : pitch;
            if (isLong && high < surface - 1e-3)
                wrong ??= $"the thread begins at Z{Text(high)}, under the surface";
            if (pieces > 1 && high + (pieces - 1) * pitch < surface - 1e-3)
                wrong ??= $"the highest turn ends at Z{Text(high)}: the {pieces} teeth do not reach the surface";
            if (pieces == 0 && cycle != 265 && Math.Abs(cut - pitch) > 1e-3)
                wrong ??= $"{Text(cut / pitch)} turns, not one";
            if (pieces > 1 && Math.Abs(turns.Count * pieces * pitch - (Math.Ceiling(depth / (pieces * pitch) - 1e-9) * pieces * pitch)) > 1e-3)
                wrong ??= $"{turns.Count} turns {Text(between)} apart over {Text(depth)}";

            foreach (var move in path.Moves)
            {
                for (int i = 0; i <= 12; i++)
                {
                    double t = i / 12.0, z = move.Start.Z + (move.End.Z - move.Start.Z) * t, from = (On(move, t) - middle).Length;
                    if (z < surface - 1e-6 && (outside ? from < radius - 1e-3 : from > radius + 1e-3))
                        wrong ??= $"line {move.Line + 1}: the tool is {Text(Math.Abs(from - radius))} past the thread at Z{Text(z)}";
                }
            }
            for (int i = 1; i < path.Moves.Count; i++)
            {
                if (Vec3.Distance(path.Moves[i - 1].End, path.Moves[i].Start) > 1e-6)
                    wrong ??= $"the path jumps at Z{Text(path.Moves[i].Start.Z)}";
            }
            var last = path.Moves[^1].End;
            if (last.Z < surface + 50 - 1e-6)
                wrong ??= $"it ends at {last}, not at the second clearance";
            Assert.True(wrong is null, $"Part {number}, heidenhain-iso: {wrong}\n\n{program}");
        }
    }
}
