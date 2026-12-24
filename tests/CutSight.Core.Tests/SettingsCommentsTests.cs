using CutSight.Core.Bridge;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.Core.Tests;

/// <summary>The settings of the viewer written into the program, in its CUTSIGHT comments.</summary>
public class SettingsCommentsTests
{
    private const string Cut = "G21 G90\nT1 M6\nG0 X0 Y0 Z5\nG1 Z-1 F100\nX10\nM30\n";

    private static string Set(string program, params string[] texts) =>
        SettingsComments.Set(program, Dialect.Generic, texts.Select(t => new SettingText(SettingsComments.Of($"(CUTSIGHT {t})")[0].Key, t))).Apply();

    private static string Remove(string program, string key) =>
        SettingsComments.Set(program, Dialect.Generic, new Dictionary<string, IReadOnlyList<string>> { [key] = [] }).Apply();

    [Theory]
    [InlineData("%\nO2001 (PLATE)\n", "%\nO2001 (PLATE)\n")]
    [InlineData("%\nO2001\n(PLATE)\n(SECOND SIDE)\n", "%\nO2001\n(PLATE)\n")]
    [InlineData("O2001\nG17\n", "O2001\n")]
    [InlineData("%PM\nN9001 (PLATE)\n", "%PM\nN9001 (PLATE)\n")]
    [InlineData("\nG17\n", "")]
    [InlineData("O100 SUB\n", "")]
    [InlineData("(PLATE)\n", "")]
    public void A_new_comment_goes_under_the_number_and_the_title_of_the_program(string head, string above)
    {
        string set = Set(head + Cut, "STOCK D60 L40");
        Assert.Equal(above + "(CUTSIGHT STOCK D60 L40)\n" + head[above.Length..] + Cut, set);
    }

    [Fact]
    public void One_that_is_there_changes_in_its_place()
    {
        string program = "O1\n( cutsight stock X0 Y0 Z-20 X100 Y80 Z0) (KEEP)\n(CUTSIGHT T1 D10)\n" + Cut;
        Assert.Equal(program.Replace("X0 Y0 Z-20 X100 Y80 Z0", "D60 L40").Replace("stock", "STOCK"), Set(program, "STOCK D60 L40"));
        Assert.True(SettingsComments.Set(program, Dialect.Generic, [new SettingText("T1", "T1 D10")]).IsEmpty);
        // Also far down in the program, and with values that could not be read.
        Assert.Equal("O1\n" + Cut + "(CUTSIGHT T1 D8 FL20)\n", Set("O1\n" + Cut + "(CUTSIGHT T01 X)\n", "T1 D8 FL20"));
    }

    [Fact]
    public void Given_twice_it_is_there_once()
    {
        string program = "O1\n(CUTSIGHT VISE Y Z-5 W100 T30)\nN5 G17 (CUTSIGHT VISE X Z-5 W100 T30)\n(CUTSIGHT VISE X Z-6 W100 T30)\n" + Cut;
        Assert.Equal("O1\n(CUTSIGHT VISE Y Z-8 W90 T30)\nN5 G17\n" + Cut, Set(program, "VISE Y Z-8 W90 T30"));
        Assert.Equal("O1\nN5 G17\n" + Cut, Remove(program, "VISE"));
        Assert.Equal(program, Remove(program, "STOCK"));
    }

    [Fact]
    public void Nothing_that_holds_the_part_is_said_and_taken_back()
    {
        const string program = "%\nO1 (PLATE)\n(CUTSIGHT VISE Y Z-12 W150 T40)\n(CUTSIGHT CLAMP X0 Y0 Z0 X10 Y10 Z10)\nG21\nG0 X0 Y0 Z5\nM30\n";
        string none = SettingsComments.Set(program, Dialect.Generic, [SettingsComments.NoFixture]).Apply();
        Assert.Equal("%\nO1 (PLATE)\n(CUTSIGHT FIXTURE NONE)\nG21\nG0 X0 Y0 Z5\nM30\n", none.ReplaceLineEndings("\n"));
        var settings = Interpreter.Run(none).Settings!;
        Assert.True(settings is { NoFixture: true, SetsFixture: true, Fixture.IsEmpty: true });
        Assert.Contains(SettingsComments.NoFixture, SettingsComments.All(settings, false));

        // A vise from a template takes its place.
        string held = SettingsComments.Insert(none, Dialect.Generic, false, "G21\n(CUTSIGHT VISE X Z-5 W100 T20)\n").Apply();
        Assert.DoesNotContain("FIXTURE", held);
        Assert.True(Interpreter.Run(held).Settings is { NoFixture: false, Fixture.Vise.AlongX: true });
    }

