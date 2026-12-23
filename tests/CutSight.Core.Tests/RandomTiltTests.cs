using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using static CutSight.Core.Tests.RandomParts;

namespace CutSight.Core.Tests;

/// <summary>
/// Random parts in tilted working planes. The plane's axes are worked out here from its angles; the moves on the part, seen
/// from the plane again, must be the ones that were programmed in it.
/// </summary>
public partial class RandomProgramTests
{
    private static readonly TiltKind[] HeidenhainPlanes = [TiltKind.Spatial, TiltKind.Euler, TiltKind.Vector, TiltKind.Points, TiltKind.Cycle19];

    [Theory]
    [InlineData("fanuc")]
    [InlineData("heidenhain-iso")]
    [InlineData("heidenhain-iso", true)]
    public void Moves_in_a_tilted_plane_are_where_the_plane_puts_them(string control, bool klartext = false)
    {
        for (int number = 0; number < Parts; number++)
        {
            var random = new RandomParts(number);
            bool heidenhain = control != "fanuc"; // G68.2 I J K are Euler angles, X Y Z its origin
            var steps = random.Tilted(corners: true, heidenhain ? HeidenhainPlanes : [TiltKind.Euler], shift: heidenhain);
            string program = WriterOf(control, klartext).Write([.. steps, new Step.Tilt(null)], random.Radius);
            var path = Run(program, control);
            int first = steps.FindLastIndex(s => s is Step.Tilt);
            var before = steps.Take(first).OfType<Step.Frame>().FirstOrDefault()?.At ?? Placement.None;
            var planes = steps.OfType<Step.Tilt>().Select(s => s.Plane!).ToList();
            var inPlane = steps.Skip(first + 1).ToList();
            Vec3 Back(Vec3 p) => planes.Aggregate(Unplaced(p, before), (q, plane) => plane.ToPlane(q));
            // Only what is cut in the plane; the way there and back has other heights.
            List<Move> Seen(IReadOnlyList<Move> moves) => [.. moves.Where(m => m.Frame is not null)
                .Select(m => m with { Start = Back(m.Start), End = Back(m.End), Center = m.IsArc ? Back(m.Center) : m.Center, Frame = null })];
            string? wrong = WrongMessage(path)
                ?? WrongMove(Seen(path.ProgrammedMoves), Moves(inPlane, scalesHeight: true))
                ?? WrongContour(Seen(path.Moves), inPlane);
            Assert.True(wrong is null, $"Part {number}, {control}: {wrong}\n\n{program}");
        }
    }

    /// <summary>A pocket in a tilted plane, against the block it is cut into: straight down from the top, the first point that is not in the pocket.</summary>
    [Theory]
    [InlineData("rectangle")]
    [InlineData("circle")]
    [InlineData("slot")]
    public void A_pocket_in_a_tilted_plane_is_cut_into_the_stock(string kind)
    {
        for (int number = 0; number < 12; number++)
        {
            var random = new RandomParts(number);
            var pocket = random.Pocket(kind, "DTSM", widest: 100).OfType<Step.Pocket>().Single() with { Hold = 0 }; // the way from a corner to the middle would cut the block above the plane
            var plane = new ProgrammedPlane(TiltKind.Spatial, number * 7 % 80 - 40, 35 - number * 5 % 70, number * 31 % 360, Vec3.Zero);
            string program = new KlartextWriter().Write([new Step.Tilt(plane), new Step.RapidZ(50), pocket, new Step.Tilt(null)], random.Radius)
                .Replace("TOOL CALL 1 Z S1000", $"TOOL CALL 1 Z S1000 ; D{N(random.Radius * 2)} END MILL FL200", StringComparison.Ordinal);
            var path = Run(program, "heidenhain-iso");
            Assert.True(WrongMessage(path) is null, $"Pocket {number}: {WrongMessage(path)}\n\n{program}");
            const double half = 50, cell = 2 * half / 400;
            var (map, _) = MaterialSimulation.RunAll(path, new StockBox(new Vec3(-half, -half, -60), new Vec3(half, half, 0)), 400);

            double Expected(double x, double y)
            {
                bool Gone(double z)
                {
                    var p = plane.ToPlane(new Vec3(x, y, z));
                    return p.Z > -pocket.Depth && pocket.Shape.Outside(new P2(p.X, p.Y)) < 0;
                }
                double z = 0;
                while (z > -60 && Gone(z))
                    z -= 0.05;
                return z;
            }
            for (double x = -half + 1.3; x < half; x += 3.1)
            {
                for (double y = -half + 1.3; y < half; y += 3.1)
                {
                    double[] around = [.. from dx in (double[])[-2 * cell, 0, 2 * cell] from dy in (double[])[-2 * cell, 0, 2 * cell] select Expected(x + dx, y + dy)];
                    double left = map.HeightAt(x, y)!.Value;
                    Assert.True(left > around.Min() - 0.2 && left < around.Max() + 0.2,
                        $"Pocket {number}: Z{Text(left)} is left at ({Text(x)}, {Text(y)}), not Z{Text(around.Min())} to Z{Text(around.Max())}\n\n{program}");
                }
            }
        }
    }

    /// <summary>A point of the part, in the coordinates before a shift and a turn about Z.</summary>
    private static Vec3 Unplaced(Vec3 p, Placement at)
    {
        var (sin, cos) = Math.SinCos(at.Turn * Math.PI / 180);
        double x = p.X - at.Shift.X, y = p.Y - at.Shift.Y;
        return new Vec3(x * cos + y * sin, y * cos - x * sin, p.Z);
    }
}
