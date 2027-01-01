using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace CutSight.Core.Updates;

/// <summary>
/// Puts a new version in place of the one that runs. Windows does not let a file in use be written or deleted, but it can
/// be renamed: the old files step aside under another name and are deleted at a later start. Notepad++ goes on with
/// the plugin it has loaded until it is started again.
/// </summary>
public sealed class UpdateInstaller
{
    private const string Old = ".cutsight-old", New = ".cutsight-new";
    private const int MaxFiles = 5000;
    private const long MaxBytes = 1L << 30;

    private readonly string _viewer;
    private readonly string? _plugin;

    /// <param name="viewerFolder">The folder of CutSight.exe.</param>
    public UpdateInstaller(string viewerFolder)
    {
        _viewer = Path.TrimEndingDirectorySeparator(Path.GetFullPath(viewerFolder));
        string? parent = Path.GetDirectoryName(_viewer);
        if (parent is not null && Path.GetFileName(_viewer).Equals("viewer", StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(parent, "CutSight.dll")))
            _plugin = parent;
        BySetup = parent is not null && File.Exists(Path.Combine(parent, "unins000.exe"));
        SelfContained = File.Exists(Path.Combine(_viewer, "coreclr.dll"));
    }

    /// <summary>
    /// The installer (src/CutSight.Setup) has put it there. Then a newer installer updates it, not <see cref="Install"/>: it has the
    /// rights for the folder, and Windows knows the version and all files for the day CutSight is removed.
    /// </summary>
    public bool BySetup { get; }

    /// <summary>The viewer carries its own .NET runtime.</summary>
    public bool SelfContained { get; }

    /// <summary>The viewer is in the folder of the plugin, which is updated with it.</summary>
    public bool HasPlugin => _plugin is not null;