    [Theory]
    [InlineData("(CUTSIGHT FIXTURE NONE)\n(CUTSIGHT VISE Y Z-12 W150 T40)", "does not count", true)]
    [InlineData("(CUTSIGHT FIXTURE VISE)", "is not read", false)]
    public void None_beside_a_fixture_or_another_word_is_told(string comments, string message, bool vise)
    {
        var path = Interpreter.Run($"G21\n{comments}\nG0 X0 Y0 Z5\nM30");
        Assert.Contains(path.Diagnostics, d => d.Line == 1 && d.Severity == DiagnosticSeverity.Warning && d.Text.English.Contains(message));
        Assert.True(path.Settings is { NoFixture: false } s && s.Fixture.IsEmpty != vise);
    }

    [Fact]
    public void Clamps_are_as_many_as_given()
    {
        const string a = "CLAMP X0 Y0 Z0 X1 Y1 Z1", b = "CLAMP X5 Y0 Z0 X6 Y1 Z1", c = "CLAMP D5 X9 Y0 Z0 Z1";
        string two = "O1\n(CUTSIGHT STOCK D60 L40)\n(CUTSIGHT CLAMP X8 Y0 Z0 X9 Y1 Z1)\n(CUTSIGHT CLAMP D1)\n(CUTSIGHT T1 D10)\n";
        Assert.Equal($"O1\n(CUTSIGHT STOCK D60 L40)\n(CUTSIGHT {a})\n(CUTSIGHT {b})\n(CUTSIGHT {c})\n(CUTSIGHT T1 D10)\n{Cut}", Set(two + Cut, a, b, c));
        Assert.Equal($"O1\n(CUTSIGHT STOCK D60 L40)\n(CUTSIGHT {a})\n(CUTSIGHT T1 D10)\n{Cut}", Set(two + Cut, a));
    }

    [Fact]
    public void New_ones_stand_in_order_among_the_others()
    {
        string set = Set("O1\n(CUTSIGHT T2 D8)\n(NOTE)\n" + Cut, "T10 D3", "T1 D10", "G55 X5", "STOCK D60 L40", "MACHINE HAAS VF-2");
        Assert.Equal("O1\n(CUTSIGHT MACHINE HAAS VF-2)\n(CUTSIGHT STOCK D60 L40)\n(CUTSIGHT G55 X5)\n(CUTSIGHT T1 D10)\n(CUTSIGHT T2 D8)\n(CUTSIGHT T10 D3)\n(NOTE)\n" + Cut, set);
        Assert.Equal(["MACHINE", "STOCK", "G55", "T1", "T2", "T10"], SettingsComments.Of(set).Select(s => s.Key));
    }

    [Fact]
    public void Only_comments_in_a_program_can_all_go_or_change()
    {
        Assert.Equal("", Remove("(CUTSIGHT STOCK D60 L40)", "STOCK"));
        Assert.Equal("(CUTSIGHT T1 D10)", Set("", "T1 D10").TrimEnd());
    }

    [Fact]
    public void Line_ends_stay_as_they_are()
    {
        foreach (string end in new[] { "\r\n", "\n", "\r" })
            Assert.Equal("O1\n(CUTSIGHT STOCK D60 L40)\n(CUTSIGHT T1 D10)\nG17\n".Replace("\n", end), Set("O1\nG17\n".Replace("\n", end), "STOCK D60 L40", "T1 D10"));
    }

