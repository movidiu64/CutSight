using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using Xunit;

namespace CutSight.Core.Tests;

/// <summary>What driven tools leave of a turned part, against volumes and places worked out by hand. The geometry is invented.</summary>
public class MilledStockTests
{
    private static TurnedRun Cut(string program, StockBox bar, Dialect? dialect = null) =>
        TurnedSimulation.Run(Interpreter.Run(program, new InterpreterOptions { Dialect = dialect ?? Dialect.FanucLathe }), bar);

    private static readonly StockBox Bar = StockBox.Cylinder(0, 0, 50, -40, 0);

    private static readonly double Whole = new TurnedStock(Bar).Volume;

    private static void Near(double expected, double actual, double part) =>
        Assert.True(Math.Abs(expected - actual) <= Math.Abs(expected) * part, $"{actual} instead of {expected}");

    [Fact]
    public void Holes_in_the_face_take_their_volume()
    {
        var run = Cut("(CUTSIGHT T5 D8)\nT0505\nG98 G97 S1500 M3\nG0 X30. Z5. C0\nG83 Z-12. R-3. F120\nC120.\nC240.\nG80\nG0 Z50.\n", Bar);
        Assert.Empty(run.Collisions);
        Near(3 * Math.PI * 16 * 12, Whole - run.Result.Volume, 0.015);
        Assert.False(run.Result.SolidAt(new Vec3(15, 0, -5)));
        Assert.True(run.Result.SolidAt(new Vec3(15, 0, -12.2)));
        Assert.True(run.Result.SolidAt(new Vec3(0, 15, -5)));
        Assert.False(run.Result.SolidAt(Lathe.Turned(new Vec3(18.8, 0, -5), 120)));
        Assert.True(run.Result.SolidAt(Lathe.Turned(new Vec3(19.2, 0, -5), 120)));
    }

    [Fact]
    public void A_hole_across_the_axis_goes_in_from_its_side_only()
    {
        var run = Cut("(CUTSIGHT T7 D6)\nT0707\nG98 G97 S1500 M3\nG0 X60. Z-20. C90.\nG87 X20. F100\nG80\nG0 X100.\n", Bar);
        Assert.Empty(run.Collisions);
        // From the flat bottom at 10 up to the outside: a cylinder of 3 through one of 25.
        double volume = 0;
        const int n = 2000;
        for (int i = 0; i < n; i++)
        {
            double y = 3 * (2 * (i + 0.5) / n - 1);
            volume += 2 * Math.Sqrt(9 - y * y) * (Math.Sqrt(625 - y * y) - 10) * 6 / n;
        }
        Near(volume, Whole - run.Result.Volume, 0.015);
        Assert.False(run.Result.SolidAt(new Vec3(0, 12, -20)));
        Assert.True(run.Result.SolidAt(new Vec3(0, 9.8, -20)));
        Assert.True(run.Result.SolidAt(new Vec3(0, -12, -20)));
        Assert.True(run.Result.SolidAt(new Vec3(12, 0, -20)));
    }

    [Fact]
    public void A_flat_is_flat()
    {
        // The end of a cutter of 16 goes along the axis once, over a flat 20 from the centre.
        var run = Cut("(CUTSIGHT T3 D40 RADIAL)\nT0303\nG98 G97 S2000 M3\nG0 X60. Z25. C0\nX40.\nG1 Z-15. F200\nG0 X60.\nZ50.\n", Bar);
        Assert.Empty(run.Collisions);
        for (double y = -14; y <= 14; y += 3.5)
        {
            Assert.True(run.Result.SolidAt(new Vec3(19.95, y, -10)));
            Assert.False(run.Result.SolidAt(new Vec3(20.05, y, -10)));
        }
        // The round end of the cutter reaches 5 past... its centre is at Z-15, so on the middle line it cuts to Z-35.
        Assert.False(run.Result.SolidAt(new Vec3(22, 0, -34.8)));
        Assert.True(run.Result.SolidAt(new Vec3(22, 0, -35.2)));
    }

