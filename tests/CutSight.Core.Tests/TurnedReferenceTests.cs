using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>A turned part against a model, and against the part of another program.</summary>
public class TurnedReferenceTests
{
    private static readonly StockBox Bar = StockBox.Cylinder(0, 0, 40, -60, 1);

    private const string Shaft = """
        (T0101 CNMG120400)
        T0101
        G97 S1000 M3
        G0 X42. Z0.
        G1 X-1. F0.2
        G0 X30. Z2.
        G1 Z-20.
        X36. Z-26.
        Z-40.
        X44.
        G0 Z2.
        """;

    // The same shaft: its outline from the axis at the front to the axis at the back.
    private static readonly (double Z, double R)[] Outline = [(0, 0), (0, 15), (-20, 15), (-26, 18), (-40, 18), (-40, 0)];

    /// <summary>A program without driven tools.</summary>
    private static readonly Toolpath Turning = Interpreter.Run("", new InterpreterOptions { Dialect = Dialect.FanucLathe });

    private static TurnedStock Cut(string program, StockBox? bar = null)
    {
        var path = Interpreter.Run(program, new InterpreterOptions { Dialect = Dialect.FanucLathe });
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return TurnedSimulation.Run(path, bar ?? Bar).Result;
    }

    /// <summary>An outline turned round Z, in flat pieces whose corners lie on the circles; it goes round the material with the outside on the left.</summary>
    private static StlMesh Turned(IReadOnlyList<(double Z, double R)> outline, int sides = 48, Func<int, double>? radiusAt = null)
    {
        var triangles = new List<(Vec3, Vec3, Vec3)>();
        Vec3 At((double Z, double R) p, int side)
        {
            double angle = 2 * Math.PI * side / sides, r = radiusAt is null ? p.R : Math.Min(p.R, radiusAt(side % sides));
            return new(r * Math.Cos(angle), r * Math.Sin(angle), p.Z);
        }
        for (int k = 1; k < outline.Count; k++)
        {
            for (int s = 0; s < sides; s++)
            {
                var (a, b, c, d) = (At(outline[k - 1], s), At(outline[k], s), At(outline[k], s + 1), At(outline[k - 1], s + 1));
                triangles.Add((a, b, c));
                triangles.Add((a, c, d));
            }
        }
        return new StlMesh(triangles);
    }

    [Fact]
    public void A_part_like_its_model_is_the_same_all_over_but_for_the_bar_behind_it()
    {
        var part = Cut(Shaft);
        var model = TurnedReference.Of(Turned(Outline), part);
        Assert.True(model.IsRound);
        var result = model.Compare(part, Turning, 0.02);
        Assert.Equal((0, 0), (result.TooDeep, result.Left));
        Assert.Null(result.DeepestAt);
        Assert.Null(result.MostAt);
        double outside = Math.PI * 15 * 15 + 2 * Math.PI * 15 * 20 + 2 * Math.PI * 16.5 * Math.Sqrt(45) + 2 * Math.PI * 18 * 14;
        Assert.Equal(outside, result.Same, 15.0);
        Assert.Contains(result.Faces, f => f.Match == TurnedMatch.None);
        Assert.All(result.Faces.Where(f => f.Match == TurnedMatch.None), f => Assert.True(f.Face.From.Z <= -39.9));
    }

    [Theory]
    [InlineData(15.1, TurnedMatch.TooDeep)] // the model is thicker than what was cut
    [InlineData(14.9, TurnedMatch.Left)]
    public void A_wrong_diameter_is_found_with_its_size_and_place(double radius, TurnedMatch expected)
    {
        var part = Cut(Shaft);
        var result = TurnedReference.Of(Turned([(0, 0), (0, radius), (-20, radius), (-26, 18), (-40, 18), (-40, 0)]), part).Compare(part, Turning, 0.05);
        var (off, at, surface, other) = expected == TurnedMatch.TooDeep ? (result.Deepest, result.DeepestAt, result.TooDeep, result.Left)
            : (result.Most, result.MostAt, result.Left, result.TooDeep);
        Assert.Equal(0.1, off, 0.01);
        Assert.InRange(at!.Value.Z, -21, 0.01);
        Assert.InRange(surface, 2 * Math.PI * 15 * 20 - 10, 2 * Math.PI * 15 * 20 + 2 * Math.PI * 16 * 3.5); // and the first half of the cone
        Assert.Equal(0, other);
    }

