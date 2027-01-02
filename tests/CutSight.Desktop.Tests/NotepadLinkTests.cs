using System.IO.Pipes;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using CutSight.Core.Bridge;
using static CutSight.Desktop.Tests.WindowTests;

namespace CutSight.Desktop.Tests;

/// <summary>A window that was opened from Notepad++, and one that was opened by itself while Notepad++ runs.</summary>
public sealed class NotepadLinkTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("cutsight").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(string name, int x)
    {
        string file = Path.Combine(_folder, name);
        File.WriteAllText(file, $"%\nO1\nG21 G90\nT1 M6 (D10 END MILL)\nG0 X{x}. Y0 Z5.\nG1 Z-1. F200\nM30\n%");
        return file;
    }

    /// <summary>What the plugin does: connects and sends the program that is in front.</summary>
    private static async Task<NamedPipeClientStream> Notepad(string pipe, string program)
    {
        var notepad = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await notepad.ConnectAsync(5000, TestContext.Current.CancellationToken);
        await notepad.WriteAsync(BridgeProtocol.Encoding.GetBytes(
            BridgeProtocol.Serialize(new HelloMessage("notepad++", 1)) + "\n" + BridgeProtocol.Serialize(new DocumentMessage(program, File.ReadAllText(program), Revision: 1)) + "\n"),
            TestContext.Current.CancellationToken);
        return notepad;
    }

    [AvaloniaFact]
    public async Task A_window_from_Notepad_shows_its_program_and_keeps_it_when_Notepad_closes()
    {
        string there = Write("there.nc", 1);
        await using var link = new BridgeServer("CutSight.Test." + Guid.NewGuid().ToString("N"));
        var (window, view, text) = await Open(null, link: link);
        link.Start();
        Assert.True(view.FindControl<Control>("BridgeStatus")!.IsVisible);
        await using (await Notepad(link.PipeName, there))
        {
            await Until(() => view.FileTitle.Text == "there.nc");
            Assert.False(view.ShowsText);
            Assert.False(view.FindControl<MenuItem>("RecentItem")!.IsEnabled);
        }
        await Until(() => view.ShowsText && text.Path == there); // the end of the link is known a moment before the program is taken over

        // Notepad++ again, and nothing was done here meanwhile: its program comes back.
        await using (await Notepad(link.PipeName, there))
            await Until(() => !view.ShowsText);
        await Until(() => view.ShowsText);
        window.Close();
    }

    [AvaloniaFact]
    public async Task From_a_program_with_many_tools_to_one_with_few()
    {
        string many = Path.Combine(_folder, "many.nc"), one = Path.Combine(_folder, "one.nc"), none = Path.Combine(_folder, "none.nc");
        const string head = "(CUTSIGHT STOCK X0 Y0 Z-20 X100 Y80 Z0)\n(CUTSIGHT CLAMP X0 Y0 X20 Y20 Z10)\nG21 G90\n";
        File.WriteAllText(many, head + string.Concat(Enumerable.Range(1, 12).Select(i => $"T{i} M6 (D10 END MILL)\nG0 X{i * 5}. Y30. Z5.\nG1 Z-1. F200\nX50.\nG0 Z50.\n")) + "M30\n");
        File.WriteAllText(one, head + "T1 M6 (D10 END MILL)\nG0 X30. Y30. Z5.\nG1 Z-1. F200\nM30\n");
        File.WriteAllText(none, head + "M30\n");
        await using var link = new BridgeServer("CutSight.Test." + Guid.NewGuid().ToString("N"));
        var (window, view, _) = await Open(null, link: link);
        link.Start();
        await using var notepad = await Notepad(link.PipeName, many);
        _ = Task.Run(async () => { var b = new byte[65536]; while (await notepad.ReadAsync(b, TestContext.Current.CancellationToken) > 0) { } }, TestContext.Current.CancellationToken);
        int revision = 1;
        foreach (bool play in new[] { false, true })
        foreach (bool stock in new[] { false, true })
        foreach (int wait in new[] { 0, 30, 400 })
        foreach (string next in new[] { one, none })
        {
            view.FindControl<Avalonia.Controls.Primitives.ToggleButton>("StockCheck")!.IsChecked = stock;
            await Send(new DocumentMessage(many, File.ReadAllText(many), Revision: ++revision));
            await Until(() => view.FileTitle.Text == "many.nc");
            await Send(new CaretMessage(58));
            if (play) view.PlayButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            for (int k = 0; k < 1 + wait / 10; k++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10, TestContext.Current.CancellationToken); }
            await Send(new DocumentMessage(next, File.ReadAllText(next), Revision: ++revision));
            await Until(() => view.FileTitle.Text == Path.GetFileName(next));
            for (int k = 0; k < 10; k++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10, TestContext.Current.CancellationToken); }
            // The same file, much shorter now.
            await Send(new DocumentMessage(many, File.ReadAllText(many), Revision: ++revision));
            await Until(() => view.FileTitle.Text == "many.nc");
            await Send(new CaretMessage(58));
            await Send(new DocumentMessage(many, File.ReadAllText(next), Revision: ++revision));
            for (int k = 0; k < 15; k++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10, TestContext.Current.CancellationToken); }
        }
        window.Close();
        async Task Send(BridgeMessage m) => await notepad.WriteAsync(BridgeProtocol.Encoding.GetBytes(BridgeProtocol.Serialize(m) + "\n"), TestContext.Current.CancellationToken);
    }

    [AvaloniaFact]
    public async Task What_is_written_after_Notepad_closed_is_not_covered_by_the_next_Notepad()
    {
        string there = Write("there.nc", 1);
        await using var link = new BridgeServer("CutSight.Test." + Guid.NewGuid().ToString("N"));
        var (window, view, text) = await Open(null, link: link);
        link.Start();
        await using (await Notepad(link.PipeName, there))
            await Until(() => view.FileTitle.Text == "there.nc");
        await Until(() => view.ShowsText && text.Path == there);

        text.Editor.Document.Insert(0, "(MINE)\n");
        Dispatcher.UIThread.RunJobs();
        Assert.True(text.Unsaved);
        Assert.False(view.FindControl<Control>("BridgeStatus")!.IsVisible);
        await using var next = new NamedPipeClientStream(".", link.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Assert.ThrowsAnyAsync<Exception>(() => next.ConnectAsync(300, TestContext.Current.CancellationToken));
        Assert.True(view.ShowsText);
        Assert.StartsWith("(MINE)", text.Text);
        text.Editor.Undo();
        window.Close();
    }

    [AvaloniaFact]
    public async Task Caret_in_Notepad_stays_where_somebody_puts_it_while_the_program_plays()
    {
        string file = Path.Combine(_folder, "rows.nc");
        File.WriteAllText(file, "G21 G90\nT1 M6 (D10 END MILL)\n" + string.Concat(Enumerable.Range(1, 600).Select(i => $"G1 X{i % 2 * 20}. Y{i}. F500\n")) + "M30\n");
        await using var link = new BridgeServer("CutSight.Test." + Guid.NewGuid().ToString("N"));
        var (window, view, _) = await Open(null, link: link);
        link.Start();
        await using var notepad = await Notepad(link.PipeName, file);
        await Until(() => view.FileTitle.Text == "rows.nc");
        var sent = new System.Collections.Concurrent.ConcurrentQueue<string>();
        _ = Task.Run(async () =>
        {
            using var reader = new StreamReader(notepad, leaveOpen: true);
            while (await reader.ReadLineAsync(TestContext.Current.CancellationToken) is { } line)
                sent.Enqueue(line);
        }, TestContext.Current.CancellationToken);

        view.SpeedSlider.Value = Math.Log10(100);
        view.PlayButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await PlayUntil(() => sent.Count(IsFollow) >= 3);

        await notepad.WriteAsync(BridgeProtocol.Encoding.GetBytes(BridgeProtocol.Serialize(new CaretMessage(500)) + "\n"), TestContext.Current.CancellationToken);
        double time = view.TimeSlider.Value;
        await PlayUntil(() => view.TimeSlider.Value > time + 50); // it has come by now
        sent.Clear();
        await PlayUntil(() => view.TimeSlider.Value > time + 120);
        Assert.DoesNotContain(sent, IsFollow);

        view.PlayButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); // pause, and on
        view.PlayButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await PlayUntil(() => sent.Any(IsFollow));
        window.Close();

        static bool IsFollow(string message) => message.Contains("\"goto\"") && message.Contains("follow");

        static Task PlayUntil(Func<bool> done) => Until(() =>
        {
            Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            return done();
        });
    }

    [AvaloniaFact]
    public async Task A_window_opened_by_itself_does_not_speak_of_Notepad()
    {
        var (window, view, _) = await Open(Write("own.nc", 2));
        Assert.True(view.ShowsText);
        Assert.False(view.FindControl<Control>("BridgeStatus")!.IsVisible);
        window.Close();
    }

    [Fact]
    public void Two_windows_do_not_take_back_what_the_other_one_set()
    {
        var before = Json("""{ "Grid": true, "Speed": 10, "Chuck": { "D": 200, "L": 90 }, "Stock": { "A": [1], "B": [2] } }""");
        var file = Json("""{ "Grid": false, "Speed": 10, "Chuck": { "D": 160, "L": 80 }, "Stock": { "A": [1], "B": [2], "C": [3] }, "Newer": 1 }""");
        var now = Json("""{ "Grid": true, "Speed": 20, "Chuck": { "D": 200, "L": 90 }, "Stock": { "A": [9] } }""");
        SettingsFile.Merge(before, now, file, name => name == "Stock");
        Assert.Equal("""{"Grid":false,"Speed":20,"Chuck":{"D":160,"L":80},"Stock":{"A":[9],"C":[3]},"Newer":1}""", file.ToJsonString());

        // A chuck is one thing: its sizes are not mixed from two windows.
        now["Chuck"]!["D"] = 250;
        SettingsFile.Merge(before, now, file, name => name == "Stock");
        Assert.Equal("""{"D":250,"L":90}""", file["Chuck"]!.ToJsonString());

        static JsonObject Json(string text) => JsonNode.Parse(text)!.AsObject();
    }
}
