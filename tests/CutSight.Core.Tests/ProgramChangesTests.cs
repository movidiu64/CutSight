using CutSight.Core.Analysis;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machines;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>What changed between two versions of a program, and how close each tool passes to the fixture.</summary>
public class ProgramChangesTests
{
    private const string Plate = """
        G21 G90 G54
        (CUTSIGHT T1 D10 FL30 SO45)
        (CUTSIGHT T2 D6 DRILL FL40 SO60)
        T1 M06
        M03 S3000
        G00 X-10 Y20
        G43 H1 Z5
        G01 Z-3 F300
        X70 F500
        G00 Z50
        T2 M06
        M03 S2000
        G00 X10 Y10
        G43 H2 Z5
        G81 Z-8 R2 F150
        X50
        G80
        G00 Z50
        M30
        """;

    private static Toolpath Run(string program, InterpreterOptions? options = null) => Interpreter.Run(program, options);

    private static Dictionary<string, ToolChanges> Find(string before, string now) => ProgramChanges.Find(Run(before), Run(now)).ToDictionary(t => t.Name ?? "Program");

    private static ProgramChange Only(ToolChanges tool, string start) => Assert.Single(tool.Changes, c => c.Text.English.StartsWith(start, StringComparison.Ordinal));

    [Fact]
    public void The_same_program_has_no_changes_whatever_its_lines()
    {
        var changes = ProgramChanges.Find(Run(Plate), Run("(another title)\n\n" + Plate.Replace("G01 Z-3", "N10 G01 Z-3.")));
        Assert.Equal([1, 2], changes.Select(c => c.Tool));
        Assert.All(changes, c => Assert.Empty(c.Changes));
    }

    [Fact]
    public void Deeper_and_faster_stand_out_with_their_line()
    {
        var changes = Find(Plate, Plate.Replace("Z-3 F300", "Z-3.5 F300").Replace("F500", "F800"));
        Assert.Empty(changes["T2"].Changes);
        var deeper = Only(changes["T1"], "lowest Z");
        Assert.Equal(("lowest Z -3 → -3.5", true, 7), (deeper.Text.English, deeper.Look, deeper.Line));
        var faster = Only(changes["T1"], "F ");
        Assert.Equal(("F 300 / 500 → 300 / 800", true, 8), (faster.Text.English, faster.Look, faster.Line));
        Only(changes["T1"], "another path from line 8");
        Assert.Contains("time", Only(changes["Program"], "time").Text.English);

        var back = Find(Plate.Replace("Z-3 F300", "Z-3.5 F300"), Plate);
        Assert.False(Only(back["T1"], "lowest Z").Look); // higher than before
    }

    [Fact]
    public void Registers_speeds_and_tools_are_compared()
    {
        var changes = Find(Plate, Plate.Replace("H2", "H1").Replace("S2000", "S2500").Replace("G54", "G55").Replace("D10 FL30 SO45", "D12 FL30 SO45"));
        Only(changes["T2"], "H2 → H1");
        Only(changes["T2"], "S 2000 → 2500");
        Only(changes["T2"], "G54 → G55");
        Assert.Equal("tool Ø10 flat → Ø12 flat", Only(changes["T1"], "tool").Text.English);
        Only(Find(Plate, Plate.Replace("SO45", "SO35"))["T1"], "flute length 30 → 30, stick-out 45 → 35 mm");
    }

    [Fact]
    public void A_tool_that_is_new_gone_or_in_another_place_is_said()
    {
        string onlyFirst = Plate[..Plate.IndexOf("T2 M06", StringComparison.Ordinal)] + "M30";
        var added = Find(onlyFirst, Plate);
        Assert.True(Only(added["T2"], "only in this program").Look);
        Assert.Equal("order T1 → T1 T2", Only(added["Program"], "order").Text.English);
        Only(Find(Plate, onlyFirst)["T2"], "only in the other program");
    }

    [Fact]
    public void Figures_that_stay_the_same_do_not_hide_another_path_or_other_feeds()
    {
        // The slot moves over: same depth, feeds and length.
        var moved = Find(Plate, Plate.Replace("X-10 Y20", "X-10 Y21"))["T1"];
        Assert.StartsWith("another path from line 6", Assert.Single(moved.Changes).Text.English);
        // The two feeds change places.
        string swapped = Plate.Replace("Z-3 F300", "Z-3 F500").Replace("X70 F500", "X70 F300");
        Assert.StartsWith("feed, speed or registers changed from line 8", Find(Plate, swapped)["T1"].Changes[0].Text.English);
    }

    [Fact]
    public void Wire_programs_are_compared_by_their_registers_and_not_with_a_mill()
    {
        const string wire = "G90 G92 X0 Y0\nH001=000125\nC001\nG41 H001 G01 X10 Y0\nY20\nX-10\nM02";
        var path = Run(wire, new InterpreterOptions { Machine = MachineKind.WireEdm });
        Assert.All(ProgramChanges.Find(path, path), c => Assert.Empty(c.Changes));
        Assert.Contains("milling", Assert.Single(ProgramChanges.Find(path, Run(Plate))).Changes[0].Text.English);
    }

    // ---------------------------------------------------------------- the closest passes

