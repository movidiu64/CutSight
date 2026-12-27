using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CutSight.Core.Editing;
using static CutSight.Desktop.Tests.WindowTests;

namespace CutSight.Desktop.Tests;

/// <summary>What the editor remembers of its programs from one start to the next.</summary>
public sealed class KeptProgramsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("cutsight").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private KeptPrograms Kept() => new(Path.Combine(_folder, "settings", "programs.json"));

    private string Write(string name, int x)
    {
        string file = Path.Combine(_folder, name);
        File.WriteAllText(file, $"%\nO1\nG21 G90\nT1 M6 (D10 END MILL)\nG0 X{x}. Y0 Z5.\nG1 Z-1. F200\nM30\n%");
        return file;
    }

    private static async Task Close(MainWindow window)
    {
        window.Close();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
    }

    private static List<string> Names(ProgramText text) => [.. text.Tabs.Select(t => t.Name)];

    private static List<string> Offered(ViewerControl view)
    {
        view.FindControl<MenuItem>("RecentItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        return [.. view.RecentMenu.Items.OfType<MenuItem>().Skip(1).SkipLast(1).Select(i => ((TextBlock)i.Header!).Text!)];
    }

    /// <summary>Three programs open, the second one in front with the caret on its fifth line, and the window closed.</summary>
    private async Task WorkOnThree()
    {
        var (window, view, text) = await Open(Write("a.nc", 1), kept: Kept());
        view.OpenProgram(Write("b.nc", 2));
        view.OpenProgram(Write("c.nc", 3));
        text.Select(text.Tabs[1]);
        text.Editor.TextArea.Caret.Line = 5;
        await Close(window);
    }

    [AvaloniaFact]
    public async Task The_programs_of_the_last_time_are_open_again_and_read_only_when_they_are_chosen()
    {
        await WorkOnThree();
        var (window, view, text) = await Open(null, kept: Kept());
        await Until(() => view.FileTitle.Text == "b.nc");
        Assert.Equal(["a.nc", "b.nc", "c.nc"], Names(text));
        Assert.Equal([true, false, true], text.Tabs.Select(t => t.Waits));
        Assert.Equal(5, text.Editor.TextArea.Caret.Line);
        Assert.Contains("X2.", text.Text);
        Assert.DoesNotContain(text.Tabs, t => t.Unsaved);

        // As the file is now, not as it was at the start of the window.
        Write("c.nc", 33);
        text.Select(text.Tabs[2]);
        await Until(() => view.FileTitle.Text == "c.nc");
        Assert.Contains("X33.", text.Text);
        text.Editor.Undo(); // the reading of the file is no change of the user
        Assert.Contains("X33.", text.Text);
        await Close(window);

        // What was never looked at is still there the next time.
        var (next, again, tabs) = await Open(null, kept: Kept());
        await Until(() => again.FileTitle.Text == "c.nc");
        Assert.Equal(["a.nc", "b.nc", "c.nc"], Names(tabs));
        Assert.Equal(4, tabs.LineOf(tabs.Tabs[1]));
        await Close(next);
    }

    [AvaloniaFact]
    public async Task A_program_that_is_asked_for_comes_in_front_of_those_of_the_last_time()
    {
        await WorkOnThree();
        var (window, view, text) = await Open(Write("d.nc", 4), kept: Kept());
        await Until(() => text.Tabs.Count == 4);
        Assert.Equal(["a.nc", "b.nc", "c.nc", "d.nc"], Names(text));
        Assert.Equal("d.nc", text.Tab.Name);
        view.OpenProgram(Path.Combine(_folder, "a.nc")); // its tab waits: it is filled, not made twice
        Assert.Equal((4, "a.nc", false), (text.Tabs.Count, text.Tab.Name, text.Tab.Waits));
        Assert.Contains("X1.", text.Text);
        await Close(window);
    }

    [AvaloniaFact]
    public async Task Files_that_are_gone_do_not_come_back()
    {
        await WorkOnThree();
        File.Delete(Path.Combine(_folder, "b.nc"));
        var (window, view, text) = await Open(null, kept: Kept());
        await Until(() => view.FileTitle.Text == "a.nc");
        Assert.Equal(["a.nc", "c.nc"], Names(text));

        // Deleted while its tab waits: said, and the tab goes.
        string? told = null;
        text.Unreadable += (tab, _) => told = tab.Name;
        File.Delete(Path.Combine(_folder, "c.nc"));
        text.Close(text.Tab);
        Assert.Equal("c.nc", told);
        Assert.True(Assert.Single(text.Tabs).IsBlank);
        await Close(window);
    }

    [AvaloniaFact]
    public async Task With_the_setting_off_the_window_starts_empty_and_the_recent_ones_are_still_offered()
    {
        await WorkOnThree();
        var (window, view, text) = await Open(null, new ViewerSettings { Temporary = true, Language = "en", OpenLastPrograms = false }, Kept());
        await Until(() => view.FindControl<MenuItem>("RecentItem")!.IsEnabled);
        Assert.True(Assert.Single(text.Tabs).IsBlank);
        Assert.Equal(["c.nc", "b.nc", "a.nc"], Offered(view));

        view.RecentMenu.Items.OfType<MenuItem>().ElementAt(2).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Until(() => view.FileTitle.Text == "b.nc");
        Assert.Equal(["c.nc", "a.nc"], Offered(view)); // the open one is in its tab
        view.RecentMenu.Hide();

        text.FocusText();
        window.KeyPress(Key.W, RawInputModifiers.Control, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(text.Tab.IsBlank);
        window.KeyPress(Key.T, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.None, null);
        await Until(() => view.FileTitle.Text == "b.nc");
        await Close(window);
    }

    [AvaloniaFact]
    public async Task A_second_window_leaves_the_programs_to_the_first_one()
    {
        await WorkOnThree();
        var (first, view, _) = await Open(null, kept: Kept());
        await Until(() => view.FileTitle.Text == "b.nc");
        var (second, _, text) = await Open(Write("d.nc", 4), kept: Kept());
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(["d.nc"], Names(text));
        await Close(second);
        await Close(first);
        Assert.Equal(["a.nc", "b.nc", "c.nc"], Kept().Read().Last.Select(l => Path.GetFileName(l.Path)));
        Assert.Equal("d.nc", Path.GetFileName(Kept().Read().Recent[0])); // the recent ones are of all windows
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_an_empty_history()
    {
        using var kept = Kept();
        kept.Change(h => h.With("/a.nc"));
        File.WriteAllText(Path.Combine(_folder, "settings", "programs.json"), "{ \"Recent\": [null, \"/b.nc\"], \"Last\": [null] }");
        Assert.Equal(["/b.nc"], kept.Read().Recent);
        Assert.Empty(kept.Read().Last);
        File.WriteAllText(Path.Combine(_folder, "settings", "programs.json"), "not JSON");
        Assert.Empty(kept.Read().Recent);
    }
}
