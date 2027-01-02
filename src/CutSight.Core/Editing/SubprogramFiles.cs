using System.Collections.Concurrent;

namespace CutSight.Core.Editing;

/// <summary>
/// The subprograms in files beside a program, as <see cref="ProgramFolder"/> finds them, and when each of them was written: to see later that
/// one is another now, or has come meanwhile.
/// </summary>
public sealed class SubprogramFiles(string program)
{
    private readonly ConcurrentDictionary<string, (string[] Names, string? File, string Stamp)> _asked = new();

    /// <summary>A subprogram by its number: O2001, O2001.nc, 2001.nc…</summary>
    public (string Text, string Name)? Subprogram(int number) => Read(ProgramFolder.NamesOf(number));

    public (string Text, string Name)? Named(string name) => Read([name]);

    private (string Text, string Name)? Read(string[] names)
    {
        string? file = ProgramFolder.Find(program, names);
        string stamp = StampOf(file); // before it is read: what is written meanwhile is found the next time
        var read = ProgramFolder.Read(program, names);
        _asked[string.Join('|', names)] = (names, file, read is null && file is not null ? "not read" : stamp);
        return read;
    }

    /// <summary>The name of a file that is another one than when it was read, or that was missing then; null when all are as they were.</summary>
    public string? Changed()
    {
        foreach (var (names, file, stamp) in _asked.Values)
        {
            string? now = ProgramFolder.Find(program, names);
            if (now != file || StampOf(now) != stamp)
                return Path.GetFileName(now ?? file);
        }
        return null;
    }

    private static string StampOf(string? file) => file is null ? "" : ProgramFolder.Stamp(file);
}
