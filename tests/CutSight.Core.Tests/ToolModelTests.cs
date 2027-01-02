using CutSight.Core.Geometry;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;
using Xunit;

namespace CutSight.Core.Tests;

/// <summary>Tools made of a model: its axis, its tip, its outline, its flutes and its holder. The models are made here, with invented sizes.</summary>
public class ToolModelTests
{
    private static readonly Func<Vec3, Vec3> Upright = p => p;

    /// <summary>A tool with this outline (radius, height), round but for gullets up to a height, put somewhere.</summary>
    private static StlMesh Model(Func<Vec3, Vec3> place, double flutes, params (double R, double Z)[][] bodies)
    {
        const int around = 96;
        var triangles = new List<(Vec3, Vec3, Vec3)>();
        var pieces = new List<int>();
        for (int body = 0; body < bodies.Length; body++)
        {
            var outline = bodies[body];
            for (int k = 1; k < outline.Length; k++)
            {
                var (low, high) = (outline[k - 1], outline[k]);
                // Teeth stand where the outline is, the gullets between them are deeper.
                bool cut = low.Z < flutes - 1e-6 && high.Z <= flutes + 1e-6;
                for (int i = 0; i < around; i++)
                {
                    Vec3 a = At(low, i, cut), b = At(low, i + 1, cut), c = At(high, i + 1, cut), d = At(high, i, cut);
                    Add(a, b, c, body);
                    Add(a, c, d, body);
                }
            }
        }
        return new StlMesh(triangles, [.. pieces]);

        Vec3 At((double R, double Z) p, int i, bool cut)
        {
            double angle = 2 * Math.PI * (i % around) / around, r = p.R * (cut && i % 24 is > 6 and < 18 ? 0.7 : 1);
            return place(new Vec3(r * Math.Cos(angle), r * Math.Sin(angle), p.Z));
        }

        void Add(Vec3 a, Vec3 b, Vec3 c, int body)
        {
            if (Vec3.Distance(a, b) < 1e-9 || Vec3.Distance(b, c) < 1e-9 || Vec3.Distance(a, c) < 1e-9)
                return;
            triangles.Add((a, b, c));
            pieces.Add(body);
        }
    }

    private static readonly (double, double)[] TSlot = [(0, 0), (12.5, 0), (12.5, 8), (6, 8), (6, 28), (8, 30), (8, 80), (0, 80)];

    private static Vec3 Leaning(Vec3 p)
    {
        var (s, c) = Math.SinCos(0.7);
        var (t, d) = Math.SinCos(-0.4);
        var q = new Vec3(p.X, p.Y * c - p.Z * s, p.Y * s + p.Z * c);
        return new Vec3(q.X * d + q.Z * t + 31, q.Y - 12, q.Z * d - q.X * t + 5);
    }

    private static void Same(string expected, ToolForm form)
    {
        var steps = ToolForm.Parse(expected)!.Steps;
        Assert.True(steps.Count == form.Steps.Count && steps.Zip(form.Steps).All(p => Math.Abs(p.First.Diameter - p.Second.Diameter) < 0.011 && Math.Abs(p.First.UpperDiameter - p.Second.UpperDiameter) < 0.011
            && Math.Abs(p.First.Length - p.Second.Length) < 0.011 && Math.Abs(p.First.Radius - p.Second.Radius) < 0.05), $"{form} instead of {expected}");
    }

    public static TheoryData<string> Places => ["upright", "along X", "downwards", "leaning"];

    [Theory]
    [MemberData(nameof(Places))]
    public void A_tool_is_read_wherever_it_lies(string where)
    {
        var model = ToolModel.Of(Model(where switch
        {
            "along X" => p => new Vec3(p.Z + 100, p.Y + 20, 7 - p.X),
            "downwards" => p => new Vec3(p.X - 3, -p.Y, 50 - p.Z),
            "leaning" => Leaning,
            _ => Upright,
        }, 8, TSlot));
        Assert.True(model.KnowsTip);
        var tool = model.Tool(false, out var notes);
        Assert.Empty(notes);
        Same("D25 L8 D12 L20 D12/16 L2 D16 L50", tool.Form!);
        Assert.Equal((25, 8, 80), (Math.Round(tool.Diameter, 2), Math.Round(tool.FluteLength, 2), Math.Round(tool.StickOut, 2)));
        Assert.Null(tool.HeldBy);
    }

