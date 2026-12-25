using CutSight.Core.Analysis;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machines;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>The list of what was checked: in order, with problems, or not checked and why.</summary>
public class ProgramChecksTests
{
    private const string Reading = "Reading the program", Tools = "Tool sizes", Rapids = "Rapid moves through the stock",
        Shank = "Shank against the stock", Holder = "Holder against the stock", Fixture = "Tool and holder against the fixture",
        Spindle = "Spindle turning (M03, S)", Length = "Tool length (G43, H)", Nothing = "Operations that cut nothing", Travel = "Travel of the machine",
        Speeds = "Spindle speed and feed of the machine", Passes = "Passes, offsets and start holes", Lean = "Lean of the wire, U and V", Under = "Tools below the part", WireFixture = "Wire against the fixture";

    private static readonly StockBox Block = new(new Vec3(0, 0, -20), new Vec3(60, 40, 0));

    private static readonly MachineProfile Whole = new()
    {
        Name = "Test", X = new(500, -500), Y = new(400, -400), Z = new(400), Spindle = 8000, Feed = 5000,
    };

    private static string Slot(string start = "M03 S3000", string down = "G01 Z-3 F300", string tool = "(CUTSIGHT T1 D10 FL30 SO45)") => $"""
        G21 G90
        {tool}
        T1 M06
        {start}
        G00 X-10 Y20
        G43 H1 Z5
        {down}
        G01 X70 F500
        G00 Z50
        M30
        """;

    private static Dictionary<string, ProgramCheck> Find(string program, InterpreterOptions? options = null, Func<CheckInput, CheckInput>? input = null, bool cut = true)
    {
        var path = Interpreter.Run(program, options);
        var given = new CheckInput { Stock = cut ? MaterialSimulation.Run(path, Block, 150) : null };
        return ProgramChecks.Find(path, input is null ? given : input(given)).ToDictionary(c => c.Name.English);
    }

    [Fact]
    public void With_everything_given_all_is_in_order_but_for_the_depth_of_the_machine()
    {
        var options = new InterpreterOptions { MillingMachine = Whole, WorkOffsets = new Dictionary<int, Vec3> { [54] = new(-300, -200, -300) } };
        var checks = Find(Slot(), options, i => i with { FixtureChosen = true, FixtureHits = [] });
        Assert.Equal([Reading, Tools, Rapids, Shank, Holder, Fixture, Under, Spindle, Length, Nothing, Travel, Speeds], checks.Keys);
        Assert.All(checks.Values.Where(c => c.Name.English != Travel), c => Assert.Equal(CheckState.InOrder, c.State));
        Assert.Equal("no contact, stick-out given for all tools", checks[Holder].Note!.English); // the data it was checked with
        Assert.Equal((CheckState.Limited, "with the data of Test, Z by its length only"), (checks[Travel].State, checks[Travel].Note!.English));
    }

    [Fact]
    public void What_was_not_checked_says_why()
    {
        var checks = Find(Slot(), cut: false);
        foreach (string name in new[] { Rapids, Shank, Holder, Spindle, Length, Nothing })
            Assert.Equal((CheckState.NotChecked, "the stock is off or not set"), (checks[name].State, checks[name].Note!.English));
        Assert.Equal("no fixture chosen (Setup)", checks[Fixture].Note!.English);
        Assert.Equal((CheckState.NotChecked, "no machine chosen (Machines)"), (checks[Travel].State, checks[Travel].Note!.English));
        Assert.False(checks.ContainsKey(Speeds));

        checks = Find(Slot(), input: i => new CheckInput { StockRunning = true, FixtureChosen = true, FixtureRunning = true });
        Assert.Equal(CheckState.Running, checks[Rapids].State);
        Assert.Equal(CheckState.Running, checks[Fixture].State);
        Assert.Equal(CheckState.NotChecked, Find(Slot(), input: i => i with { FixtureChosen = true })[Fixture].State); // could not be read
    }

    [Fact]
    public void A_run_of_the_program_before_an_edit_does_not_count()
    {
        var before = MaterialSimulation.Run(Interpreter.Run(Slot()), Block, 150);
        var checks = ProgramChecks.Find(Interpreter.Run(Slot()), new CheckInput { Stock = before, StockRunning = true });
        Assert.Equal(CheckState.Running, checks.Single(c => c.Name.English == Rapids).State);
    }

    [Fact]
    public void Problems_have_their_number_and_first_line()
    {
        var checks = Find(Slot(down: "G00 Z-3", start: "S3000").Replace("G01 X70", "G00 X30\nG00 X35\nG01 X70"));
        Assert.Equal((CheckState.Error, "2 lines, from line 8", 7), (checks[Rapids].State, checks[Rapids].Note!.English, checks[Rapids].Line));
        Assert.Equal([7, 8], checks[Rapids].Lines); // a click goes to the next one
        Assert.Equal((CheckState.Warning, "line 10", 9), (checks[Spindle].State, checks[Spindle].Note!.English, checks[Spindle].Line));

        var high = Find(Slot(down: "G01 Z2 F300"));
        Assert.Equal((CheckState.Warning, 7), (high[Nothing].State, high[Nothing].Line));

        var hit = Find(Slot(), input: i => i with { FixtureChosen = true, FixtureHits = [new FixtureHit(3, 7, 1, 2, ToolPart.Holder)] });
        Assert.Equal((CheckState.Error, 7), (hit[Fixture].State, hit[Fixture].Line));

        var small = Find(Slot(), new InterpreterOptions { MillingMachine = Whole with { X = new(50), Spindle = 2000 } });
        Assert.Equal(CheckState.Warning, small[Travel].State);
        Assert.Equal(CheckState.Warning, small[Speeds].State);
    }

