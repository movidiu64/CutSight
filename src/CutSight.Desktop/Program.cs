using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.OpenGL;

namespace CutSight.Desktop;

/// <summary>
/// CutSight.Desktop [file] [--dock HWND] [--language ro]. As the WPF viewer: with --dock it lives inside that window, the
/// panel of Notepad++, and ends with it; otherwise it opens its own.
/// </summary>
internal static class Program
{
    public static string? File { get; private set; }

    /// <summary>The panel to live in, or zero.</summary>
    public static nint Dock { get; private set; }

    [STAThread]
    private static int Main(string[] args)
    {
        string? language = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--dock" && i + 1 < args.Length)
                Dock = ParseHandle(args[++i]);
            else if (args[i] == "--language" && i + 1 < args.Length)
                language = args[++i];
            else if (!args[i].StartsWith('-'))
                File ??= args[i];
        }
        if (Dock != 0 && !(OperatingSystem.IsWindows() && DockedWindow.IsUsableParent(Dock)))
            return 0; // Notepad++ was closed meanwhile
        Use(language ?? LanguageOfViewer());
        return Build().StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
    }

    /// <summary>
    /// The 3D view needs desktop OpenGL 3.3, which Avalonia does not take by itself: on Windows it draws with Direct3D, on Linux
    /// it may choose OpenGL ES. Without OpenGL the window still opens, and says so in the place of the 3D view.
    /// </summary>
    public static AppBuilder Build() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .With(new Win32PlatformOptions
        {
            RenderingMode = [Win32RenderingMode.Wgl, Win32RenderingMode.Software],
            WglProfiles = [new GlVersion(GlProfileType.OpenGL, 4, 0), new GlVersion(GlProfileType.OpenGL, 3, 3)],
        })
        .With(new X11PlatformOptions
        {
            RenderingMode = [X11RenderingMode.Glx, X11RenderingMode.Software],
            GlProfiles = [new GlVersion(GlProfileType.OpenGL, 4, 0), new GlVersion(GlProfileType.OpenGL, 3, 3)],
            GlxRendererBlacklist = [], // software OpenGL (llvmpipe) is slow, but it shows the part
        });

    private static void Use(string? language)
    {
        Language.Use(language);
        // Numbers are written as in programs, with a point.
        CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
    }

    /// <summary>The language chosen in the WPF viewer. Its settings are only read here.</summary>
    private static string? LanguageOfViewer()
    {
        try
        {
            string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CutSight", "viewer.json");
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
