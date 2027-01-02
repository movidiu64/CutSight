using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CutSight.Core.Export;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Core.Tests;

/// <summary>A face that goes all the way round is written cut open along a seam: else CAD adds the seam by itself and tells that the part had to be repaired.</summary>
public partial class StepSeamTests
{
    private const string Ring = "G1 Z-7 F200\nX17.3\nG3 X17.3 Y14.2 I-2 J0\nG1 X15.3";

    private static Dictionary<string, string> Step(int cells, string tool, string moves)
    {
        var path = Interpreter.Run($"(CUTSIGHT STOCK X0 Y0 Z-20 X30 Y30 Z0)\n(CUTSIGHT T1 {tool} FL40 SO50)\nG21 G90 G17\nT1 M6\nS2000 M3\nG0 X15.3 Y14.2\nG0 Z2\n{moves}\nG0 Z30\nM30");
        var file = new MemoryStream();
        StockExport.Write(file, StockFormat.Step, StockProbe.ForAll(path, MaterialSimulation.RunAll(path, path.Settings!.Stock!, cells).Result), "Part", null, default);
        return Entity().Matches(Encoding.ASCII.GetString(file.ToArray())).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
    }

    private static List<string> Of(Dictionary<string, string> step, string entity) => [.. Number().Matches(entity).Select(m => step[m.Groups[1].Value])];

    [Theory]
    [InlineData("DRILL D8", "G1 Z-26 F100", 1)] // all the way through: the wall
    [InlineData("DRILL D8", "G1 Z-12 F100", 2)] // and the cone to its point
    [InlineData("BALL D6", "G1 Z-7 F100", 2)] // and half a ball to its pole
    [InlineData("D10 R2", Ring, 2)] // the round at the foot of the wall
    [InlineData("BALL D6", Ring, 2)] // the line at its inner side is no circle
    public void A_face_that_goes_all_the_way_round_has_a_seam(string tool, string moves, int seams)
    {
        var step = Step(400, tool, moves);
        int found = 0;
        foreach (string face in step.Values.Where(e => e.StartsWith("ADVANCED_FACE", StringComparison.Ordinal)))
        {
            var parts = Of(step, face);
            if (parts[^1].StartsWith("PLANE", StringComparison.Ordinal))
                continue;
            var bound = Assert.Single(parts[..^1]);
            var line = Of(step, Assert.Single(Of(step, bound)));
            var edges = line.Select(e => Number().Match(e).Groups[1].Value).ToList();
            found += edges.Count - edges.Distinct().Count();

            // One after the other, each from where the last one ended.
            var ends = line.Select(e =>
            {
                var corners = Number().Matches(step[Number().Match(e).Groups[1].Value]).Select(m => m.Groups[1].Value).ToList();
                return e.Contains(".T.") ? (From: corners[0], To: corners[1]) : (From: corners[1], To: corners[0]);
            }).ToList();
            for (int k = 0; k < ends.Count; k++)
                Assert.Equal(ends[k].To, ends[(k + 1) % ends.Count].From);
        }
        Assert.Equal(seams, found);
    }

    /// <summary>Floor and round are one plane there over a good way, so a place on that line is easily found far beside it.</summary>
    [Theory]
    [InlineData(400)]
    [InlineData(900)]
    public void The_round_at_the_foot_of_a_round_pocket_meets_the_floor_in_a_circle(int cells) =>
        Assert.DoesNotContain(Step(cells, "D10 R2", "G1 Z-10.217 F200\nX17.762\nG3 X17.762 Y14.2 I-2.462 J0\nG1 X15.3").Values, e => e.StartsWith("B_SPLINE", StringComparison.Ordinal));

    /// <summary>
    /// A round larger than the circle it goes along is turned from the axis to the axis. SolidCraft asks for ends that are on it to 1e-12 mm: a
    /// surface that only almost closes there cannot be worked on.
    /// </summary>
    [Fact]
    public void A_round_up_to_the_axis_ends_exactly_on_it()
    {
        var step = Step(400, "BALL D6", Ring);
        var surface = Of(step, Assert.Single(step.Values, e => e.StartsWith("SURFACE_OF_REVOLUTION", StringComparison.Ordinal)));
        var axis = Of(step, surface[1]);
        var (centre, along) = (Numbers(axis[0]), Numbers(axis[1]));
        var circle = Of(step, surface[0])[0];
        double radius = double.Parse(circle[(circle.LastIndexOf(',') + 1)..^1], CultureInfo.InvariantCulture);
        var place = Of(step, Of(step, circle)[0]).Select(Numbers).ToList();
        var (middle, square, first) = (place[0], place[1], place[2]);
        var second = Vec3.Cross(square, first);
        var ends = Parameter().Matches(surface[0]).Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(2, ends.Count);
        Assert.All(ends, t => Assert.InRange(Vec3.Cross(middle + (first * Math.Cos(t) + second * Math.Sin(t)) * radius - centre, along).Length, 0, 1e-12));
    }

    /// <summary>Each is found from its own points; the corner of a seam has to be on the seam of both faces.</summary>
    [Fact]
    public void The_round_faces_of_one_hole_have_the_same_axis()
    {
        var step = Step(400, "DRILL D8", "G1 Z-26 F100\nG0 Z30\n(CUTSIGHT T2 CHAMFER D16 A90 FL40 SO50)\nT2 M6\nS2000 M3\nG0 X15.3 Y14.2\nG0 Z2\nG1 Z-6 F100");
        var axes = step.Values.Where(e => e.StartsWith("CYLINDRICAL_SURFACE", StringComparison.Ordinal) || e.StartsWith("CONICAL_SURFACE", StringComparison.Ordinal))
            .Select(e => Numbers(Of(step, Of(step, e)[0])[0])).ToList();
        Assert.Equal(2, axes.Count);
        Assert.Equal((axes[0].X, axes[0].Y), (axes[1].X, axes[1].Y));
    }

    /// <summary>A point or a direction.</summary>
    private static Vec3 Numbers(string entity)
    {
        var n = entity[(entity.LastIndexOf('(') + 1)..].TrimEnd(')').Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToList();
        return new(n[0], n[1], n[2]);
    }

    [GeneratedRegex(@"PARAMETER_VALUE\((-?[\d.]+)\)")]
    private static partial Regex Parameter();

    [GeneratedRegex(@"#(\d+)=(.*);")]
    private static partial Regex Entity();

    [GeneratedRegex(@"#(\d+)")]
    private static partial Regex Number();
}
