using Avalonia.Platform;

namespace CutSight.Desktop;

/// <summary>The window of its own, without Notepad++: with the text of the program beside the 3D view (ViewerControl.Text.cs).</summary>
internal sealed class MainWindow : Window
{
    private readonly ViewerControl _viewer;
    private bool _mayClose;

    public MainWindow(ViewerControl viewer)
    {
        _viewer = viewer;
        // As wide as without the text, and the text beside it, if the screen has the room.
        double room = (Screens.Primary ?? Screens.All.FirstOrDefault()) is { } screen ? screen.WorkingArea.Width / screen.Scaling - 40 : 1280;
        (Width, Height, MinWidth, MinHeight) = (Math.Clamp(1280 + (viewer.ShowsText ? viewer.TextWidth : 0), 480, Math.Max(room, 480)), 800, 480, 360);
        Title = "CutSight";
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://CutSight/Assets/CutSight.ico")));
        Content = viewer;
        viewer.ShowsTextChanged += KeepOnTop;
        KeepOnTop();
        viewer.TitleChanged += title => Title = title;
        AddHandler(KeyDownEvent, (_, e) => viewer.TextKey(e));
        Activated += async (_, _) => await viewer.LookAtFiles();
        Opened += async (_, _) => await viewer.OpenLastPrograms();
        Closing += OnClosing;
        Closed += async (_, _) => await viewer.DisposeAsync();
    }

    /// <summary>Kept between runs, for the view alone and with the text.</summary>
    private void KeepOnTop() => Topmost = _viewer.AlwaysOnTop;

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_viewer.IsInstalling) // for a moment, until the new files are in place
        {
            e.Cancel = true;
            return;
        }
        if (_mayClose || !_viewer.TextIsUnsaved)
            return;
        e.Cancel = true;
        if (await _viewer.MayLeaveText())
        {
            _mayClose = true;
            Close();
        }
    }
}
