using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Help;
using CutSight.Core.Languages;
using CutSight.Core.Machines;
using CutSight.Core.Remote;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>The help of the viewer, made from the pages of the guide: the same in both languages, and only with examples that work.</summary>
public class HelpBookTests
{
    private static readonly HelpBook English = HelpBook.In(Language.English), Romanian = HelpBook.In(Language.Romanian);

    [Fact]
    public void Both_languages_have_the_same_comments_rules_and_keys()
    {
        Assert.Equal(SettingsHelp.Rows.Count, English.Comments.Count);
        Assert.Equal(English.Comments.Select(c => (c.Key, string.Join('|', c.Examples), c.Use)), Romanian.Comments.Select(c => (c.Key, string.Join('|', c.Examples), c.Use)));
        Assert.Equal(English.Rules.Count, Romanian.Rules.Count);
        Assert.Equal(English.Written.Count, Romanian.Written.Count);
        Assert.Equal(English.Mouse.Count, Romanian.Mouse.Count);
        Assert.Equal(English.Keyboard.Select(k => k.Press), Romanian.Keyboard.Select(k => k.Press));
        Assert.Contains(English.Keyboard, k => k.Press == "`F1`");
        Assert.All(English.Comments.Zip(Romanian.Comments), c => Assert.NotEqual(c.First.Text, c.Second.Text));
    }

    [Fact]
    public void Every_comment_is_shown_for_some_program()
    {
        var shown = Enum.GetValues<ToolUse>().SelectMany(English.For).ToHashSet();
        Assert.All(English.Comments, c => Assert.Contains(c, shown));
    }

    [Theory]
    [InlineData(ToolUse.Milling, "STOCK VISE CLAMP CHUCK ROTARY AXES CENTRES T1 G55 MACHINE CONTROL TEMPLATE")]
    [InlineData(ToolUse.Turning, "STOCK CHUCK CHUCK2 TAILSTOCK SPINDLE POLAR T1 G55 MACHINE CONTROL TEMPLATE")]
    [InlineData(ToolUse.Wire, "STOCK G55 WIRE GUIDES RATE MACHINE CONTROL TEMPLATE")]
    public void The_first_page_has_one_line_for_each_thing(ToolUse use, string keys)
    {
        foreach (var book in new[] { English, Romanian })
        {
            var quick = book.Quick(use).ToList();
            Assert.Equal(keys.Split(' '), quick.Select(c => c.Key));
            Assert.All(quick, c => Assert.InRange(c.Short.Length, 5, 145));
            Assert.All(quick, c => Assert.DoesNotContain("](", c.Text));
        }
        Assert.Equal(use == ToolUse.Turning, English.Quick(use).First().Examples[0].StartsWith("STOCK D", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(ToolUse.Milling, false)]
    [InlineData(ToolUse.Milling, true)]
    [InlineData(ToolUse.Turning, false)]
    [InlineData(ToolUse.Turning, true)]
    [InlineData(ToolUse.Wire, false)]
    [InlineData(ToolUse.Wire, true)]
    public void An_example_put_into_a_program_is_read_there(ToolUse use, bool inch)
    {
        var dialect = use switch { ToolUse.Turning => Dialect.FanucLathe, ToolUse.Wire => Dialect.CharmillesRobofil, _ => Dialect.Generic };
        string program = $"%\nO1\n{(inch ? "G20" : "G21")}\nG0 X0 Z5\nM30\n";
        Assert.All(English.For(use).SelectMany(c => c.Examples), example =>
        {
            var setting = new SettingText(SettingsComments.KeyOf(example)!, SettingsComments.InUnits(example, dialect, inch));
            var edit = SettingsComments.Set(program, dialect, [setting]);
            Assert.Null(edit.Refusal);
            string text = edit.Apply();
            Assert.Contains(SettingsComments.Comment(setting.Text, dialect), text);
            var path = Interpreter.Run(text, new InterpreterOptions { Machines = MachineTemplates.All, Dialect = dialect, TemplateSource = _ => ("G21\n(CUTSIGHT CONTROL haas)\n", "Vise 150"), PartSource = EarlierPartTests.Block });
            Assert.Contains(path.Diagnostics, d => d.Line == 2 && d.Text.English.Contains("From the CUTSIGHT comment"));
            Assert.DoesNotContain(path.Diagnostics, d => d.Line == 2 && d.Severity != DiagnosticSeverity.Info);
        });
    }

    [Fact]
    public void An_example_is_converted_to_inches()
    {
        Assert.Equal("STOCK D2.3622 Z-1.5748 Z0", SettingsComments.InUnits("STOCK D60 L40", Dialect.Generic, inch: true));
        Assert.Equal("STOCK D60 L40", SettingsComments.InUnits("STOCK D60 L40", Dialect.Generic, inch: false));
        Assert.Equal("; CUTSIGHT STOCK D60 L40", SettingsComments.Comment("STOCK D60 L40", Dialect.HeidenhainIso));
    }
}
