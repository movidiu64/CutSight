using Avalonia.Styling;
using System.Diagnostics;
using CutSight.Core.Editing;

namespace CutSight.Desktop;

/// <summary>
/// The programs opened before: the recent ones in the File menu, and those of the last time, open again at the start. Both only with the
/// text beside the view: Notepad++ remembers its own files.
/// </summary>
public partial class ViewerControl
{
    private readonly KeptPrograms? _history;
    private readonly MenuFlyout _recentMenu = new() { Placement = PlacementMode.BottomEdgeAlignedLeft, OverlayDismissEventPassThrough = true };
    internal MenuFlyout RecentMenu => _recentMenu;

    private readonly DispatcherTimer _historyTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };

    private void SetUpPrograms()
    {
        RecentItem.IsVisible = OpenLastPart.IsVisible = _own is not null;
        if (_own is null)
            return;
        OpenLastCheck.IsChecked = _settings.OpenLastPrograms;
        _own.TabsChanged += () =>
        {
            _historyTimer.Stop();
            _historyTimer.Start();
        };
        _own.Unreadable += (tab, reason) => Dialogs.Show(this, T($"{tab.Path} could not be opened: {reason}"));
        _historyTimer.Tick += (_, _) => KeepLast();
        _recentMenu.FlyoutPresenterTheme = Found<ControlTheme>("BarMenuStyle");
        FillRecent();
        BarMenu.CloseByButton(FileMenuButton, () => _recentMenu.IsOpen);
        ((MenuFlyout)FileMenuButton.Flyout!).Opening += (_, _) => ShowRecentItem();
    }

    private void OpenLast_Click(object sender, RoutedEventArgs e)
    {
        _settings.OpenLastPrograms = OpenLastCheck.IsChecked == true;
        SaveSettings();
    }

    // ---------------------------------------------------------------- recent ones

    private IReadOnlyList<string> Recent() =>
        OwnTextInUse && _history is not null ? _history.Read().Offered([.. _own!.Tabs.Select(t => t.Path).OfType<string>()]) : [];

    private void ShowRecentItem() => RecentItem.IsEnabled = Recent().Count > 0;

    private void Remember(string? path)
    {
        if (path is not null && OwnTextInUse)
            _history?.Change(h => h.With(path));
    }

    private void RecentItem_Click(object? sender, RoutedEventArgs e)
    {
        FillRecent();
        // Once the menu with this item is closed.
        Dispatcher.UIThread.Post(() => _recentMenu.ShowAt(FileMenuButton));
    }

    private void FillRecent()
    {
        var items = _recentMenu.Items;
        items.Clear();
        items.Add(new MenuItem { Theme = Found<ControlTheme>("BarMenuHeader"), Header = T("Recent programs") });
        var recent = Recent();
        foreach (string path in recent)
        {
            var item = Item(Path.GetFileName(path), "IconProgram", ProgramHistory.ShortFolder(path), () => OpenRecent(path));
            ToolTip.SetTip(item, path);
            if (path == recent[0])
                BarMenu.SetKeys(item, "Ctrl+Shift+T");
        }
        items.Add(new Separator { Theme = Found<ControlTheme>("BarMenuSeparator") });
        Item(T("Clear this list"), "IconClose", T("The files stay where they are"), () => _history?.Change(h => h with { Recent = [] }));

        MenuItem Item(string text, string icon, string detail, Action action)
        {
            // As a text block: an underscore in a file name is not an access key.
            var item = new MenuItem { Theme = Found<ControlTheme>("BarMenuItem"), Header = new TextBlock { Text = text } };
            BarMenu.SetIcon(item, Found<Geometry>(icon));
            BarMenu.SetDetail(item, detail);
            item.Click += (_, _) => action();
            items.Add(item);
            return item;
        }
    }

    /// <summary>Ctrl+Shift+T: the program that was closed last.</summary>
    private void OpenLastClosed()
    {
        if (Recent() is [var path, ..])
            OpenRecent(path);
    }

    private async void OpenRecent(string path)
    {
        if (File.Exists(path))
            OpenFile(path);
        else if (await Dialogs.Ask(this, T($"{path} is not there now: it was moved or deleted, or its drive is not connected. Take it out of the list?")))
            _history?.Change(h => h.Without(path));
    }

    // ---------------------------------------------------------------- those of the last time

    /// <summary>The window is there: the programs that were open at the end of the last time come back, each one read when its tab is chosen.</summary>
    internal async Task OpenLastPrograms()
    {
        if (_own is null || _history is null || await NotepadComes() || !_history.TakeLast())
            return;
        var history = _history.Read();
        // After an update the window goes on as it was, whatever is set.
        if (_settings.OpenLastPrograms || Program.Updated is not null)
        {
            // Looked for beside the window: a network drive that does not answer would hold it still.
            var there = await Task.Run(() => history.Last.Where(p => File.Exists(p.Path)).ToList());
            var front = history.Last.ElementAtOrDefault(history.Front);
            if (_history.HasLast) // not closed meanwhile
                _own.OpenBehind(there, Math.Max(0, front is null ? 0 : there.IndexOf(front)));
        }
        KeepLast();
    }

    /// <summary>
    /// True when Notepad++ is connected, in a window that was opened from there. It connects by itself, within a second: it is waited for, so
    /// that nothing is opened here which it would hide at once.
    /// </summary>
    private async Task<bool> NotepadComes()
    {
        if (_bridge is not null && NotepadRuns())
        {
            for (var clock = Stopwatch.StartNew(); !NotepadConnected && clock.ElapsedMilliseconds < 5000;)
                await Task.Delay(50);
        }
        return NotepadConnected;
    }

    internal static bool NotepadRuns()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        var found = Process.GetProcessesByName("notepad++");
        foreach (var process in found)
            process.Dispose();
        return found.Length > 0;
    }

    /// <summary>Writes down what is open now. Also while the window works, not only at its end: a computer can go off.</summary>
    private void KeepLast()
    {
        _historyTimer.Stop();
        if (_own is null || _history is not { HasLast: true })
            return;
        var open = _own.Tabs.Where(t => t.Path is not null).ToList();
        LastProgram[] last = [.. open.Select(t => new LastProgram(t.Path!, _own.LineOf(t)))];
        int front = Math.Max(0, open.IndexOf(_own.Tab));
        _history.Change(h => h with { Last = last, Front = front });
    }
}
