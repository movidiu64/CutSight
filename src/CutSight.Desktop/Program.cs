using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia.OpenGL;
using CutSight.Core.Remote;
using CutSight.Core.Updates;

namespace CutSight.Desktop;

/// <summary>
/// CutSight.exe [file] [--dock HWND | --notepad] [--language ro] [--pictures folder [--white]], or --mcp. With --dock it lives inside that window, the
/// panel of Notepad++, and ends with it; otherwise it opens its own. Only with --dock or --notepad, which the plugin gives, it is linked to Notepad++.
/// </summary>
internal static class Program
{
    public static string? File { get; private set; }

    /// <summary>The panel to live in, or zero.</summary>
    public static nint Dock { get; private set; }

    /// <summary>
    /// Opened from Notepad++, so linked to it: shows the program that is in front there. A viewer that was opened by itself has its own text
    /// and its own files, whether Notepad++ runs or not.
    /// </summary>
    public static bool Linked { get; private set; }

    public const string LinkedArgument = "--notepad";

    /// <summary>The folder for pictures of the interface (--pictures), which are made without anybody there; else null.</summary>
    public static string? Pictures { get; private set; }

    /// <summary>What --language says, or null.</summary>
    public static string? ChosenLanguage { get; private set; }

    /// <summary>--white: the pictures are made in the white theme.</summary>
    public static bool White { get; private set; }

    /// <summary>Started by the version before this one: whether the plugin was exchanged too. Null when started by hand.</summary>
    public static bool? Updated { get; private set; }

    /// <summary>Started by an AI program, to pass its requests on to the viewer.</summary>
    public const string ToolsArgument = "--mcp";

    /// <summary>This program, to start it again: the AppImage where it is one, since the folder it runs from goes away with it.</summary>
    public static string Own => AppImage.Running ?? Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "CutSight.exe" : "CutSight");

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains(ToolsArgument))
            return ServeTools();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--dock" && i + 1 < args.Length)
                Dock = ParseHandle(args[++i]);
            else if (args[i] == LinkedArgument)
                Linked = true;
            else if (args[i] == "--language" && i + 1 < args.Length)
                ChosenLanguage = args[++i];
            else if (args[i] == "--pictures" && i + 1 < args.Length)
                Pictures = args[++i];
            else if (args[i] == "--white")
                White = true;
            else if (args[i] is ViewerControl.Updated or ViewerControl.UpdatedPlugin)
                Updated = args[i] == ViewerControl.UpdatedPlugin;
            else if (!args[i].StartsWith('-'))
                File ??= args[i];
        }
        if (Dock != 0 && !(OperatingSystem.IsWindows() && DockedWindow.IsUsableParent(Dock)))
            return 0; // Notepad++ was closed meanwhile
        Linked = OperatingSystem.IsWindows() && (Linked || Dock != 0);
        Use(ChosenLanguage ?? LanguageOfViewer());
        try
        {
            if (Pictures is null)
                Log.Start(ViewerControl.Describe());
            int result = Build().StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
            Log.End("Ends");
            return result;
        }
        catch (Exception ex)
        {
            if (Dock != 0 && !(OperatingSystem.IsWindows() && DockedWindow.IsUsableParent(Dock)))
                return 0; // Notepad++ was closed while the viewer was moving into its panel
            Log.Error("at the start", ex);
            Log.End("Ends");
            Tell(T($"CutSight could not start.\n\n{ex.Reason()}"));
            return 1;
        }
    }

    /// <summary>A message without a window of ours: there is none, or it does not work.</summary>
    private static void Tell(string text)
    {
        Console.Error.WriteLine(text);
        if (OperatingSystem.IsWindows() && Pictures is null)
            MessageBoxW(0, text, "CutSight", 0x10);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint type);

    /// <summary>The font of Windows. Some have it not (Wine), and without its default font the window shows no text.</summary>
    private static bool HasSegoe() =>
        OperatingSystem.IsWindows() && System.IO.File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf"));

    /// <summary>
    /// The 3D view needs desktop OpenGL 3.3, which Avalonia does not take by itself: on Windows it draws with Direct3D, on Linux
    /// it may choose OpenGL ES. Without OpenGL the window still opens, and says so in the place of the 3D view.
    /// </summary>
    public static AppBuilder Build() => ForSystem(AppBuilder.Configure<App>())
        .UseSkia()
        .UseHarfBuzz()
        .WithInterFont()
        .With(new FontManagerOptions
        {
            DefaultFamilyName = HasSegoe() ? "Segoe UI" : "fonts:Inter#Inter",
            FontFallbacks = [new FontFallback { FontFamily = new FontFamily("fonts:Inter#Inter") }],
        });

    /// <summary>The windows of this system. A package has only the library of its own (CutSight.Desktop.csproj).</summary>
    private static AppBuilder ForSystem(AppBuilder builder)
    {
#if !ONLY_LINUX
        if (OperatingSystem.IsWindows())
            return builder.UseWin32()
                .With(new Win32PlatformOptions
                {
                    RenderingMode = [Win32RenderingMode.Wgl, Win32RenderingMode.Software],
                    WglProfiles = [new GlVersion(GlProfileType.OpenGL, 4, 0), new GlVersion(GlProfileType.OpenGL, 3, 3)],
                });
#endif
#if !ONLY_WINDOWS
        if (OperatingSystem.IsLinux())
            return builder.UseX11()
                .With(new X11PlatformOptions
                {
                    RenderingMode = [X11RenderingMode.Glx, X11RenderingMode.Software],
                    GlProfiles = [new GlVersion(GlProfileType.OpenGL, 4, 0), new GlVersion(GlProfileType.OpenGL, 3, 3)],
                    GlxRendererBlacklist = [], // software OpenGL (llvmpipe) is slow, but it shows the part
                });
#endif
        throw new PlatformNotSupportedException();
    }

    /// <summary>No window: the tools of an AI program on the standard input and output (see docs/ai-tools.md).</summary>
    private static int ServeTools()
    {
        var host = new ToolHost(new RemoteClient(RemoteServer.PipeName), typeof(Program).Assembly.GetName().Version ?? new Version(0, 0, 0),
            () => ViewerSettings.Load().AllowTools, StartViewer);
        try
        {
            host.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput()).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex); // where AI programs look for what went wrong
            return 1;
        }

        // Through the shell: the viewer must not hold the input and output of this process. While somebody works in Notepad++, the program
        // that is asked about is the one there.
        static void StartViewer() => Process.Start(OperatingSystem.IsWindows()
            ? new ProcessStartInfo(Own, ViewerControl.NotepadRuns() ? LinkedArgument : "") { UseShellExecute = true }
            : new ProcessStartInfo("/bin/sh", ["-c", "\"$0\" < /dev/null > /dev/null 2>&1 &", Own]))?.Dispose();
    }

    private static void Use(string? language)
    {
        Language.Use(language);
        // Numbers are written as in programs, with a point.
        CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
    }

    /// <summary>The language chosen before, read ahead of everything else.</summary>
    private static string? LanguageOfViewer()
    {
        try
        {
            string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "CutSight", "viewer.json");
            using var settings = JsonDocument.Parse(System.IO.File.ReadAllBytes(file));
            return settings.RootElement.TryGetProperty("Language", out var value) ? value.GetString() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static nint ParseHandle(string text)
    {
        bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return long.TryParse(hex ? text[2..] : text, hex ? NumberStyles.HexNumber : NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)
            ? (nint)value : 0;
    }
}
