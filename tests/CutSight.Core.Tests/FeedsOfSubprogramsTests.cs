using CutSight.Core.Editing;
using CutSight.Core.GCode;

namespace CutSight.Core.Tests;

/// <summary>Feeds and speeds by percent where a tool runs lines that are not its own, or goes on with the feed of another tool.</summary>
public class FeedsOfSubprogramsTests
{
    private const string Head = "G21 G90 G54\nT1 M6\nS1000 M3\nG0 X0 Y0\nG43 Z5 H1\n";

    private static string Done(ProgramEdit edit)
    {
        Assert.True(edit.Refusal is null, edit.Refusal?.English);
        return edit.Apply();
    }

    [Fact]
    public void The_speed_stays_when_the_thread_is_in_a_subprogram()
    {
        string program = "O1\n" + Head.Replace("S1000", "S500") + "M98 P100\nG0 Z50\nT2 M6\nS800 M3\nG0 X0 Y0\nG43 Z5 H2\nG1 Z-1 F200\nX10\nG0 Z50\nM30\n";
        const string Thread = "O100\nG84 Z-10 R2 F625\nX20\nG80\nM99\n";
        foreach (int? tool in new int?[] { null, 1 })
        {
            string faster = Done(FeedsByPercent.Run(program + Thread, 100, 120, tool));
            Assert.Contains("S500 M3", faster);
            Assert.Contains("F625", faster);
            Assert.Contains(tool is null ? "S960 M3" : "S800 M3", faster);
        }
        // The same when it is in another file.
        var beside = new InterpreterOptions { SubprogramSource = n => n == 100 ? (Thread, "O0100.nc") : null };
        Assert.Contains("S500 M3", Done(FeedsByPercent.Run(program, 100, 120, null, beside)));
        // And nobody knows when it is not there.
        Assert.Contains(FeedsByPercent.Run(program, 100, 120).Notes, n => n.Line == 6 && n.Text.English.Contains("not found"));
    }

    [Fact]
    public void A_tool_that_goes_on_with_the_feed_of_the_one_before_is_named()
    {
        string program = Head + "G1 Z-1 F100\nX10\nG0 Z50\nT2 M6\nS2000 M3\nG0 X0 Y0\nG43 Z5 H2\nG1 Z-1\nX10\nG0 Z50\nM30\n";
        var edit = FeedsByPercent.Run(program, 50, 100, tool: 1);
        Assert.Contains("F50", Done(edit));
        Assert.Contains(edit.Notes, n => n.Line == 12 && n.Text.English.Contains("T2 changes too"));
        edit = FeedsByPercent.Run(program, 50, 100, tool: 2);
        Assert.True(edit.IsEmpty);
        Assert.Contains(edit.Notes, n => n.Line == 12 && n.Text.English.Contains("no feed of its own"));
        // With a feed for each revolution a thread keeps its pitch at another speed.
        edit = FeedsByPercent.Run("G21 G18 G40 G99\nT0101\nG97 S1000 M3\nG0 X42. Z2.\nG1 Z-20. F0.1\nG0 X100. Z50.\nT0303\nG0 X24. Z4.\nG92 X19. Z-8. F1.5\nG0 X100. Z50.\nM30\n", 100, 120);
        Assert.Contains("S1200", Done(edit));
        Assert.Contains(edit.Notes, n => n.Line == 8 && n.Text.English.Contains("T3 changes too"));
        // A thread must not get the other feed.
        Assert.NotNull(FeedsByPercent.Run(program.Replace("G1 Z-1\nX10\nG0 Z50\nM30", "G84 Z-1 R2\nG80\nG0 Z50\nM30"), 50, 100, tool: 1).Refusal);
    }

    [Fact]
    public void The_feeds_of_a_subprogram_that_stay_are_named()
    {
        string program = "O1\n" + Head + "M98 P100\nG0 Z50\nT2 M6\nS800 M3\nG0 X0 Y0\nG43 Z5 H2\nG1 Z-1 F200\nG0 Z50\nM30\nO100\nG1 Z-10 F600\nX20\nG0 Z10\nM99\n";
        var edit = FeedsByPercent.Run(program, 50, 100, tool: 1);
        Assert.Contains(edit.Notes, n => n.Line == 16 && n.Text.English.Contains("feeds and speeds stay"));
        Assert.Empty(FeedsByPercent.Run(program, 50, 100, tool: 2).Notes);
        Assert.Contains("F300", Done(FeedsByPercent.Run(program, 50, 100)));
    }
}
