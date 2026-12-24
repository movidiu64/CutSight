using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CutSight.Core.Remote;

namespace CutSight.App;

public partial class App : Application
{
    // Keeps the docked host (and its timer) alive for the life of the process.
    private DockHost? _dockHost;

    internal DockHost? DockHost => _dockHost;

    // The panel to live in (--dock), or zero for a window of its own.
    private IntPtr _dock;

    /// <summary>Started by an AI program, to pass its requests on to the viewer.</summary>
    internal const string ToolsArgument = "--mcp";

    /// <summary>The window of the panel the viewer lives in, or zero.</summary>
    internal IntPtr Dock => _dock;

    public App()
    {
#pragma warning disable WPF0001 // Fluent theme is experimental in WPF.
        ThemeMode = ThemeMode.Dark;
#pragma warning restore WPF0001
        DispatcherUnhandledException += OnUnhandledException;
        EventManager.RegisterClassHandler(typeof(TextBox), Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(HideClearButton), handledEventsToo: true);
    }

    /// <summary>
    /// The theme puts a button that clears the text into the field being written in. In a field for a number it takes the place
    /// of the number itself, so only wide fields keep it.
    /// </summary>
    private static void HideClearButton(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { ActualWidth: < 160 } field && field.Template?.FindName("DeleteButton", field) is Button clear)
            clear.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// CutSight.exe [file] [--dock HWND]. With --dock the viewer lives inside that window (the
    /// Notepad++ panel created by the plugin), and ends with it, also when Notepad++ is closed while
    /// the viewer is still loading; otherwise it opens its own window.
    /// --updated and --updated-plugin come from the viewer that has just put this version in its place.
    /// --mcp has no window: it serves the tools of an AI program on the standard input and output (see docs/ai-tools.md).
    /// CutSight.exe file --pictures folder [--language ro] saves pictures of the interface and ends (see SavePictures).
    /// </summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Contains(ToolsArgument))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            ServeTools();
            return;
        }
        try
        {
            Start(e);
        }
        catch (Exception ex)
        {
            if (PanelGone)
            {
                Shutdown(); // Notepad++ was closed while the viewer was moving into its panel
                return;
            }
            // Without a window the process would stay behind, invisible (and keep the Notepad++ link).
            MessageBox.Show(T($"CutSight could not start.\n\n{ex.Reason()}"), "CutSight", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private async void ServeTools()
    {
        var host = new ToolHost(new RemoteClient(RemoteServer.PipeName), typeof(App).Assembly.GetName().Version ?? new Version(0, 0, 0),
            () => ViewerSettings.Load().AllowTools, StartViewer);
        int result = 0;
        try
        {
            await Task.Run(() => host.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput()));
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync(ex.ToString()); // where AI programs look for what went wrong
            result = 1;
        }
        Shutdown(result);

        // Through the shell: the viewer must not hold the input and output of this process.
        static void StartViewer() => Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "CutSight.exe")) { UseShellExecute = true })?.Dispose();
    }

    private void Start(StartupEventArgs e)
    {
        string? file = null, pictures = null, language = null;
        for (int i = 0; i < e.Args.Length; i++)
        {
            if (e.Args[i] == "--dock" && i + 1 < e.Args.Length)
                _dock = ParseHandle(e.Args[++i]);
            else if (e.Args[i] == "--pictures" && i + 1 < e.Args.Length)
                pictures = e.Args[++i];
            else if (e.Args[i] == "--language" && i + 1 < e.Args.Length)
                language = e.Args[++i];
            else if (!e.Args[i].StartsWith('-'))
                file ??= e.Args[i];
        }

        if (PanelGone)
        {
            Shutdown();
            return;
        }
        if (pictures is not null)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            // Nobody is there to read a message box: the error goes into the folder and ends the run.
            DispatcherUnhandledException -= OnUnhandledException;
            DispatcherUnhandledException += (_, error) =>
            {
                error.Handled = true;
                Directory.CreateDirectory(pictures);
                File.WriteAllText(Path.Combine(pictures, "error.txt"), error.Exception.ToString());
                Shutdown(1);
            };
            ViewerControl.SavePictures(file, pictures, language);
            return;
        }
        if (_dock != IntPtr.Zero)
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var viewer = new ViewerControl(file);
        if (e.Args.Contains(ViewerControl.UpdatedPlugin) || e.Args.Contains(ViewerControl.Updated))
            viewer.ShowUpdated(plugin: e.Args.Contains(ViewerControl.UpdatedPlugin));
        if (_dock != IntPtr.Zero)
        {
            // Loading takes a moment: a panel that has gone by now makes this throw, see OnStartup.
            _dockHost = new DockHost(_dock, viewer);
        }
        else
        {
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            var window = new MainWindow(viewer);
            MainWindow = window;
            window.Show();
        }
    }

    /// <summary>Started for a Notepad++ panel that is no longer there: nothing to show, and no window to open instead.</summary>
    private bool PanelGone => _dock != IntPtr.Zero && !DockHost.IsUsableParent(_dock);

    private static IntPtr ParseHandle(string text)
    {
        bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return long.TryParse(hex ? text[2..] : text, hex ? NumberStyles.HexNumber : NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)
            ? new IntPtr(value)
            : IntPtr.Zero;
    }

    private readonly HashSet<string> _errorsShown = new();
    private bool _showingError;

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        if (PanelGone)
        {
            if (_dockHost is null)
                Shutdown(); // else the host ends the viewer by itself
            return;
        }
        // An error in drawing comes back with every frame: show each one once, and one box at a time.
        string key = e.Exception.GetType().FullName + ": " + e.Exception.Message;
        if (!_showingError && _errorsShown.Add(key))
        {
            _showingError = true;
            try
            {
                MessageBox.Show(e.Exception.ToString(), T("CutSight – unexpected error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _showingError = false;
            }
        }
        if (MainWindow is null && _dockHost is null)
            Shutdown(1); // nothing on screen to go on with
    }
}
