using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using CutSight.Core.Bridge;

namespace CutSight.Desktop;

public partial class App : Application
{
    // Keeps the docked window alive for the life of the process.
    private object? _docked;
    private Visual? _viewer;
    private readonly HashSet<string> _errorsShown = [];

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (Program.Pictures is { } folder)
            {
                Dispatcher.UIThread.UnhandledException += (_, error) =>
                {
                    // Nobody is there to read a message: the error goes into the folder and ends the run.
                    error.Handled = true;
                    Directory.CreateDirectory(folder);
                    File.WriteAllText(Path.Combine(folder, "error.txt"), error.Exception.ToString());
                    Shutdown(1);
                };
                Dispatcher.UIThread.Post(() => ViewerControl.SavePictures(Program.File, folder, Program.ChosenLanguage));
            }
            else
            {
                Dispatcher.UIThread.UnhandledException += OnUnhandledException;
                Start(desktop);
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void Start(IClassicDesktopStyleApplicationLifetime desktop)
    {
        bool docked = Program.Dock != 0 && OperatingSystem.IsWindows();
        var text = docked ? null : new ProgramText();
        var link = Program.Linked ? BridgeServer.ForCurrentSession() : null;
        var viewer = new ViewerControl(Program.File, text, link);
        link?.Start();
        _viewer = viewer;
        if (Program.Updated is { } plugin)
            viewer.ShowUpdated(plugin);
        if (docked && OperatingSystem.IsWindows())
        {
            _docked = new DockedWindow(Program.Dock, viewer, () => desktop.Shutdown());
        }
        else
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            desktop.MainWindow = new MainWindow(viewer);
        }
    }

    internal static void Shutdown(int result) => (Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown(result);

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        Log.Error("in the window", e.Exception);
        // An error in drawing comes back with every frame: each one is shown once.
        if (_viewer is not null && _errorsShown.Add(e.Exception.GetType().FullName + ": " + e.Exception.Message))
            Dialogs.Show(_viewer, T("CutSight – unexpected error") + Environment.NewLine + Environment.NewLine + e.Exception);
    }
}