    [Fact]
    public void Klartext_blocks_are_numbered_again()
    {
        const string program = "0 BEGIN PGM A MM\n1 BLK FORM 0.1 Z X+0 Y+0 Z-20\n2 BLK FORM 0.2 X+50 Y+50 Z+0\n3 CYCL DEF 200 DRILLING ~\n    Q200=2 ~\n    Q201=-5\n4 END PGM A MM\n";
        var set = SettingsComments.Set(program, Dialect.HeidenhainIso, [new SettingText("T1", "T1 D10 FL30")]);
        Assert.Equal("0 BEGIN PGM A MM\n1 ; CUTSIGHT T1 D10 FL30\n2 BLK FORM 0.1 Z X+0 Y+0 Z-20\n3 BLK FORM 0.2 X+50 Y+50 Z+0\n4 CYCL DEF 200 DRILLING ~\n    Q200=2 ~\n    Q201=-5\n5 END PGM A MM\n", set.Apply());
        Assert.Equal(program, SettingsComments.Set(set.Apply(), Dialect.HeidenhainIso, new Dictionary<string, IReadOnlyList<string>> { ["T1"] = [] }).Apply());
        // Without numbers there are none to give.
        Assert.StartsWith("BEGIN PGM A MM\n; CUTSIGHT T1 D10\nL X+1", SettingsComments.Set("BEGIN PGM A MM\nL X+1 F100\nEND PGM A MM", Dialect.HeidenhainIso, [new SettingText("T1", "T1 D10")]).Apply());
    }