    [Fact]
    public void Grooves_that_run_out_on_the_neck_do_not_cut_there()
    {
        var tool = ToolModel.Of(Model(Upright, 28, TSlot)).Tool(false, out var notes);
        Assert.Equal((25, 8), (Math.Round(tool.Diameter, 2), Math.Round(tool.FluteLength, 2)));
        Assert.Contains("goes on to 28 mm, over the neck", Assert.Single(notes).English, StringComparison.Ordinal);
    }

    [Fact]
    public void A_large_ball_is_as_wide_as_it_is_drawn()
    {
        // 36 on a neck of 15, with grooves up to the shank of 25.
        var ball = Enumerable.Range(0, 200).Select(k => k * Math.PI / 220).Select(a => (18 * Math.Sin(a), 18 - 18 * Math.Cos(a))).TakeWhile(p => p.Item2 <= 34.3).ToList();
        double neck = 18 + Math.Sqrt(18 * 18 - 7.5 * 7.5);
        var tool = ToolModel.Of(Model(Leaning, neck + 11, [.. ball, (7.5, neck), (7.5, neck + 3), (12.5, neck + 11), (12.5, 95), (0, 95)])).Tool(false, out _);
        Assert.Equal(36, tool.Diameter);
        Assert.Equal(neck, tool.FluteLength, 0.02);
        Same("D0/15 L34.363 R18 D15 L3 D15/25 L8 D25 L49.637", tool.Form!);
    }

    [Theory]
    [InlineData(18)]
    [InlineData(24)]
    [InlineData(36)]
    [InlineData(60)]
    [InlineData(120)]
    public void A_coarse_model_turns_too(int around)
    {
        // As CAD writes an STL with its usual settings: flat pieces, two long triangles each.
        foreach (var outline in new (double R, double Z)[][] { [(0, 0), (25, 0), (25, 50), (0, 50)], [(0, 0), (5, 0), (5, 70), (0, 70)], TSlot, [(0, 0), (6, 6), (6, 20), (10, 25), (10, 60), (0, 60)] })
        {
            var triangles = new List<(Vec3, Vec3, Vec3)>();
            for (int k = 1; k < outline.Length; k++)
            {
                for (int i = 0; i < around; i++)
                {
                    var (a, b, c, d) = (At(outline[k - 1], i), At(outline[k - 1], i + 1), At(outline[k], i + 1), At(outline[k], i));
                    if (outline[k - 1].R > 0) triangles.Add((a, b, c));
                    if (outline[k].R > 0) triangles.Add((a, c, d));
                }
            }
            var tool = ToolModel.Of(new StlMesh(triangles)).Tool(false, out _);
            Assert.Equal(2 * outline.Max(p => p.R), tool.Form!.Steps.Max(s => Math.Max(s.Diameter, s.UpperDiameter)), 0.01);
            Assert.Equal(outline[^1].Z, tool.Form.Length, 0.01);

            Vec3 At((double R, double Z) p, int i)
            {
                var (sin, cos) = Math.SinCos(2 * Math.PI * i / around);
                return Leaning(new Vec3(p.R * cos, p.R * sin, p.Z));
            }
        }
    }

    [Fact]
    public void Turned_over_it_has_its_tip_at_the_other_end()
    {
        var tool = ToolModel.Of(Model(Upright, 8, TSlot)).Tool(true, out _);
        Same("D16 L50 D16/12 L2 D12 L20 D25 L8", tool.Form!);
    }

    [Fact]
    public void A_second_body_round_the_shank_is_the_holder()
    {
        var mesh = Model(Leaning, 8, TSlot, [(8, 60), (16, 60), (16, 100), (25, 110), (25, 130), (0, 130)]);
        var tool = ToolModel.Of(mesh).Tool(false, out _);
        Assert.Equal((8, 60), (Math.Round(tool.FluteLength, 2), Math.Round(tool.StickOut, 2)));
        Assert.Equal([32, 32, 50], tool.HeldBy!.Steps.Select(s => Math.Round(s.Diameter, 1)));
    }

    [Fact]
    public void A_holder_tells_the_tip_of_a_tool_without_flutes()
    {
        var mesh = Model(p => new Vec3(p.Z, p.X, p.Y), 0, [(0, 130), (4, 130), (4, 70), (0, 70)], [(4, 90), (16, 90), (16, 10), (20, 10), (20, 0), (0, 0)]);
        var model = ToolModel.Of(mesh);
        Assert.True(model is { KnowsTip: true, UpsideDown: true });
        Assert.Equal((40, 40), (Math.Round(model.Tool(false, out _).StickOut, 2), Math.Round(model.Tool(false, out _).HeldBy!.Length - 50, 2)));
    }

