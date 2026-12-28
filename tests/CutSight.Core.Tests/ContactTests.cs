using CutSight.Core.Analysis;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Where along a move the tool hits, for the red stretches of the path.</summary>
public class ContactTests
{
    private static Toolpath Program(params string[] lines) => Interpreter.Run(string.Join("\n", ["(T1 D10 FLAT)", "T1 M6", .. lines]));

    private static StockBox Block(double x0, double y0, double z0, double x1, double y1, double z1) => new(new Vec3(x0, y0, z0), new Vec3(x1, y1, z1));

    [Fact]
    public void The_stretch_begins_and_ends_where_the_cutter_meets_the_clamp()
    {
        // A clamp X40..60 across a cut along X from 0 to 100: the R5 cutter is in it from X35 to X65.
        var fixture = new SimpleFixture(null, [Block(40, -10, -20, 60, 10, 10)]).Mesh(null)!;
        var tp = Program("G0 X0 Y0 Z50.", "Z-5.", "G1 X100. F500", "G0 Z50.");
        var contact = Assert.Single(FixtureCheck.Run(tp, fixture).Contacts);
        Assert.Equal(4, tp.Moves[contact.MoveIndex].Line);
        Assert.Equal(0.35, contact.From, 0.01);
        Assert.Equal(0.65, contact.To, 0.01);
        Assert.Equal(ToolPart.Cutter, contact.Part);
        Assert.False(contact.IfEachAxis);
    }

    [Fact]
    public void Only_the_clamps_that_are_hit_are_struck()
    {
        // Three clamps, the second and the third side by side with a wall in common; the cut goes through the first and the second.
        var fixture = new SimpleFixture(null, [Block(20, -10, -20, 30, 10, 10), Block(60, -10, -20, 70, 10, 10), Block(60, 10, -20, 70, 30, 10)]).Mesh(null)!;
        var tp = Program("G0 X0 Y0 Z50.", "Z-5.", "G1 X100. F500", "G0 Z50.");
        var run = FixtureCheck.Run(tp, fixture);
        Assert.Equal(2, run.Contacts.Count);
        Assert.Equal([0, 1], run.Struck.Select(t => fixture.Pieces[t]).Distinct().Order());
        Assert.Equal(fixture.Pieces.Count(p => p is 0 or 1), run.Struck.Count);
    }

    [Fact]
    public void The_bodies_of_an_stl_are_told_apart()
    {
        // The same triangles, as they come from a file: without saying which belong together.
        var known = new SimpleFixture(null, [Block(0, 0, 0, 10, 10, 10), Block(20, 0, 0, 30, 10, 10)]).Mesh(null)!;
        var read = new StlMesh(known.Triangles);
        Assert.Equal(2, read.Pieces.Distinct().Count());
        for (int t = 1; t < read.Pieces.Count; t++)
            Assert.Equal(known.Pieces[t] == known.Pieces[t - 1], read.Pieces[t] == read.Pieces[t - 1]);
    }

    [Fact]
    public void A_clear_program_has_no_contacts_and_strikes_nothing()
    {
        var fixture = new SimpleFixture(null, [Block(40, 50, -20, 60, 70, 10)]).Mesh(null)!;
        var tp = Program("G0 X0 Y0 Z50.", "Z-5.", "G1 X100. F500", "G0 Z50.");
        var run = FixtureCheck.Run(tp, fixture);
        Assert.Empty(run.Contacts);
        Assert.Empty(run.Struck);
        Assert.Empty(MaterialSimulation.Run(tp, Block(0, 50, -20, 100, 70, 0), 200).FindContacts());
    }

    [Fact]
    public void A_rapid_that_only_the_other_way_would_hit_has_that_way()
    {
        // X and Y each at its own speed: 45 degrees to X40 Y40, then along X; the clamp stands on the corner, off the straight line.
        var fixture = new SimpleFixture(null, [Block(35, 38, -20, 45, 48, 10)]).Mesh(null)!;
        var tp = Program("G0 X0 Y0 Z50.", "Z-5.", "X120. Y40.", "Z50.");
        var run = FixtureCheck.Run(tp, fixture);
        Assert.True(run.Hits.Single().IfEachAxis);
        Assert.NotEmpty(run.Contacts);
        Assert.All(run.Contacts, c => Assert.True(c.IfEachAxis));
        Assert.All(run.Contacts, c => Assert.All(c.Way!, p => Assert.InRange(p.X, 28, 51)));
        Assert.Empty(run.Struck);
    }

    [Fact]
    public void A_rapid_down_into_the_stock_is_marked_only_in_the_material()
    {
        // From Z50 to Z-10, the top of the stock at Z0: the last sixth.
        var tp = Program("G0 X50. Y50. Z50.", "Z-10.", "G1 X60. F500", "G0 Z50.");
        var run = MaterialSimulation.Run(tp, Block(0, 0, -20, 100, 100, 0), 200);
        var contact = Assert.Single(run.FindContacts());
        Assert.Equal(3, tp.Moves[contact.MoveIndex].Line);
        Assert.Equal(50.0 / 60, contact.From, 0.02);
        Assert.Equal(1, contact.To, 3);
        Assert.Equal(ToolPart.Cutter, contact.Part);
    }