    [Fact]
    public void A_shoulder_in_the_wrong_place_is_found_along_z()
    {
        var part = Cut(Shaft.Replace("Z-40.", "Z-39.5"));
        var result = TurnedReference.Of(Turned([.. Outline.SkipLast(2), (-40, 18), (-40, 20), (-50, 20), (-50, 0)]), part).Compare(part, Turning, 0.05);
        Assert.Equal(0.5, result.Most, 0.05);
        Assert.InRange(result.MostAt!.Value.Z, -40.1, -39.4);
    }

    [Fact]
    public void A_groove_that_is_missing_shows_its_whole_depth()
    {
        var part = Cut(Shaft);
        var result = TurnedReference.Of(Turned([(0, 0), (0, 15), (-10, 15), (-10, 12), (-12, 12), (-12, 15), .. Outline.Skip(2)]), part).Compare(part, Turning, 0.05);
        Assert.Equal(3, result.Most, 0.05);
        Assert.InRange(result.MostAt!.Value.Z, -12.1, -9.9);
        Assert.Equal(0, result.TooDeep);
        Assert.Equal(2 * Math.PI * 15 * 2, result.Left, 15.0);
    }

    [Fact]
    public void A_bore_is_compared_like_the_outside()
    {
        var bar = Bar with { Bore = 20 };
        const string bore = "(T0202 CCMT060200 A16R-SCLCR06)\nT0202\nG97 S1000 M3\nG0 X24. Z3.\nG1 Z-30. F0.1\nX19.\nG0 Z3.\n";
        var part = Cut(bore, bar);
        StlMesh Model(double radius) => Turned([(1, radius), (1, 20), (-60, 20), (-60, 10), (-30, 10), (-30, radius), (1, radius)]);
        var same = TurnedReference.Of(Model(12), part).Compare(part, Turning, 0.02);
        Assert.Equal((0, 0), (same.TooDeep, same.Left));
        var small = TurnedReference.Of(Model(12.2), part).Compare(part, Turning, 0.05);
        Assert.Equal(0.2, small.Most, 0.01);
        Assert.Equal(0, small.TooDeep);
    }

    [Fact]
    public void Of_a_part_that_is_not_round_the_largest_circle_counts()
    {
        var part = Cut(Shaft);
        // A flat over a sixth of the turn, milled after the turning.
        var model = TurnedReference.Of(Turned(Outline, 48, side => side < 8 ? 13 : 100), part);
        Assert.False(model.IsRound);
        var result = model.Compare(part, Turning, 0.02);
        Assert.Equal((0, 0), (result.TooDeep, result.Left));
    }

    [Fact]
    public void Two_programs_are_compared_with_their_threads()
    {
        const string thread = "\nT0404 (T0404 THREAD 60DEG)\nG97 S500 M3\nG0 X32. Z3.\nG92 X29.4 Z-15. F1.5\nX28.6\nX28.16\nG0 X50. Z50.\n";
        var (plain, threaded) = (Cut(Shaft), Cut(Shaft + thread));
        var result = TurnedReference.Of(plain, Turning).Compare(threaded, Turning, 0.05);
        Assert.True(result.TooDeep > 0);
        Assert.Equal(0.92, result.Deepest, 0.05);
        Assert.Equal(0, TurnedReference.Of(plain, Turning).Compare(plain, Turning, 0).TooDeep);

        // A model has a cylinder there: the thread is left out.
        var path = Interpreter.Run(Shaft + thread, new InterpreterOptions { Dialect = Dialect.FanucLathe });
        var model = TurnedReference.Of(Turned(Outline), threaded).Compare(threaded, Turning, 0.05, by => by >= 0 && path.Moves[by].Turning is { IsThread: true });
        Assert.Equal((0, 0), (model.TooDeep, model.Left));
        Assert.Contains(model.Faces, f => f.Match == TurnedMatch.None && f.Face.From.Z > -10);
    }

    [Fact]
    public void A_model_beside_the_bar_is_not_there()
    {
        var part = Cut(Shaft);
        Assert.False(TurnedReference.Of(Turned([(500, 0), (500, 15), (450, 15), (450, 0)]), part).IsThere);
    }
}
