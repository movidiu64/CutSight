namespace CutSight.Core.Updates;

/// <summary>
/// CutSight for Linux as one file. While it runs, its files are in a folder that belongs to that process and goes away with it: so what
/// starts CutSight again, or has its address written down, needs the file itself. An update replaces the file; the running one goes on
/// with the old one, which the system keeps until then.
/// </summary>
public static class AppImage
{
    private const string New = ".cutsight-new";

    /// <summary>The file this process was started from, or null when it is no AppImage.</summary>
    public static string? Running { get; } = OperatingSystem.IsLinux()
        ? Find(Environment.GetEnvironmentVariable("APPIMAGE"), Environment.GetEnvironmentVariable("APPDIR"), AppContext.BaseDirectory)
        : null;

    /// <summary>The two variables are inherited: a CutSight that another AppImage has started is none itself.</summary>
    internal static string? Find(string? file, string? folder, string program) =>
        file is { Length: > 0 } && folder is { Length: > 0 }
        && Path.GetFullPath(program).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? file : null;

    /// <summary>Puts a new version in the place of the file. It is written beside it first, so a full disk or a folder without the right to write changes nothing.</summary>
    public static void Replace(Stream package, string file)
    {
        file = File.ResolveLinkTarget(file, returnFinalTarget: true)?.FullName ?? file;
        string written = file + New;
        try
        {
            using (var into = new FileStream(written, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                package.CopyTo(into);
                into.Flush(flushToDisk: true);
            }
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(written, File.GetUnixFileMode(file) | UnixFileMode.UserExecute);
            File.Move(written, file, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(written);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
            throw;
        }
    }
}
