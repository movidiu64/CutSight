using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CutSight.Core.Languages;

namespace CutSight.Core.Parts;

/// <summary>Why a STEP file could not be read.</summary>
public sealed class StepException(LocalText text) : FormatException(text.English), IHasText
{
    public LocalText Text => text;
}

/// <summary>
/// A model from a STEP file as triangles. The converter, a program of its own (src/CutSight.Step), makes them with solidcore, the
/// 3D kernel of SolidCraft. What it made is kept, so a file that did not change is read at once the next time.
/// </summary>
public sealed class StepFile
{
    /// <summary>Longer than any part of a shop should take; an assembly of thousands of faces may.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromMinutes(3);

    private const int Kept = 30;

    private static readonly SemaphoreSlim OneAtATime = new(1);

    private StepFile(StlMesh mesh, IReadOnlyList<string> names, IReadOnlyList<LocalText> problems) => (Mesh, Names, Problems) = (mesh, names, problems);

    public StlMesh Mesh { get; }

    public int Bodies => Names.Count;

    /// <summary>What the file calls each body; its number is that of the piece of the mesh. Empty where it has no name.</summary>
    public IReadOnlyList<string> Names { get; }

    /// <summary>What of the file is not in the triangles, or was assumed.</summary>
    public IReadOnlyList<LocalText> Problems { get; }

