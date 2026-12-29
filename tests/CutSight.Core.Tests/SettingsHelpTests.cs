using System.Text;
using System.Text.RegularExpressions;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machines;
using CutSight.Core.Machining;
using CutSight.Core.Remote;

namespace CutSight.Core.Tests;

/// <summary>The CUTSIGHT comments as AI programs are told about them, and what they get wrong most: the middle of a vise.</summary>
public class SettingsHelpTests
{
    [Fact]
    public void Every_comment_that_is_read_is_explained()
    {
        // The words as the reader has them: STOCK|VISE|…|RATE|G…
        string words = Regex.Match(ProgramSettings.Entry.ToString(), @"\(\?<key>(?<words>[A-Z0-9|]+)\|G").Groups["words"].Value;
        var all = words.Split('|').Append("T3").Append("G55").Append("G54.1 P2").ToList();
        Assert.True(all.Count > 9);
        Assert.All(all, word =>
        {
            string? help = SettingsHelp.For(word);
            Assert.NotNull(help);
            Assert.Contains("`" + Regex.Match(word, "^[A-Z]+").Value, help);
            Assert.True(help.Length < SettingsHelp.For(null)!.Length);
        });
        Assert.All(all, word => Assert.Contains(Regex.Match(word, "^[A-Z]+").Value, SettingsHelp.Words));
    }

    [Fact]
    public void Every_example_is_read_without_a_warning()
    {
        var examples = SettingsHelp.Rows.SelectMany(r => SettingsHelp.Quoted().Matches(r.Row).Select(m => (Text: m.Groups[1].Value, Lathe: r.Row.Contains("A lathe tool") || r.Row.Contains("On a lathe"))))
            .Where(e => e.Text.Contains(' ') && ProgramSettings.KeyOf(e.Text) is not null).ToList();
        Assert.True(examples.Count >= SettingsHelp.Rows.Count);
        Assert.All(examples, e =>
        {
            var path = Interpreter.Run($"G21\n(CUTSIGHT {e.Text})\nG0 X0 Z5\nM30",
                new InterpreterOptions { Machines = MachineTemplates.All, Dialect = e.Lathe ? Dialect.FanucLathe : Dialect.Generic, TemplateSource = _ => ("G21\n(CUTSIGHT CONTROL haas)\n", "Vise 150"), PartSource = EarlierPartTests.Block });
            Assert.Contains(path.Diagnostics, d => d.Line == 1 && d.Text.English.Contains("From the CUTSIGHT comment"));
            Assert.DoesNotContain(path.Diagnostics, d => d.Line == 1 && d.Severity != DiagnosticSeverity.Info);
        });
    }

    [Fact]
    public void One_word_can_be_asked_in_many_ways()
    {
        Assert.Equal(SettingsHelp.For("VISE"), SettingsHelp.For(" (cutsight vise "));
        Assert.DoesNotContain("`CLAMP", SettingsHelp.For("VISE"));
        Assert.Contains("`T1", SettingsHelp.For("holder"));
        Assert.Null(SettingsHelp.For("TURRET"));
        Assert.DoesNotContain("](", SettingsHelp.For(""));
        Assert.DoesNotContain("Written by the viewer", SettingsHelp.For(null));
    }

    [Theory]
    [InlineData(false, 150, null, null)] // wider than the stock
    [InlineData(false, 60, null, null)] // the stock is longer than the jaws
    [InlineData(false, 60, 40.0, null)]
    [InlineData(false, 60, 200.0, "do not touch")]
    [InlineData(false, 60, 5.0, null)] // 35 of 60
    [InlineData(false, 60, -10.0, "hold only 20 mm")]
    [InlineData(false, 150, -50.0, "hold only 25 mm")]
    [InlineData(true, 60, 40.0, null)] // the middle in Y
    [InlineData(true, 60, 120.0, "do not touch")]
    public void Jaws_beside_the_stock_are_told(bool alongX, double width, double? centre, string? said)
    {
        var stock = new StockBox(new Vec3(0, 0, -20), new Vec3(120, 80, 0));
        var message = new Vise(alongX, -12, width, 40, centre).Misplaced(stock);
        if (said is null)
            Assert.Null(message);
        else
            Assert.Contains(said, message!.English);
    }

    [Fact]
    public void A_round_stock_is_held_at_its_middle()
    {
        var bar = StockBox.Cylinder(0, 0, 60, -40, 0);
        Assert.Null(new Vise(false, -10, 40, 30).Misplaced(bar));
        Assert.Null(new Vise(false, -10, 40, 30, 19).Misplaced(bar));
        Assert.Contains("do not touch", new Vise(false, -10, 40, 30, 21).Misplaced(bar)!.English);
        Assert.Null(new Vise(false, -40, 40, 30, 200).Misplaced(bar)); // under the stock: that is told already
    }

    [Fact]
    public void A_file_holds_the_text_that_an_editor_shows_of_it()
    {
        var ansi = ProgramFile.Read([.. "(PIES"u8, 0xC3, .. ")\r\nG0 X1\r\n"u8]);
        Assert.True(ansi.Holds("(PIESĂ)\r\nG0 X1\r\n"));
        Assert.True(ansi.Holds("(PIESĂ)\nG0 X1\n"));
        Assert.False(ansi.Holds("(PIESĂ)\r\nG0 X2\r\n"));
        Assert.False(ansi.Holds("(PIES)\r\nG0 X1\r\n"));
        Assert.True(ProgramFile.Read(Encoding.UTF8.GetPreamble().Concat("G0 X1"u8.ToArray()).ToArray()).Holds("G0 X1"));
    }
}
