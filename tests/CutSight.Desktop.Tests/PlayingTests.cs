using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using static CutSight.Desktop.Tests.WindowTests;

namespace CutSight.Desktop.Tests;

/// <summary>The program plays or goes on move by move, while the text is beside it.</summary>
public sealed class PlayingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("cutsight").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(string name, string text)
    {
        string file = Path.Combine(_folder, name);
        File.WriteAllText(file, text);
        return file;
    }

    private static string Rows(int count) => "G21 G90\n(CUTSIGHT T1 D6)\nT1 M6\nG0 X0 Y0 Z5\n"
        + string.Concat(Enumerable.Range(1, count).Select(i => FormattableString.Invariant($"G1 X{i % 2 * 20}. Y{i * 0.1:0.0} F500\n"))) + "M30\n";

    private static void Press(MainWindow window, Key key)
    {
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>As long as the tool takes for some lines.</summary>
    private static async Task PlayOn()
    {
        for (int i = 0; i < 3; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(60, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
    }

    private async Task<(MainWindow Window, ViewerControl View, ProgramText Text)> Play()
    {
        var (window, view, text) = await Open(Write("rows.nc", Rows(600)));
        view.SpeedSlider.Value = Math.Log10(10);
        Click(window, text.Editor.TextArea);
        view.PlayButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await PlayOn();
        return (window, view, text);
    }

    [AvaloniaFact]
    public async Task Caret_goes_along_with_the_tool_until_the_text_is_used()
    {
        var (window, view, text) = await Play();
        int before = text.Editor.TextArea.Caret.Line;
        // At this speed a line takes a little longer than one turn of playing, so the next line can need a second one.
        for (int i = 0; i < 20 && text.Editor.TextArea.Caret.Line <= before; i++)
            await PlayOn();
        Assert.True(text.Editor.TextArea.Caret.Line > before, $"{before}, then {text.Editor.TextArea.Caret.Line}");
        window.Close();
    }

    [AvaloniaFact]
    public async Task What_is_typed_while_the_program_plays_stays_together()
    {
        var (window, view, text) = await Play();
        Press(window, Key.Right); // from here on the caret is that of the keys
        text.Editor.CaretOffset = text.Editor.Document.GetLineByNumber(500).EndOffset;
        foreach (char c in "(CHECK THIS LINE)")
        {
            window.KeyTextInput(c.ToString());
            await PlayOn();
        }
        string[] was = Rows(600).Split('\n'), now = text.Text.Split('\n');
        Assert.Equal(was[499] + "(CHECK THIS LINE)", now[499]);
        Assert.Equal(was.Length, now.Length);
        Assert.Equal([499], Enumerable.Range(0, was.Length).Where(i => was[i] != now[i]));
        Assert.True(view.TimeSlider.Value > 0);
        text.Editor.Undo();
        window.Close();
    }

    [AvaloniaFact]
    public async Task Lines_chosen_while_the_program_plays_stay_chosen()
    {
        var (window, view, text) = await Play();
        window.KeyPress(Key.Down, RawInputModifiers.Shift, PhysicalKey.None, null);
        window.KeyPress(Key.Down, RawInputModifiers.Shift, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
        string chosen = text.Editor.SelectedText;
        Assert.NotEmpty(chosen);
        await PlayOn();
        await PlayOn();
        Assert.Equal(chosen, text.Editor.SelectedText);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(0.04)]  // less than a millisecond each
    [InlineData(0.001)]
    public async Task Steps_go_through_every_move_however_short(double length)
    {
        string program = "G21 G90\nT1 M6 (D6 END MILL)\nG0 X0 Y0 Z5.\nG1 Z-1. F5000\n"
            + string.Concat(Enumerable.Range(1, 40).Select(i => string.Create(CultureInfo.InvariantCulture, $"X{i * length:0.####}\n"))) + "M30\n";
        var (window, view, text) = await Open(Write("steps.nc", program));
        int moves = view.ToolpathInUse.Moves.Count;
        view.ViewHost.Focus();
        var lines = new List<int>();
        for (int i = 0; i < moves; i++)
        {
            Press(window, Key.Right);
            lines.Add(text.Editor.TextArea.Caret.Line - 1);
        }
        Assert.Equal(view.ToolpathInUse.Moves.Select(m => m.Line), lines);
        Assert.Equal(view.TimeSlider.Maximum, view.TimeSlider.Value, 6);
        for (int i = moves - 2; i >= 0; i--)
        {
            Press(window, Key.Left);
            Assert.Equal(view.ToolpathInUse.Moves[i].Line, text.Editor.TextArea.Caret.Line - 1);
        }
        window.Close();
    }

    [AvaloniaTheory]
    [MemberData(nameof(Samples), MemberType = typeof(WindowTests))]
    public async Task Steps_come_to_the_end_of_every_sample(string name)
    {
        var (window, view, _) = await Open(Sample(name));
        int moves = view.ToolpathInUse.Moves.Count;
        if (moves <= 3000) // more take too long here
        {
            view.ViewHost.Focus();
            for (int i = 0; i < moves; i++)
                Press(window, Key.Right);
            Assert.Equal(view.TimeSlider.Maximum, view.TimeSlider.Value, 6);
        }
        window.Close();
    }

    /// <summary>A heavy program takes long to get to a place that is jumped to: the window goes on in between, and the stock comes after.</summary>
    [AvaloniaFact]
    public async Task A_jump_far_ahead_does_not_hold_the_window()
    {
        var (window, view, _) = await Open(Write("rows.nc", Rows(200)), new() { Temporary = true, Language = "en", ShowStock = false });
        view.LongestCut = TimeSpan.Zero;
        view.TimeSlider.Value = view.TimeSlider.Maximum * 0.8;
        view.StockCheck.IsChecked = true;
        view.StockCheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(view.StockIsBehind);
        Assert.False(view.StockFileItem.IsEnabled);
        await Until(() => !view.StockIsBehind);
        Assert.True(view.StockFileItem.IsEnabled);
        Assert.NotNull(view.DrawnStock);
        window.Close();
    }
}
