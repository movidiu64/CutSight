using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// Turned parts at random, roughed with G71, G72 or G73 and finished with G70, outside and in a bore. The moves and what is left of the
/// bar are compared with the contour as it is drawn: the allowances after the roughing, the contour itself after the finishing.
/// </summary>
public partial class RandomProgramTests
{
    private const int TurnedParts = 15;

    [Theory]
    [InlineData("fanuc-lathe", TurnPart.Cycle.G71, false)]
    [InlineData("fanuc-lathe", TurnPart.Cycle.G71, true)]
    [InlineData("fanuc-lathe", TurnPart.Cycle.G72, false)]
    [InlineData("fanuc-lathe", TurnPart.Cycle.G72, true)]
    [InlineData("fanuc-lathe", TurnPart.Cycle.G73, false)]
    [InlineData("fanuc-lathe", TurnPart.Cycle.G73, true)]
    [InlineData("haas-lathe", TurnPart.Cycle.G71, false)]
    [InlineData("haas-lathe", TurnPart.Cycle.G71, true)]
    [InlineData("haas-lathe", TurnPart.Cycle.G72, false)]
    [InlineData("haas-lathe", TurnPart.Cycle.G72, true)]
    [InlineData("haas-lathe", TurnPart.Cycle.G73, false)]
    [InlineData("haas-lathe", TurnPart.Cycle.G73, true)]
    [InlineData("fanuc-lathe", TurnPart.Cycle.G71, false, TurnPart.Form.Inch)]
    [InlineData("fanuc-lathe", TurnPart.Cycle.G72, true, TurnPart.Form.Inch)]
    [InlineData("fanuc-lathe", TurnPart.Cycle.G73, false, TurnPart.Form.Inch)]
    [InlineData("haas-lathe", TurnPart.Cycle.G71, true, TurnPart.Form.Inch)]
    [InlineData("haas-lathe", TurnPart.Cycle.G72, false, TurnPart.Form.Inch)]
    [InlineData("haas-lathe", TurnPart.Cycle.G73, true, TurnPart.Form.Inch)]
    [InlineData("fanuc-lathe", TurnPart.Cycle.G71, false, TurnPart.Form.SystemB)]
    [InlineData("fanuc-lathe", TurnPart.Cycle.G72, true, TurnPart.Form.SystemB)]
    [InlineData("fanuc-lathe", TurnPart.Cycle.G73, false, TurnPart.Form.SystemB)]
    internal void Turned_part_is_the_drawn_one(string control, TurnPart.Cycle cycle, bool inside, TurnPart.Form form = TurnPart.Form.Plain)
    {
        for (int number = 0; number < TurnedParts; number++)
        {
            var part = new TurnPart(number, cycle, inside);
            bool haas = control == "haas-lathe", inFigure = haas && number % 2 == 0;
            foreach (bool finish in (bool[])[false, true])
            {
                string program = part.Program(haas, finish, inFigure, form);
                string? wrong = WrongTurning(program, control, part, finish, inFigure);
                Assert.True(wrong is null, $"Part {number}, {control}: {(finish ? "" : "roughing, ")}{wrong}\n\n{program}");
            }
        }
    }

    [Theory]
    [InlineData("fanuc-lathe", TurnPart.Cycle.G71, false)]
    [InlineData("fanuc-lathe", TurnPart.Cycle.G72, true)]
    [InlineData("fanuc-lathe", TurnPart.Cycle.G73, false, TurnPart.Form.Inch)]
    [InlineData("haas-lathe", TurnPart.Cycle.G71, true)]
    [InlineData("haas-lathe", TurnPart.Cycle.G72, false)]
    [InlineData("haas-lathe", TurnPart.Cycle.G73, true)]
    internal void Turned_part_is_its_mirror_image_at_the_second_spindle(string control, TurnPart.Cycle cycle, bool inside, TurnPart.Form form = TurnPart.Form.Plain)
    {
        const double zero = -120;
        for (int number = 0; number < TurnedParts; number++)
        {
            var part = new TurnPart(number, cycle, inside);
            bool haas = control == "haas-lathe";
            string program = part.Program(haas, true, haas && number % 2 == 0, form);
            string there = $"(CUTSIGHT G55 Z{(form == TurnPart.Form.Inch ? "-4.724409" : "-120")})\n(CUTSIGHT SPINDLE 2)\n{(haas ? "G55 G14\n" : "G55\n")}{program}";
            var (dialect, machine) = ControlCatalog.All[control];
            var options = new InterpreterOptions { Dialect = dialect, Machine = machine };
            var (first, second) = (Interpreter.Run(program, options), Interpreter.Run(there, options));
            string? wrong = WrongMessage(second) ?? Mirrored(first, second);
            Assert.True(wrong is null, $"Part {number}, {control}: {wrong}\n\n{there}");

            string? Mirrored(Toolpath one, Toolpath other)
            {
                var (a, b) = (one.Moves.Where(m => !m.IsRapid).ToList(), other.Moves.Where(m => !m.IsRapid).ToList());
                if (a.Count != b.Count)
                    return $"{b.Count} moves instead of {a.Count}";
                for (int i = 0; i < a.Count; i++)
                {
                    if (!Turned(a[i].Start).ApproximatelyEquals(b[i].Start, 1e-3) || !Turned(a[i].End).ApproximatelyEquals(b[i].End, 1e-3) || a[i].IsArc != b[i].IsArc
                        || a[i].IsArc && (a[i].Kind == b[i].Kind || !Turned(a[i].Center).ApproximatelyEquals(b[i].Center, 1e-3)))
                        return $"move {i + 1} is {b[i]} for {a[i]}";
                }
                StockBox Bar(double from, double to) => StockBox.Cylinder(0, 0, 2 * (part.Inside ? part.Near + 5 : part.Bar), from, to) with { Bore = part.Inside ? 2 * part.Bar : 0 };
                var run = TurnedSimulation.Run(one, Bar(-part.Length - 5, 0));
                var turned = TurnedSimulation.Run(other, Bar(zero, zero + part.Length + 5));
                if (run.Collisions.Count != turned.Collisions.Count || run.Rubs.Count != turned.Rubs.Count)
                    return $"{turned.Collisions.Count} collisions and {turned.Rubs.Count} rubs instead of {run.Collisions.Count} and {run.Rubs.Count}";
                return Math.Abs(run.Result.Volume - turned.Result.Volume) > 2e-3 * run.Result.Volume ? $"{turned.Result.Volume} mm3 are left instead of {run.Result.Volume}" : null;
            }

            static Vec3 Turned(Vec3 p) => p with { Z = zero - p.Z };
        }
    }

