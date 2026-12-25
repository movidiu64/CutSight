using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machines;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>CUTSIGHT TEMPLATE: a program takes from a saved template what it does not say itself.</summary>
public class TemplateCommentTests
{
    private const string Vise = "G21\n(CUTSIGHT MACHINE Haas VF-2)\n(CUTSIGHT STOCK X0 Y0 Z-20 X100 Y80 Z0)\n(CUTSIGHT VISE Y Z-12 W150 T40)\n(CUTSIGHT ROTARY Y0 Z-25)\n(CUTSIGHT G55 X100)\n(CUTSIGHT T1 D16 FL40)\n(CUTSIGHT T2 D8 FL20 SO35)\n";
    private const string Cut = "G21 G90\nT1 M6\nG0 X0 Y0 Z5\nG1 Z-2 F200\nX50\nT2 M6\nG0 X0 Y0 Z5\nG1 Z-2 F200\nX50\nM30\n";

    private static Toolpath Run(string program, string template = Vise, Func<InterpreterOptions, InterpreterOptions>? with = null)
    {
        var options = new InterpreterOptions
        {
            Machines = MachineTemplates.All,
            TemplateSource = name => TemplateName.Find(["Vise 150", "Bară D50"], name) is { } saved ? (template, saved) : null,
        };
        return Interpreter.Run(program, with?.Invoke(options) ?? options);
    }

    [Fact]
    public void One_comment_brings_the_whole_setup()
    {
        var path = Run("(CUTSIGHT TEMPLATE VISE 150)\n" + Cut);
        var settings = path.Settings!;
        Assert.Equal(("Vise 150", "Haas VF-2"), (settings.Template, settings.Machine));
        Assert.Equal(new StockBox(new Vec3(0, 0, -20), new Vec3(100, 80, 0)), settings.Stock);
        Assert.Equal(-12, settings.Fixture.Vise!.Top);
        Assert.Equal(-25, settings.Rotary!.Z);
        Assert.Equal(100, settings.WorkOffsets[55].X);
        Assert.True(settings.StockFromTemplate && settings.FixtureFromTemplate);
        Assert.Equal((16, 8), (path.Tools[1].Diameter, path.Tools[2].Diameter));
        Assert.Contains(path.Diagnostics, d => d.Line == 0 && d.Message.Contains("is from the template \"Vise 150\""));
        Assert.DoesNotContain(path.Diagnostics, d => d.Line == 0 && d.Severity != DiagnosticSeverity.Info);
    }

    [Fact]
    public void What_the_program_says_itself_wins()
    {
        var path = Run("(CUTSIGHT TEMPLATE Vise 150)\n(CUTSIGHT STOCK D60 L40)\n(CUTSIGHT CLAMP X-20 Y10 Z-20 X15 Y40 Z12)\n(CUTSIGHT T1 D10)\n(T2 D8. CR=0. - FLAT END MILL)\n" + Cut);
        var settings = path.Settings!;
        Assert.Equal(60, settings.Stock!.Diameter);
        Assert.False(settings.StockFromTemplate || settings.FixtureFromTemplate);
        Assert.Null(settings.Fixture.Vise);
        Assert.Single(settings.Fixture.Clamps);
        Assert.Equal((10, 0), (path.Tools[1].Diameter, path.Tools[1].FluteLength));
        Assert.Equal((8, 35), (path.Tools[2].Diameter, path.Tools[2].StickOut)); // the same tool: the template completes it
    }

    [Fact]
    public void A_tool_of_another_size_in_a_plain_comment_is_not_replaced()
    {
        var path = Run("(CUTSIGHT TEMPLATE Vise 150)\n(T1 D=6. CR=0. - FLAT END MILL)\n" + Cut);
        Assert.Equal((6, 0), (path.Tools[1].Diameter, path.Tools[1].FluteLength));
        Assert.Contains(path.Diagnostics, d => d.Message.Contains("Ø16 mm in the template \"Vise 150\""));
    }

    [Fact]
    public void Tools_set_for_this_program_win_over_those_of_the_template()
    {
        var path = Run("(CUTSIGHT TEMPLATE Vise 150)\n" + Cut, with: o => o with { Tools = new Dictionary<int, ToolDefinition> { [1] = ToolDefinition.Default(1, 12), [2] = ToolDefinition.Default(2, 3) }, SetTools = new HashSet<int> { 1 } });
        Assert.Equal((12, 8), (path.Tools[1].Diameter, path.Tools[2].Diameter)); // T2 is only of the tool table
    }