    [Fact]
    public void The_editor_gets_new_and_taken_lines()
    {
        var edit = SettingsComments.Set("O1\n(CUTSIGHT VISE Y Z-5 W100 T30)\nG17\n(CUTSIGHT T1 D10)\n", Dialect.Generic,
            new Dictionary<string, IReadOnlyList<string>> { ["VISE"] = [], ["STOCK"] = ["STOCK D60 L40"], ["T1"] = ["T1 D8"] });
        Assert.Equal("0\tO1\r(CUTSIGHT STOCK D60 L40)\n1\n3\t(CUTSIGHT T1 D8)\n", EditMessage.For("a.nc", edit, 7).Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_is_written_reads_back_the_same(bool inch)
    {
        ToolDefinition[] tools =
        [
            new(1, ToolShape.Flat, 12.7, 0, 25.4, 50.8) { Holder = ToolHolder.Parse("D31.75 L50.8 D63.5 L25.4") }, new(2, ToolShape.Ball, 6.35), new(3, ToolShape.Bull, 25.4, 2.54, 12.7),
            new(4, ToolShape.Drill, 5.08), new(5, ToolShape.Drill, 5.08, PointAngle: 140), new(6, ToolShape.Drill, 12.7, PointAngle: 90, StickOut: 38.1),
        ];
        var fixture = new SimpleFixture(new Vise(true, -5.08, 101.6, 25.4, 12.7), [StockBox.Cylinder(0, 25.4, 12.7, 0, 25.4)]);
        SettingText[] texts =
        [
            SettingsComments.ForMachine("Shop 1")!.Value, SettingsComments.ForControl("haas"), .. SettingsComments.For(fixture, inch), .. tools.Select(t => SettingsComments.For(t, inch)),
            SettingsComments.For(55, new Vec3(100, 0, -2.54), inch), SettingsComments.For(1002, new Vec3(0, 50.8, 0), inch),
            SettingsComments.ForWire(0.254, 0.0254, 25.4, 2.54, inch)!.Value, SettingsComments.For(new WireMachine(127, 25.4, 38.1, 30), inch)!.Value,
            SettingsComments.For(new Dictionary<string, double> { ["C001"] = 2.54, ["P3"] = 5.08 }, inch)!.Value,
        ];
        var read = Interpreter.Run(SettingsComments.Set((inch ? "G20" : "G21") + "\nT1 M6\nG0 X0 Y0 Z1\nG1 Z0 F5\n", Dialect.Generic, texts).Apply()).Settings!;
        Assert.DoesNotContain(read.Messages, m => m.Message.Contains("is not read") || m.Message.Contains("more than once"));
        Assert.Equal(("SHOP 1", "haas", 0.254, 0.0254, 25.4, 2.54), (read.Machine, read.Control, Math.Round(read.WireDiameter!.Value, 6), Math.Round(read.WireGap!.Value, 6), read.PartHeight!.Value, Math.Round(read.WireFeed!.Value, 6)));
        Assert.Equal(12.7, read.Fixture.Vise!.Centre!.Value, 6);
        Assert.Equal(12.7, read.Fixture.Clamps.Single().Diameter, 6);
        Assert.Equal((-2.54, 50.8), (Math.Round(read.WorkOffsets[55].Z, 6), Math.Round(read.WorkOffsets[1002].Y, 6)));
        Assert.Equal(30, read.WireMachine.MaxAngle!.Value, 6);
        Assert.Equal(5.08, read.WireRates["P3"], 6);
        foreach (var tool in tools)
        {
            var back = read.Tools[tool.Number];
            Assert.Equal((tool.Shape, tool.EffectivePointAngle, tool.IsTwistDrill, tool.Holder?.ToString()), (back.Shape, back.EffectivePointAngle, back.IsTwistDrill, back.Holder?.ToString()));
            Assert.Equal([tool.Diameter, tool.CornerRadius, tool.FluteLength, tool.StickOut], new[] { back.Diameter, back.CornerRadius, back.FluteLength, back.StickOut }.Select(v => Math.Round(v, 6)));
        }
    }

    [Fact]
    public void A_name_that_a_comment_cannot_carry_is_not_written()
    {
        Assert.Null(SettingsComments.ForMachine("VF-2 (old)"));
        Assert.Null(SettingsComments.ForMachine("Mașină"));
    }

    [Fact]
    public void A_template_goes_into_another_program_in_its_units()
    {
        string from = "O1\n(CUTSIGHT T1 D12.7 FL25.4)\n(CUTSIGHT CLAMP X0 Y0 Z0 X25.4 Y25.4 Z12.7)\n(CUTSIGHT CLAMP D25.4 X50.8 Y0 Z0 Z12.7)\nG17 (CUTSIGHT GUIDES U127 A30)\n" + Cut;
        string template = SettingsComments.Template(from, inch: false)!;
        Assert.Equal("G21\r\n(CUTSIGHT CLAMP X0 Y0 Z0 X25.4 Y25.4 Z12.7)\r\n(CUTSIGHT CLAMP D25.4 X50.8 Y0 Z0 Z12.7)\r\n(CUTSIGHT T1 D12.7 FL25.4)\r\n(CUTSIGHT GUIDES U127 A30)\r\n", template);
        Assert.Null(SettingsComments.Template(Cut, inch: false));

        string into = "O2\n(CUTSIGHT STOCK D60 L40)\n(CUTSIGHT T1 D3)\n(CUTSIGHT T2 D4)\n" + Cut;
        Assert.Equal("O2\n(CUTSIGHT STOCK D60 L40)\n(CUTSIGHT CLAMP X0 Y0 Z0 X25.4 Y25.4 Z12.7)\n(CUTSIGHT CLAMP D25.4 X50.8 Y0 Z0 Z12.7)\n(CUTSIGHT T1 D12.7 FL25.4)\n(CUTSIGHT T2 D4)\n(CUTSIGHT GUIDES U127 A30)\n" + Cut,
            SettingsComments.Insert(into, Dialect.Generic, inch: false, template).Apply());
        Assert.Equal("(CUTSIGHT CLAMP X0 Y0 Z0 X1 Y1 Z0.5)\n(CUTSIGHT CLAMP D1 X2 Y0 Z0 Z0.5)\n(CUTSIGHT T1 D0.5 FL1)\n(CUTSIGHT GUIDES U5 A30)\nG20\n",
            SettingsComments.Insert("G20\n", Dialect.Generic, inch: true, template).Apply());
        Assert.NotNull(SettingsComments.Insert("G20\n", Dialect.Generic, inch: true, "G21\n").Refusal);
    }

    [Fact]
    public void Only_the_kinds_chosen_of_a_template_go_in_and_a_fixture_takes_the_place_of_the_one_before()
    {
        const string Template = "G21\n(CUTSIGHT STOCK X0 Y0 Z-20 X50 Y40 Z0)\n(CUTSIGHT VISE Y Z-10 W150 T40)\n(CUTSIGHT T1 D10)\n";
        string into = "(CUTSIGHT CLAMP X0 Y0 Z0 X25 Y25 Z12)\n(CUTSIGHT T1 D3)\n" + Cut;
        Assert.Equal("(CUTSIGHT VISE Y Z-10 W150 T40)\n(CUTSIGHT T1 D3)\n" + Cut,
            SettingsComments.Insert(into, Dialect.Generic, inch: false, Template, new HashSet<SettingsKind> { SettingsKind.Fixture }).Apply());
        Assert.Contains("CLAMP", SettingsComments.Insert(into, Dialect.Generic, inch: false, Template, new HashSet<SettingsKind> { SettingsKind.Tools }).Apply());
        Assert.NotNull(SettingsComments.Insert(into, Dialect.Generic, inch: false, Template, new HashSet<SettingsKind> { SettingsKind.Zeros }).Refusal);
    }

    [Fact]
    public void The_average_speed_of_the_wire_wins_over_the_one_of_the_viewer()
    {
        var path = Interpreter.Run("(CUTSIGHT CONTROL SODICK-WIRE)\n(CUTSIGHT WIRE F2)\nG92 X0 Y0\nG90 G01 X20\nY20\nM02\n", new InterpreterOptions { WireFeedRate = 9 });
        Assert.Contains(path.Diagnostics, d => d.Message.Contains("2 mm/min on average"));
        Assert.All(path.Moves, m => Assert.Equal(2, m.Feed));
    }

    [Fact]
    public void The_editing_tools_take_the_vise_and_the_clamps_along()
    {
        const string program = "(CUTSIGHT VISE Y Z-5 W100 T30 C25)\n(CUTSIGHT CLAMP X0 Y0 Z0 X10 Y20 Z5)\nG21 G90 G17\nG0 X10. Y5. Z10.\nG1 Z-2. F200\nX20.\nM30\n";
        string shifted = OriginShift.Run(program, new Vec3(5, -10, 1)).Apply();
        Assert.Contains("VISE Y Z-4 W100 T30 C30)\n(CUTSIGHT CLAMP X5 Y-10 Z1 X15 Y10 Z6)", shifted);
        string inch = UnitForm.ToInch(program.Replace("C25", "C25.4").Replace("Z-5 W100 T30", "Z-2.54 W101.6 T25.4")).Apply();
        Assert.Contains("VISE Y Z-0.1 W4 T1 C1)", inch);
    }

    [Fact]
    public void What_a_program_is_shown_with_can_be_written_whole()
    {
        const string program = "O5\n(T1 D10 FLAT FL22)\nG21 G90\nT1 M6\nG54 G0 X0 Y0 Z5\nG1 Z-1 F100\nX10\nT2 M6\nG55 G0 X0 Y0 Z5\nG1 Z-1\nM30\n";
        var options = new InterpreterOptions { WorkOffsets = new Dictionary<int, Vec3> { [55] = new(100, 0, 0), [56] = new(200, 0, 0) } };
        var stock = new StockBox(new Vec3(0, 0, -10), new Vec3(50, 40, 0));
        var fixture = new SimpleFixture(new Vise(false, -5, 100, 30), []);
        string written = SettingsComments.Set(program, Dialect.Generic,
            SettingsComments.InUse(Interpreter.Run(program, options), options, stock, fixture, "Haas VF-2", null)).Apply();
        // G56 is not used and nothing is known of T2: neither is there.
        Assert.StartsWith("O5\n(T1 D10 FLAT FL22)\n(CUTSIGHT MACHINE HAAS VF-2)\n(CUTSIGHT STOCK X0 Y0 Z-10 X50 Y40 Z0)\n(CUTSIGHT VISE Y Z-5 W100 T30)\n(CUTSIGHT G55 X100 Y0 Z0)\n(CUTSIGHT T1 D10 FL22)\nG21 G90\n", written);
        var again = Interpreter.Run(written, options);
        Assert.True(SettingsComments.Set(written, Dialect.Generic, SettingsComments.InUse(again, options, again.Settings!.Stock, again.Settings.Fixture, "Haas VF-2", null)).IsEmpty);
    }
}
