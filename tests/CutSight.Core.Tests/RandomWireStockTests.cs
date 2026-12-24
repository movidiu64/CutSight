using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using static CutSight.Core.Tests.RandomParts;

namespace CutSight.Core.Tests;

/// <summary>
/// What the wire of a random contour leaves in the stock. The wall is worked out here from the drawing at any height, and points on
/// both sides of it are looked at: first with everything still in place, where only the kerf may be missing, then with the waste out.
/// </summary>
public partial class RandomProgramTests
{
    private const int WireStocks = 5;
    private const double WireRadius = 0.125;

    [Theory]
    [InlineData("sodick-wire")]
    [InlineData("fanuc-wire")]
    [InlineData("charmilles-wire")]
    public void Wire_leaves_the_wall_of_the_drawing(string control)
    {
        for (int number = 0; number < WireStocks; number++)
        {
            var part = WirePart.Random(number, control == "charmilles-wire");
            string program = control switch { "sodick-wire" => part.Sodick(), "fanuc-wire" => part.Fanuc(), _ => part.Charmilles() };
            var first = part.Passes[0];
            double height = Math.Max(part.Held, part.Other);
            // Lean is to the left of the travel, the offset too when the wire is on the left.
            var wall = new Wall(z => first.Sides.Select(s => Points(s, s)(0)).ToList(), part.Hole, first.Left,
                [.. part.Passes.Select(p => p.Offset)],
                z => (z - part.Held) * Math.Tan(first.Lean * Math.PI / 180) * (first.Left ? 1 : -1));
            string? wrong = WrongWire(program, control, wall, height);
            Assert.True(wrong is null, $"Part {number}, {control}: {wrong}\n\n{program}");
        }
    }

    [Theory]
    [InlineData("sodick-wire", WireShapes.Way.SodickBoth)]
    [InlineData("sodick-wire", WireShapes.Way.SodickUV)]
    [InlineData("fanuc-wire", WireShapes.Way.Fanuc)]
    [InlineData("charmilles-wire", WireShapes.Way.CharmillesUV)]
    [InlineData("charmilles-wire", WireShapes.Way.CharmillesTwist)]
    internal void Wire_leaves_a_wall_from_one_shape_to_the_other(string control, WireShapes.Way way)
    {
        for (int number = 0; number < WireStocks; number++)
        {
            var part = WireShapes.Random(number, way);
            var first = part.Passes[0];
            var between = first.Sides.Zip(first.Other, Points).ToList();
            var wall = new Wall(z => between.Select(b => b(z / part.Height)).ToList(), part.Hole, first.Left, [.. part.Passes.Select(p => p.Offset)], _ => 0);
            string? wrong = WrongWire(part.Program, control, wall, part.Height);
            Assert.True(wrong is null, $"Part {number}, {control}: {wrong}\n\n{part.Program}");
        }
    }

    /// <summary>The wall as it is drawn.</summary>
    /// <param name="Sides">Its sides at a height, each as points.</param>
    /// <param name="Left">The wire is on the left of the first pass.</param>
    /// <param name="Offsets">How far the wire is from it, in each pass.</param>
    /// <param name="Lean">How much further the wire is at a height, because it leans.</param>
    private sealed record Wall(Func<double, List<List<P2>>> Sides, P2 Hole, bool Left, IReadOnlyList<double> Offsets, Func<double, double> Lean);

    /// <summary>Points of the side between two sides, at a share of the way from the first to the second: both ends of the wire arrive together.</summary>
    private static Func<double, List<P2>> Points(Side a, Side b) =>
        share => [.. Enumerable.Range(0, 49).Select(i => On(a, i / 48.0) * (1 - share) + On(b, i / 48.0) * share)];