    private static string? WrongTurning(string program, string control, TurnPart part, bool finish, bool noseInFigure)
    {
        var (dialect, machine) = ControlCatalog.All[control];
        var path = Interpreter.Run(program, new InterpreterOptions { Dialect = dialect, Machine = machine });
        if (WrongMessage(path) is { } message)
            return message;
        double nose = finish || noseInFigure ? part.Nose : 0;
        var shift = finish ? default : new P2(part.LeftZ, part.Inside ? -part.LeftX : part.LeftX);

        // Without G41 / G42 the finishing goes along the contour itself.
        if (finish && nose == 0)
        {
            var moves = path.Moves.Where(m => m.Tool == 2 && !m.IsRapid).ToList();
            for (int i = 0; i < Math.Max(moves.Count, part.Sides.Count); i++)
            {
                if (i >= moves.Count || i >= part.Sides.Count)
                    return $"{moves.Count} moves for {part.Sides.Count} sides";
                var (move, side) = (moves[i], part.Sides[i]);
                if ((Seen(move.Start) - side.From).Length > 0.002 || (Seen(move.End) - side.To).Length > 0.002)
                    return $"move {i + 1} from {Seen(move.Start)} to {Seen(move.End)} instead of {side.From} to {side.To}";
                if (move.IsArc != side.Center is not null || side.Center is { } c && ((Seen(move.Center) - c).Length > 0.005 || side.Ccw != (move.Kind == MoveKind.ArcCounterClockwise)))
                    return $"move {i + 1} is {move.Kind} about {Seen(move.Center)} instead of {side.Center}";
            }
        }

        // The tip of a sharp tool never goes into what has to stay.
        if (nose == 0)
        {
            foreach (var move in path.Moves.Where(m => m.Tool == (finish ? 2 : 1)))
            {
                for (int i = 0; i <= 8; i++)
                {
                    var p = Seen(ToolpathTimeline.PointAt(move, i / 8.0));
                    if (p.X < 1.5 && part.Away(p - shift) < -0.003)
                        return $"line {move.Line + 1} goes {Text(-part.Away(p - shift))} under the contour at {p}";
                }
            }
        }

        var bar = StockBox.Cylinder(0, 0, 2 * (part.Inside ? part.Near + 5 : part.Bar), -part.Length - 5, 0) with { Bore = part.Inside ? 2 * part.Bar : 0 };
        var run = TurnedSimulation.Run(path, bar);
        // The size of the shank is not given: where a pass goes deeper than the insert reaches, its drawing may touch.
        if (run.Collisions.FirstOrDefault(c => !c.Assumed) is { Tool: not 0 } hit)
            return $"line {hit.Line + 1}: {hit.Kind} {Text(hit.Depth)} deep in the material";
        if (run.Rubs.Count > 0)
            return $"line {run.Rubs[0].Line + 1}: the insert rubs at {Text(run.Rubs[0].Way)}°";
        int looked = 0;
        foreach (var side in part.Sides)
        {
            foreach (double t in (double[])[0.1, 0.3, 0.5, 0.7, 0.9])
            {
                var at = On(side, t);
                var along = On(side, t + 0.01) - On(side, t - 0.01);
                var air = new P2(-along.Y, along.X).Normalized * part.Air;
                foreach (double beside in (double[])[-1, -0.05, 0.05, 0.4])
                {
                    var p = at + air * beside;
                    if (Math.Abs(part.Away(p)) < Math.Abs(beside) - 0.002 || Math.Sign(part.Away(p)) != Math.Sign(beside))
                        continue; // another side is nearer
                    // The nose has to fit there.
                    if (beside > 0 && nose > 0 && part.Away(at + air * nose) < nose - 0.002)
                        continue;
                    p += shift;
                    if (p.X > -0.02 || p.X < -part.Length + 0.03 && beside > 0 || (part.Inside ? p.Y < part.Bar + 0.02 : p.Y > part.Bar - 0.02))
                        continue;
                    looked++;
                    if (run.Result.SolidAt(p.X, p.Y) != beside < 0)
                        return $"({Text(p.X)}, {Text(p.Y)}) is {(beside < 0 ? "missing" : "left")}, {Text(beside)} beside the contour";
                }
            }
        }
        return looked > 10 ? null : $"only {looked} points to look at";
    }
}
