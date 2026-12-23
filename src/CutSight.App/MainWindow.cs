using System.Windows;

namespace CutSight.App;

/// <summary>Stand-alone window around the viewer (started without --dock).</summary>
public sealed class MainWindow : Window
{
    public MainWindow(ViewerControl viewer)
    {
        Title = "CutSight";
        Width = 1280;
        Height = 800;
        MinWidth = 480;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = viewer;
        Topmost = viewer.AlwaysOnTop; // the "On top" setting, kept between runs
        viewer.TitleChanged += title => Title = title;
        Closing += (_, e) => e.Cancel = viewer.IsInstalling; // for a moment, until the new files are in place
        Closed += async (_, _) => await viewer.DisposeAsync();
    }
}
