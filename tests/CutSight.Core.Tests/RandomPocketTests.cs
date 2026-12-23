using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// Pockets, slots and studs made up at random and cleared by the cycles of a control. The moves of a cycle are the control's own
/// business, so what counts is what they must do: the tool never goes over the walls or below the floor, never cuts deeper at once
/// than it may, and what is left in the stock is the shape of the drawing, worked out here at some thousand points.
/// </summary>
public partial class RandomProgramTests
{
    private const int Pockets = 24;

    [Theory]
    [InlineData("haas", "rectangle")]
    [InlineData("haas", "slot")]
    [InlineData("haas", "circle")]
    [InlineData("philips-432", "rectangle")]
    [InlineData("philips-432", "slot")]
    [InlineData("philips-432", "circle")]
    [InlineData("heidenhain-iso", "rectangle")]
    [InlineData("heidenhain-iso", "slot")]
    [InlineData("heidenhain-iso", "circle")]
    [InlineData("heidenhain-iso", "stud")]
    [InlineData("heidenhain-iso", "round stud")]
    [InlineData("heidenhain-iso", "rectangle", true)]
    [InlineData("heidenhain-iso", "slot", true)]
    [InlineData("heidenhain-iso", "circle", true)]
    [InlineData("heidenhain-iso", "stud", true)]
    [InlineData("heidenhain-iso", "round stud", true)]
    public void A_cycle_leaves_the_shape_of_the_drawing(string control, string kind, bool klartext = false)
    {
        for (int number = 0; number < Pockets; number++)
        {
            var random = new RandomParts(number);
            // Philips goes through the middle of a groove and round its sides only (8.2.2).
            var steps = random.Pocket(kind, OrderOf(control)!, widest: control == "philips-432" && kind == "slot" ? 5.9 : 100);
            string program = WriterOf(control, klartext).Write(steps, random.Radius);
            var path = Run(program, control);
            var pocket = steps.OfType<Step.Pocket>().Single();
            var shape = pocket.Shape.Placed(steps.OfType<Step.Frame>().First().At);
            string? wrong = WrongMessage(path) ?? WrongPath(path, pocket, shape, random.Radius) ?? WrongStock(path, pocket, shape, random.Radius);
            Assert.True(wrong is null, $"Pocket {number}, {control}: {wrong}\n\n{program}");
        }
    }

    /// <summary>The tool over a wall, below the floor, deeper at once than the infeed, or at rapid in the material.</summary>
    private static string? WrongPath(Toolpath path, Step.Pocket pocket, Box shape, double radius)
    {
        double floor = -pocket.Depth;
        double reached = 0;
        foreach (var m in path.Moves)
        {
            double low = Math.Min(m.Start.Z, m.End.Z);
            if (low < floor - 0.001)
                return $"below the floor Z{Text(floor)}: {Export.MoveList.Text(m)}";
            if (low > -1e-6)
                continue;
            for (int i = 0; i <= 16; i++)
            {
                double z = m.Start.Z + (m.End.Z - m.Start.Z) * i / 16, outside = shape.Outside(On(m, i / 16.0));
                if (z < -1e-6 && (shape.Blank is null ? outside > 0.001 - radius : outside < radius - 0.001))
                    return $"over the wall by {Text(shape.Blank is null ? outside + radius : radius - outside)}: {Export.MoveList.Text(m)}";
            }
            if (reached - low > pocket.Infeed + 0.001)
                return $"{Text(reached - low)} deeper at once, not {Text(pocket.Infeed)}: {Export.MoveList.Text(m)}";
            reached = Math.Min(reached, low);
        }
        return Math.Abs(reached - floor) > 0.001 ? $"only down to Z{Text(reached)}, not Z{Text(floor)}" : null;
    }

    private static string? WrongStock(Toolpath path, Step.Pocket pocket, Box shape, double radius)
    {
        const double half = 60, cell = 2 * half / 400;
        const double near = cell * 1.2; // a cell is cut or not by its middle
        var (map, collisions) = MaterialSimulation.RunAll(path, new StockBox(new Vec3(-half, -half, -20), new Vec3(half, half, 0)), 400);
        // The shank and the holder may touch: the tools here are as short as their diameter gives them.
        if (collisions.Any(c => c.Kind is not (CollisionKind.Shank or CollisionKind.Holder)))
            return $"a collision: {collisions.First(c => c.Kind is not (CollisionKind.Shank or CollisionKind.Holder))}";
        var blank = shape.Blank is { } size ? new Box(shape.Center, size.X, size.Y, shape.IsRound ? size.X / 2 : 0, shape.Angle) : null;
        for (double x = -half + 0.7; x < half; x += 1.1)
        {
            for (double y = -half + 0.7; y < half; y += 1.1)
            {
                double outside = shape.Outside(new P2(x, y));
                bool cut, known = Math.Abs(outside) > near;
                if (blank is null)
                {
                    cut = outside < 0;
                }
                else
                {
                    // Round the blank the tool goes on for a while; nothing is said about it.
                    cut = outside > 0;
                    known &= !cut || blank.Outside(new P2(x, y)) < -near;
                }
                if (known && Math.Abs(map.HeightAt(x, y)!.Value - (cut ? -pocket.Depth : 0)) > 0.002)
                    return $"Z{Text(map.HeightAt(x, y)!.Value)} is left at ({Text(x)}, {Text(y)}), {Text(outside)} outside the shape, not Z{Text(cut ? -pocket.Depth : 0)}";
            }
        }
        return null;
    }

    private static string Text(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}
