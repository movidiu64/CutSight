namespace CutSight.Core.Editing;

/// <summary>A program that was open when the editor was closed, with the line of the caret (zero-based).</summary>
public sealed record LastProgram(string Path, int Line);

/// <summary>What the editor remembers of its programs from one start to the next: their files, never their text.</summary>
public sealed record ProgramHistory
{
    /// <summary>So many are remembered. Those that are open are left out of the list that is shown, so more than <see cref="Shown"/>.</summary>
    public const int Most = 30;

    /// <summary>So many are offered.</summary>
    public const int Shown = 10;

    /// <summary>On Linux a.nc and A.nc are two files.</summary>
    public static StringComparer PathComparer { get; } = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>The programs opened and closed last, the newest first.</summary>
    public IReadOnlyList<string> Recent { get; init; } = [];

    /// <summary>The programs that were open at the end, in the order of their tabs.</summary>
    public IReadOnlyList<LastProgram> Last { get; init; } = [];

    /// <summary>Which of <see cref="Last"/> was in front.</summary>
    public int Front { get; init; }

    public static bool Same(string? a, string? b) => PathComparer.Equals(a, b);

    /// <summary>With this program as the newest one.</summary>
    public ProgramHistory With(string path) => this with { Recent = [path, .. Recent.Where(p => !Same(p, path)).Take(Most - 1)] };

    public ProgramHistory Without(string path) => this with { Recent = [.. Recent.Where(p => !Same(p, path))] };

    /// <summary>What can be opened again: the recent ones that are not open.</summary>
    public IReadOnlyList<string> Offered(IReadOnlyCollection<string> open) => [.. Recent.Where(p => !open.Any(o => Same(o, p))).Take(Shown)];

    /// <summary>The folder of a file for a narrow place: its start and its end, which tell more than the middle.</summary>
    public static string ShortFolder(string path, int most = 44)
    {
        string folder = Path.GetDirectoryName(path) ?? "";
        if (folder.Length <= most)
            return folder;
        char[] separators = ['\\', '/'];
        // A share starts with two of them: \\server.
        int start = folder.IndexOfAny(separators, Math.Min(2, folder.Length));
        string head = start > 0 && start < most / 2 ? folder[..(start + 1)] : "";
        int room = most - head.Length - 1;
        int cut = folder.IndexOfAny(separators, folder.Length - room);
        return head + "…" + folder[(cut < 0 ? folder.Length - room : cut)..];
    }
}
