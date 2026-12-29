using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using CutSight.Core.Bridge;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Setup;
using CutSight.Desktop;
using CutSight.Desktop.Tests;

[assembly: AvaloniaTestApplication(typeof(TestApp))]

namespace CutSight.Desktop.Tests;

public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).WithInterFont();
}

/// <summary>
/// The window without a screen: the mouse and the keys go to it as from the system, and what it shows is read back. Runs on any system.
/// There is no OpenGL here, so the 3D view itself is not drawn. The pages have their own check: CutSight.Desktop --pictures.
/// </summary>
public sealed class WindowTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("cutsight").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>
    /// A program that asks for more cutting than there is time for runs slower, and its stock does not fall behind until one picture takes a
    /// long stop. The stock costs so many ms for each picture and for each second of the program; it waits as long as it took.
    /// </summary>
    [Theory]
    [InlineData(19, 5, 15, 19)]   // there is time enough: as fast as asked for
    [InlineData(28, 6, 30, 5)]    // the short moves of a leaning tool
    [InlineData(19, 15, 60, 1.9)] // the same in a fine grid
    [InlineData(1000, 5, 1, 100)]
    public void Playing_slows_down_before_the_stock_falls_behind(double speed, double each, double second, double atLeast)
    {
        double pace = 60, cost = 5;
        for (int picture = 0; picture < 200; picture++)
        {
            double between = (2 * cost + 16) / 1000; // seconds: the cut, as long again without one, and a picture
            cost = each + second * Math.Min(speed, pace) * between;
            Assert.True(cost < 150, $"picture {picture}: {cost:0} ms at {pace:0.0}");
            pace = ViewerControl.PaceAfter(pace, speed, cost, moves: 20);
        }
        Assert.True(cost <= 60, $"{cost:0} ms");
        Assert.True(Math.Min(speed, pace) >= atLeast, $"{pace:0.0}");
    }

    [Fact]
    public void Playing_is_not_slowed_down_where_that_does_not_help()
    {
        double pace = 1000;
        for (int picture = 0; picture < 50; picture++)
            pace = ViewerControl.PaceAfter(pace, 1000, 90, moves: 1); // a large cutter: every picture costs the same
        Assert.Equal(250, pace);
        Assert.Equal(10, ViewerControl.PaceAfter(10, 10, 90, moves: 1));
    }

    /// <summary>Without a graphics card every picture takes long, however little of the program is in it.</summary>
    [Theory]
    [InlineData(35)]
    [InlineData(90)]
    public void Playing_gets_faster_again_where_every_picture_takes_long(double cost)
    {
        double pace = 60;
        for (int picture = 0; picture < 20; picture++)
            pace = ViewerControl.PaceAfter(pace, 0.1, cost, moves: 1); // as slow as the slider goes
        for (int picture = 0; picture < 5; picture++)
            pace = ViewerControl.PaceAfter(pace, 10, 90, moves: 20);
        for (int picture = 0; picture < 20; picture++)
            pace = ViewerControl.PaceAfter(pace, 10, cost, moves: 1);
        Assert.True(pace >= 10, $"{pace:0.0}");
    }

    [AvaloniaFact]
    public async Task Speed_that_is_chosen_while_the_program_plays_counts_at_once()
    {
        var (window, view, _) = await Open(Sample("guide-plate.nc"));
        view.SpeedSlider.Value = 1;
        view.PlayButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        view.LimitPace(0.1);
        Assert.Equal(0.1, view.Pace);
        view.SpeedSlider.Value = Math.Log10(50);
        Assert.Equal(50, view.Pace, 6);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Program_is_read_and_shown()
    {
        var (window, view, text) = await Open(Sample("guide-plate.nc"));
        Assert.Equal(3, view.OperationsList.ItemCount);
        Assert.StartsWith("O1100", text.Text.Split('\n')[1]);
        Assert.Equal("guide-plate.nc – CutSight", window.Title);
        window.Close();
    }

    /// <summary>There is no OpenGL here, as nothing is drawn while the window is minimised: each stock that was replaced used to stay until the next picture.</summary>
    [AvaloniaFact]
    public async Task Stock_that_was_never_drawn_does_not_wait_for_a_picture()
    {
        var (window, view, _) = await Open(Sample("guide-plate.nc"), new() { Temporary = true, Language = "en", ShowStock = true });
        foreach (string name in new[] { "mill-3axis-pocket-profile.nc", "turn-shaft-fanuc.nc", "guide-plate.nc", "turn-shaft-fanuc.nc" })
        {
            var before = view.DrawnStock;
            view.OpenProgram(Sample(name));
            await Until(() => view.FileTitle.Text == name && view.DrawnStock is { } now && !ReferenceEquals(now, before));
            Assert.Equal(0, view.WaitingForCard);
        }
        window.Close();
    }

    [AvaloniaFact]
    public async Task Texts_have_the_font_of_the_system_not_that_of_the_theme()
    {
        var (window, view, _) = await Open(Sample("guide-plate.nc"));
        Assert.Equal(FontFamily.DefaultFontFamilyName, window.FontFamily.Name);
        Assert.Equal(FontFamily.DefaultFontFamilyName, view.OperationsList.FontFamily.Name);
        window.Close();
    }

    /// <summary>The cube and the sizes were made anew after the layout of each picture, and so were missing for as long as the view kept turning.</summary>
    [AvaloniaFact]
    public async Task Cube_is_seen_in_every_picture_while_the_view_turns()
    {
        var (window, view, _) = await Open(Sample("guide-plate.nc"));
        view.View.Preparing += view.View_Prepare; // left out with temporary settings
        var at = view.ViewHost.TranslatePoint(new Point(view.ViewHost.Bounds.Width / 2, view.ViewHost.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        Control? before = null;
        for (int i = 1; i <= 10; i++)
        {
            window.MouseMove(at + new Point(i * 12, i * 5), RawInputModifiers.LeftMouseButton);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            Assert.NotEmpty(view.ViewCube.Children);
            Assert.NotSame(before, view.ViewCube.Children[0]); // it did turn
            before = view.ViewCube.Children[0];
            Assert.All(view.ViewCube.Children, part => Assert.True(part.IsArrangeValid && part.Bounds.Width > 0));
        }
        window.MouseUp(at, MouseButton.Left);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("guide-plate.nc")]
    [InlineData("turn-driven-tools-fanuc.nc")]
    public async Task Stock_does_not_blink_while_the_program_is_edited(string sample)
    {
        var (window, view, text) = await Open(Sample(sample));
        view.StockCheck.IsChecked = true;
        view.StockCheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => view.DrawnStock is not null);
        object before = view.DrawnStock!;
        var editor = Editor(text);
        editor.Document.Insert(editor.Document.GetLineByNumber(8).EndOffset, "\nG0 X300."); // the path reaches farther, so the middle of the view moves too
        await Until(() =>
        {
            Assert.NotNull(view.DrawnStock);
            return view.DrawnStock != before; // the new one is there
        });
        window.Close();
    }

    [AvaloniaFact]
    public async Task Going_back_to_a_program_does_not_cut_its_stock_again()
    {
        var (window, view, _) = await Open(Sample("mill-4axis-block-haas.nc"));
        view.StockCheck.IsChecked = true;
        view.StockCheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => view.StockRunInUse is not null);
        int moves = view.StockRunInUse!.CutMoves;
        Assert.True(moves > 0);
        view.OpenProgram(Sample("guide-plate.nc"));
        await Until(() => view.FileTitle.Text == "guide-plate.nc" && view.StockRunInUse is not null);
        view.OpenProgram(Sample("mill-4axis-block-haas.nc"));
        await Until(() => view.FileTitle.Text == "mill-4axis-block-haas.nc" && view.StockRunInUse is not null);
        Assert.Equal(0, view.StockRunInUse!.CutMoves);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Line_of_the_caret_is_shown_in_the_view()
    {
        var (window, view, text) = await Open(Sample("guide-plate.nc"));
        Editor(text).TextArea.Caret.Line = 34;
        Dispatcher.UIThread.RunJobs();
        Assert.StartsWith("Line 34:", view.SelectionStatus.Text);
        Assert.Equal(1, view.OperationsList.SelectedIndex);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Operation_that_is_clicked_is_shown_in_the_text()
    {
        var (window, view, text) = await Open(Sample("guide-plate.nc"));
        Click(window, view.OperationsList.ContainerFromIndex(1)!);
        int line = Editor(text).TextArea.Caret.Line;
        Assert.InRange(line, 2, text.Text.Split('\n').Length);
        Assert.StartsWith($"Line {line}:", view.SelectionStatus.Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Text_typed_in_the_program_is_read_again()
    {
        var (window, view, text) = await Open(Sample("guide-plate.nc"));
        var editor = Editor(text);
        Click(window, editor.TextArea);
        editor.TextArea.Caret.Offset = editor.Text.IndexOf("G1 X44.", StringComparison.Ordinal);
        string before = view.Summary.Text!;
        window.KeyTextInput("Q");
        await Until(() => view.Summary.Text != before);
        Assert.Contains("QG1 X44.", text.Text);
        Assert.Equal("* guide-plate.nc – CutSight", window.Title);
        window.Close();
    }

    /// <summary>A control reads the file next: nothing in it may change but what was typed.</summary>
    [AvaloniaTheory]
    [InlineData("utf-8", "\r\n")]
    [InlineData("utf-8", "\n")]
    [InlineData("latin1", "\r\n")]
    [InlineData("utf-16", "\r\n")]
    public async Task Saved_file_keeps_its_encoding_and_line_ends(string encoding, string end)
    {
        var form = Encoding.GetEncoding(encoding);
        string start = string.Join(end, "%", "O7001 (PIÈCE)", "G21 G90", "G0 X0 Y0 Z5.", ""), rest = string.Join(end, "G1 Z-1. F200", "X20.", "M30", "%");
        string file = Path.Combine(_folder, "O7001.nc");
        File.WriteAllBytes(file, [.. form.GetPreamble(), .. form.GetBytes(start + rest)]);
        var (window, _, text) = await Open(file);
        var editor = Editor(text);
        Click(window, editor.TextArea);
        editor.TextArea.Caret.Offset = start.Length;
        window.KeyTextInput("G0 X5.");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.S, null);
        await Until(() => !text.Unsaved);
        Assert.Equal([.. form.GetPreamble(), .. form.GetBytes($"{start}G0 X5.{end}{rest}")], File.ReadAllBytes(file));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Window_with_changes_asks_before_it_closes()
    {
        string file = Path.Combine(_folder, "plate.nc");
        File.Copy(Sample("guide-plate.nc"), file);
        var (window, _, text) = await Open(file);
        Click(window, Editor(text).TextArea);
        window.KeyTextInput("(A)");
        window.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.IsVisible);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.IsVisible && text.Unsaved);
        window.Close();
        Dispatcher.UIThread.RunJobs();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); // Save has the focus
        await Until(() => !window.IsVisible);
        Assert.Contains("(A)", File.ReadAllText(file));
    }

    [AvaloniaFact]
    public void Lines_changed_by_the_viewer_are_one_step_to_undo()
    {
        const string program = "%\r\nO1\r\nG0 X1.\r\nG0 X2.\r\nM30";
        var text = new ProgramText();
        long revision = 0;
        text.Sent += m => revision = m is DocumentMessage d ? d.Revision : revision;
        text.Open(null, ProgramFile.Read(Encoding.UTF8.GetBytes(program)));
        Assert.True(text.Take(new EditMessage("", "1\tO1\r(CUTSIGHT STOCK)\n2\n3\tG0 X3.\n4\n", revision)));
        Assert.Equal("%\r\nO1\r\n(CUTSIGHT STOCK)\r\nG0 X3.", text.Text);
        Assert.False(text.Take(new EditMessage("", "0\tX\n", revision - 1))); // made for another text
        Editor(text).Undo();
        Assert.Equal(program, text.Text);
    }

    [AvaloniaFact]
    public async Task Simulation_steps_with_the_keys()
    {
        var (window, view, _) = await Open(Sample("guide-plate.nc"));
        view.ViewHost.Focus();
        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        double first = view.TimeSlider.Value;
        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        Assert.True(first > 0 && view.TimeSlider.Value > first);
        window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
        Assert.Equal(view.TimeSlider.Maximum, view.TimeSlider.Value);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.Equal(0, view.TimeSlider.Value);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Text_goes_along_with_the_simulation()
    {
        string file = Path.Combine(_folder, "rows.nc");
        File.WriteAllText(file, "G21 G90\n(CUTSIGHT T1 D6)\nT1 M6\nG0 X0 Y0 Z5\n" + string.Concat(Enumerable.Range(1, 600).Select(i => $"G1 X{i % 2 * 20} Y{i * 0.1:0.0} F500\n")));
        var (window, view, text) = await Open(file);
        var lines = Editor(text).TextArea.TextView;
        bool Seen(int line) => lines.GetVisualTopByDocumentLine(line) is var top && top >= lines.VerticalOffset && top < lines.VerticalOffset + lines.Bounds.Height;
        Dispatcher.UIThread.RunJobs();
        Assert.True(Seen(1) && !Seen(604));
        view.ViewHost.Focus();
        window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(604, Editor(text).TextArea.Caret.Line);
        Assert.True(Seen(604));
        view.TimeSlider.Value = view.TimeSlider.Maximum / 2;
        Dispatcher.UIThread.RunJobs();
        Assert.InRange(Editor(text).TextArea.Caret.Line, 250, 350);
        Assert.True(Seen(Editor(text).TextArea.Caret.Line));
        window.Close();
    }

    /// <summary>What was changed on the first step is not lost when the second is changed too, wherever each of them stands.</summary>
    [AvaloniaTheory]
    [InlineData("", false)]
    [InlineData("", true)]
    [InlineData("(CUTSIGHT STOCK X0 Y0 Z-20 X40 Y30 Z0)\n", false)]
    [InlineData("(CUTSIGHT STOCK X0 Y0 Z-20 X40 Y30 Z0)\n(CUTSIGHT VISE X W100 D5)\n", false)]
    [InlineData("(CUTSIGHT STOCK X0 Y0 Z-20 X40 Y30 Z0)\n", true)]
    public async Task Setup_applies_the_stock_and_the_fixture_together(string comments, bool writes)
    {
        string file = Path.Combine(_folder, "setup.nc");
        File.WriteAllText(file, "%\nO1\n" + comments + "G21 G90 G54\n(CUTSIGHT T1 D6)\nT1 M6\nG0 X5 Y5 Z5\nG1 Z-2 F100\nG1 X35 Y25\nG0 Z5\nM30\n%\n");
        var (window, view, text) = await Open(file, new() { Temporary = true, Language = "en", WriteInProgram = writes });
        var page = OpenSetup(view);
        page.Use(page.Draft!.WithStock(StockSource.Block, new StockBox(new Vec3(-10, 0, -20), new Vec3(70, 30, 0))));
        page.Show(SetupStep.Fixture);
        page.Use(page.Draft! with { Vise = SetupDraft.NewVise(page.Draft!.Stock!) with { Width = 125 } });
        page.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("accent")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(writes || comments.Length > 0, text.Text.Contains("CUTSIGHT STOCK X-10 Y0 Z-20 X70 Y30 Z0"));
        Assert.Equal(writes || comments.Contains("VISE"), text.Text.Contains("CUTSIGHT VISE"));

        await Until(() => view.StockInUse?.Max.X == 70);
        page = OpenSetup(view);
        Assert.Equal((-10, 70), (page.Draft!.Stock!.Min.X, page.Draft.Stock.Max.X));
        Assert.Equal(125, page.Draft.Vise?.Width);
        window.Close();

        static SetupPage OpenSetup(ViewerControl view)
        {
            view.StockSetupButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            return view.GetVisualDescendants().OfType<SetupPage>().Single();
        }
    }

    /// <summary>Four plunges at rapid, 1 to 4 mm deep, as a loop or written out.</summary>
    private static string Plunges(bool loop) => "(CUTSIGHT CONTROL fanuc)\n(CUTSIGHT STOCK X-10 Y-10 Z-15 X70 Y20 Z0)\n(CUTSIGHT T1 D6 FL20 SO35)\nG21 G90 G17\nT1 M6\nG0 X0 Y5. Z8.\n"
        + (loop ? "#1=1\nWHILE [#1 LE 4] DO1\nG0 X[#1*12.]\nG0 Z[-#1]\nG0 Z8.\n#1=#1+1\nEND1\n"
            : string.Concat(Enumerable.Range(1, 4).Select(i => $"G0 X{i * 12}.\nG0 Z-{i}.\nG0 Z8.\n"))) + "M30\n";

    private static List<DiagnosticRow> Rows(ViewerControl view) => [.. view.DiagnosticsList.ItemsSource?.Cast<DiagnosticRow>() ?? []];

    [AvaloniaFact]
    public async Task Loop_written_out_in_the_editor_has_each_collision_on_its_own_line()
    {
        string file = Path.Combine(_folder, "plunges.nc");
        File.WriteAllText(file, Plunges(loop: true));
        var (window, view, text) = await Open(file, new() { Temporary = true, Language = "en", ShowStock = true, StockCells = 300 });
        await Until(() => view.StockRunInUse is not null);
        Assert.Single(Rows(view), r => r.Severity == DiagnosticSeverity.Error);
        var before = view.StockRunInUse;
        Editor(text).Document.Text = Plunges(loop: false);
        await Until(() => view.StockRunInUse is { } now && now != before);
        Assert.True(view.StockRunInUse!.ReusedMoves > 0);
        Assert.Equal(["8", "11", "14", "17"], Rows(view).Where(r => r.Severity == DiagnosticSeverity.Error).Select(r => $"{r.Line + 1}"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Errors_are_counted_and_told_whatever_the_filters_hide()
    {
        string file = Path.Combine(_folder, "plunges.nc");
        File.WriteAllText(file, Plunges(loop: false));
        var (window, view, _) = await Open(file, new() { Temporary = true, Language = "en", ShowStock = true, StockCells = 300 });
        await Until(() => view.StockRunInUse is not null);
        Assert.StartsWith("Messages · 4 errors · 0 warnings · ", view.MessagesHeader.Text);
        Assert.False(view.HiddenErrors.IsVisible);
        view.AnalyzeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => view.MessagesHeader.Text!.StartsWith("Program report · 4 errors · ", StringComparison.Ordinal));

        view.CheckFilter.IsChecked = false;
        view.CheckFilter.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.DoesNotContain(Rows(view), r => r.Severity == DiagnosticSeverity.Error);
        Assert.StartsWith("Program report · 4 errors · ", view.MessagesHeader.Text);
        Assert.True(view.HiddenErrors.IsVisible);
        Assert.StartsWith("4 errors hidden", view.HiddenErrors.Content as string);

        view.HiddenErrors.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(4, Rows(view).Count(r => r.IsMessage && r.Severity == DiagnosticSeverity.Error));
        Assert.True(view.CheckFilter.IsChecked == true && !view.HiddenErrors.IsVisible);
        window.Close();
    }

    /// <summary>The time can be dragged and the panels are not over each other, in every size of the window and of its texts.</summary>
    [AvaloniaTheory]
    [InlineData(1920, 1080, 1)]
    [InlineData(1366, 768, 1.3)]
    [InlineData(1280, 720, 1.3)]
    [InlineData(1024, 640, 1.5)]
    [InlineData(960, 650, 1.3)]
    [InlineData(900, 600, 1)]
    [InlineData(480, 360, 1)]
    public async Task Time_bar_and_panels_have_room_in_every_window(double width, double height, double scale)
    {
        var (window, view, _) = await Open(Sample("turn-shaft-fanuc.nc"), new() { Temporary = true, Language = "ro", InterfaceScale = scale });
        (window.Width, window.Height) = (width, height);
        await Settle();
        Assert.True(view.TimeSlider.Bounds.Width >= 119, $"the time has {view.TimeSlider.Bounds.Width:0}");
        Assert.True(Right(view.SimBar.GetVisualDescendants().OfType<CheckBox>().Single()) <= window.Bounds.Width + 0.5, "the end of the bar is cut off");
        Apart();

        // The one that is asked for comes up, also where there is room only for one.
        bool both = view.OpsPanel.IsVisible && view.InfoPanel.IsVisible;
        foreach (var (key, panel) in new[] { (Key.O, view.OpsPanel), (Key.I, view.InfoPanel) })
        {
            if (panel.IsVisible)
                await Press(key);
            Assert.False(panel.IsVisible);
            await Press(key);
            Assert.True(panel.IsVisible);
            Apart();
        }
        Assert.Equal(both, view.OpsPanel.IsVisible && view.InfoPanel.IsVisible);

        // Back in a large window both are there again.
        (window.Width, window.Height) = (1920, 1080);
        await Settle();
        Assert.True(view.OpsPanel.IsVisible && view.InfoPanel.IsVisible);
        Assert.True(view.FollowText.IsVisible && view.ToEndButton.IsVisible && view.SpeedText.IsVisible && view.SpeedSlider is { IsVisible: true, Width: 120 });
        window.Close();

        double Right(Control c) => c.TranslatePoint(new Point(c.Bounds.Width, 0), window)!.Value.X;
        void Apart() => Assert.True(!view.OpsPanel.IsVisible || !view.InfoPanel.IsVisible || Right(view.OpsPanel) <= view.InfoPanel.TranslatePoint(default, window)!.Value.X, "the panels are over each other");
        async Task Press(Key key)
        {
            view.ViewHost.Focus();
            window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
            await Settle();
        }
        static async Task Settle()
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task Window_without_a_program_says_how_to_begin()
    {
        var (window, view, text) = await Open(null);
        await Until(() => view.NextBox.IsVisible);
        Assert.StartsWith("Open a program", view.NextText.Text);
        Assert.False(view.OpsPanel.IsVisible || view.PropertiesCard.SetupPanel.IsVisible || view.NextOther.IsVisible);
        Editor(text).Document.Text = Plunges(loop: false);
        await Until(() => view.OpsPanel.IsVisible && view.PropertiesCard.SetupPanel.IsVisible);
        await Until(() => !view.NextText.Text!.StartsWith("Open a program", StringComparison.Ordinal));
        window.Close();
    }

    /// <summary>Every sample opens, runs to its end and closes: mills, lathes, wire.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(Samples))]
    public async Task Sample_runs_to_its_end(string name)
    {
        var (window, view, _) = await Open(Sample(name));
        view.ViewHost.Focus();
        window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
        Assert.True(view.TimeSlider.Value > 0);
        Assert.Equal(view.TimeSlider.Maximum, view.TimeSlider.Value);
        window.Close();
    }

    public static TheoryData<string> Samples => [.. Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "samples"), "*.nc").Select(f => Path.GetFileName(f)!).Order()];

    internal static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "samples", name);

    internal static async Task<(MainWindow Window, ViewerControl View, ProgramText Text)> Open(string? file, ViewerSettings? settings = null, KeptPrograms? kept = null, BridgeServer? link = null)
    {
        var text = new ProgramText();
        var view = new ViewerControl(file, settings ?? new() { Temporary = true, Language = "en" }, text, kept, link);
        var window = new MainWindow(view);
        window.Show();
        if (file is not null)
            await Until(() => view.FileTitle.Text == Path.GetFileName(file));
        return (window, view, text);
    }

    internal static async Task Until(Func<bool> done)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), "it takes too long");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static TextEditor Editor(ProgramText text) => text.Editor;

    internal static void Click(MainWindow window, Visual on)
    {
        Dispatcher.UIThread.RunJobs();
        var at = on.TranslatePoint(new Point(on.Bounds.Width / 2, on.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }
}
