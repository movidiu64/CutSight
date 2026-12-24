using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>What driven tools cut on a lathe, against a model and against the part of another program.</summary>
public class DrivenComparisonTests
{
    private static readonly StockBox Bar = StockBox.Cylinder(0, 0, 40, -60, 1);

    private const string Shaft = """
        (T0101 CNMG120400)
        T0101
        G97 S1000 M3
        G0 X42. Z0.
        G1 X-1. F0.2
        G0 X30. Z2.
        G1 Z-30.
        X44.
        G0 Z50.
        M5

        """;

    private const string Square = """
        (CUTSIGHT T3 D12 AXIAL)
        (CUTSIGHT POLAR RADIUS)
        T0303
        G97 S2000 M13
        G98
        G0 X60. C0 Z3.
        G1 Z-8. F500
        G12.1
        G42 G1 X10. F240
        C10.
        X-10.
        C-10.
        X10.
        C1.
        G40 X36.
        G13.1
        G0 Z20.

        """;

    private const string Hole = """
        (CUTSIGHT T5 D8 AXIAL)
        T0505
        G97 S2000 M13
        G98
        G0 X16. C0 Z2.
        G1 Z-10. F100
        G0 Z20.

        """;

    private const string Keyway = """
        (CUTSIGHT T7 D8 RADIAL)
        T0707
        G97 S2400 M13
        G98
        G0 X34. Z-12. C30.
        G1 X22. F150
        Z-20. F200
        G0 X34.
        Z20.

        """;

    private static (TurnedStock Part, Toolpath Path) Cut(string program)
    {
        var path = Interpreter.Run(program, new InterpreterOptions { Dialect = Dialect.FanucLathe });
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return (TurnedSimulation.Run(path, Bar).Result, path);
    }

    private static Func<double, double> Round(double radius) => _ => radius;

    /// <summary>A square with its corners between the axes, <paramref name="half"/> from the middle to a side.</summary>
    private static Func<double, double> Sides(double half) => a => half / Math.Max(Math.Abs(Math.Cos(a)), Math.Abs(Math.Sin(a)));

    /// <summary>A circle round the axis of the bar as seen from a place beside it.</summary>
    private static Func<double, double> Around(double x, double radius) => a => -x * Math.Cos(a) + Math.Sqrt(radius * radius - x * x * Math.Sin(a) * Math.Sin(a));

    /// <summary>Loops round one axis, joined one after the other and closed at both ends.</summary>
    private static StlMesh Model(double x, params (double Z, Func<double, double> Radius)[] loops)
    {
        const int sides = 96;
        var triangles = new List<(Vec3, Vec3, Vec3)>();
        Vec3 At(int loop, int side)
        {
            double angle = 2 * Math.PI * (side % sides) / sides, r = loops[loop].Radius(angle);
            return new(x + r * Math.Cos(angle), r * Math.Sin(angle), loops[loop].Z);
        }
        for (int s = 0; s < sides; s++)
        {
            triangles.Add((new(x, 0, loops[0].Z), At(0, s), At(0, s + 1)));
            triangles.Add((new(x, 0, loops[^1].Z), At(loops.Length - 1, s + 1), At(loops.Length - 1, s)));
            for (int k = 1; k < loops.Length; k++)
            {
                triangles.Add((At(k - 1, s), At(k, s), At(k, s + 1)));
                triangles.Add((At(k - 1, s), At(k, s + 1), At(k - 1, s + 1)));
            }
        }
        return new StlMesh(triangles);
    }

    private static StlMesh SquareModel(double half = 10, double depth = 8) => Model(0, (0, Sides(half)), (-depth, Sides(half)), (-depth, Round(15)), (-30, Round(15)));

    private static StlMesh HoleModel(double radius = 4, double depth = 10) => Model(8, (-depth, Round(radius)), (0, Round(radius)), (0, Around(8, 15)), (-30, Around(8, 15)));

    private static TurnedComparison Compare(StlMesh model, string program, double tolerance)
    {
        var (part, path) = Cut(program);
        return TurnedReference.Of(model, part).Compare(part, path, tolerance);
    }

    [Fact]
    public void A_square_like_its_model_is_the_same_all_over()
    {
        var result = Compare(SquareModel(), Shaft + Square, 0.03);
        Assert.Equal((0, 0), (result.TooDeep, result.Left));
        Assert.Null(result.DeepestAt);
        Assert.Null(result.MostAt);
        Assert.NotNull(result.Patches);
        double sides = 80 * 8, front = 20 * 20, step = Math.PI * 15 * 15 - 400, outside = 2 * Math.PI * 15 * 22;
        Assert.Equal(sides + front + step + outside, result.Same, 60.0);
    }

