using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.Editing;
using CutSight.Core.GCode;

namespace CutSight.Core.Machining;

/// <summary>One program of a part that is made in several clampings.</summary>
/// <param name="File">Its full path; for one that is missing the name in the comment.</param>
/// <param name="Clamping">In which clamping it cuts, from 1. Several programs can be in one.</param>
/// <param name="Place">How the part stands against the program before; null for the first one.</param>
/// <param name="IsMissing">A program names it, but it is not there.</param>
public sealed record PartProgram(string File, int Clamping, PartPlace? Place, bool IsMissing = false)
{
    public string Name => Path.GetFileName(File);
}

/// <summary>
/// The programs of a part, in the order they cut it. No list of them is kept anywhere: each one says in its STOCK FROM comment what it comes
/// after, so the list is found from any of them.
/// </summary>
public sealed partial class PartPrograms
{
    /// <summary>The comment stands at the top; long programs are not read whole for it.</summary>
    private const int Head = 64 * 1024;

    private readonly Dictionary<string, (string Stamp, PartPlace? From)> _seen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What a program says it starts from; null when that is no other program.</summary>
    public static PartPlace? FromOf(string text)
    {
        if (!text.Contains(ProgramSettings.Keyword, StringComparison.OrdinalIgnoreCase))
            return null;
        string? rest = SettingsComments.Of(text).Where(s => s.Key == SettingsComments.Stock).Select(s => s.Text[SettingsComments.Stock.Length..].Trim()).LastOrDefault();
        return rest is not null && PartPlace.Speaks(rest) ? PartPlace.Read(rest, 1) : null;
    }

    /// <summary>
    /// The program that seems to come before this one, as a comment names it: OP1 before OP2, 1203-10 before 1203-20. Only its name says so,
    /// so it is a proposal; null when there is none.
    /// </summary>
    public static string? Before(string program)
    {
        // Only the last number may differ, or the program of another part would do.
        static (string Around, decimal Number)? Read(string file) => Path.GetFileNameWithoutExtension(file) is var name && Number().Match(name) is { Success: true, Length: < 28 } last
            ? (name[..last.Index] + "#" + name[(last.Index + last.Length)..], decimal.Parse(last.Value, CultureInfo.InvariantCulture)) : null;

        if (Read(program) is not { } own)
            return null;
        return ProgramFolder.Programs(program).Select(f => (File: f, Read: Read(f)))
            .Where(f => f.Read is { } other && other.Number < own.Number && other.Around.Equals(own.Around, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.Read!.Value.Number).ThenBy(f => f.File, StringComparer.Ordinal).Select(f => ProgramFolder.NameFor(program, f.File)).FirstOrDefault();
    }

    /// <summary>The last number in a name.</summary>
    [GeneratedRegex(@"\d+(?!.*\d)", RegexOptions.CultureInvariant)]
    private static partial Regex Number();

    /// <summary>The programs of the part that this one cuts, itself among them; none when no program goes before or after it.</summary>
    /// <param name="text">The program as it stands in the editor: that counts, not its file.</param>
    public IReadOnlyList<PartProgram> Of(string? program, string text)
    {
        if (!ProgramFolder.Exists(program))
            return [];
        string own = Path.GetFullPath(program!);
        var from = new Dictionary<string, PartPlace>(StringComparer.OrdinalIgnoreCase);
        var files = ProgramFolder.Programs(own).Select(Path.GetFullPath).ToList();
        foreach (string file in files)
        {
            if ((ProgramFolder.Same(file, own) ? FromOf(text) : FromFile(file)) is { } place)
                from[file] = place;
        }
        if (from.Count == 0)
            return [];
        var before = from.ToDictionary(f => f.Key, f => ProgramFolder.Pick(files, f.Key, f.Value.File), StringComparer.OrdinalIgnoreCase);

        // Up to the first one, then down again through all that follow.
        string first = own;
        var way = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { own };
        while (before.GetValueOrDefault(first) is { } earlier && way.Add(earlier))
            first = earlier;
        var found = new List<PartProgram>();
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int start = 1;
        if (from.TryGetValue(first, out var lost) && before[first] is null)
        {
            found.Add(new(lost.File, 1, null, IsMissing: true));
            start = Next(1, lost);
        }
        Add(first, start);
        return found.Count > 1 ? found : [];

        void Add(string file, int clamping)
        {
            if (!done.Add(file))
                return;
            found.Add(new(file, clamping, from.GetValueOrDefault(file)));
            // Those in the same clamping come first: the part is not taken out for them.
            foreach (var (next, place) in from.Where(f => file.Equals(before[f.Key], StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.Value.IsSame ? 0 : 1).ThenBy(f => f.Key, StringComparer.OrdinalIgnoreCase))
                Add(next, Next(clamping, place));
        }

        static int Next(int clamping, PartPlace place) => place.IsSame ? clamping : clamping + 1;
    }

    private PartPlace? FromFile(string file)
    {
        string stamp = ProgramFolder.Stamp(file);
        lock (_seen)
        {
            if (_seen.TryGetValue(file, out var seen) && seen.Stamp == stamp)
                return seen.From;
        }
        PartPlace? from = null;
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[Math.Min(Head, stream.Length)];
            int read = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            // Only whole lines: with a letter cut in two it would not be read as UTF-8.
            if (read == Head && Array.LastIndexOf(bytes, (byte)'\n') is > 0 and int end)
                read = end;
            from = FromOf(ProgramFile.Read(bytes[..read]).Text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
        lock (_seen)
            _seen[file] = (stamp, from);
        return from;
    }
}
