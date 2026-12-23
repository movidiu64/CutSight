using System.Reflection;
using System.Text.RegularExpressions;
using CutSight.Core.GCode;

namespace CutSight.Core.Remote;

/// <summary>
/// The CUTSIGHT comments explained for an AI program that writes them. The text is docs/settings-in-comments.md itself,
/// so the two cannot say different things.
/// </summary>
public static partial class SettingsHelp
{
    private static readonly string Page = Read();

    /// <summary>The rows of the table: what each can be asked by (STOCK, T, G54 …), and the row.</summary>
    internal static IReadOnlyList<(string Word, string Row)> Rows { get; } =
        [.. Page.Split('\n').Where(l => l.StartsWith("| `", StringComparison.Ordinal))
            .Select(l => (WordOf(Quoted().Match(l).Groups[1].Value) ?? throw new InvalidOperationException($"Not a CUTSIGHT comment: {l}"), l))];

    /// <summary>All the comments, or those of one word; null when there are none of it.</summary>
    public static string? For(string? word)
    {
        word = Keyword().Replace(word ?? "", "").Trim();
        if (word.Length == 0)
            return Page;
        string? asked = WordOf(word);
        var rows = Rows.Where(r => r.Word == asked).ToList();
        if (rows.Count == 0) // HOLDER, BALL … are in the row of the tool
            rows = [.. Rows.Where(r => Regex.IsMatch(r.Row, $@"(?<!\w){Regex.Escape(word)}(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))];
        if (rows.Count == 0)
            return null;
        var notes = Page.Split('\n').Where(l => l.StartsWith("- ", StringComparison.Ordinal));
        return string.Join('\n', ["Written in the program as (CUTSIGHT …), in Heidenhain programs as ; CUTSIGHT …", "", .. rows.Select(r => r.Row), "", .. notes]);
    }

    /// <summary>What can be asked for.</summary>
    public static string Words => string.Join(", ", Rows.Select(r => r.Word).Distinct());

    private static string? WordOf(string comment) => ProgramSettings.KeyOf(comment) switch
    {
        null => null,
        ['T', >= '0' and <= '9', ..] => "T1",
        ['G', >= '0' and <= '9', ..] => "G54",
        var key => key,
    };

    /// <summary>The page without its title and without the part about the windows of the viewer.</summary>
    private static string Read()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("CutSight.SettingsInComments.md")!;
        using var reader = new StreamReader(stream);
        string page = reader.ReadToEnd().ReplaceLineEndings("\n");
        int end = page.IndexOf("\n## ", StringComparison.Ordinal);
        page = (end < 0 ? page : page[..end]).Trim();
        return Link().Replace(page[(page.IndexOf('\n') + 1)..].Trim(), "$1");
    }

    [GeneratedRegex(@"^\s*[(;]?\s*CUTSIGHT\b[\s:]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Keyword();

    [GeneratedRegex("`([^`]+)`")]
    internal static partial Regex Quoted();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)")]
    private static partial Regex Link();
}