    [Fact]
    public void A_square_on_the_face_has_its_volume()
    {
        var run = Cut("(CUTSIGHT T9 D20)\n(CUTSIGHT POLAR RADIUS)\nT0909\nG98 G97 S2000 M3\nG0 X90. C0 Z-6.\nG12.1\nG42 G1 X15. F200\nC15.\nX-15.\nC-15.\nX15.\nC0\nG40 X45.\nG13.1\nG0 Z20.\n", Bar);
        Assert.Empty(run.Collisions);
        Near((Math.PI * 625 - SquareInCircle(15, 25)) * 6, Whole - run.Result.Volume, 0.015); // half a slice more or less at the bottom
        Assert.True(run.Result.SolidAt(new Vec3(14.9, 14.9, -3)));
        Assert.False(run.Result.SolidAt(new Vec3(15.1, 14.9, -3)));
        Assert.True(run.Result.SolidAt(new Vec3(20, 0, -6.2)));

        // A square with this half side in a circle: where its corners are outside, the circle ends it.
        static double SquareInCircle(double half, double r)
        {
            const int n = 20000;
            double sum = 0;
            for (int i = 0; i < n; i++)
            {
                double x = half * (i + 0.5) / n;
                sum += Math.Min(half, Math.Sqrt(r * r - x * x)) * half / n;
            }
            return 4 * sum;
        }
    }

    [Fact]
    public void A_groove_round_the_side_is_as_deep_everywhere()
    {
        var run = Cut("(CUTSIGHT T3 D6 RADIAL)\nT0303\nG98 G97 S2000 M3\nG0 X60. Z-20. C0\nG1 X42. F100\nC360. F400\nG0 X60.\nZ30.\n", Bar);
        Assert.Empty(run.Collisions);
        for (int c = 0; c < 360; c += 7)
        {
            Assert.False(run.Result.SolidAt(Lathe.Turned(new Vec3(21.06, 0, -20), c)));
            Assert.True(run.Result.SolidAt(Lathe.Turned(new Vec3(20.95, 0, -20), c)));
            Assert.True(run.Result.SolidAt(Lathe.Turned(new Vec3(23, 0, -16.8), c)));
        }
        Near(Math.PI * (625 - 441) * 6, Whole - run.Result.Volume, 0.02);
    }

    [Fact]
    public void Turning_and_milling_in_either_order_leave_the_same()
    {
        const string turn = "T0101\nG99 G97 S800 M3\nG0 X44. Z2.\nG1 Z-30. F0.2\nX52.\nG0 X100. Z50.\n", mill = "T0505\nG98 G97 S1500 M3\nG0 X38. Z5. C0\nG83 Z-12. F120\nC90.\nG80\nG0 X100. Z50.\n";
        const string tools = "(CUTSIGHT T1 CNMG120408)\n(CUTSIGHT T5 D8 DRILL)\n";
        var a = Cut(tools + turn + mill, Bar);
        var b = Cut(tools + mill + turn, Bar);
        Assert.Equal(a.Result.Volume, b.Result.Volume, 6);
        Assert.True(a.Cuts.Zip(a.Toolpath.Moves).Count(c => c.First && c.Second.Driven is not null) >= 2);
    }

    [Fact]
    public void A_rapid_through_the_part_and_a_holder_in_it_are_found()
    {
        var run = Cut("(CUTSIGHT T5 D8)\nT0505\nG98 G97 S1500 M3\nG0 X30. Z5. C0\nG1 Z-6. F100\nG0 C90.\nZ20.\n", Bar);
        Assert.Contains(run.Collisions, c => c.Kind == CollisionKind.Rapid && c.Line == 5);
        Assert.DoesNotContain(run.Collisions, c => c.Line != 5);
        run = Cut("(CUTSIGHT T5 D8 FL10 SO12)\nT0505\nG98 G97 S1500 M3\nG0 X30. Z5. C0\nG1 Z-16. F100\nG0 Z20.\n", Bar);
        Assert.Contains(run.Collisions, c => c.Kind == CollisionKind.Holder && c.Line == 4);
    }

    [Fact]
    public void Going_back_in_time_gives_the_part_of_that_moment()
    {
        var path = Interpreter.Run("(CUTSIGHT T5 D8)\nT0505\nG98 G97 S1500 M3\nG0 X30. Z5. C0\nG83 Z-12. F120\nC90.\nC180.\nG80\nG0 Z50.\n", new InterpreterOptions { Dialect = Dialect.FanucLathe });
        var simulation = new TurnedSimulation(path, Bar);
        int second = path.Moves.Select((m, i) => (m, i)).Where(t => t.m.Kind == MoveKind.Linear).ElementAt(1).i;
        simulation.AdvanceTo(second, 0);
        double before = simulation.Current.Volume;
        simulation.AdvanceTo(path.Moves.Count, 0);
        Assert.True(simulation.Current.Volume < before - 500);
        simulation.AdvanceTo(second, 0);
        Assert.Equal(before, simulation.Current.Volume, 6);
        Assert.True(simulation.Current.SolidAt(new Vec3(0, 15, -5)));
    }
}