    [Fact]
    public void The_names_of_the_bodies_tell_what_cuts()
    {
        // All round, and its shank as thick as the cutter: only the names say where it cuts.
        var mesh = Model(p => new Vec3(p.X, p.Y, -p.Z), 0, [(0, 0), (5, 0), (5, 18), (0, 18)], [(0, 18), (5, 18), (5, 70), (0, 70)]);
        var model = ToolModel.Of(mesh, ["CUT", "NOCUT"]);
        Assert.True(model is { KnowsTip: true, UpsideDown: true });
        Assert.Equal(18, model.Tool(false, out _).FluteLength, 2);
    }

    [Fact]
    public void A_neck_in_the_body_that_cuts_does_not_cut()
    {
        // The body with the name of the cutter has the neck and the beginning of the shank too.
        var mesh = Model(Upright, 0, [(0, 0), (12.5, 0), (12.5, 8), (6, 8), (6, 28), (8, 30), (8, 40), (0, 40)], [(0, 40), (8, 40), (8, 80), (0, 80)]);
        var tool = ToolModel.Of(mesh, ["CUT", "NOCUT"]).Tool(false, out var notes);
        Assert.Equal(8, tool.FluteLength, 2);
        Assert.Contains("goes on to 40 mm, over the neck", Assert.Single(notes).English, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(28)] // up to the neck
    [InlineData(45)] // and on the shank, which is as wide as the cutter
    public void Grooves_on_a_shank_as_wide_as_the_cutter_do_not_cut(double grooves)
    {
        var tool = ToolModel.Of(Model(Upright, grooves, [(0, 0), (8, 0), (8, 8), (5, 8), (5, 28), (8, 31), (8, 45), (8, 80), (0, 80)])).Tool(false, out _);
        Assert.Equal((16, 8), (Math.Round(tool.Diameter, 2), Math.Round(tool.FluteLength, 2)));
    }

    [Fact]
    public void Two_cutters_on_one_neck_both_cut()
    {
        var tool = ToolModel.Of(Model(Upright, 20, [(0, 0), (10, 0), (10, 6), (5, 6), (5, 14), (8, 14), (8, 20), (5, 20), (5, 40), (6, 41), (6, 80), (0, 80)])).Tool(false, out var notes);
        Assert.Equal((20, 20), (Math.Round(tool.Diameter, 2), Math.Round(tool.FluteLength, 2)));
        Assert.Empty(notes);
    }

    [Fact]
    public void A_step_drill_cuts_with_all_its_steps()
    {
        var tool = ToolModel.Of(Model(Upright, 50, [(0, 0), (4, 2), (4, 20), (6, 22), (6, 50), (6, 80), (0, 80)])).Tool(false, out var notes);
        Assert.Equal(50, tool.FluteLength, 0.5);
        Assert.Empty(notes);
    }

    [Fact]
    public void Without_flutes_it_says_what_it_assumes()
    {
        // A ball of 10 on a neck of 6.
        var ball = Enumerable.Range(0, 73).Select(k => k * Math.PI / 90).Select(a => (5 * Math.Sin(a), 5 - 5 * Math.Cos(a))).TakeWhile(p => p.Item2 <= 9).ToList();
        var tool = ToolModel.Of(Model(Upright, 0, [.. ball, (3, 9), (3, 30), (0, 30)])).Tool(false, out var notes);
        Assert.Equal(2, notes.Count);
        Assert.Equal(ToolShape.Form, tool.Shape);
        Assert.Equal(10, tool.Diameter); // not 9.999
        Assert.Equal(9, tool.FluteLength, 0.02);
        Same("D0/6 L9 R5 D6 L21", tool.Form!);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    public void A_block_is_no_tool(int sides)
    {
        var triangles = new List<(Vec3, Vec3, Vec3)>();
        Vec3 P(int k, double z) => new(20 * Math.Cos(2 * Math.PI * k / sides), 20 * Math.Sin(2 * Math.PI * k / sides), z);
        for (int k = 0; k < sides; k++)
        {
            triangles.Add((P(k, 0), P(k + 1, 0), P(k + 1, 90)));
            triangles.Add((P(k, 0), P(k + 1, 90), P(k, 90)));
            triangles.Add((new(0, 0, 0), P(k + 1, 0), P(k, 0)));
            triangles.Add((new(0, 0, 90), P(k, 90), P(k + 1, 90)));
        }
        Assert.Contains("not a tool that turns", Assert.Throws<ToolModelException>(() => ToolModel.Of(new StlMesh(triangles))).Message, StringComparison.Ordinal);
    }
}
