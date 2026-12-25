using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// The same crash, told another way: with the setup from a template or from the viewer in place of comments, in inches, under a work offset, with
/// models in place of blocks and clamps, or at the second spindle. What is told has to stay the same, line by line and as deep.
/// </summary>
public partial class RandomProgramTests
{
    private const int SameCrashes = 15;

    private sealed record ToldCrash(string Text, string Kind, double Depth);

    private static List<ToldCrash> ToldIn(string program, Toolpath path, StockBox stock, SimpleFixture fixture, StlMesh? shape = null)
    {
        var lines = program.Split('\n');
        var run = MaterialSimulation.Run(path, stock, Crash.Cells);
        return [.. run.Collisions.Concat(run.RapidCollisions).Select(c => (c.Line, Kind: c.Kind.ToString() + (c.IfEachAxis ? "?" : ""), c.Depth))
            .Concat(FixtureCheck.Run(path, fixture, stock, shape).Hits.Select(h => (h.Line, Kind: "Fixture" + (h.IfEachAxis ? "?" : ""), h.Depth)))
            .Select(h => new ToldCrash(lines[h.Line], h.Kind, h.Depth))];
    }

    /// <summary>A line of the program as it was written first can look otherwise in the second: only its number after the settings counts.</summary>
    private static void SameCrash(List<ToldCrash> first, List<ToldCrash> second, double close, string context, bool texts = true)
    {
        string All(List<ToldCrash> told) => string.Join("; ", told.Select(t => $"{t.Text}: {t.Kind} {t.Depth:0.###}"));
        bool same = first.Count == second.Count && first.Zip(second).All(p => (!texts || p.First.Text == p.Second.Text) && p.First.Kind == p.Second.Kind && Math.Abs(p.First.Depth - p.Second.Depth) <= close);
        Assert.True(same, $"{context}\nfirst: {All(first)}\nsecond: {All(second)}");
    }

    private static readonly Regex Setting = new(@"^(\(CUTSIGHT |; CUTSIGHT )");

    [Theory]
    [InlineData("fanuc", false)]
    [InlineData("haas", true)]
    [InlineData("linuxcnc", false)]
    [InlineData("klartext", false)]
    [InlineData("philips-432", false)]
    public void A_crash_does_not_depend_on_where_the_setup_comes_from(string control, bool table)
    {
        string name = control == "klartext" ? "heidenhain-iso" : control;
        var (dialect, machine) = ControlCatalog.All[name];
        int crashes = 0;
        for (int number = 100; number < 100 + SameCrashes; number++)
        {
            var made = new Crash(control, table, number);
            string program = made.Program;
            var path = Run(program, name);
            var (stock, fixture) = (path.Settings!.Stock!, path.Settings.Fixture);
            var told = ToldIn(program, path, stock, fixture);
            crashes += told.Count > 0 ? 1 : 0;
            string context = $"{control} {number}\n{program}";
            string bare = string.Join('\n', program.Split('\n').Where(l => !Setting.IsMatch(l)));

            // From a template, in either unit. In inches the sizes are rounded: what is only grazed can then fall on either side of a cell.
            bool grazed = !made.Kinds.SetEquals(made.Perhaps);
            foreach (bool inch in grazed ? [false] : new[] { false, true })
            {
                string template = SettingsComments.AsTemplate(SettingsComments.All(path.Settings, inch), inch)!;
                string named = SettingsComments.Comment("TEMPLATE Mine", dialect) + "\n" + bare;
                var from = Interpreter.Run(named, new InterpreterOptions { Dialect = dialect, Machine = machine, TemplateSource = _ => (template, "Mine") });
                Assert.Null(WrongMessage(from));
                SameCrash(told, ToldIn(named, from, from.Settings!.Stock!, from.Settings.Fixture), inch ? 0.06 : 1e-9, $"template, inch {inch}: {template}\n{context}");
            }

            // Set in the viewer, and kept there for this program.
            var set = Interpreter.Run(bare, new InterpreterOptions { Dialect = dialect, Machine = machine, Tools = path.Tools });
            Assert.Null(WrongMessage(set));
            SameCrash(told, ToldIn(bare, set, stock, fixture), 1e-9, "viewer: " + context);

            // Written into the program by the viewer.
            string written = SettingsComments.Set(bare, dialect, SettingsComments.InUse(set, new InterpreterOptions { Tools = path.Tools }, stock, fixture, null, null)).Apply(bare).ReplaceLineEndings("\n");
            var again = Run(written, name);
            SameCrash(told, ToldIn(written, again, again.Settings!.Stock!, again.Settings.Fixture), 1e-9, $"written: {written}\n{context}");
        }
        Assert.True(crashes > SameCrashes / 3, $"only {crashes} crashes");
    }

