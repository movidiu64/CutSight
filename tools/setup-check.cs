#:project ../src/CutSight.Core/CutSight.Core.csproj
#:property PublishAot=false
// Checks the installer on Windows, silently: something in the way, over a folder copied by hand, over a version that runs, moved to another place, and removed.
// It installs CutSight for real and deletes the settings of this user, so it runs only on a build machine (or with CUTSIGHT_SETUP_CHECK=yes).
//
//   dotnet run tools/setup-check.cs -- out/CutSight-x.y.z-setup-win-x64.exe
using System.Diagnostics;
using System.Runtime.InteropServices;
using CutSight.Core.Updates;
using Microsoft.Win32;

if (!OperatingSystem.IsWindows() || (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" && Environment.GetEnvironmentVariable("CUTSIGHT_SETUP_CHECK") != "yes"))
{
    Console.Error.WriteLine("Only on a build machine with Windows: it deletes the settings of CutSight.");
    return 2;
}

string setup = Path.GetFullPath(args[0]);
string root = Path.Combine(Path.GetTempPath(), "cutsight setup " + Guid.NewGuid().ToString("N")[..8]);
string notepad = Path.Combine(root, "Notepad++"), plugin = Path.Combine(notepad, "plugins", "CutSight"), viewer = Path.Combine(plugin, "viewer");
string alone = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "CutSight");
string settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CutSight");
string shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "CutSight.lnk");
const string classes = @"HKEY_LOCAL_MACHINE\Software\Classes\";
var clock = Stopwatch.StartNew();
try
{
    // Notepad++ needs only its name here, and to be a program for x64. In it, an older CutSight copied by hand.
    Directory.CreateDirectory(notepad);
    File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), Path.Combine(notepad, "notepad++.exe"));
    foreach (string file in new[] { "CutSight.dll", "viewer/CutSight.exe", "viewer/Gone.dll", "viewer/xx/Gone.resources.dll", "viewer/mine.nc" })
        Write(Path.Combine(plugin, file), "by hand");
    Write(Path.Combine(settings, "viewer.json"), "{}");
    Registry.SetValue(classes + ".nc", "", "Other.Program");

    // Something in the way: an installation that fails leaves what was there.
    Directory.CreateDirectory(Path.Combine(plugin, "LICENSE"));
    Run(setup, $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART \"/NOTEPAD={notepad}\"", 5);
    Directory.Delete(Path.Combine(plugin, "LICENSE"));
    Check(Directory.EnumerateFiles(plugin, "*", SearchOption.AllDirectories).Count(f => File.ReadAllText(f) == "by hand") == 5, "the older files are back after an installation that failed");

    Run(setup, $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART \"/NOTEPAD={notepad}\" /TASKS=programs", 0);
    Check(File.Exists(Path.Combine(viewer, "coreclr.dll")) && new FileInfo(Path.Combine(viewer, "CutSight.exe")).Length > 10000
        && new FileInfo(Path.Combine(plugin, "CutSight.dll")).Length > 10000, "the plugin and the viewer with .NET are in Notepad++");
    Check(!File.Exists(Path.Combine(viewer, "Gone.dll")) && !Directory.Exists(Path.Combine(viewer, "xx")), "what was left of the copy made by hand is gone");
    Check(File.Exists(Path.Combine(viewer, "mine.nc")), "a file of somebody else is not");
    Check(new UpdateInstaller(viewer).BySetup, "the viewer knows that it was installed");
    Check(File.Exists(shortcut), "it is in the Start menu");
    Check(Opens(".nc") == "CutSight.Program" && Opens(".tap") == "CutSight.Program" && Opens(".h") != "CutSight.Program", "a double click opens .nc and .tap, not .h");

    // An "older version": the same files with a few bytes more, in use while the new one comes, as when the viewer updates itself.
    string[] changed = [Path.Combine(viewer, "CutSight.exe"), Path.Combine(viewer, "CutSight.Core.dll"), Path.Combine(plugin, "CutSight.dll")];
    var sizes = changed.ToDictionary(f => f, f => new FileInfo(f).Length);
    foreach (string file in changed)
        File.AppendAllText(file, "older");
    var loaded = NativeLibrary.Load(changed[2]);
    using (var running = Process.Start(new ProcessStartInfo(changed[0], "--mcp") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true })!)
    {
        Thread.Sleep(4000);
        Run(setup, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /UPDATE=1", 100);
        Check(changed.All(f => new FileInfo(f).Length == sizes[f]), "the new files are in place, and the plugin is told as changed");
        Check(!running.HasExited, "the older viewer goes on");
        running.StandardInput.Close();
        Check(running.WaitForExit(30000), "it ends with its input");
    }
    NativeLibrary.Free(loaded);
    Run(setup, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /UPDATE=1", 0);
    Check(!Directory.EnumerateFiles(plugin, "*cutsight-old*", SearchOption.AllDirectories).Any(), "the same version again changes nothing, and the older files are gone");
    Check(Opens(".nc") == "CutSight.Program", "the choice of files is kept");

    Run(setup, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOTEPAD=none", 0);
    Check(File.Exists(Path.Combine(alone, "viewer", "CutSight.exe")) && !File.Exists(Path.Combine(alone, "CutSight.dll")), "CutSight with its own editor, in Program Files");
    Check(Directory.EnumerateFiles(plugin, "*", SearchOption.AllDirectories).Select(Path.GetFileName).SequenceEqual(["mine.nc"]), "nothing of it stays in Notepad++");
    Check(File.Exists(Path.Combine(settings, "viewer.json")), "the settings are still there");
    Run(setup, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /UPDATE=1", 0);
    Check(!File.Exists(Path.Combine(plugin, "CutSight.dll")) && File.Exists(Path.Combine(alone, "viewer", "CutSight.exe")), "an update stays without the plugin");

    Run(Path.Combine(alone, "unins000.exe"), "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SETTINGS=delete", 0);
    // The uninstaller that was started has ended, but a copy of it goes on: it deletes the folder, and after that the settings.
    for (int i = 0; i < 40 && (Directory.Exists(alone) || Directory.Exists(settings) || Opens(".nc") != "Other.Program"); i++)
        Thread.Sleep(250);
    if (Directory.Exists(alone))
    {
        Console.Error.WriteLine(File.ReadAllText(Path.Combine(Path.GetTempPath(), "cutsight-setup.log")));
        Console.Error.WriteLine("left: " + string.Join(", ", Directory.EnumerateFileSystemEntries(alone, "*", SearchOption.AllDirectories)));
    }
    Check(!Directory.Exists(alone), "removed with its folder");
    Check(!Directory.Exists(settings) && !File.Exists(shortcut), "the settings and the shortcut are gone too");
    Check(Opens(".nc") == "Other.Program" && Opens(".tap") is null or "", "a double click opens what it did before");
    Check(Registry.GetValue(@"HKEY_LOCAL_MACHINE\Software\CutSight\Capabilities", "ApplicationName", null) is null && Registry.GetValue(classes + "CutSight.Program", "", null) is null,
        "nothing stays in the registry");
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    return 1;
}
Directory.Delete(root, recursive: true);
return 0;

void Run(string file, string arguments, int expected)
{
    string log = Path.Combine(Path.GetTempPath(), "cutsight-setup.log");
    using var process = Process.Start(new ProcessStartInfo(file, $"{arguments} \"/LOG={log}\"") { UseShellExecute = false })!;
    bool ended = process.WaitForExit(120000);
    if (ended && process.ExitCode == expected)
        return;
    Console.Error.WriteLine(File.Exists(log) ? File.ReadAllText(log) : "no log");
    throw new InvalidOperationException($"{Path.GetFileName(file)} {arguments}: " + (ended ? $"exit code {process.ExitCode}, not {expected}" : "it did not end"));
}

string? Opens(string extension) => Registry.GetValue(classes + extension, "", null) as string;

static void Write(string file, string text)
{
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    File.WriteAllText(file, text);
}

void Check(bool good, string what)
{
    if (!good)
        throw new InvalidOperationException("not so: " + what);
    Console.WriteLine($"ok  {what} ({clock.Elapsed.TotalSeconds:0} s)");
}