    /// <summary>Whether the bytes are those of the signed list. Without a digest they are not.</summary>
    public static bool IsIntact(Stream file, ReleaseFile expected) =>
        expected.Sha256 is { } sha && Convert.ToHexString(SHA256.HashData(file)).Equals(sha, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Replaces the files that differ. All of them are written next to the old ones first, so a full disk or a folder
    /// without the right to write changes nothing; if a file cannot be exchanged, the others are put back.
    /// </summary>
    /// <returns>Whether the plugin changed too, so that Notepad++ has to be started again.</returns>
    public bool Install(Stream package)
    {
        using var zip = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
        var files = Plan(zip);
        bool plugin = false;
        if (!Alone(TimeSpan.FromSeconds(10), () => plugin = Exchange(files)))
            throw new UpdateException("Another window of CutSight is being updated. Try again in a moment.");
        return plugin;
    }

    private bool Exchange(List<(ZipArchiveEntry Entry, string Target)> files)
    {
        var written = new List<string>();
        var done = new List<(string File, string? Aside)>();
        bool plugin = false;
        try
        {
            foreach (var (entry, target) in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                written.Add(target); // before it is there: a file half written is removed too
                entry.ExtractToFile(target + New, overwrite: true);
            }
            foreach (string target in written)
            {
                if (Same(target, target + New))
                    continue;
                string? aside = null;
                if (File.Exists(target))
                {
                    aside = FreeName(target);
                    File.Move(target, aside);
                }
                done.Add((target, aside));
                File.Move(target + New, target);
                plugin |= _plugin is not null && target == Path.Combine(_plugin, "CutSight.dll");
            }
            return plugin;
        }
        catch
        {
            for (int i = done.Count - 1; i >= 0; i--)
            {
                var (file, aside) = done[i];
                Try(() => File.Delete(file));
                if (aside is not null)
                    Try(() => File.Move(aside, file));
            }
            throw;
        }
        finally
        {
            foreach (string target in written)
                Try(() => File.Delete(target + New));
        }
    }

    /// <summary>
    /// Deletes what an update left behind, except files that are still in use, and returns those. The viewer before this one
    /// takes a moment to end; the plugin stays in use until Notepad++ is closed. While an update is being put in place nothing is deleted:
    /// its new files and the old ones that have stepped aside have the same names.
    /// </summary>
    public IReadOnlyList<string> CleanUp()
    {
        List<string> still = [];
        Try(() => still = Left());
        if (still.Count == 0)
            return still;
        Alone(TimeSpan.Zero, () => Try(() =>
        {
            // An update that was cut off between its two steps: the old file has stepped aside and the new one is whole, but not in its place.
            foreach (string file in Left().Where(f => f.EndsWith(New, StringComparison.Ordinal)))
            {
                string target = file[..^New.Length];
                if (!File.Exists(target) && File.Exists(target + Old))
                    Try(() => File.Move(file, target));
            }
            foreach (string file in Left())
                Try(() => File.Delete(file));
            still = Left();
        }));
        return still;

        List<string> Left()
        {
            var left = Directory.EnumerateFiles(_viewer, "*", SearchOption.AllDirectories);
            if (_plugin is not null)
                left = left.Concat(Directory.EnumerateFiles(_plugin));
            return left.Where(IsLeft).ToList();
        }

        static bool IsLeft(string file) => file.EndsWith(New, StringComparison.Ordinal) || Path.GetExtension(file).StartsWith(Old, StringComparison.Ordinal);
    }

    /// <summary>
    /// The libraries of the window that CutSight had until 0.9.0 (WPF, 80 MB in a viewer with its own .NET). An update by ZIP writes the new
    /// files and leaves those; they are deleted when the viewer that runs does not name them among its own.
    /// </summary>
    public void RemoveOldWindow() => Try(() =>
    {
        string list = Path.Combine(_viewer, "CutSight.deps.json");
        if (BySetup || !File.Exists(list)) // the installer removes them itself
            return;
        string own = File.ReadAllText(list);
        foreach (string file in OldWindow.SelectMany(name => Directory.EnumerateFiles(_viewer, name)).ToList())
        {
            if (!own.Contains($"{Path.GetFileName(file)}\"", StringComparison.OrdinalIgnoreCase))
                Try(() => File.Delete(file));
        }
    });

    private static readonly string[] OldWindow =
    [
        "GLWpfControl.dll", "OpenTK.Compute.dll", "OpenTK.Audio.OpenAL.dll", "OpenTK.Input.dll", "glfw3.dll", "Presentation*.dll", "ReachFramework.dll", "UIAutomation*.dll", "WindowsFormsIntegration.dll",
        "DirectWriteForwarder.dll", "System.Xaml.dll", "System.Printing.dll", "System.Windows.*.dll", "System.Private.Windows.*.dll", "Microsoft.VisualBasic.Forms.dll", "Accessibility.dll",
        "wpfgfx_cor3.dll", "PenImc_cor3.dll", "D3DCompiler_47_cor3.dll", "vcruntime140_cor3.dll",
    ];

    /// <summary>The files of the package and where each goes; the package has one folder, CutSight, as in the plugins folder.</summary>
    private List<(ZipArchiveEntry Entry, string Target)> Plan(ZipArchive zip)
    {
        const string root = "CutSight/", viewer = root + "viewer/";
        if (zip.Entries.Count > MaxFiles || zip.Entries.Sum(e => e.Length) > MaxBytes)
            throw new UpdateException("The package is far larger than CutSight.");
        var files = new List<(ZipArchiveEntry, string)>();
        foreach (var entry in zip.Entries)
        {
            string name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/'))
                continue;
            if (name.StartsWith(viewer, StringComparison.Ordinal))
                files.Add((entry, Inside(_viewer, name[viewer.Length..])));
            else if (_plugin is not null && name.StartsWith(root, StringComparison.Ordinal))
                files.Add((entry, Inside(_plugin, name[root.Length..])));
        }
        bool Has(string file) => files.Any(f => f.Item2 == file);
        if (!Has(Path.Combine(_viewer, "CutSight.exe")) || (_plugin is not null && !Has(Path.Combine(_plugin, "CutSight.dll"))))
            throw new UpdateException("The package is not one of CutSight.");
        return files;
    }

    /// <summary>A path of the package under a folder; one that leads out of it is refused.</summary>
    private static string Inside(string folder, string name)
    {
        string path = Path.GetFullPath(Path.Combine(folder, name));
        if (!path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new UpdateException("The package is not one of CutSight.");
        return path;
    }

    /// <summary>Does something while no other CutSight changes the files of this folder.</summary>
    /// <returns>False when another one still did after <paramref name="patience"/>; then nothing is done.</returns>
    private bool Alone(TimeSpan patience, Action action)
    {
        string folder = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_viewer.ToUpperInvariant())));
        using var turn = new Mutex(false, @"Local\CutSight.Update." + folder[..16]);
        try
        {
            if (!turn.WaitOne(patience))
                return false;
        }
        catch (AbandonedMutexException)
        {
            // The other one has ended in the middle of it: it is this one's turn all the same.
        }
        try
        {
            action();
        }
        finally
        {
            turn.ReleaseMutex();
        }
        return true;
    }

    private static string FreeName(string file)
    {
        for (int i = 0; ; i++)
        {
            string name = $"{file}{Old}{(i == 0 ? "" : i)}";
            Try(() => File.Delete(name));
            if (!File.Exists(name))
                return name;
        }
    }

    private static bool Same(string old, string now)
    {
        var a = new FileInfo(old);
        if (!a.Exists || a.Length != new FileInfo(now).Length)
            return false;
        using var x = new FileStream(old, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var y = File.OpenRead(now);
        return SHA256.HashData(x).AsSpan().SequenceEqual(SHA256.HashData(y));
    }

    private static void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