    private static FixturePass Closest(string moves, SimpleFixture fixture, RapidShape rapids = RapidShape.Straight) =>
        Assert.Single(FixtureClearance.Find(Run("(CUTSIGHT T1 D10 FL30 SO45)\nG21 G90\nT1 M6\nM3 S3000\nG43 H1 Z80\n" + moves,
            new InterpreterOptions { MillingMachine = new MachineProfile { Name = "Test", Rapids = rapids, Rapid = 10_000 } }), fixture.Mesh(null)!));

    private static readonly SimpleFixture Clamp = new(null, [new StockBox(new Vec3(40, 40, -20), new Vec3(60, 60, 12))]);

    [Fact]
    public void The_closest_pass_is_between_the_tool_and_the_clamp()
    {
        var beside = Closest("G0 X0 Y20\nZ-5\nG1 X100 F500\nG0 Z80", Clamp); // the side of the tool at Y25, the clamp from Y40
        Assert.Equal((15, 7, ToolPart.Cutter), (Math.Round(beside.Distance, 1), beside.Line, beside.Part));
        var over = Closest("G0 X0 Y50\nZ15\nX100\nZ80", Clamp); // the tip 3 mm above it
        Assert.Equal((3, 7), (Math.Round(over.Distance, 1), over.Line));
        var corner = Closest("G0 X0 Y31\nZ15\nX100\nZ80", Clamp); // 4 mm aside and 3 above
        Assert.Equal(5, corner.Distance, 1);
        Assert.Equal(0, Closest("G0 X0 Y50\nZ5\nX100\nZ80", Clamp).Distance);
    }

    [Fact]
    public void The_holder_and_the_other_way_of_a_rapid_count_too()
    {
        // At Z-40 the holder starts at Z5, under the top of the clamp, and is wider than the tool.
        var holder = Closest("G0 X0 Y20\nZ-40\nG1 X100 F500\nG0 Z80", Clamp);
        Assert.Equal(ToolPart.Holder, holder.Part);
        Assert.InRange(holder.Distance, 5, 14.9);

        const string diagonal = "G0 X0 Y0\nZ5\nX100 Y35\nZ80"; // straight: far below the clamp; at 45° up to Y35 first
        Assert.False(Closest(diagonal, Clamp).IfEachAxis);
        var known = Closest(diagonal, Clamp, RapidShape.EachAxis);
        Assert.Equal((0, 7), (Math.Round(known.Distance, 1), known.Line));
        var possible = Closest(diagonal, Clamp, RapidShape.NotKnown);
        Assert.Equal((0, true), (Math.Round(possible.Distance, 1), possible.IfEachAxis));
    }

    [Fact]
    public void Coming_nearer_to_the_fixture_is_a_change()
    {
        string At(string y) => $"(CUTSIGHT T1 D10 FL30 SO45)\nT1 M6\nG0 X0 Y{y} Z80\nZ-5\nG1 X100 F500\nG0 Z80";
        var (before, now, mesh) = (Run(At("20")), Run(At("32")), Clamp.Mesh(null)!);
        var change = Only(ProgramChanges.Find(before, now, FixtureClearance.Find(before, mesh), FixtureClearance.Find(now, mesh)).Single(c => c.Tool == 1), "to the fixture");
        Assert.True(change.Look);
        Assert.Matches("^to the fixture 15.0.* → 3.0.* mm$", change.Text.English);
    }

    [Fact]
    public void A_lathe_program_is_compared_in_its_own_terms()
    {
        const string shaft = "(T0101 CNMG120408 PCLNR2525M12)\nT0101\nG50 S2500\nG96 S180 M3\nG0 X42. Z0.\nG1 X-1. F0.2\nG0 X30. Z2.\nG1 Z-20.\nX44.\nG0 X100. Z50.\n"
            + "(T0202 CCMT09T304 A16R-SCLCR09)\nT0202\nG97 S900 M3\nG0 X24. Z3.\nG1 Z-30. F0.1\nX22.\nG0 Z50.\n";
        static Toolpath Read(string text) => Interpreter.Run(text, new InterpreterOptions { Dialect = Dialect.FanucLathe });
        var changed = shaft.Replace("CNMG120408", "CNMG120404").Replace("S180", "S220").Replace("F0.2", "F0.25").Replace("X30. Z2.", "X29. Z2.").Replace("T0202\n", "T0203\n").Replace("X24.", "X24.5");
        var changes = ProgramChanges.Find(Read(shaft), Read(changed)).ToDictionary(t => t.Name ?? "Program", t => t.Changes.Select(c => c.Text.English).ToList());
        Assert.Contains("tool CNMG120408 PCLNR2525M12 → CNMG120404 PCLNR2525M12", changes["T1"]);
        Assert.Contains("G96 S 180 → 220 m/min", changes["T1"]);
        Assert.Contains("F 0.2 → 0.25", changes["T1"]);
        Assert.Contains("largest Ø 24 → 24.5", changes["T2"]);
        Assert.Contains("offset number 2 → 3", changes["T2"]);
        Assert.All(ProgramChanges.Find(Read(shaft), Read(shaft)), t => Assert.Empty(t.Changes));
        Assert.Contains(ProgramChanges.Find(Run("G0 X5"), Read(shaft))[0].Changes, c => c.Text.English == "turning here, milling there");
    }
}
