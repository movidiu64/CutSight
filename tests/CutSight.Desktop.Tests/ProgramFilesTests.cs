using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CutSight.Core.Editing;
using static CutSight.Desktop.Tests.WindowTests;

namespace CutSight.Desktop.Tests;

/// <summary>The programs and their files: saved, closed, written by others meanwhile, and what the viewer keeps for each of them.</summary>
public sealed class ProgramFilesTests : IDisposable
{
    private const string WithoutPoints = "G21 G90\nT1 M6\nG0 X1000 Y0\nG1 Z-1000 F200\nX2000\nM30\n";

    private readonly string _folder = Directory.CreateTempSubdirectory("cutsight").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(string name, string text, Encoding? encoding = null)
    {
        string file = Path.Combine(_folder, name);
        File.WriteAllBytes(file, (encoding ?? new UTF8Encoding(false)).GetBytes(text));
        return file;
    }

    private static void Press(MainWindow window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static MenuItem ControlItem(ViewerControl view, string id) =>
        ((MenuFlyout)view.FindControl<Button>("ControlMenuButton")!.Flyout!).Items.OfType<MenuItem>().First(i => i.Tag as string == id);

    private static double MaxX(ViewerControl view) => Math.Round(view.ToolpathInUse.Bounds.Max.X, 3);

    private static async Task ChooseIncrements(ViewerControl view)
    {
        ControlItem(view, "fanuc-increments").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Until(() => MaxX(view) == 2);
    }

    [AvaloniaFact]
    public async Task Control_chosen_for_a_program_stays_with_it_when_it_is_saved()
    {
        var settings = new ViewerSettings { Temporary = true, Language = "en" };
        var (window, view, text) = await Open(null, settings);
        text.Editor.Document.Text = WithoutPoints;
        await Until(() => MaxX(view) == 2000);
        await ChooseIncrements(view);

        string path = Path.Combine(_folder, "part.nc");
        text.Save(text.Tab, path);
        await Until(() => view.FileTitle.Text == "part.nc");
        Assert.Equal(2, MaxX(view));
        Assert.Equal([ControlChoice.Key(path)], settings.ControlByFile!.Keys);

        // A copy under another name is the same program, and the first one is still there.
        string copy = Path.Combine(_folder, "copy.nc");
        text.Save(text.Tab, copy);
        await Until(() => view.FileTitle.Text == "copy.nc");
        Assert.Equal(2, MaxX(view));
        Assert.Equal(2, settings.ControlByFile!.Count);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Control_of_a_program_that_was_given_up_is_not_that_of_the_next_new_one()
    {
        var settings = new ViewerSettings { Temporary = true, Language = "en", ControlByFile = new() { [ControlChoice.Key("new 1")] = "fanuc-increments" } };
        var (window, view, text) = await Open(null, settings);
        text.Editor.Document.Text = WithoutPoints;
        await Until(() => view.ToolpathInUse.Moves.Count > 0);
        Assert.Equal(2000, MaxX(view)); // not that of a new 1 of another day
        await ChooseIncrements(view);

        text.Close(text.Tab);
        Assert.Equal("new 1", text.Tab.Name);
        Assert.Empty(settings.ControlByFile!);
        text.Editor.Document.Text = WithoutPoints + "\n";
        await Until(() => view.ToolpathInUse.LineCount == 8 && view.ToolpathInUse.Moves.Count > 0);
        Assert.Equal(2000, MaxX(view));
        window.Close();
    }

    [AvaloniaFact]
    public async Task File_that_was_locked_when_the_window_looked_is_read_the_next_time()
    {
        var (window, view, text) = await Open(Write("a.nc", "G21 G90\nG0 X1.\nM30\n"));
        File.WriteAllText(text.Path!, "G21 G90\nG0 X2.55\nM30\n");
        using (new FileStream(text.Path!, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            await view.LookAtFiles();
        Assert.Contains("X1.", text.Text);
        await view.LookAtFiles();
        Assert.Contains("X2.55", text.Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Subprogram_that_was_written_anew_or_came_later_is_read()
    {
        Write("O2001.nc", "O2001\nG1 X10.\nM99\n");
        var (window, view, _) = await Open(Write("main.nc", "O1\nG21 G90\nT1 M6 (D6 END MILL)\nG0 X0 Y0 Z5.\nG1 Z-1. F100\nM98 P2001\nM98 P2002\nG0 Z5.\nM30\n"));
        Assert.Equal(10, MaxX(view));
        var before = view.ToolpathInUse;
        await view.LookAtFiles();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(before, view.ToolpathInUse); // nothing is read for nothing

        Write("O2001.nc", "O2001\nG1 X90.5\nM99\n");
        await view.LookAtFiles();
        await Until(() => MaxX(view) == 90.5);
        Assert.Equal("O2001.nc was changed by another program and read again.", view.SelectionStatus.Text);

        Write("O2002.nc", "O2002\nG1 X120.\nM99\n");
        await view.LookAtFiles();
        await Until(() => MaxX(view) == 120);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Closing_twice_asks_once()
    {
        var (window, view, text) = await Open(Write("a.nc", "G21 G90\nG0 X1.\nM30\n"));
        text.Editor.Document.Insert(0, "(A)");
        window.Close();
        window.Close();
        Dispatcher.UIThread.RunJobs();
        var over = OverlayLayer.GetOverlayLayer(view)!;
        Assert.Single(over.Children);
        Press(window, Key.Escape);
        Assert.Empty(over.Children);
        Assert.True(window.IsVisible);
        window.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Single(over.Children); // and it asks again the next time
        text.Editor.Undo();
        Press(window, Key.Escape);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Names_that_differ_only_in_capitals_are_two_programs_on_Linux()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "one file there");
        var (window, view, text) = await Open(Write("a.nc", "G21 G90\nG1 X100. F100\nX0\nM30\n"));
        view.ViewHost.Focus();
        Press(window, Key.End);
        Assert.True(view.TimeSlider.Value > 0);
        view.OpenProgram(Write("A.nc", "G21 G90\nG1 X200. F100\nX0\nM30\n"));
        await Until(() => view.FileTitle.Text == "A.nc");
        Assert.Equal((2, 0), (text.Tabs.Count, view.TimeSlider.Value));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Lines_to_replace_in_go_along_with_the_text()
    {
        var (window, view, text) = await Open(Write("a.nc", "G1 X1.\nG1 X2.\nG1 X3.\nG1 X4.\nG1 X5.\n"));
        text.FocusText();
        var document = text.Editor.Document;
        text.Editor.Select(document.GetLineByNumber(2).Offset, document.GetLineByNumber(3).EndOffset - document.GetLineByNumber(2).Offset);
        Press(window, Key.H, RawInputModifiers.Control);
        (text.FindBox.Text, text.ReplaceBox.Text) = ("G1", "G0");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, text.Found.Count);
        document.Insert(0, "(ONE)\n(TWO)\n");
        Dispatcher.UIThread.RunJobs();
        text.ReplaceAll();
        Assert.Equal("(ONE)\n(TWO)\nG1 X1.\nG0 X2.\nG0 X3.\nG1 X4.\nG1 X5.\n", text.Text);

        // The whole line is replaced, and is still one of them.
        (text.FindBox.Text, text.ReplaceBox.Text) = ("G0 X3.", "G2 X3.");
        Dispatcher.UIThread.RunJobs();
        text.ReplaceAll();
        text.FindBox.Text = "X";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, text.Found.Count);

        // Taken out, they do not give their place to the lines after them.
        document.Remove(document.GetLineByNumber(4).Offset, document.GetLineByNumber(6).Offset - document.GetLineByNumber(4).Offset);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(text.Found);
        text.Editor.Undo();
        window.Close();
    }

    [AvaloniaFact]
    public async Task What_was_typed_while_an_update_came_is_asked_for_before_the_restart()
    {
        var (window, view, text) = await Open(Write("a.nc", "G21 G90\nG0 X1.\nM30\n"));
        text.Editor.Document.Insert(0, "(TYPED MEANWHILE)\n");
        var restart = view.RestartWhenSaved();
        Dispatcher.UIThread.RunJobs();
        Assert.Single(OverlayLayer.GetOverlayLayer(view)!.Children);
        Press(window, Key.Escape); // the window stays, with the text
        await restart;
        Assert.True(window.IsVisible && text.Unsaved);
        Assert.Equal("The new version is in place. It starts with the next start of CutSight.", view.SettingsCard.UpdateText.Text);
        text.Editor.Undo();
        window.Close();
    }

    [AvaloniaFact]
    public async Task Stock_of_an_ANSI_file_is_the_same_in_the_comparison_with_itself()
    {
        const string Part = "G21 G90\n(CUTSIGHT STOCK X-20 Y-20 Z-10 X60 Y40 Z0)\nT2 M6 (FREZA Ø16)\nS1000 M3\nG0 X0 Y0 Z5.\nG1 Z-5. F100\nG1 X40.\nG0 Z50.\nM30\n";
        string other = Write("b.nc", Part, Encoding.Latin1);
        var (window, view, _) = await Open(Write("a.nc", Part, Encoding.Latin1), new() { Temporary = true, Language = "en", ShowStock = true, StockCells = 200 });
        await Until(() => view.StockRunInUse is not null);
        view.CompareWithProgram(other);
        await Until(() => view.OtherToolpath is not null);
        Assert.Equal(16, view.OtherToolpath!.Tools[2].Diameter);
        window.Close();
    }

    /// <summary>The questions have the size of the texts in the settings, as the cards.</summary>
    [AvaloniaFact]
    public async Task Questions_are_as_large_as_the_other_texts()
    {
        var (window, view, text) = await Open(Write("a.nc", "G21 G90\nG0 X1.\nM30\n"), new() { Temporary = true, Language = "en", InterfaceScale = 1.5 });
        text.Editor.Document.Insert(0, "(A)");
        window.Close();
        Dispatcher.UIThread.RunJobs();
        var save = OverlayLayer.GetOverlayLayer(view)!.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Save");
        Assert.Equal(15, save.TranslatePoint(new Point(10, 0), window)!.Value.X - save.TranslatePoint(default, window)!.Value.X, 3);
        text.Editor.Undo();
        Press(window, Key.Escape);
        window.Close();
    }
}
