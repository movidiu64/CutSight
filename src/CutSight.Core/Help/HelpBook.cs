using System.Reflection;
using System.Text.RegularExpressions;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Help;

/// <summary>One CUTSIGHT comment: examples of it, and what it takes. In the text, `…` is code and **…** a name in the viewer.</summary>
/// <param name="Key">What it sets, as <see cref="SettingsComments.KindOf"/> takes it.</param>
/// <param name="Use">The programs it is for; null for all of them.</param>
public sealed partial record HelpComment(string Key, IReadOnlyList<string> Examples, string Text, ToolUse? Use)
{
    /// <summary>The start of the text, long enough to know what the numbers are.</summary>
    public string Short
    {
        get
        {
            const int most = 140;
            string text = Text[..(FirstEnd().Match(Text) is { Success: true } end ? end.Index : Text.Length)];
            if (text.Length > most && text.IndexOf(": ", StringComparison.Ordinal) is > 0 and var colon)
                text = text[..colon];
            if (text.Length > most)
                text = text[..text.LastIndexOf(", ", most, StringComparison.Ordinal)] + " …";
            return text;
        }
    }

    [GeneratedRegex(@";\s|\.\s+(?=\p{Lu}|`)|\.$", RegexOptions.CultureInvariant)]
    private static partial Regex FirstEnd();
}

/// <summary>A line of the table of the mouse or of the keys: what is pressed (`…` for a key), and what it does.</summary>
public readonly record struct HelpKey(string Press, string Does);

/// <summary>
/// The help of the viewer. Its texts are those of the guide, in both languages: docs/settings-in-comments.md with its page in Romanian,
/// and the page of the 3D view. So what the viewer tells and what the guide tells cannot differ.
/// </summary>
public sealed partial class HelpBook
{
    private static readonly HelpBook InEnglish = new("CutSight.SettingsInComments.md", "CutSight.Help.view.en.md");
    private static readonly HelpBook InRomanian = new("CutSight.Help.settings.ro.md", "CutSight.Help.view.ro.md");

    private HelpBook(string settings, string view)
    {
        string[] page = Read(settings);
        // Whose programs a comment is for stands at the start of its text in English; the rows are the same in both languages.
        var uses = Rows(settings == EnglishPage ? page : Read(EnglishPage)).Select(r => UseOf(r.Text)).ToList();
        Comments = [.. Rows(page).Select((r, i) => new HelpComment(ProgramSettings.KeyOf(r.Examples[0])!, r.Examples, uses[i] is null ? r.Text : WithoutUse(r.Text), uses[i]))];
        int second = Array.FindIndex(page, l => l.StartsWith("## ", StringComparison.Ordinal));
        Rules = Points(page[..second]);
        Written = Points(page[second..]);
        string[] keys = Read(view);
        var heads = Enumerable.Range(0, keys.Length).Where(i => keys[i].StartsWith("## ", StringComparison.Ordinal)).ToList();
        Mouse = Keys(keys[heads[0]..heads[1]]);
        Keyboard = Keys(keys[heads[1]..heads[2]]);
    }

    private const string EnglishPage = "CutSight.SettingsInComments.md";

    public static HelpBook In(Language language) => language == Language.Romanian ? InRomanian : InEnglish;

    /// <summary>All the comments, in the order of the guide.</summary>
    public IReadOnlyList<HelpComment> Comments { get; }

    /// <summary>How the comments are read.</summary>
    public IReadOnlyList<string> Rules { get; }

    /// <summary>What the viewer writes by itself, and where.</summary>
    public IReadOnlyList<string> Written { get; }

    public IReadOnlyList<HelpKey> Mouse { get; }

    public IReadOnlyList<HelpKey> Keyboard { get; }

    /// <summary>The comments that a program of this kind can use.</summary>
    public IEnumerable<HelpComment> For(ToolUse use) => Comments.Where(c => (c.Use ?? use) == use && (use == ToolUse.Milling || !OnlyMilling(c, use)));

    /// <summary>The first page: one comment for each thing that can be set, the simplest one.</summary>
    public IEnumerable<HelpComment> Quick(ToolUse use) => For(use).Where(c => c.Key != SettingsComments.Fixture).DistinctBy(c => c.Key[0] is 'T' or 'G' && c.Key.Any(char.IsDigit) ? c.Key[..1] : c.Key);

    /// <summary>A lathe has no Y and its tools are inserts; what holds a part on the wire machine is not cut by it, and it has no tools.</summary>
    private static bool OnlyMilling(HelpComment comment, ToolUse use) => comment.Use is null
        && (SettingsComments.KindOf(comment.Key) == SettingsKind.Tools || comment.Key is SettingsComments.Rotary or SettingsComments.Axes or SettingsComments.Centres
            || (use == ToolUse.Wire && SettingsComments.KindOf(comment.Key) == SettingsKind.Fixture)
            || comment.Examples[0].StartsWith("STOCK FROM", StringComparison.Ordinal) || (use == ToolUse.Turning && comment.Examples.Any(e => NotTurned().IsMatch(e))));

    private static ToolUse? UseOf(string text) => text.StartsWith("On a lathe", StringComparison.Ordinal) ? ToolUse.Turning
        : text.StartsWith("Wire EDM", StringComparison.Ordinal) ? ToolUse.Wire : null;

    /// <summary>The page of a kind of program says already whose it is.</summary>
    private static string WithoutUse(string text)
    {
        text = text[(text.IndexOf(": ", StringComparison.Ordinal) + 2)..];
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    private static IEnumerable<(IReadOnlyList<string> Examples, string Text)> Rows(string[] page) =>
        page.Where(l => l.StartsWith("| `", StringComparison.Ordinal)).Select(l => l.Trim('|', ' ').Split(" | ", 2))
            .Select(cells => ((IReadOnlyList<string>)[.. Code().Matches(cells[0]).Select(m => m.Groups[1].Value)], cells[1]));

    /// <summary>The points of a list, each on a line of its own.</summary>
    private static string[] Points(string[] lines) => [.. lines.Where(l => l.StartsWith("- ", StringComparison.Ordinal)).Select(l => l[2..])];

    private static HelpKey[] Keys(string[] lines) =>
        [.. lines.Where(l => l.StartsWith("| ", StringComparison.Ordinal) && l.Any(char.IsLetter)).Select(l => l.Trim('|', ' ').Split(" | ", 2)).Select(c => new HelpKey(c[0], c[1]))];

    private static string[] Read(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return KeyCap().Replace(Link().Replace(reader.ReadToEnd().ReplaceLineEndings("\n"), "$1"), "`$1`").Split('\n');
    }

    [GeneratedRegex("`([^`]+)`")]
    private static partial Regex Code();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)")]
    private static partial Regex Link();

    [GeneratedRegex("<kbd>([^<]+)</kbd>")]
    private static partial Regex KeyCap();

    /// <summary>A place in Y, or a stock or a chuck that has places in X.</summary>
    [GeneratedRegex(@"(?<=\s)Y(?=[-\d.\s]|$)|^(?:STOCK|CHUCK)\b.*\sX")]
    private static partial Regex NotTurned();
}
