using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
/// There is no OpenGL here, so the 3D view itself is not drawn.
/// </summary>
public class WindowTests
{
    [AvaloniaFact]
    public async Task Program_is_read_and_shown()
    {
        var (window, view) = await Open("guide-plate.nc");
        Assert.Equal(3, Find<ListBox>(view, "Operations").ItemCount);
        Assert.StartsWith("O1100", Find<AvaloniaEdit.TextEditor>(view, "Editor").Text.Split('\n')[1]);
        Assert.Equal("guide-plate.nc – CutSight", window.Title);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Line_typed_in_the_field_is_gone_to()
    {
        var (window, view) = await Open("guide-plate.nc");
        Click(window, Find<TextBox>(view, "LineBox"));
        window.KeyTextInput("34");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Equal(34, Find<AvaloniaEdit.TextEditor>(view, "Editor").TextArea.Caret.Line);
        Assert.Equal(1, Find<ListBox>(view, "Operations").SelectedIndex);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Text_typed_in_the_program_is_read_again()
    {
        var (window, view) = await Open("guide-plate.nc");
        var editor = Find<AvaloniaEdit.TextEditor>(view, "Editor");
        Click(window, editor.TextArea);
        editor.TextArea.Caret.Offset = editor.Text.IndexOf("G1 X44.", StringComparison.Ordinal);
        int before = view.Program.Toolpath.Diagnostics.Count;
        window.KeyTextInput("Q");
        await Until(() => view.Program.Text.Contains("QG1 X44."));
        Assert.True(view.Program.Toolpath.Diagnostics.Count > before);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Stock_is_set_in_its_drop_down()
    {
        var (window, view) = await Open("guide-plate.nc");
        Click(window, Find<Button>(view, "StockButton"));
        window.KeyTextInput("-70"); // the first field has the keyboard, its number is selected
        Assert.Equal("-70", Find<TextBox>(view, "FromX").Text);
        Find<Button>(view, "StockApply").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Until(() => view.Program.Stock!.Min.X == -70);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Simulation_steps_with_the_keys()
    {
        var (window, view) = await Open("guide-plate.nc");
        Click(window, Find<SceneView>(view, "Scene"));
        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        double first = view.Time;
        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        Assert.True(first > 0 && view.Time > first);
        window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
        Assert.Equal(view.Program.Timeline.TotalSeconds, view.Time);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.Equal(0, view.Time);
        window.Close();
    }

    /// <summary>Every sample opens, runs to its end and closes: mills, lathes, wire.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(Samples))]
    public async Task Sample_runs_to_its_end(string name)
    {
        var (window, view) = await Open(name);
        Assert.NotEmpty(view.Program.Toolpath.Moves);
        Click(window, Find<SceneView>(view, "Scene"));
        window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
        Assert.Equal(view.Program.Timeline.TotalSeconds, view.Time);
        window.Close();
    }

    public static TheoryData<string> Samples => [.. Directory.EnumerateFiles(Folder, "*.nc").Select(f => Path.GetFileName(f)!).Order()];

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "samples");

    private static async Task<(MainWindow Window, MainView View)> Open(string sample)
    {
        var view = new MainView();
        var window = new MainWindow(view);
        window.Show();
        view.Start(Path.Combine(Folder, sample), docked: false);
        await Until(() => view.Program.Path is not null);
        return (window, view);
    }

    private static async Task Until(Func<bool> done)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), "it takes too long");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static T Find<T>(MainView view, string name) where T : Control => view.FindControl<T>(name) ?? throw new InvalidOperationException(name);

    private static void Click(MainWindow window, Visual on)
    {
        Dispatcher.UIThread.RunJobs();
        var at = on.TranslatePoint(new Point(on.Bounds.Width / 2, on.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }
}