    [Fact]
    public void No_fixture_in_the_program_leaves_out_the_one_of_the_template() =>
        Assert.True(Run("(CUTSIGHT TEMPLATE Vise 150)\n(CUTSIGHT FIXTURE NONE)\n" + Cut).Settings is { NoFixture: true, FixtureFromTemplate: false, Fixture.IsEmpty: true });

    [Fact]
    public void The_template_has_its_own_units()
    {
        var path = Run("(CUTSIGHT TEMPLATE Vise 150)\n(CUTSIGHT T3 D0.5)\n" + Cut.Replace("G21", "G20"));
        Assert.Equal(100, path.Settings!.Stock!.Max.X);
        Assert.Equal(12.7, path.Settings.Tools[3].Diameter, 6);
        Assert.Equal(2540, Run("(CUTSIGHT TEMPLATE Vise 150)\n" + Cut, Vise.Replace("G21", "G20")).Settings!.Stock!.Max.X, 6);
    }

    [Fact]
    public void The_control_of_the_template_reads_the_program()
    {
        var path = Run("(CUTSIGHT TEMPLATE Vise 150)\n(T1 CNMG120408)\nG21\nG0 X50 Z5\nG1 Z-20 F0.2\nM30\n", "G21\n(CUTSIGHT CONTROL haas-lathe)\n(CUTSIGHT STOCK D50 L80)\n(CUTSIGHT CHUCK D160 Z-70)\n(CUTSIGHT T1 DNMG150608)\n");
        Assert.True(path.IsTurning);
        Assert.Equal(-70, path.Settings!.Fixture.Chuck!.Face);
        Assert.Empty(path.Settings.TemplateTools);
        Assert.Contains(path.Diagnostics, d => d.Message.Contains("are not used on a lathe"));
        // The machine that the program names brings its own control.
        Assert.Null(Run("(CUTSIGHT MACHINE Haas VF-2)\n(CUTSIGHT TEMPLATE Vise 150)\n" + Cut, "(CUTSIGHT CONTROL linuxcnc)").Settings!.Control);
    }

