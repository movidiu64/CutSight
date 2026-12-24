using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// What inserts of any shape leave in the part, by their corner angle, nose and holder: a cylinder, a slope up or down, and a cylinder again,
/// without G41 / G42. Along the slope a nose of radius r leaves r (sin a + cos a − 1), below zero where it cuts too deep; steeper down than
/// its back edge allows, the insert takes more, and that is told.
/// </summary>
public partial class RandomProgramTests
{
    private const int InsertCuts = 200;

    [Theory]
    [InlineData(3)] // outside, towards the chuck
    [InlineData(4)] // outside, away from it
    [InlineData(2)] // inside, towards the chuck
    [InlineData(1)]
    public void An_insert_leaves_what_its_corner_and_nose_leave(int tip)
    {
        int up = 0, down = 0, rubs = 0;
        for (int number = 0; number < InsertCuts; number++)
        {
            var random = new Random(number * 31 + tip);
            double Number(double from, double to) => Math.Round(from + random.NextDouble() * (to - from), 3);
            var (code, corner) = ((string, double)[])[("CNMG1204", 80), ("DNMG1506", 55), ("VNMG1604", 35), ("TNMG1604", 60), ("WNMG0804", 80)] is var shapes
                ? shapes[random.Next(shapes.Length)] : default;
            double nose = ((double[])[0, 0.4, 0.8, 1.2])[random.Next(4)];
            double approach = Math.Round(Number(90, Math.Min(107, 176 - corner)), 1), allowed = 180 - approach - corner;
            double angle = random.Next(2) == 0 ? Number(5, 80) : -Number(1, Math.Min(allowed + 15, 60));
            if (Math.Abs(-angle - allowed) < 1.5)
                continue; // on the edge of what it can
            var (sin, cos) = Math.SinCos(angle * Math.PI / 180);

            // In the frame of tip 3: towards the chuck is ahead, off the part is up.
            double way = Number(6, 9), first = 8, height = 10;
            P2[] points = [new(0, height), new(-first, height), new(-first - way * cos, height + way * sin), new(-first - way * cos - 14, height + way * sin)];
            bool inside = tip is 1 or 2, back = tip is 1 or 4;
            const double axis = 40, middle = -40;
            P2 Placed(P2 p) => new(back ? middle - (p.X + 16) : middle + p.X + 16, inside ? axis - p.Y : axis + p.Y);
            string At(P2 p) => FormattableString.Invariant($"X{2 * Placed(p).Y:0.0###} Z{Placed(p).X:0.0###}");
            double top = points.Max(p => p.Y) + 5;
            P2 Off(P2 p) => p with { Y = top + 3 };
            string program = string.Join("\n", (string[])[$"(T0101 {code}{(int)Math.Round(nose * 10):00} {FormattableString.Invariant($"KR{approach}")}{(inside ? " ID" : "")} TIP{tip})", "T0101", "G97 S800 M3",
                FormattableString.Invariant($"G0 X{2 * Placed(Off(default)).Y:0.0###} Z30.0"), At(Off(points[0])), "G1 F0.2", .. points.Select(At), At(Off(points[^1])), "M30"]);
            var path = Interpreter.Run(program, new InterpreterOptions { Dialect = Dialect.FanucLathe });
            string? wrong = WrongMessage(path);
            var bar = StockBox.Cylinder(0, 0, 2 * (inside ? axis + 20 : axis + top), -80, 0) with { Bore = inside ? 2 * (axis - top) : 0 };
            var run = TurnedSimulation.Run(path, bar);

            bool rubbing = -angle > allowed;
            double left = nose * (sin + cos - 1);
            var on = points[1] + (points[2] - points[1]) * (rubbing ? 0.2 : 0.5) + new P2(0, left / cos); // the height over the slope, not across it
            if (rubbing)
            {
                // The nose touches the slope behind the tip, and from there the back edge goes away from it into the part.
                double behind = 0.8 * way * cos - nose * (1 - sin);
                left = behind * (-Math.Tan(angle * Math.PI / 180) - Math.Tan(allowed * Math.PI / 180));
            }
            foreach (double beside in (double[])[-0.06, 0.06])
            {
                var p = Placed(on + new P2(0, beside));
                if (rubbing ? left > 0.12 && run.Result.SolidAt(p.X, p.Y) : run.Result.SolidAt(p.X, p.Y) != beside < 0)
                    wrong ??= $"{p} on the slope is {(beside < 0 && !rubbing ? "missing" : "left")}";
            }
            var flat = (points[0] + points[1]) * 0.5;
            foreach (double beside in (double[])[-0.06, 0.06])
            {
                var p = Placed(flat + new P2(0, beside));
                if (!rubbing && run.Result.SolidAt(p.X, p.Y) != beside < 0)
                    wrong ??= $"{p} on the cylinder is {(beside < 0 ? "missing" : "left")}";
            }
            if (rubbing != run.Rubs.Count > 0)
                wrong ??= rubbing ? "the back edge cuts, and nothing says it" : $"the back edge is said to rub at {run.Rubs[0].Way}°";
            Assert.True(wrong is null, $"Part {number}, tip {tip}, slope {angle}°, allowed {allowed}°: {wrong}\n\n{program}");
            (up, down, rubs) = (up + (angle > 0 ? 1 : 0), down + (angle < 0 && !rubbing ? 1 : 0), rubs + (rubbing ? 1 : 0));
        }
        Assert.True(up > 20 && down > 20 && rubs > 20, $"{up} up, {down} down, {rubs} too steep");
    }
}
