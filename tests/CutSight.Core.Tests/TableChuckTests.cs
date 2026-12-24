using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Setup;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>The chuck of a rotary table: it lies along X, turns with the bar, and no tool may run into it at any angle. The geometry is invented.</summary>
public class TableChuckTests
{
    private const string Head = "G21\nG17 G40 G80 G90 G94\n(CUTSIGHT STOCK D40 X-100 X0)\n(CUTSIGHT T1 D10 FL20 SO30 HOLDER D40 L50)\nT1 M6\nG0 G54 X10. Y0 A0. S1000 M3\nG43 H1 Z60.\n";
    private static readonly StockBox Bar = StockBox.Lying(0, 0, 40, -100, 0);
    private static readonly Chuck Held = new(125, -80, 30, 90) { AlongX = true };

    private static Toolpath Run(string program, Dialect? dialect = null) => Interpreter.Run(Head + program + "\nM30\n", new InterpreterOptions { Dialect = dialect ?? Dialect.Haas });

    private static SimpleFixture With(Chuck chuck) => SimpleFixture.None with { Chuck = chuck };

    private static FixtureRun Check(Toolpath path, Chuck? chuck = null) => FixtureCheck.Run(path, With(chuck ?? Held), Bar);

    [Theory]
    [InlineData("CHUCK D160 X-70")]
    [InlineData("CHUCK D160 X-70 L30")]
    [InlineData("CHUCK D160 X-70 L30 J110")]
    [InlineData("CHUCK D160 X70 L30 J110 RIGHT")]
    [InlineData("CHUCK D163.5 X-70 L28 J96 W72.5")]
    [InlineData("CHUCK D163.5 X70 L28 J96 W72.5 RIGHT")]
    public void The_comment_says_what_it_reads(string text)
    {
        var path = Run($"(CUTSIGHT {text})");
        var chuck = path.Settings!.Fixture.Chuck!;
        Assert.True(chuck.AlongX);
        Assert.Equal(text.EndsWith("RIGHT", StringComparison.Ordinal), chuck.AtRight);
        Assert.Equal(text, Assert.Single(SettingsComments.For(path.Settings.Fixture, false)).Text);
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Error);
        Assert.Contains("X", With(chuck).Describe(false).Single().English, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CHUCK D160 Z-70")] // of a lathe
    [InlineData("CHUCK X-70")]
    [InlineData("CHUCK D160 X-70 J110")]
    [InlineData("CHUCK D160 X-70 W0")]
    [InlineData("CHUCK D160 X-70 LEFT")]
    [InlineData("TAILSTOCK D60 X0 L35")]
    public void What_it_cannot_read_is_said(string text)
    {
        var path = Run($"(CUTSIGHT {text})");
        Assert.Null(path.Settings!.Fixture.Chuck);
        Assert.Contains(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("CUTSIGHT", StringComparison.Ordinal));
    }

    [Fact]
    public void A_lathe_reads_its_own_as_before()
    {
        var path = Interpreter.Run("G21\n(CUTSIGHT STOCK D50 Z-100 Z0)\n(CUTSIGHT CHUCK D160 Z-70 L30 J110)\n(T0101 CNMG120408)\nT0101\nG96 S200 M3\nG0 X60. Z2.\nG1 X40. F0.2\nM30\n",
            new InterpreterOptions { Dialect = Dialect.HaasLathe });
        Assert.Equal(new Chuck(160, -70, 30, 110), path.Settings!.Fixture.Chuck);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(37)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void The_holder_runs_into_the_jaws_at_any_angle(int a)
    {
        // The holder, Ø40, ends 30 over the tip: at Z10 its lower end is 5 under the top of the jaws, and its edge 5 past their end.
        var run = Check(Run($"G0 A{a}.\nG0 X-65.\nG1 Z10. F200\nG0 Z60."));
        var hit = run.Hits.First(h => h.Part == ToolPart.Holder && h.Depth > 4.9);
        Assert.True(hit.Chuck);
        Assert.Equal(5, hit.Depth, 2);
        Assert.NotEmpty(run.Struck);
        Assert.Contains(run.Contacts, c => c.Part == ToolPart.Holder);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(200)]
    public void Beside_the_jaws_it_is_clear_from_every_side(int a)
    {
        // The edge of the holder is 5 before the jaws. Seen only from above, the chuck would stand in the way of a tool that comes from below.
        var path = Run($"G0 A{a}.\nG0 X-55.\nG1 Z10. F200\nG0 Z60.");
        Assert.Empty(Check(path).Hits);
        var pass = Assert.Single(FixtureClearance.Find(path, With(Held), Bar));
        Assert.Equal(5, pass.Distance, 2);
        Assert.Equal(ToolPart.Holder, pass.Part);
    }

    [Fact]
    public void Turning_all_the_way_is_as_far_from_the_jaws_as_standing()
    {
        var path = Run("G0 X-55.\nG1 Z10. F200\nG1 A720. F600.\nG0 Z60.");
        Assert.Empty(Check(path).Hits);
        Assert.Equal(5, Assert.Single(FixtureClearance.Find(path, With(Held), Bar)).Distance, 2);
        var into = Check(Run("G0 X-65.\nG0 Z20.\nG1 X-66. Z10. A360. F600.\nG0 Z60."));
        Assert.Contains(into.Hits, h => h.Part == ToolPart.Holder);
        Assert.Equal(into.Hits.Count, into.Hits.DistinctBy(h => h.Line).Count()); // one for a line, though it is cut in many pieces
    }

    [Fact]
    public void One_at_the_right_is_the_same_the_other_way_round()
    {
        var right = Held with { Face = -20, AtRight = true };
        Assert.Contains(Check(Run("G0 X-35.\nG1 Z10. F200\nG0 Z60."), right).Hits, h => h.Part == ToolPart.Holder && Math.Abs(h.Depth - 5) < 0.01);
        Assert.DoesNotContain(Check(Run("G0 X-45. Z60.\nG1 Z10. F200\nG0 Z60."), right).Hits, h => h.Line > 7);
        Assert.Equal(20, TableChuck.Hold(right, Bar), 9);
        Assert.Equal(80, TableChuck.StandsOut(right, Bar), 9);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void It_is_drawn_about_the_axis_of_the_table_and_looks_outwards(bool atRight)
    {
        var chuck = Held with { AtRight = atRight };
        var mesh = With(chuck).Mesh(Bar, null, new RotaryTable(5, -30))!;
        Assert.Equal(5, (mesh.Bounds.Min.Y + mesh.Bounds.Max.Y) / 2, 6);
        Assert.Equal(-30, (mesh.Bounds.Min.Z + mesh.Bounds.Max.Z) / 2, 6);
        Assert.Equal(-80, atRight ? mesh.Bounds.Min.X : mesh.Bounds.Max.X, 6);
        // The volume by its surface is that of the body and of three jaws: positive when every triangle looks out of the material.
        double volume = mesh.Triangles.Sum(t => (t.A.X * (t.B.Y * t.C.Z - t.B.Z * t.C.Y) + t.A.Y * (t.B.Z * t.C.X - t.B.X * t.C.Z) + t.A.Z * (t.B.X * t.C.Y - t.B.Y * t.C.X)) / 6);
        double body = Math.PI * (62.5 * 62.5 - 20 * 20) * 60, jaws = Math.PI * (45 * 45 - 20 * 20) * 30 * 3 * 28 / 360;
        Assert.InRange(volume, 0.98 * (body + jaws), body + jaws);
    }

    [Fact]
    public void A_clamp_and_a_chuck_are_both_checked()
    {
        var fixture = With(Held) with { Clamps = [new StockBox(new Vec3(-30, -60, -20), new Vec3(-10, -40, 30))] };
        var path = Run("G0 X-20. Y-50.\nG1 Z10. F200\nG0 Z60.\nG0 X-65. Y0\nG1 Z10.\nG0 Z60.");
        var run = FixtureCheck.Run(path, fixture, Bar);
        Assert.Equal([false, true], run.Hits.Where(h => h.Depth > 4).Select(h => h.Chuck).Distinct());
        var mesh = fixture.Mesh(Bar)!;
        Assert.Equal(2, run.Struck.Select(t => mesh.Pieces[t]).Distinct().Count());
    }

    [Fact]
    public void Random_tools_against_points_of_the_chuck()
    {
        var random = new Random(20261224);
        double Number(double from, double to) => Math.Round(from + random.NextDouble() * (to - from), 1);
        int struck = 0;
        for (int n = 0; n < 60; n++)
        {
            double body = Number(80, 200), over = Number(50, body), jaws = Number(10, 40), face = Number(-90, -60);
            double d = Number(4, 20), flute = Number(8, 25), stick = flute + Number(1, 25), holder = d + Number(5, 40), a = Number(-180, 180), x = Number(-100, 0), y = Number(-60, 60), z = Number(-10, 70);
            string text = FormattableString.Invariant($"(CUTSIGHT T1 D{d} FL{flute} SO{stick} HOLDER D{holder} L60)\nT1 M6\nG0 X{x} Y{y} A{a}\nG43 H1 Z{z}\n");
            var path = Interpreter.Run("G21 G90 G17\n(CUTSIGHT STOCK D40 X-100 X0)\n" + text + "M30\n", new InterpreterOptions { Dialect = Dialect.Haas });
            var last = path.Moves[^1] with { Index = 0 };
            var tool = path.ToolFor(last);
            var chuck = new Chuck(body, face, jaws, over) { AlongX = true };
            // The table as the control has it: the tool upright over Y Z, whatever the angle.
            double nearest = double.PositiveInfinity;
            bool inside = false;
            for (int k = 0; k < 40; k++)
            {
                for (int i = 0; i <= 24; i++)
                {
                    double from = k < 20 ? face - jaws * (k + 0.5) / 20 : face - jaws - 60 * (k - 20) / 19.0, radius = (k < 20 ? over : body) / 2;
                    foreach (double part in new[] { 0.2, 0.4, 0.6, 0.8, 0.9, 1 })
                    {
                        double angle = Math.PI * i / 24, py = radius * part * Math.Cos(angle), pz = radius * part * Math.Sin(angle), up = pz - z, out_ = Math.Sqrt((from - x) * (from - x) + (py - y) * (py - y));
                        foreach (var (r, z0, z1) in new[] { (d / 2, 0, flute), (tool.EffectiveShankDiameter / 2, flute, stick), (holder / 2, stick, stick + 60) })
                        {
                            double away = Math.Sqrt(Math.Pow(Math.Max(0, out_ - r), 2) + Math.Pow(Math.Max(0, Math.Max(z0 - up, up - z1)), 2));
                            nearest = Math.Min(nearest, away);
                            inside |= away <= 0 && up > z0 + 0.1 && up < z1 - 0.1 && out_ < r - 0.1;
                        }
                    }
                }
            }
            var alone = Interpreter.Run("G21 G90 G17\n(CUTSIGHT STOCK D40 X-100 X0)\n" + text + "M30\n", new InterpreterOptions { Dialect = Dialect.Haas, InitialPosition = new Vec3(x, y, z) });
            var hits = TableChuck.Run(alone, chuck, Bar).Hits;
            double pass = Assert.Single(FixtureClearance.Find(alone, With(chuck), Bar)).Distance;
            if (inside)
            {
                struck++;
                Assert.True(hits.Count > 0, $"{n}: a point of the chuck is in the tool");
                Assert.InRange(pass, 0, 0.01);
            }
            else if (nearest > 5)
            {
                Assert.Empty(hits);
                Assert.InRange(pass, nearest - 5, nearest + 0.01); // the points stand up to some mm apart
            }
        }
        Assert.InRange(struck, 10, 50);
    }

    [Fact]
    public void To_begin_with_it_holds_the_end_that_the_cuts_leave_free()
    {
        var left = SetupDraft.NewTableChuck(Bar, Run("G0 X-60.\nG1 Z15. F200\nG1 X10.\nG0 Z60."));
        Assert.Equal((false, -70.0, 125.0), (left.AtRight, left.Face, left.Diameter));
        var right = SetupDraft.NewTableChuck(Bar, Run("G0 X-60.\nG1 Z15. F200\nG1 X-110.\nG0 Z60."));
        Assert.Equal((true, -30.0), (right.AtRight, right.Face));
        // Little room: only as much as is free, or the tools would run into the jaws at once.
        Assert.Equal(-85, SetupDraft.NewTableChuck(Bar, Run("G0 X-78.\nG1 Z15. F200\nG1 X10.\nG0 Z60.")).Face);
    }

    [Fact]
    public void One_that_was_measured_gives_its_sizes_to_the_next_program()
    {
        var measured = new Chuck(163.5, 40, 28, 96) { AlongX = true, AtRight = true, Body = 72.5 };
        var next = SetupDraft.NewTableChuck(Bar, Run("G0 X-60.\nG1 Z15. F200\nG1 X10.\nG0 Z60."), measured);
        Assert.Equal(new Chuck(163.5, -70, 28, 100) { AlongX = true, Body = 72.5 }, next);
        var bounds = With(next).Mesh(Bar)!.Bounds;
        Assert.Equal((-170.5, -70.0, 163.5), (Math.Round(bounds.Min.X, 6), Math.Round(bounds.Max.X, 6), Math.Round(bounds.Max.Z - bounds.Min.Z, 6)));
    }

    [Fact]
    public void It_goes_with_the_end_of_the_bar()
    {
        var draft = new SetupDraft(StockSource.Round, Bar).HeldBy(Held);
        Assert.Equal(-100, draft.WithStock(StockSource.Round, StockBox.Lying(0, 0, 40, -120, 0)).Chuck!.Face);
        Assert.Equal(-80, draft.WithStock(StockSource.Round, StockBox.Lying(0, 0, 40, -100, 5)).Chuck!.Face);
        Assert.Null(draft.Held(null).Chuck);
    }

    [Fact]
    public void The_page_says_what_runs_into_it_and_pulls_the_bar_out()
    {
        var path = Run("G0 X-65. A90.\nG1 Z10. F200\nG0 Z60.");
        var draft = new SetupDraft(StockSource.Round, Bar).HeldBy(Held);
        var review = SetupReview.Find(path, draft, false);
        var note = Assert.Single(review.FixtureNotes, n => n.State == NoteState.Error);
        Assert.Contains("runs into the chuck", note.Text.English, StringComparison.Ordinal);
        Assert.NotEmpty(review.Struck);
        var repaired = note.Repair!.Find(default)!;
        Assert.InRange(repaired.Chuck!.Face, -92, -87);
        Assert.Equal(20, TableChuck.Hold(repaired.Chuck, repaired.Stock!), 6);
        Assert.Equal(StockShape.Bar, repaired.Stock!.Shape);
        var after = SetupReview.Find(path, repaired, false);
        Assert.DoesNotContain(after.FixtureNotes, n => n.State is NoteState.Error or NoteState.Warning);
        Assert.Contains(after.FixtureNotes, n => n.Text.English == "The jaws hold 20 mm of the bar");
        Assert.Contains(SetupReview.Find(path, draft with { Chuck = Held with { Face = -110 } }, false).FixtureNotes, n => n.Text.English == "The jaws do not reach the bar");
    }

    [Fact]
    public void Its_place_goes_with_the_zero_and_with_the_units()
    {
        string program = Head + "(CUTSIGHT CHUCK D125 X-80 L30 J90 RIGHT)\nG0 X-50.\nG1 Z15. F200\nG0 Z60.\nM30\n";
        var options = new InterpreterOptions { Dialect = Dialect.Haas };
        Assert.Contains("CHUCK D125 X-70 L30 J90 RIGHT", string.Join('\n', OriginShift.Run(program, new Vec3(10, 0, 0), options).Lines.Values), StringComparison.Ordinal);
        Assert.Contains("CHUCK D4.9213 X-3.1496 L1.1811 J3.5433 RIGHT", string.Join('\n', UnitForm.ToInch(program, options).Lines.Values), StringComparison.Ordinal);
    }
}
