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
    private const int Pockets = 30;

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
            // Round the blank of a stud the tool goes on for a while; nothing is said about it.
            var blank = shape.Blank is { } size ? new Box(shape.Center, size.X, size.Y, shape.IsRound ? size.X / 2 : 0, shape.Angle) : null;
            string? wrong = Wrong(path, pocket.Depth, pocket.Infeed, random.Radius,
                p => blank is null ? shape.Outside(p) : -shape.Outside(p), p => blank is null || blank.Outside(p) < -0.4);
            Assert.True(wrong is null, $"Pocket {number}, {control}: {wrong}\n\n{program}");
        }
    }

    [Theory]
    [InlineData("haas", false)]
    [InlineData("heidenhain-iso", false)]
    [InlineData("heidenhain-iso", true)]
    [InlineData("heidenhain-iso", false, true)]
    [InlineData("heidenhain-iso", true, true)]
    public void An_outline_is_cleared_as_far_as_the_cutter_reaches(string control, bool island, bool klartext = false)
    {
        for (int number = 0; number < Pockets; number++)
        {
            var random = new RandomParts(number);
            var steps = random.Region(island, OrderOf(control)!);
            string program = WriterOf(control, klartext).Write(steps, random.Radius);
            var path = Run(program, control);
            var region = steps.OfType<Step.Region>().Single();
            var frame = steps.OfType<Step.Frame>().First().At;
            var sides = region.Shape.Sides.Select(s => s.Placed(frame)).ToList();
            var middle = frame.Of(region.Inside);
            double Stays(P2 p)
            {
                double wall = sides.Min(s => Distance(p, s)) * (IsInside(p, sides) ? -1 : 1);
                return region.Island is { } r ? Math.Max(wall, r - (p - middle).Length) : wall;
            }
            // In the corners the cutter does not reach all of it: a point must be cut when the cutter fits beside the wall next to it.
            bool Reached(P2 p)
            {
                const double d = 1e-4;
                double here = Stays(p);
                if (here < -random.Radius)
                    return true;
                var away = new P2(here - Stays(p + new P2(d, 0)), here - Stays(p + new P2(0, d))).Normalized;
                return Stays(p + away * (random.Radius + here)) < 0.002 - random.Radius;
            }
            string? wrong = WrongMessage(path) ?? Wrong(path, region.Depth, region.Infeed, random.Radius, Stays, Reached);
            Assert.True(wrong is null, $"Outline {number}, {control}: {wrong}\n\n{program}");
        }
    }

    /// <summary>Inside a closed outline: an odd number of sides to the right of the point.</summary>
    private static bool IsInside(P2 p, IReadOnlyList<RandomParts.Side> sides)
    {
        bool inside = false;
        foreach (var s in sides)
        {
            int parts = s.Center is null ? 1 : 32;
            for (int i = 0; i < parts; i++)
            {
                var (a, b) = (On(s, (double)i / parts), On(s, (i + 1.0) / parts));
                if (a.Y > p.Y != b.Y > p.Y && p.X < a.X + (p.Y - a.Y) / (b.Y - a.Y) * (b.X - a.X))
                    inside = !inside;
            }
        }
        return inside;
    }

    /// <summary>What the cutter does wrong, or what is wrong in the stock after it; null when all is right.</summary>
    /// <param name="stays">How far a point is in the material that must stay, below zero in what is cut away.</param>
    /// <param name="reached">Whether a point of what is cut away must be gone.</param>
    private static string? Wrong(Toolpath path, double depth, double infeed, double radius, Func<P2, double> stays, Func<P2, bool> reached) =>
        WrongPath(path, depth, infeed, radius, stays) ?? WrongStock(path, depth, stays, reached);

    /// <summary>The tool over a wall, below the floor, or deeper at once than the infeed.</summary>
    private static string? WrongPath(Toolpath path, double depth, double infeed, double radius, Func<P2, double> stays)
    {
        double reached = 0;
        foreach (var m in path.Moves)
        {
            double low = Math.Min(m.Start.Z, m.End.Z);
            if (low < -depth - 0.001)
                return $"below the floor Z{Text(-depth)}: {Export.MoveList.Text(m)}";
            if (low > -1e-6)
                continue;
            for (int i = 0; i <= 16; i++)
            {
                double z = m.Start.Z + (m.End.Z - m.Start.Z) * i / 16, over = stays(On(m, i / 16.0)) + radius;
                if (z < -1e-6 && over > 0.01) // an arc given by R lies a little beside the one it is rounded from
                    return $"over the wall by {Text(over)}: {Export.MoveList.Text(m)}";
            }
            if (reached - low > infeed + 0.001)
                return $"{Text(reached - low)} deeper at once, not {Text(infeed)}: {Export.MoveList.Text(m)}";
            reached = Math.Min(reached, low);
        }
        return Math.Abs(reached + depth) > 0.001 ? $"only down to Z{Text(reached)}, not Z{Text(-depth)}" : null;
    }

    private static string? WrongStock(Toolpath path, double depth, Func<P2, double> stays, Func<P2, bool> reached)
    {
        const double half = 72, cell = 2 * half / 480;
        const double near = cell * 1.2; // a cell is cut or not by its middle
        var (map, collisions) = MaterialSimulation.RunAll(path, new StockBox(new Vec3(-half, -half, -20), new Vec3(half, half, 0)), 480);
        // The shank and the holder may touch: the tools here are as short as their diameter gives them.
        if (collisions.Any(c => c.Kind is not (CollisionKind.Shank or CollisionKind.Holder)))
            return $"a collision: {collisions.First(c => c.Kind is not (CollisionKind.Shank or CollisionKind.Holder))}";
        for (double x = -half + 0.7; x < half; x += 1.1)
        {
            for (double y = -half + 0.7; y < half; y += 1.1)
            {
                var p = new P2(x, y);
                double stay = stays(p);
                if (Math.Abs(stay) < near || (stay < 0 && !reached(p)))
                    continue;
                double wanted = stay < 0 ? -depth : 0, left = map.HeightAt(x, y)!.Value;
                if (Math.Abs(left - wanted) > 0.002)
                    return $"Z{Text(left)} is left at ({Text(x)}, {Text(y)}), {Text(Math.Abs(stay))} {(stay < 0 ? "in the pocket" : "behind its wall")}, not Z{Text(wanted)}";
            }
        }
        return null;
    }

    private static string Text(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}
