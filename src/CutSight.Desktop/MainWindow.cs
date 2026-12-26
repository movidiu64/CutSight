using Avalonia.Controls;
using Avalonia.Platform;

namespace CutSight.Desktop;

/// <summary>The window of its own, without Notepad++: with the text of the program beside the 3D view.</summary>
internal sealed class MainWindow : Window
{
    public MainWindow(MainView view)
    {
        (Width, Height, MinWidth, MinHeight) = (1280, 780, 420, 320);
        Title = "CutSight";
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://CutSight.Desktop/Assets/CutSight.ico")));
        Content = view;
        view.TitleChanged += title => Title = title;
        Closed += async (_, _) => await view.DisposeAsync();
    }
}