    [Theory]
    [InlineData(10.1, 8, 0.1, true)] // the model is larger than what was cut
    [InlineData(9.9, 8, 0.1, false)]
    [InlineData(10, 7.8, 0.2, true)]
    [InlineData(10, 8.2, 0.2, false)]
    public void A_wrong_size_of_a_square_is_found(double half, double depth, double off, bool tooDeep)
    {
        var result = Compare(SquareModel(half, depth), Shaft + Square, 0.05);
        Assert.Equal(off, tooDeep ? result.Deepest : result.Most, 0.045); // more at the corners, across them
        Assert.Equal(0, tooDeep ? result.Left : result.TooDeep);
        double expected = depth == 8 ? 80 * 8 : Math.PI * 15 * 15 - 400;
        Assert.Equal(expected, tooDeep ? result.TooDeep : result.Left, expected * 0.12); // the cells at its edges are left out
    }

    [Fact]
    public void A_square_that_is_not_milled_is_left()
    {
        // The driven tool only starts and does not reach the part.
        var result = Compare(SquareModel(), Shaft + Square.Replace("Z-8.", "Z1."), 0.05);
        Assert.Equal(0, result.TooDeep);
        Assert.Equal(5, result.Most, 0.1); // from the round outside to the side of the square
        Assert.InRange(result.MostAt!.Value.Z, -8.1, 0.01);
        Assert.Equal(0, Math.IEEERemainder(result.MostC!.Value, 90), 6.0);
    }

    [Fact]
    public void A_hole_is_compared_with_its_diameter_depth_and_place()
    {
        var same = Compare(HoleModel(), Shaft + Hole, 0.03);
        Assert.Equal((0, 0), (same.TooDeep, same.Left));

        var small = Compare(HoleModel(4.1), Shaft + Hole, 0.05);
        Assert.Equal(0.1, small.Most, 0.02);
        Assert.Equal(0, small.TooDeep);

        var shallow = Compare(HoleModel(4, 13), Shaft + Hole, 0.05);
        Assert.Equal(3, shallow.Most, 0.05);
        Assert.Equal((16, -13), (2 * 8, Math.Round(shallow.MostAt!.Value.Z)));

        // In the right place on the circle, but at another angle.
        var turned = Compare(HoleModel(), Shaft + Hole.Replace("C0", "C90."), 0.05);
        Assert.True(turned.TooDeep > 0 && turned.Left > 0);
    }

    [Fact]
    public void A_part_that_is_the_same_all_round_shows_what_a_driven_tool_should_not_have_cut()
    {
        var result = Compare(Model(0, (0, Round(15)), (-30, Round(15))), Shaft + Keyway, 0.05);
        Assert.Equal(0, result.Left);
        Assert.Equal(4, result.Deepest, 0.05); // the floor is 11 from the axis
        Assert.Equal(30, result.DeepestC!.Value, 20.0);
        Assert.InRange(result.DeepestAt!.Value.Z, -24.1, -7.9);
    }

    [Fact]
    public void Two_programs_with_driven_tools_are_compared()
    {
        string both = Shaft + Square + Hole.Replace("X16.", "X24.").Replace("D8", "D4") + Keyway;
        var (part, path) = Cut(both);
        var same = TurnedReference.Of(part, path).Compare(Cut(both).Part, path, 0.01);
        Assert.True(same is { TooDeep: 0, Left: 0 }, $"{same.TooDeep} {same.Deepest} {same.DeepestAt} {same.DeepestC} / {same.Left} {same.Most} {same.MostAt} {same.MostC} of {same.Surface}");

        var (deeper, other) = Cut(both.Replace("G1 X22.", "G1 X21.6"));
        var result = TurnedReference.Of(part, path).Compare(deeper, other, 0.05);
        Assert.Equal(0.2, result.Deepest, 0.01);
        Assert.Equal(0, result.Left);
        Assert.Equal(11 - 0.2, result.DeepestAt!.Value.R, 0.9);
        var back = TurnedReference.Of(deeper, other).Compare(part, path, 0.05);
        Assert.Equal((0, 0.2), (back.TooDeep, Math.Round(back.Most, 2)));

        // Without a driven tool here, with one there: the keyway is missing.
        var (plain, turning) = Cut(Shaft);
        var missing = TurnedReference.Of(Cut(Shaft + Keyway).Part, Cut(Shaft + Keyway).Path).Compare(plain, turning, 0.05);
        Assert.Equal(4, missing.Most, 0.1);
        Assert.Equal(0, missing.TooDeep);
    }
}
