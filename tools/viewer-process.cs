#:project ../src/CutSight.Core/CutSight.Core.csproj
#:property PublishAot=false
// Checks on Windows, with the package of the plugin, what unit tests cannot: CutSight.exe --mcp answers on its standard input and
// output, and an update exchanges the files of a viewer that runs.
//
//   dotnet run tools/viewer-process.cs -- out/CutSight-x.y.z-win-x64.zip
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json.Nodes;
using CutSight.Core.Remote;
using CutSight.Core.Updates;

string package = Path.GetFullPath(args[0]);
string root = Path.Combine(Path.GetTempPath(), "cutsight-" + Guid.NewGuid().ToString("N"));
ZipFile.ExtractToDirectory(package, root);
string viewer = Path.Combine(root, "CutSight", "viewer");
string[] changed = [Path.Combine(viewer, "CutSight.exe"), Path.Combine(viewer, "CutSight.Core.dll"), Path.Combine(root, "CutSight", "CutSight.dll")];
try
{
    // An "older version": the same files with a few bytes more, which do not matter to Windows.
    var sizes = changed.ToDictionary(f => f, f => new FileInfo(f).Length);
    foreach (string file in changed)
        await File.AppendAllTextAsync(file, "older");

    using var running = Start();
    await Ask(running, "initialize", """{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"check","version":"1"}}""", 1);
    await running.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
    var tools = await Ask(running, "tools/list", "{}", 2);
    int count = tools["result"]!["tools"]!.AsArray().Count;
    Check(count == ViewerTools.All.Count, $"{count} tools listed by CutSight.exe --mcp");
    var refused = await Ask(running, "tools/call", """{"name":"status","arguments":{}}""", 3);
    Check((bool?)refused["result"]!["isError"] == true, "refused, as it is not allowed in the settings");

    var installer = new UpdateInstaller(viewer);
    await using (var zip = File.OpenRead(package))
        Check(installer.Install(zip), "installed while the viewer runs, and the plugin changed");
    Check(changed.All(f => new FileInfo(f).Length == sizes[f]), "the new files are in place");
    Check(!running.HasExited && (await Ask(running, "tools/list", "{}", 4))["result"] is not null, "the older viewer goes on");

    using var next = Start();
    await Ask(next, "initialize", """{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"check","version":"1"}}""", 1);
    Console.WriteLine("ok  the new viewer starts next to it");
    await End(running);
    var left = installer.CleanUp();
    for (int i = 0; i < 10 && left.Count > 0; i++)
    {
        Console.WriteLine("    still in use: " + string.Join(", ", left.Select(Path.GetFileName)));
        await Task.Delay(1000);
        left = installer.CleanUp();
    }
    Check(left.Count == 0, "the older files are cleaned up");
    await End(next);
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    return 1; // the folder stays: a viewer may still run in it
}
Directory.Delete(root, recursive: true);
return 0;

Process Start() => Process.Start(new ProcessStartInfo(Path.Combine(viewer, "CutSight.exe"), "--mcp")
    { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true })!;

static async Task<JsonNode> Ask(Process process, string method, string parameters, int id)
{
    await process.StandardInput.WriteLineAsync($$"""{"jsonrpc":"2.0","id":{{id}},"method":"{{method}}","params":{{parameters}}}""");
    await process.StandardInput.FlushAsync();
    while (await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)) is { } line)
    {
        if (JsonNode.Parse(line) is { } answer && (int?)answer["id"] == id)
            return answer;
    }
    throw new InvalidOperationException($"{method}: the viewer ended without an answer");
}

static async Task End(Process process)
{
    process.StandardInput.Close();
    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
    Check(process.ExitCode == 0, "it ends with its input");
}

static void Check(bool good, string what)
{
    if (!good)
        throw new InvalidOperationException("not so: " + what);
    Console.WriteLine("ok  " + what);
}
