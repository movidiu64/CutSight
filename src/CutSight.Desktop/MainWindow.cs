using Avalonia.Platform;

namespace CutSight.Desktop;

/// <summary>The window of its own, without Notepad++: with the text of the program beside the 3D view.</summary>
internal sealed class MainWindow : Window
{
    private readonly ViewerControl _viewer;
    private readonly ColumnDefinition _between = new(GridLength.Auto), _textPlace = new(0, GridUnitType.Pixel);
    private readonly GridSplitter _splitter = new() { Width = 5, Background = PageParts.Brush("#11141A"), ResizeDirection = GridResizeDirection.Columns };
    private readonly ProgramText _text;
    private bool _mayClose;

    public MainWindow(ViewerControl viewer, ProgramText text)
    {
        (_viewer, _text) = (viewer, text);
        // As wide as without the text, and the text beside it, if the screen has the room.
        double room = (Screens.Primary ?? Screens.All.FirstOrDefault()) is { } screen ? screen.WorkingArea.Width / screen.Scaling - 40 : 1280;
        (Width, Height, MinWidth, MinHeight) = (Math.Clamp(1280 + (viewer.ShowsText ? viewer.TextWidth : 0), 480, Math.Max(room, 480)), 800, 480, 360);
        Title = "CutSight";
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://CutSight.Desktop/Assets/CutSight.ico")));
        Grid.SetColumn(_splitter, 1);
        Grid.SetColumn(viewer, 2);
        Content = new Grid
        {
            // The text on the left and the 3D view on the right, as with the panel in Notepad++.
            ColumnDefinitions = { _textPlace, _between, new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 300 } },
            Children = { text, _splitter, viewer },
        };
        _splitter.DragCompleted += (_, _) => viewer.TextWidth = text.Bounds.Width;
        viewer.ShowsTextChanged += ShowText;
        ShowText();
        Topmost = viewer.AlwaysOnTop; // the "On top" setting, kept between runs
        viewer.TitleChanged += title => Title = title;
        AddHandler(KeyDownEvent, (_, e) => viewer.TextKey(e));
        Activated += async (_, _) => await viewer.LookAtFiles();
        Closing += OnClosing;
        Closed += async (_, _) => await viewer.DisposeAsync();
    }

    private void ShowText()
    {
        bool show = _viewer.ShowsText;
        _splitter.IsVisible = _text.IsVisible = show;
        _textPlace.MinWidth = show ? 120 : 0;
        _textPlace.Width = new GridLength(show ? Math.Clamp(_viewer.TextWidth, 120, 2000) : 0);
    }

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