    [Fact]
    public void What_is_assumed_is_said()
    {
        var checks = Find(Slot(tool: ""), input: i => i with { StockEstimated = true });
        Assert.Equal((CheckState.Limited, "not given for T1, assumed"), (checks[Tools].State, checks[Tools].Note!.English));
        Assert.Equal("nothing found, but with a stock estimated from the path", checks[Rapids].Note!.English);
        Assert.Equal("no contact, but flute length assumed for T1", checks[Shank].Note!.English);
        Assert.Equal((CheckState.Limited, "no contact, but stick-out assumed for T1"), (checks[Holder].State, checks[Holder].Note!.English));

        // Deeper than the assumed flutes: only a warning, as in the messages.
        var deep = Interpreter.Run(Slot(tool: "(CUTSIGHT T1 D2)", down: "G01 Z-19.5 F300"));
        var run = MaterialSimulation.Run(deep, Block, 150);
        Assert.Contains(run.Collisions, c => c.Kind == CollisionKind.Shank);
        Assert.Equal(CheckState.Warning, ProgramChecks.Find(deep, new CheckInput { Stock = run }).Single(c => c.Name.English == Shank).State);

        Assert.Equal((CheckState.NotChecked, "the program never starts it"),
            (Find(Slot(start: ""))[Spindle] is var never ? never.State : default, never.Note!.English));
        var sizes = Find(Slot(), new InterpreterOptions { MillingMachine = Whole with { X = new(500), Y = new(400), Feed = null } });
        Assert.Equal((CheckState.Limited, "by size only: where the zero is on the machine is not known"), (sizes[Travel].State, sizes[Travel].Note!.English));
        Assert.Equal((CheckState.Limited, "the speed only: the highest feed is not set (Machines)"), (sizes[Speeds].State, sizes[Speeds].Note!.English));
        Assert.Equal("without Y: not known for Test", Find(Slot(), new InterpreterOptions { MillingMachine = Whole with { Y = null } })[Travel].Note!.English);
    }

    [Fact]
    public void A_program_with_errors_or_codes_left_out_says_so_first()
    {
        var bad = Find(Slot().Replace("G01 X70", "G02 X70 I1 J1"));
        Assert.Equal((CheckState.Error, 7), (bad[Reading].State, bad[Reading].Line));
        // The rest was checked only as far as the program was read: none of it is simply in order.
        Assert.DoesNotContain(bad.Values, c => c.State == CheckState.InOrder);
        Assert.Equal((CheckState.Limited, "only for what could be read of the program"), (bad[Tools].State, bad[Tools].Note!.English));
        var none = Assert.Single(ProgramChecks.Find(Interpreter.Run("(nothing)"), new CheckInput()));
        Assert.Equal(Reading, none.Name.English);
        Assert.Empty(ProgramChecks.Find(Toolpath.Empty, new CheckInput()));
    }

    [Fact]
    public void A_wire_program_has_checks_of_its_own()
    {
        string Die(string angle, string guides = "") => $"""
            {guides}
            H000 = +000000.100000;
            TP 20.;
            TN 0.;
            G92 X20. Y20.;
            G41 H000;
            G51 A0.;
            T91;
            G01 X30.;
            A{angle}.;
            Y30.;
            X10.;
            Y10.;
            X30.;
            Y20.;
            G50 A0.;
            G40 H000;
            G01 X20.;
            M02;
            """;
        var upright = Find(Die("0"), input: i => i with { StockEstimated = true });
        Assert.Equal([Reading, Passes, WireFixture, Rapids, Travel], upright.Keys);
        Assert.Equal(CheckState.InOrder, upright[Passes].State);
        Assert.Equal(CheckState.InOrder, upright[Rapids].State);

        Assert.Equal(CheckState.NotChecked, Find(Die("5"))[Lean].State);
        Assert.Equal(CheckState.InOrder, Find(Die("5", "(CUTSIGHT GUIDES U60 L20 T30 A30)"))[Lean].State);
        Assert.Contains("estimated heights", Find(Die("5", "(CUTSIGHT GUIDES T30 A30)"))[Lean].Note!.English);
        Assert.Contains("angle only", Find(Die("5", "(CUTSIGHT GUIDES A30)"))[Lean].Note!.English);
        Assert.Equal(CheckState.Warning, Find(Die("5", "(CUTSIGHT GUIDES U60 L20 T30 A3)"))[Lean].State);
    }
}
