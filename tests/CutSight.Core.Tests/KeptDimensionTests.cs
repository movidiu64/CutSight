using CutSight.Core.GCode;
using CutSight.Core.Measure;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

public class KeptDimensionTests
{
    [Theory]
    [InlineData("30", 30, null, null)]
    [InlineData("Ø30 ±0.02", 30, 0.02, -0.02)]
    [InlineData("30+-0,02", 30, 0.02, -0.02)]
    [InlineData("30 +0.02 -0.01", 30, 0.02, -0.01)]
    [InlineData("30 -0.01/-0.03", 30, -0.01, -0.03)]
    [InlineData("30 0 -0.1", 30, 0.0, -0.1)]
    [InlineData("30 +0.021", 30, 0.021, 0.0)]
    [InlineData("30 H7", 30, 0.021, 0.0)]
    [InlineData("30h6", 30, 0.0, -0.013)]
    [InlineData("50.5 js8", 50.5, 0.023, -0.023)]
    [InlineData("-12.5", -12.5, null, null)]
    public void A_nominal_is_read_as_on_a_drawing(string text, double size, double? upper, double? lower)
    {
        var nominal = Nominal.Parse(text)!;
        Assert.Equal(size, nominal.Size, 9);
        Assert.Equal(upper is null, nominal.Upper is null);
        Assert.Equal(upper ?? 0, nominal.Upper ?? 0, 9);
        Assert.Equal(lower ?? 0, nominal.Lower ?? 0, 9);
    }

    [Theory]
    [InlineData("")]
    [InlineData("about 30")]
    [InlineData("30 H4")]
    [InlineData("600 H7")]
    [InlineData("30 g6")]
    [InlineData("30 ±")]
    public void What_is_no_nominal_is_refused(string text) => Assert.Null(Nominal.Parse(text));

    [Fact]
    public void The_deviation_is_judged_only_with_a_tolerance()
    {
        Assert.Null(Nominal.Parse("30")!.Accepts(31));
        Assert.Equal(1, Nominal.Parse("30")!.Deviation(31), 9);
        var fit = Nominal.Parse("30 H7")!;
        Assert.True(fit.Accepts(30.021));
        Assert.False(fit.Accepts(30.022));
        Assert.False(fit.Accepts(29.999));
        Assert.Equal(25.4, Nominal.Parse("1 +0.001 0", 25.4)!.Size, 9);
        Assert.Equal(0.0254, Nominal.Parse("1 +0.001 0", 25.4)!.Upper!.Value, 9);
    }

    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", ["G90 G21 F200", "G0 X0 Y0", .. lines, "M30"]));

    private static KeptDimension Keep(Toolpath on, string name, params PathPick[] picks)
    {
        var result = picks.Length == 1 ? PathMeasure.Of(picks[0]) : PathMeasure.Between(picks[0], picks[1]);
        var choice = Assert.Single(KeptDimension.Choices(result), c => c.Name == name);
        return new KeptDimension(choice.Name, choice.Dimension, on) { Picks = picks };
    }

    private static PathPick End(Move move) => PathPick.Point(SnapKind.End, move.End, move);

    [Fact]
    public void Two_points_give_the_distance_and_the_sizes_along_the_axes()
    {
        var m = Run("G1 X30 Y40", "X50").ProgrammedMoves;
        var choices = KeptDimension.Choices(PathMeasure.Between(PathPick.Point(SnapKind.End, m[0].Start, m[0]), End(m[0])));
        Assert.Equal(["Distance", "ΔX", "ΔY"], choices.Select(c => c.Name));
        Assert.Equal([50, 30, 40], choices.Select(c => Math.Round(c.Dimension.Value, 9)));
        // Along one axis there is only one size.
        Assert.Single(KeptDimension.Choices(PathMeasure.Of(PathPick.Element(m[1], m[1].End))));
    }

    [Fact]
    public void An_arc_gives_radius_and_diameter_and_two_circles_the_wall_between_them()
    {
        var tp = Run("G1 X10", "G3 X10 Y0 I-5", "G0 X40", "G3 X40 Y0 I-5");
        var m = tp.ProgrammedMoves.Where(x => x.IsArc).ToList();
        Assert.Equal(["Ø", "R"], KeptDimension.Choices(PathMeasure.Of(PathPick.Element(m[0], m[0].End))).Select(c => c.Name));
        var wall = Keep(tp, "Gap between the circles", PathPick.Element(m[0], m[0].End), PathPick.Element(m[1], m[1].End));
        Assert.Equal(20, wall.Value, 6);
        Assert.Equal((10, 30), (Math.Round(wall.Dimension.A.X, 6), Math.Round(wall.Dimension.B.X, 6)));
    }

    [Fact]
    public void A_kept_dimension_follows_the_program()
    {
        var before = Run("G1 X30", "Y20", "X0", "Y0");
        var kept = Keep(before, "Length", PathPick.Element(before.ProgrammedMoves[1], before.ProgrammedMoves[1].End)) with { Nominal = Nominal.Parse("20.5 ±0.1") };
        Assert.False(kept.Nominal!.Accepts(kept.Value));

        // The size is changed in the program: measured again, its nominal stays.
        var changed = kept.After(Run("G1 X30", "Y20.5", "X0", "Y0"));
        Assert.Equal(20.5, changed.Value, 9);
        Assert.True(changed.Nominal!.Accepts(changed.Value));
        Assert.False(changed.Outdated);

        // A line more before it, or after it, does not matter.
        Assert.Equal((20, false), At(kept.After(Run("G1 X15", "X30", "Y20", "X0", "Y0"))));
        Assert.Equal((20, false), At(kept.After(Run("G1 X30", "Y20", "X0", "Y0", "X5"))));

        // Its move is gone: the old value, marked; back again, it holds.
        var lost = kept.After(Run("G1 X30", "G3 X0 Y20 R40"));
        Assert.Equal((20, true), At(lost));
        Assert.Equal((21, false), At(lost.After(Run("G1 X30", "Y21", "X0", "Y0"))));

        static (double, bool) At(KeptDimension d) => (Math.Round(d.Value, 9), d.Outdated);
    }

    [Fact]
    public void Points_follow_too_and_a_dimension_of_the_stock_is_marked()
    {
        var before = Run("G1 X30", "Y20", "X0", "Y0");
        var m = before.ProgrammedMoves;
        var now = Run("G1 X30", "Y20", "X2", "Y0");
        Assert.Equal(28, Keep(before, "ΔX", End(m[0]), End(m[2])).After(now).Value, 9);

        var stock = new KeptDimension("Wall along X", new Dimension(DimensionKind.Linear, default, default, default, 5), before);
        Assert.True(stock.After(now).Outdated);
        Assert.False(stock.After(Run("G1 X30", "(a comment)", "Y20", "X0", "Y0")).Outdated);
    }
}
