namespace CutSight.Core.Editing;

/// <summary>The other programs in the folder of a program, by their names.</summary>
public static class ProgramFolder
{
    /// <summary>Heidenhain point tables are asked for with their extension: NAME.PNT often stands beside NAME.H.</summary>
    private const string PointTable = ".pnt";

    /// <summary>What programs are called at the end.</summary>
    public static IReadOnlyList<string> Extensions { get; } =
        ["", ".nc", ".ngc", ".tap", ".cnc", ".gcode", ".mpf", ".spf", ".eia", ".iso", ".i", ".pm", ".prg", ".ptp", ".h", ".hc", ".txt"];

    public static bool Exists(string? program) => program is not null && Directory.Exists(Path.GetDirectoryName(program));

    /// <summary>The programs in the folder, without point tables; none when it cannot be read.</summary>
    public static IReadOnlyList<string> Programs(string program)
    {
        try
        {
            return [.. Directory.EnumerateFiles(Path.GetDirectoryName(program)!).Where(IsProgram)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
    }

    private static bool IsProgram(string file) => Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The file with one of these names (without extension, in any case) beside the program; null when there is none. Several with this name
    /// (1.tap, 1.i): the one with the program's own extension first.
    /// </summary>
    public static string? Find(string program, params string[] names)
    {
        try
        {
            string own = Path.GetExtension(program);
            return Directory.EnumerateFiles(Path.GetDirectoryName(program)!)
                .OrderBy(f => Path.GetExtension(f).Equals(own, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(f => f, StringComparer.Ordinal)
                .FirstOrDefault(file => PointTable.Equals(Path.GetExtension(file), StringComparison.OrdinalIgnoreCase)
                    ? names.Contains(Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)
                    : IsProgram(file) && names.Contains(Path.GetFileNameWithoutExtension(file), StringComparer.OrdinalIgnoreCase) && !Same(file, program));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The program that a comment names, with or without its extension.</summary>
    public static string? Named(string program, string name) => Pick(Programs(program), program, name);

    internal static string? Pick(IEnumerable<string> files, string program, string name)
    {
        string own = Path.GetExtension(program);
        return files.Where(f => !Same(f, program)).OrderBy(f => f, StringComparer.Ordinal).Select(f => (File: f, Rank: Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase) ? 0
                : !Path.GetFileNameWithoutExtension(f).Equals(name, StringComparison.OrdinalIgnoreCase) ? 3 : Path.GetExtension(f).Equals(own, StringComparison.OrdinalIgnoreCase) ? 1 : 2))
            .Where(f => f.Rank < 3).OrderBy(f => f.Rank).Select(f => f.File).FirstOrDefault();
    }

    /// <summary>How a comment names a file beside the program: without its extension, unless another one would be found then.</summary>
    public static string NameFor(string program, string file)
    {
        string stem = Path.GetFileNameWithoutExtension(file);
        return Named(program, stem) is { } found && Same(found, file) ? stem : Path.GetFileName(file);
    }

    /// <summary>Reads the file with one of these names beside the program, and says its name.</summary>
    public static (string Text, string Name)? Read(string program, params string[] names)
    {
        try
        {
            return Find(program, names) is { } file ? (ProgramFile.Read(File.ReadAllBytes(file)).Text, Path.GetFileName(file)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A subprogram by its number: O2001, O2001.nc, 2001.nc…</summary>
    public static (string Text, string Name)? Subprogram(string program, int number) => Read(program, NamesOf(number));

    internal static string[] NamesOf(int number) => [$"O{number:0000}", $"O{number}", $"{number:0000}", $"{number}"];

    public static bool Same(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    public static bool InSameFolder(string a, string b) => string.Equals(Path.GetDirectoryName(Path.GetFullPath(a)), Path.GetDirectoryName(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>When a file was written, and how long it is: to see that it is another one now. Empty when it is not there.</summary>
    internal static string Stamp(string file)
    {
        try
        {
            var info = new FileInfo(file);
            return info.Exists ? FormattableString.Invariant($"{info.LastWriteTimeUtc.Ticks} {info.Length}") : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "";
        }
    }
}