    [Fact]
    public void What_cannot_be_used_is_told()
    {
        Assert.Contains(Run("(CUTSIGHT TEMPLATE Other)\n" + Cut).Diagnostics, d => d is { Line: 0, Severity: DiagnosticSeverity.Warning } && d.Message.Contains("no template \"Other\""));
        Assert.Contains(Interpreter.Run("(CUTSIGHT TEMPLATE Vise 150)\n" + Cut).Diagnostics, d => d.Message.Contains("no template"));
        Assert.Contains(Run("(CUTSIGHT TEMPLATE)\n" + Cut).Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("takes the name of a template"));
        Assert.Contains(Run("(CUTSIGHT TEMPLATE Vise 150)\n" + Cut, "G21\n").Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("has no CUTSIGHT comments"));
        Assert.Contains(Run("G21\n(CUTSIGHT TEMPLATE Vise 150)\n" + Cut, "G21\n(CUTSIGHT STOCK X5)\n").Diagnostics,
            d => d is { Line: 1, Severity: DiagnosticSeverity.Warning } && d.Message.StartsWith("Template \"Vise 150\", line 2: ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("VISE 150", "Vise 150")]
    [InlineData("vise-150", "Vise 150")]
    [InlineData("BARA D50", "Bară D50")]
    [InlineData("Vise 15", null)]
    [InlineData("", null)]
    public void A_name_is_found_by_its_letters_and_digits(string written, string? found) =>
        Assert.Equal(found, TemplateName.Find(["Vise 150", "Bară D50", "A 1", "A-1"], written));

    [Fact]
    public void Two_names_alike_are_not_guessed_between()
    {
        Assert.Null(TemplateName.Find(["A 1", "A-1"], "A1"));
        Assert.Equal("A-1", TemplateName.Find(["A 1", "A-1"], "a-1"));
    }

    [Fact]
    public void The_name_is_written_as_a_comment_can_carry_it()
    {
        Assert.Equal(new SettingText("TEMPLATE", "TEMPLATE Bara D50 lunga"), SettingsComments.ForTemplate("Bară D50 (lungă)"));
        Assert.Equal("Bară D50 (lungă)", TemplateName.Find(["Bară D50 (lungă)"], "Bara D50 lunga"));
        Assert.Null(SettingsComments.ForTemplate("()"));
        Assert.Equal("O1\n(CUTSIGHT TEMPLATE Vise 150)\n(CUTSIGHT MACHINE Haas VF-2)\n" + Cut,
            SettingsComments.Set("O1\n(CUTSIGHT MACHINE Haas VF-2)\n" + Cut, Dialect.Haas, [SettingsComments.ForTemplate("Vise 150")!.Value]).Apply());
    }

    [Fact]
    public void The_setup_on_the_screen_is_saved_without_a_comment_in_the_program()
    {
        var stock = new StockBox(new Vec3(0, 0, -20), new Vec3(100, 80, 0));
        var used = SettingsComments.InUse(Interpreter.Run(Cut), new InterpreterOptions(), stock, new SimpleFixture(new Vise(false, -12, 150, 40), []), "HAAS VF-2", null);
        string template = SettingsComments.AsTemplate(SettingsComments.OnScreen(used, []), inch: false)!;
        Assert.Equal("G21\r\n(CUTSIGHT MACHINE HAAS VF-2)\r\n(CUTSIGHT STOCK X0 Y0 Z-20 X100 Y80 Z0)\r\n(CUTSIGHT VISE Y Z-12 W150 T40)\r\n", template);
        Assert.Equal(stock, Run("(CUTSIGHT TEMPLATE Vise 150)\n" + Cut, template).Settings!.Stock);

        // What stands in the program and is not in use goes along; another fixture and the name of a template do not.
        var all = SettingsComments.OnScreen(used, SettingsComments.Of("(CUTSIGHT T9 D6)\n(CUTSIGHT CLAMP X0 Y0 Z0 X1 Y1 Z1)\n(CUTSIGHT TEMPLATE X)\n(CUTSIGHT STOCK D60 L40)\n"));
        Assert.Equal([.. used.Select(s => s.Key), "T9"], all.Select(s => s.Key));
        Assert.Null(SettingsComments.AsTemplate([new SettingText("TEMPLATE", "TEMPLATE X")], inch: false));
    }

    [Theory]
    [InlineData("STOCK X0 Y0 Z-20 X100 Y80 Z0", true)]
    [InlineData("STOCK D60 L40", true)]
    [InlineData("CHUCK D160 Z-70", true)]
    [InlineData("T3 D10 FL30", true)]
    [InlineData("G55 X100", true)]
    [InlineData("FIXTURE NONE", true)]
    [InlineData("MACHINE Haas VF-2", true)]
    [InlineData("CHUCK D160", false)]
    [InlineData("VISE what", false)]
    [InlineData("SOMETHING X1", false)]
    [InlineData("", false)]
    [InlineData("TEMPLATE Vise 150", false)]
    [InlineData("MACHINE Haas (VF-2)", false)]
    public void A_value_typed_into_a_template_is_checked(string text, bool right) => Assert.Equal(right, SettingsComments.Wrong(text) is null);

    [Fact]
    public void The_values_come_in_the_place_of_the_name()
    {
        const string Named = "(CUTSIGHT TEMPLATE Vise 150)\n" + Cut;
        var kinds = new HashSet<SettingsKind> { SettingsKind.Fixture };
        Assert.Equal("(CUTSIGHT VISE Y Z-12 W150 T40)\n" + Cut, SettingsComments.Insert(Named, Dialect.Haas, false, Vise, kinds, insteadOfNamed: true).Apply());
        Assert.Contains("TEMPLATE Vise 150", SettingsComments.Insert(Named, Dialect.Haas, false, Vise, kinds).Apply());
    }

    [Fact]
    public void Shifting_the_program_tells_that_the_template_stays() =>
        Assert.Contains(OriginShift.Run("(CUTSIGHT TEMPLATE Vise 150)\n" + Cut, new Vec3(10, 0, 0)).Notes, n => n.Line == 0 && n.Text.English.Contains("template"));
}