    /// <summary>Where the converter is: beside the viewer. Another place is for tests.</summary>
    public static string Converter { get; set; } = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "cutsight-step.exe" : "cutsight-step");

    /// <summary>Where the triangles are kept.</summary>
    public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "CutSight", "step");

    public static bool IsStep(string? path) => Path.GetExtension(path)?.ToLowerInvariant() is ".step" or ".stp";

    /// <summary>True when the triangles of the file, as it is now, were made before.</summary>
    public static bool IsKept(string path)
    {
        try
        {
            string kept = KeptAs(path);
            return File.Exists(kept + ".json") && File.Exists(kept + ".stl");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>The model as it was made before; null when the file is new or was changed since.</summary>
    public static StepFile? Find(string path)
    {
        try
        {
            return IsKept(path) ? Read(KeptAs(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            return null; // it is made again
        }
    }

    /// <summary>The model, made now when it was not kept.</summary>
    /// <exception cref="StepException">It is no STEP file with a shape, or the converter could not read it.</exception>
    public static StepFile Load(string path, CancellationToken cancel = default)
    {
        if (Find(path) is { } before)
            return before;
        OneAtATime.Wait(cancel); // it takes all the processors
        try
        {
            if (Find(path) is { } meanwhile)
                return meanwhile;
            string kept = KeptAs(path);
            Directory.CreateDirectory(Folder);
            string own = $"{kept}.{Guid.NewGuid():N}", triangles = own + ".tmp", report = own + ".report.tmp";
            try
            {
                File.WriteAllText(report, Convert(path, triangles, cancel));
                if (Keep(triangles, report, kept, () => Find(path), cancel) is { } others)
                    return others;
            }
            finally
            {
                File.Delete(triangles);
                File.Delete(report);
            }
            DropOld();
            return Read(kept);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw new StepException("The converter for STEP files gave an answer that could not be read.");
        }
        finally
        {
            OneAtATime.Release();
        }
    }

    /// <summary>
    /// Puts what was made in its place. Another CutSight may have made the same model at the same time and hold the files just then: its
    /// model is as good.
    /// </summary>
    /// <returns>The model of the other one; null when this one was kept.</returns>
    internal static StepFile? Keep(string triangles, string report, string kept, Func<StepFile?> find, CancellationToken cancel = default)
    {
        for (int tries = 0; ; tries++)
        {
            try
            {
                if (File.Exists(triangles))
                    File.Move(triangles, kept + ".stl", overwrite: true);
                File.Move(report, kept + ".json", overwrite: true); // the last one, and whole: with it the model is there
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && tries < 40)
            {
                if (find() is { } others)
                    return others;
                cancel.WaitHandle.WaitOne(50);
                cancel.ThrowIfCancellationRequested();
            }
        }
    }

    /// <summary>Changes with the file and with the converter.</summary>
    private static string KeptAs(string path)
    {
        var (file, converter) = (new FileInfo(path), new FileInfo(Converter));
        string key = $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{(converter.Exists ? converter.Length : 0)}|{(converter.Exists ? converter.LastWriteTimeUtc.Ticks : 0)}";
        return Path.Combine(Folder, System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24]);
    }

    private static string Convert(string path, string triangles, CancellationToken cancel)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("There is no such file.", path);
        if (!File.Exists(Converter))
            throw new StepException($"{Path.GetFileName(Converter)} is missing beside the viewer. Install CutSight again.");
        var start = new ProcessStartInfo(Converter)
        {
            ArgumentList = { Path.GetFullPath(path), triangles },
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        start.Environment["RUST_MIN_STACK"] = "67108864"; // solidcore works with deep stacks, on each of its threads
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(Patience);
        try
        {
            using var process = Process.Start(start) ?? throw new StepException("The converter for STEP files did not start.");
            using var stop = limit.Token.Register(() => Stop(process));
            try
            {
                process.PriorityClass = ProcessPriorityClass.BelowNormal; // the view stays smooth meanwhile
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
            }
            var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
            string report = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            cancel.ThrowIfCancellationRequested();
            if (limit.IsCancellationRequested)
                throw new StepException($"It takes more than {Patience.TotalMinutes:0} minutes. Export only the part, or an STL.");
            if (process.ExitCode != 0)
                throw new StepException(errors.Result.Trim() is { Length: > 0 } reason ? LocalText.Format("{0}", reason.Split('\n')[^1].Trim()) : "The converter for STEP files stopped.");
            return report;
        }
        catch (Win32Exception ex)
        {
            throw new StepException($"The converter for STEP files did not start: {ex.Message}");
        }

        static void Stop(Process process)
        {
            try
            {
                process.Kill();
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                // It ended by itself.
            }
        }
    }

    private static StepFile Read(string kept)
    {
        using var report = JsonDocument.Parse(File.ReadAllText(kept + ".json"));
        var bodies = report.RootElement.GetProperty("bodies").EnumerateArray()
            .Select(b => (Triangles: b.GetProperty("triangles").GetInt32(), Missing: b.GetProperty("missing").GetInt32(), Closed: b.GetProperty("closed").GetBoolean(),
                Name: b.TryGetProperty("name", out var name) ? name.GetString() ?? "" : "")).ToList();
        var triangles = StlMesh.Load(kept + ".stl").Triangles;
        if (bodies.Sum(b => b.Triangles) != triangles.Count)
            throw new StepException("The converter for STEP files gave an answer that could not be read.");
        // Each body is a piece: two that touch are not one.
        int[] pieces = [.. bodies.SelectMany((b, i) => Enumerable.Repeat(i, b.Triangles))];

        var problems = report.RootElement.GetProperty("problems").EnumerateArray()
            .Select(p => (Kind: p.GetProperty("kind").GetString(), Faces: p.GetProperty("faces").GetInt32())).ToList();
        int leftOut = problems.Count(p => p.Kind == "left_out"), faces = bodies.Sum(b => b.Missing) + problems.Where(p => p.Kind == "face_left_out").Sum(p => Math.Max(p.Faces, 1));
        int open = bodies.Count(b => !b.Closed);
        var told = new List<LocalText>();
        if (leftOut > 0)
            told.Add($"{leftOut} {leftOut:body|bodies} of the STEP file could not be read and {leftOut:is|are} missing.");
        if (faces > 0)
            told.Add($"{faces} {faces:face|faces} of the STEP file could not be read and {faces:is|are} missing: there is a gap in the model.");
        else if (open > 0)
            told.Add($"{open} {open:body|bodies} of the STEP file {open:is|are} not closed: surfaces, not a solid.");
        if (problems.Any(p => p.Kind == "unit"))
            told.Add("The STEP file does not say its unit clearly: its sizes were taken as millimetres.");
        return new StepFile(new StlMesh(triangles, pieces), [.. bodies.Select(b => b.Name)], told);
    }

    /// <summary>Only the models used last stay.</summary>
    private static void DropOld()
    {
        try
        {
            foreach (var old in new DirectoryInfo(Folder).GetFiles("*.stl").OrderByDescending(f => f.LastWriteTimeUtc).Skip(Kept))
            {
                File.Delete(Path.ChangeExtension(old.FullName, ".json"));
                old.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Tried again after the next model.
        }
    }
}