    [Theory]
    [InlineData("fanuc", false)]
    [InlineData("haas", true)]
    [InlineData("linuxcnc", false)]
    public void A_crash_is_the_same_in_inches(string control, bool table)
    {
        for (int number = 200; number < 200 + SameCrashes; number++)
        {
            var made = new Crash(control, table, number);
            if (!made.Kinds.SetEquals(made.Perhaps))
                continue; // only grazed: a thousandth decides
            string program = made.Program;
            var path = Run(program, control);
            var told = ToldIn(program, path, path.Settings!.Stock!, path.Settings.Fixture);
            string bare = string.Join('\n', program.Split('\n').Where(l => !Setting.IsMatch(l)));
            string inches = string.Join('\n', SettingsComments.All(path.Settings, true).Select(s => $"(CUTSIGHT {s.Text})")) + "\n"
                + Regex.Replace(bare.Replace("G21", "G20"), @"([XYZF])(-?[\d.]+)", m => m.Groups[1].Value + (double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) / 25.4).ToString("0.0#####", CultureInfo.InvariantCulture));
            var other = Run(inches, control);
            Assert.Null(WrongMessage(other));
            // The sizes are written to a ten-thousandth of an inch, so that the cells of the stock lie a little elsewhere.
            SameCrash([.. told.Where(t => t.Depth > 0.1)], [.. ToldIn(inches, other, other.Settings!.Stock!, other.Settings.Fixture).Where(t => t.Depth > 0.1)], 0.4, $"{program}\n\n{inches}", texts: false);
        }
    }

    [Theory]
    [InlineData("fanuc", "G55")]
    [InlineData("haas", "G154 P7")]
    [InlineData("linuxcnc", "G59")]
    public void A_crash_is_the_same_under_another_zero(string control, string zero)
    {
        for (int number = 300; number < 300 + SameCrashes; number++)
        {
            string program = new Crash(control, false, number).Program;
            var path = Run(program, control);
            var told = ToldIn(program, path, path.Settings!.Stock!, path.Settings.Fixture);
            // Whole cells of the stock and of the fixture, so that they lie the same.
            var shift = new Vec3(200, -100, 30);
            string moved = $"({SettingsComments.For(zero == "G55" ? 55 : zero == "G59" ? 59 : 1007, shift, false).Text.Insert(0, "CUTSIGHT ")})\n" + program.Replace("G21\n", $"G21\n{zero}\n");
            var other = Run(moved, control);
            Assert.True(WrongMessage(other) is null, WrongMessage(other) + "\n" + moved);
            Vec3 At(Vec3 p) => p + shift;
            var (stock, fixture) = (path.Settings.Stock!, path.Settings.Fixture);
            var movedStock = stock with { Min = At(stock.Min), Max = At(stock.Max) };
            var movedFixture = fixture with { Clamps = [.. fixture.Clamps.Select(c => c with { Min = At(c.Min), Max = At(c.Max) })] };
            SameCrash([.. told.Where(t => t.Depth > 0.1)], [.. ToldIn(moved, other, movedStock, movedFixture).Where(t => t.Depth > 0.1)], 0.4, moved);
        }
    }

    [Theory]
    [InlineData("fanuc")]
    [InlineData("linuxcnc")]
    public void A_crash_is_the_same_with_models_of_the_stock_and_the_clamps(string control)
    {
        for (int number = 400; number < 400 + SameCrashes; number++)
        {
            string program = new Crash(control, false, number).Program;
            var path = Run(program, control);
            var (stock, fixture) = (path.Settings!.Stock!, path.Settings.Fixture);
            var told = ToldIn(program, path, stock, fixture);
            var model = StockBox.FromMesh(new SimpleFixture(null, [stock]).Mesh(null)!);
            var clamps = fixture.Mesh(null)!;
            SameCrash([.. told.Where(t => t.Depth > 0.1)], [.. ToldIn(program, path, model, SimpleFixture.None, clamps).Where(t => t.Depth > 0.1)], 0.4, program);
        }
    }

    [Fact]
    public void A_crash_at_the_second_spindle_is_that_of_the_main_one_seen_in_a_mirror()
    {
        int hits = 0;
        for (int number = 0; number < 4 * SameCrashes; number++)
        {
            var random = new Random(number * 13 + 5);
            double Number(double from, double to) => Math.Round(from + random.NextDouble() * (to - from), 1);
            string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
            double bar = Number(40, 60), jaws = Number(15, 35), chuck = Number(110, 160), over = Number(bar + 10, 105), face = -Number(35, 50);
            var tools = new List<string>();
            var body = new List<string>();
            for (int tool = 1; tool <= 3; tool++)
            {
                int kind = random.Next(4);
                tools.Add($"(CUTSIGHT T{tool} " + kind switch
                {
                    0 => F($"CNMG120408 SH{16 + 4 * random.Next(3)}"),
                    1 => F($"DNMG150604 TIP{3 + random.Next(2)}"), // its shank is only assumed
                    2 => F($"GROOVE W3 SH20 SO{Number(8, 25)}"),
                    _ => F($"D{Number(6, 18)} DRILL SO{Number(20, 80)}"),
                } + ")");
                body.AddRange([$"T{tool}0{tool}", "G97 S800 M03", kind == 3 ? "G00 X0. Z20." : F($"G00 X{2 * Number(40, 65)} Z{Number(5, 30)}")]);
                for (int i = 0; i < 6; i++)
                {
                    string to = kind == 3 ? F($"Z{Number(-45, 10):0.0}") : F($"X{2 * Number(10, 60):0.0} Z{Number(-55, 20):0.0}");
                    body.Add(random.Next(2) == 0 ? "G00 " + to : F($"G01 {to} F0.2"));
                }
                body.AddRange([kind == 3 ? "G00 Z30." : "G00 X200.", "G53 G00 X0. Z0."]);
            }
            string all = string.Join('\n', body), blanks = string.Join('\n', tools);
            string first = F($"(CUTSIGHT STOCK D{bar} Z-70 Z1)\n(CUTSIGHT CHUCK D{chuck} Z{face} L{jaws} J{over})\n") + blanks + "\nG54\nG50 S2000\n" + all + "\nM30";
            string second = F($"(CUTSIGHT STOCK D{bar} Z-31 Z40)\n(CUTSIGHT CHUCK2 D{chuck} Z{-30 - face} L{jaws} J{over})\n(CUTSIGHT G55 Z-30)\n") + blanks + "\nG55 G14\nG50 S2000\n" + all + "\nM30";
            List<ToldCrash> Told(string program)
            {
                var path = Run(program, "haas-lathe");
                Assert.True(WrongMessage(path) is null, WrongMessage(path) + "\n" + program);
                var lines = program.Split('\n');
                return [.. TurnedSimulation.Run(path, path.Settings!.Stock!).Collisions.Select(c => new ToldCrash(lines[c.Line], $"{c.Kind}{(c.IfEachAxis ? "?" : "")}{(c.Assumed ? "~" : "")}", c.Depth)),
                    .. LatheFixtureCheck.Run(path, path.Settings.Fixture, path.Settings.Stock).Hits.Where(h => h.Depth > 0.05)
                        .Select(h => new ToldCrash(lines[h.Line], $"Chuck{(h.IfEachAxis ? "?" : "")}{(h.Assumed ? "~" : "")}", 1))]; // the jaws of the second one close on what is turned: a little deeper there
            }
            var told = Told(first).Where(t => !t.Text.StartsWith("G53", StringComparison.Ordinal)).ToList();
            hits += told.Count;
            SameCrash([.. told.Where(t => t.Depth > 0.05)], [.. Told(second).Where(t => t.Depth > 0.05 && !t.Text.StartsWith("G53", StringComparison.Ordinal))], 0.05, $"Part {number}\n{first}\n\n{second}");
        }
        Assert.True(hits > 4 * SameCrashes, $"only {hits} hits");
    }
}
