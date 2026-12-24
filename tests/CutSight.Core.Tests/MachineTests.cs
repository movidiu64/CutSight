using System.Text.Json;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machines;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.Core.Tests;

public class MachineTests
{
    private static readonly MachineProfile Small = new() { Name = "Small mill", X = new(100), Y = new(80), Z = new(60), Spindle = 6000, Feed = 2000, Rapid = 20_000 };

    private const string Plate = "G21 G90 G17\nT1 M6 (D10 FLAT END MILL)\nG54 G0 X0 Y0 S5000 M3\nG43 Z20 H1\nG1 Z-5 F300\nX90 F800\nY70\nG0 Z20\nG91 G28 Z0\nM30";

    private static Toolpath Run(string program, MachineProfile? mill, params (int Code, Vec3 At)[] offsets) =>
        Interpreter.Run(program, new InterpreterOptions { MillingMachine = mill, WorkOffsets = offsets.ToDictionary(o => o.Code, o => o.At) });

    private static List<string> Warnings(Toolpath path) => path.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning).Select(d => d.Message).ToList();

    [Theory]
    [InlineData("762", 762, null)]
    [InlineData(" 762.5 ", 762.5, null)]
    [InlineData("-762..0", 762, -762.0)]
    [InlineData("0 … -406,4", 406.4, -406.4)]
    [InlineData("-300.5..300.5", 601, -300.5)]
    public void Travel_is_a_length_or_two_limits(string text, double length, double? from)
    {
        var travel = AxisTravel.Parse(text)!;
        Assert.Equal(length, travel.Length, 9);
        Assert.Equal(from, travel.From);
        Assert.Equal(travel, AxisTravel.Parse(travel.ToString()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("5..5")]
    [InlineData("X400")]
    [InlineData("1..2..3")]
    public void Other_text_is_no_travel(string text) => Assert.Null(AxisTravel.Parse(text));

    [Fact]
    public void A_program_that_fits_has_no_warning_and_tells_what_it_takes()
    {
        var path = Run(Plate, Small);
        Assert.Empty(Warnings(path));
        var fit = MachineCheck.Find(path)!;
        // Home in Z is only drawn somewhere: 25 from Z-5 to Z20.
        Assert.Equal([90.0, 70.0, 25.0], fit.Axes.Select(a => a.Needs));
        Assert.False(fit.AtItsPlace);
        Assert.Equal(20_000, path.RapidFeedRate);
        Assert.Null(MachineCheck.Find(Run(Plate, null)));
    }

    [Fact]
    public void Too_long_too_fast_and_too_much_feed_are_warnings_on_their_lines()
    {
        var path = Run(Plate.Replace("X90", "X120").Replace("S5000", "S7000").Replace("F800", "F2500"), Small);
        var warnings = path.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning).ToList();
        Assert.Equal(3, warnings.Count);
        Assert.Contains(warnings, w => w.Line == 5 && w.Message.StartsWith("X needs 120 mm") && w.Message.Contains("100 mm"));
        Assert.Contains(warnings, w => w.Message.StartsWith("S7000 is more than the 6000 rpm of Small mill"));
        Assert.Contains(warnings, w => w.Line == 5 && w.Message.Contains("2500 mm/min") && w.Message.Contains("2000 mm/min"));
    }

    [Fact]
    public void With_its_zero_known_the_place_on_the_machine_counts()
    {
        var limits = Small with { X = new(100, -100), Y = new(80, -80) };
        Assert.Empty(Warnings(Run(Plate, limits, (54, new Vec3(-95, -75, -200)))));
        Assert.True(MachineCheck.Find(Run(Plate, limits, (54, new Vec3(-95, -75, -200))))!.AtItsPlace);

        // It fits by its size, but its zero is too far to the right.
        var past = Assert.Single(Warnings(Run(Plate, limits, (54, new Vec3(-80, -75, -200)))));
        Assert.StartsWith("X goes to 10 mm on the machine, past the limit of Small mill at 0 mm", past);
        Assert.StartsWith("Y goes to -82 mm", Assert.Single(Warnings(Run(Plate, limits, (54, new Vec3(-95, -82, -200))))));
        // Without G54 set nothing is said about the place.
        Assert.False(MachineCheck.Find(Run(Plate, limits))!.AtItsPlace);
    }

    [Fact]
    public void Parts_in_two_work_offsets_need_the_way_between_them()
    {
        const string two = "G21 G90 G17\nT1 M6 (D10)\nG54 G0 X0 Y0 S5000 M3\nG43 Z20 H1\nG1 Z-5 F300\nX60\nG0 Z20\nG55 X0 Y0\nG1 Z-5\nX60\nG0 Z20\nM30";
        Assert.Equal(60, MachineCheck.Find(Run(two, Small))!.Axes[0].Needs, 6); // the distance is not known
        var known = Run(two, Small, (54, new Vec3(-300, -100, 0)), (55, new Vec3(-220, -100, 0)));
        Assert.Equal(140, MachineCheck.Find(known)!.Axes[0].Needs, 6);
        Assert.StartsWith("X needs 140 mm", Assert.Single(Warnings(known)));
    }

    [Fact]
    public void Each_tool_has_its_own_height()
    {
        // One tool works low, the other high: their lengths differ, so together they say nothing.
        const string tools = "G21 G90 G17\nT1 M6 (D10)\nG54 G0 X0 Y0 S5000 M3\nG43 Z2 H1\nG1 Z-48 F300\nG0 Z2\nT2 M6 (D8)\nG0 X5 Y5 S5000 M3\nG43 Z50 H2\nG1 Z10 F300\nG0 Z50\nM30";
        Assert.Equal(50, MachineCheck.Find(Run(tools, Small))!.Axes[2].Needs, 6);
    }

    [Fact]
    public void The_control_of_the_machine_reads_a_program_that_does_not_say_its_own()
    {
        Assert.True(Run(Plate, Small with { Control = "haas" }).Dialect.HaasRules);
        Assert.Contains(Run(Plate, Small with { Control = "haas" }).Diagnostics, d => d.Message.Contains("the control of Small mill"));
        // One that shows it is for another control keeps that.
        Assert.True(Run("%PM\nN9001\nN1 G17 T1 M6\nN2 G0 X0 Y0 Z10", Small with { Control = "haas" }).Dialect.PhilipsCycles);
        // A wire program is not one for the mill.
        const string wire = "H001 = +000000.200000;\nTP 20.;\nTN 0.;\nG92 X0 Y0;\nT91;\nG41 H001;\nG01 X10.;\nY10.;\nM02;";
        var path = Interpreter.Run(wire, new InterpreterOptions { MillingMachine = Small with { Control = "haas" }, WireEdmMachine = new() { Name = "Wire", Wire = true, X = new(5), Guides = new WireMachine(100, 30, 60, 25) } });
        Assert.True(path.IsWireEdm);
        Assert.Equal(new WireMachine(100, 30, 60, 25), path.WireMachine);
        Assert.StartsWith("X needs", Assert.Single(Warnings(path)));
    }

    [Fact]
    public void A_part_higher_than_the_wire_machine_takes()
    {
        const string wire = "H001 = +000000.200000;\nTP 300.;\nTN 0.;\nG92 X0 Y0;\nT91;\nG41 H001;\nG01 X10.;\nY10.;\nM02;";
        var path = Interpreter.Run(wire, new InterpreterOptions { WireEdmMachine = MachineTemplates.All.First(m => m.Name == "Sodick AQ327L") });
        Assert.StartsWith("The part is 300 mm high", Assert.Single(Warnings(path)));
    }

    [Fact]
    public void A_comment_names_the_machine()
    {
        var options = new InterpreterOptions { MillingMachine = Small, Machines = MachineTemplates.All };
        var path = Interpreter.Run("(CUTSIGHT MACHINE haas vf-2)\n" + Plate, options);
        Assert.Equal("Haas VF-2", path.Machine!.Name);
        Assert.True(path.Dialect.HaasRules);
        Assert.Empty(Warnings(path));

        path = Interpreter.Run("(CUTSIGHT MACHINE Nobody's)\n" + Plate, options);
        Assert.Contains("there is no machine", Assert.Single(Warnings(path)));
        Assert.Equal(Small, path.Machine);
        Assert.Contains("takes the name", Assert.Single(Warnings(Interpreter.Run("(CUTSIGHT MACHINE)\n" + Plate, options))));
    }

    private static readonly MachineProfile SmallLathe = new() { Name = "Small lathe", Lathe = true, X = new(60), Z = new(110), MaxDiameter = 90, Spindle = 2500, Rapid = 24_000, RapidZ = 30_000 };

    private const string Shaft = "G50 S2000\nT0101 (CNMG120408)\nG97 S1500 M3\nG0 X84. Z2.\nG1 Z-60. F0.2\nG0 X100. Z50.\nM30";

    private static Toolpath Turned(string program, MachineProfile? lathe) =>
        Interpreter.Run(program, new InterpreterOptions { TurningMachine = lathe, MillingMachine = Small, Machines = MachineTemplates.All });

    [Fact]
    public void A_lathe_program_is_checked_against_the_lathe()
    {
        var path = Turned(Shaft, SmallLathe);
        Assert.True(path.IsTurning);
        Assert.Empty(Warnings(path));
        Assert.Equal("Small lathe", path.Machine!.Name);
        Assert.Equal((24_000, 30_000), (path.RapidSpeeds.X, path.RapidSpeeds.Z));
        // X is the way of the slide: from Ø84 to Ø100 it goes 8 mm.
        Assert.Equal([('X', 8.0), ('Z', 110.0)], MachineCheck.Find(path)!.Axes.Select(a => (a.Axis, a.Needs)));
        Assert.Null(Turned(Shaft, null).Machine); // never the mill
    }

    [Fact]
    public void A_lathe_warns_for_its_travel_its_diameter_and_its_speed()
    {
        var warnings = Warnings(Turned(Shaft.Replace("X84.", "X95.").Replace("Z-60.", "Z-80.").Replace("X100.", "X300.").Replace("S1500", "S2800"), SmallLathe));
        Assert.Equal(4, warnings.Count);
        Assert.Contains(warnings, w => w.StartsWith("The slide of X needs 102.5 mm (Ø205 ") && w.Contains("travels 60 mm"));
        Assert.Contains(warnings, w => w.StartsWith("Z needs 130 mm"));
        Assert.Contains(warnings, w => w == "The program turns at Ø95 mm, but Small lathe turns up to Ø90 mm.");
        Assert.Contains(warnings, w => w.StartsWith("S2800 is more than the 2500 rpm of Small lathe"));
    }

    [Fact]
    public void Each_tool_of_a_turret_is_measured_by_itself()
    {
        // The tips are at different places of the turret: one goes far out, the other far in.
        const string two = "G97 S1000 M3\nT0101\nG0 X100. Z2.\nG1 Z-10. F0.2\nG0 X110.\nT0202\nG0 X0. Z2.\nG1 Z-10. F0.1\nG0 Z2.\nM30";
        Assert.Equal(5, MachineCheck.Find(Turned(two, SmallLathe))!.Axes[0].Needs, 6);
    }

    [Fact]
    public void The_spindle_of_a_lathe_goes_no_faster_than_the_machine()
    {
        const string face = "G50 S5000\nT0101\nG96 S200 M3\nG0 X40. Z0.\nG1 X0. F0.2\nM30";
        double Speed(string program, MachineProfile? lathe) => Turned(program, lathe).Moves[^1] is { Turning: { } t } m ? Lathe.SpindleAt(t, m.SpindleSpeed, 0) : 0;
        Assert.Equal(5000, Speed(face, null));
        Assert.Equal(2500, Speed(face, SmallLathe));
        Assert.Equal(1800, Speed(face.Replace("S5000", "S1800"), SmallLathe));
        Assert.Equal(2500, Speed(face.Replace("G50 S5000\n", ""), SmallLathe));
        Assert.Empty(Warnings(Turned(face, SmallLathe))); // the control holds G96 back by itself
        Assert.Contains(Turned(face.Replace("G50 S5000\n", ""), SmallLathe).Diagnostics, d => d.Message.Contains("For Small lathe that is 2500 rpm."));
        Assert.True(Turned(face, SmallLathe).Moves[^1].Feed < Turned(face, null).Moves[^1].Feed);
    }

    [Fact]
    public void The_control_of_the_lathe_reads_a_program_that_does_not_say_its_own()
    {
        Assert.False(Turned(Shaft, SmallLathe).Dialect.HaasRules);
        var haas = Turned(Shaft, SmallLathe with { Control = "haas-lathe" });
        Assert.True(haas.Dialect.HaasRules);
        Assert.Contains(haas.Diagnostics, d => d.Message == "Read as Haas lathe, the control of Small lathe.");
        // A name in the program chooses it, also when nothing else says that this is for a lathe.
        var named = Turned("(CUTSIGHT MACHINE HAAS ST-20)\nG0 X84. Z2.\nG1 Z-60. F0.2\nM30", null);
        Assert.Equal(("Haas ST-20", true, RapidShape.EachAxis), (named.Machine!.Name, named.IsTurning, named.Rapids));
    }

    [Fact]
    public void Every_template_says_where_it_is_from_and_stands_in_the_docs()
    {
        string docs = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "docs", "machines.md"));
        Assert.Equal(MachineTemplates.All.Count, MachineTemplates.All.Select(m => m.Name).Distinct().Count());
        foreach (var machine in MachineTemplates.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(machine.Source));
            Assert.True(machine.Control is null || ControlCatalog.All.ContainsKey(machine.Control));
            string travels = machine.Lathe ? $"| {machine.Name} | {machine.X} | {machine.Z} | {machine.MaxDiameter} | {machine.Spindle} |"
                : $"| {machine.Name} | {machine.X} | {machine.Y} | {machine.Z} |";
            Assert.True(docs.Contains(travels), travels);
        }
    }

    [Fact]
    public void Every_template_is_listed_under_its_maker()
    {
        string[] makers = ["Haas", "DN Solutions", "DMG MORI", "Fanuc", "Mazak", "Sodick", "AgieCharmilles", "Mitsubishi"];
        Assert.All(MachineTemplates.All, m => Assert.Contains(MachineTemplates.MakerOf(m.Name), makers));
    }

    [Fact]
    public void Machines_are_the_same_after_saving_and_after_the_boxes_of_the_window()
    {
        var limits = Small with { X = AxisTravel.Parse("-762..0") };
        foreach (var machine in MachineTemplates.All.Append(limits))
        {
            Assert.Equal(machine, JsonSerializer.Deserialize<MachineProfile>(JsonSerializer.Serialize(machine)));
            foreach (var travel in new[] { machine.X, machine.Y, machine.Z }.OfType<AxisTravel>())
                Assert.Equal(travel, AxisTravel.Parse(travel.ToString()));
        }
    }
}