    [Fact]
    public void The_holder_is_marked_from_where_it_reaches_the_edge()
    {
        // Stick-out 20, a holder of 40: 30 deep in the block the holder goes in too, from the edge at X0.
        var tp = Interpreter.Run(string.Join("\n", "(CUTSIGHT T1 D10 FL15 SO20 HOLDER D40 L50)", "T1 M6", "G0 X-50. Y50. Z50.", "Z-30.", "G1 X50. F500", "G0 Z50."));
        var contacts = MaterialSimulation.Run(tp, Block(0, 0, -40, 100, 100, 0), 200).FindContacts();
        var cut = contacts.Where(c => tp.Moves[c.MoveIndex].Line == 4).ToList();
        Assert.Contains(cut, c => c.Part == ToolPart.Holder && Math.Abs(c.From - 0.30) < 0.03 && c.To == 1); // R20 before the edge
    }

    [Fact]
    public void After_an_edit_the_contacts_before_it_stay()
    {
        string[] start = ["G0 X50. Y50. Z50.", "Z-10.", "G1 X60. F500", "G0 Z50."];
        var many = Enumerable.Range(0, 200).SelectMany(k => new[] { $"G0 X{k % 90 + 5}. Y20.", "G1 Z-1. F200", "G0 Z5." }).ToArray();
        var stock = Block(0, 0, -20, 100, 100, 0);
        var before = MaterialSimulation.Run(Program([.. start, .. many, "G1 X90. Y90. F500"]), stock, 200);
        var after = MaterialSimulation.Run(Program([.. start, .. many, "G0 X90. Y90. Z-5."]), stock, 200, previous: before);
        Assert.True(after.ReusedMoves > 0);
        Assert.Equal(before.FindContacts()[0], after.FindContacts()[0]);
        Assert.Equal(before.FindContacts().Count + 1, after.FindContacts().Count);
    }

    /// <summary>A tilted plane anywhere in the program takes away nothing of what is known of the upright moves, and what is not known is said.</summary>
    [Theory]
    [InlineData(0.2)]
    [InlineData(0.7)]
    [InlineData(1.6)]
    public void A_close_pass_is_told_in_a_program_that_also_tilts(double gap)
    {
        var fixture = new SimpleFixture(null, [Block(30, -6, -15, 42, 6, 4)]).Mesh(null)!;
        string upright = FormattableString.Invariant($"G0 X{25 - gap} Y-25. Z40.\nG0 Z0.\nG1 Y25. F100\nG0 Z70.\n");
        const string tilted = "G68.2 X0 Y0 Z0 I0 J25. K0\nG53.1\nG0 X-60. Y-60. Z70.\nG1 X-75. F100\nG0 Z90.\nG69\n";
        foreach (var (moves, line, leans) in new[] { (upright, 6, false), (upright + tilted, 6, true), (tilted + upright, 12, true) })
        {
            var tp = Interpreter.Run($"(CUTSIGHT CONTROL fanuc)\n(CUTSIGHT T1 D10 FL30 SO50)\nG21 G90 G17\nT1 M6\n{moves}M30", new InterpreterOptions { Dialect = Dialect.Fanuc });
            var hits = FixtureCheck.Check(tp, fixture);
            var pass = Assert.Single(FixtureClearance.Find(tp, fixture));
            Assert.Empty(hits);
            Assert.Equal(gap, pass.Distance, 0.006);
            Assert.Equal(line, pass.Line);
            var check = ProgramChecks.Find(tp, new CheckInput { FixtureChosen = true, FixtureHits = hits, FixturePasses = [pass] }).Single(c => c.Name.English.Contains("fixture"));
            Assert.Equal(gap < 1 ? CheckState.Warning : leans ? CheckState.Limited : CheckState.InOrder, check.State);
            Assert.Equal(leans, check.Note!.English.Contains("not how near it passes"));
        }
    }

    [Fact]
    public void A_pass_nearer_than_a_millimetre_is_a_warning()
    {
        // The clamp ends at Z10; the tool goes over it.
        var fixture = new SimpleFixture(null, [Block(40, -10, -20, 60, 10, 10)]).Mesh(null)!;
        Assert.Equal((1, CheckState.Warning), Over("10."));    // slides on it
        Assert.Equal((1, CheckState.Warning), Over("10.6"));
        Assert.Equal((0, CheckState.InOrder), Over("11.5"));
        Assert.Equal((0, CheckState.Error), Over("9."));       // that one is a hit already

        (int Tight, CheckState State) Over(string z)
        {
            var tp = Interpreter.Run($"(CUTSIGHT T1 D10 FL30 SO45)\nT1 M6\nG0 X0 Y0 Z50.\nZ{z}\nG1 X100. F500\nG0 Z50.");
            var hits = FixtureCheck.Check(tp, fixture);
            var passes = FixtureClearance.Find(tp, fixture);
            var check = ProgramChecks.Find(tp, new CheckInput { FixtureChosen = true, FixtureHits = hits, FixturePasses = passes })
                .Single(c => c.Name.English.Contains("fixture"));
            if (check.State == CheckState.Warning)
                Assert.Equal([4], check.Lines);
            return (FixtureClearance.TightPasses(passes, hits).Count, check.State);
        }
    }
}
