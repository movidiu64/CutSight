using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace CutSight.Desktop;

public partial class App : Application
{
    // Keeps the docked window alive for the life of the process.
    private object? _docked;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var view = new MainView();
            if (Program.Dock != 0 && OperatingSystem.IsWindows())
            {
                _docked = new DockedWindow(Program.Dock, view, () => desktop.Shutdown());
            }
            else
            {
                desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
                desktop.MainWindow = new MainWindow(view);
            }
            view.Start(Program.File, docked: _docked is not null);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