    private static string? WrongWire(string program, string control, Wall wall, double height)
    {
        var (dialect, machine) = ControlCatalog.All[control];
        var path = Interpreter.Run(program, new InterpreterOptions { Dialect = dialect, Machine = machine, WireDiameter = 2 * WireRadius });
        if (WrongMessage(path) is { } message)
            return message;
        P2 Seen(P2 p) => p - wall.Hole; // the path is drawn from the start hole
        double[] heights = [height * 0.04, height * 0.37, height * 0.96];
        var outlines = heights.Select(z => wall.Sides(z).Select(s => s.Select(Seen).ToList()).ToList()).ToList();
        var all = outlines.SelectMany(o => o).SelectMany(s => s).Append(default).ToList();
        const double margin = 7;
        var box = new StockBox(new Vec3(all.Min(p => p.X) - margin, all.Min(p => p.Y) - margin, 0), new Vec3(all.Max(p => p.X) + margin, all.Max(p => p.Y) + margin, height));
        var (map, _) = MaterialSimulation.RunAll(path, box, StockGrid.Automatic(path, box));
        double near = map.Cell * 0.8 + 0.01, last = wall.Offsets.Min(), first = wall.Offsets.Max();

        var points = new List<(P2 At, double Z, double Beside, double Spare, bool OnWayIn)>();
        P2 waste = default;
        var waysIn = Enumerable.Range(0, 21).Select(i => i * height / 20).Select(z => (To: Seen(wall.Sides(z)[0][0]), Lean: Math.Abs(wall.Lean(z)))).ToList();
        for (int h = 0; h < heights.Length; h++)
        {
            double z = heights[h], lean = wall.Lean(z);
            var sides = outlines[h];
            var outline = sides.SelectMany(s => s.Take(s.Count - 1)).ToList();
            double area = outline.Select((p, i) => (p, Next: outline[(i + 1) % outline.Count])).Sum(e => e.p.X * e.Next.Y - e.p.Y * e.Next.X);
            bool wireInside = area > 0 == wall.Left;
            double Away(P2 p)
            {
                double distance = double.MaxValue;
                bool inside = false;
                for (int i = 0; i < outline.Count; i++)
                {
                    var (a, b) = (outline[i], outline[(i + 1) % outline.Count]);
                    distance = Math.Min(distance, Distance(p, new Side(a, b, null, false)));
                    if (a.Y > p.Y != b.Y > p.Y && p.X < a.X + (p.Y - a.Y) / (b.Y - a.Y) * (b.X - a.X))
                        inside = !inside;
                }
                return inside == wireInside ? distance : -distance;
            }
            foreach (var (side, low, high) in sides.Zip(wall.Sides(0), wall.Sides(height)))
            {
                foreach (int at in (int[])[7, 16, 24, 33, 41])
                {
                    var along = (side[at + 1] - side[at - 1]).Normalized;
                    var across = new P2(-along.Y, along.X) * (wall.Left ? 1 : -1);
                    // The offset moves the corners along the sides, on each face in its own way: where the shapes run in other directions,
                    // the wall between them moves with it.
                    var (one, other) = ((low[at + 1] - low[at - 1]).Normalized, (high[at + 1] - high[at - 1]).Normalized);
                    double spare = 3 * first * Math.Abs(one.X * other.Y - one.Y * other.X);
                    double[] steps = [-6, -1, last - WireRadius - near - spare - 0.01, .. wall.Offsets, first + WireRadius + near + spare + 0.01, 1.5, 6];
                    foreach (double step in steps)
                    {
                        // The middle of a cell, so that the cell's size does not count.
                        if (map.CellAt((side[at] + across * (step + lean)).X, (side[at] + across * (step + lean)).Y) is not (int i, int j))
                            continue;
                        var p = new P2(map.CellX(i), map.CellY(j));
                        // In a corner the round wire leaves more than the drawing, and it leans there in its own way.
                        double away = Away(p);
                        if (sides.Any(s => (p - s[0]).Length < 2.5 + 2 * Math.Abs(lean) + 2 * Math.Abs(away)))
                            continue;
                        // Where the shapes twist far, the start hole can be in the part at some height: the way in cuts it there.
                        bool onWayIn = waysIn.Any(w => Distance(p, new Side(default, w.To, null, false)) < 1 + w.Lean);
                        if (onWayIn && Away(default) < 1)
                            continue;
                        points.Add((p, z, away - lean, spare, onWayIn));
                    }
                }
            }
            if (h == 0)
                waste = wireInside ? sides[0][0].Normalized * -1 : new P2(box.Min.X + 1, box.Min.Y + 1); // behind the start hole
        }

        foreach (bool isOut in (bool[])[false, true])
        {
            if (isOut)
            {
                var at = map.CellAt(waste.X, waste.Y)!.Value;
                if (map.RemovePiece(at.I, at.J) == 0)
                    return "the waste is not cut free";
                WireTaperCut.Apply(map, path);
            }
            foreach (var (p, z, beside, spare, onWayIn) in points)
            {
                // A column of the stock keeps one kerf while the waste is in: beside the way in and with two passes it says nothing yet.
                bool? solid = !isOut && onWayIn ? null
                    : beside < last - WireRadius - near - spare ? true
                    : beside > first + WireRadius + near + spare ? !isOut
                    : (isOut || wall.Offsets.Count == 1) && wall.Offsets.Any(o => Math.Abs(beside - o) < WireRadius - near - spare) ? false : null;
                var cell = map.CellAt(p.X, p.Y)!.Value;
                if (solid is { } wanted && map.SolidAt(cell.I, cell.J, z) != wanted)
                    return $"{(isOut ? "with the waste out" : "with all in place")}, ({Text(p.X)}, {Text(p.Y)}, {Text(z)}) is {(wanted ? "missing" : "left")}, {Text(beside)} beside the wall ({points.Count} points, cell {Text(map.Cell)})";
            }
        }
        return points.Count > 60 ? null : $"only {points.Count} points to look at";
    }
}
