using System.Text.RegularExpressions;
using CutSight.Core.GCode;
using CutSight.Core.Help;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Editing;

/// <summary>Something that can be written at the caret: a code of the control, or a word of a CUTSIGHT comment.</summary>
/// <param name="Word">What is written.</param>
/// <param name="Text">What it does, in the language of the viewer.</param>
/// <param name="Label">What the list shows of it, when that is not all that is written.</param>
public sealed record Completion(string Word, string Text, string? Label = null)
{
    public string Shown => Label ?? Word;
}

/// <summary>What fits at the caret.</summary>
/// <param name="Start">Where the word starts in the line that is being written.</param>
/// <param name="Length">Up to the caret.</param>
/// <param name="Settings">CUTSIGHT comments: examples, whose numbers are changed once they are written.</param>
public sealed record CompletionList(int Start, int Length, IReadOnlyList<Completion> Items, bool Settings = false);

/// <summary>The codes of the program's control, and the words of CUTSIGHT comments, for the list that comes up while one writes.</summary>
public static partial class CodeCompletion
{
    /// <summary>What can stand at <paramref name="caret"/> in a line; null for nothing.</summary>
    /// <param name="asked">Asked for with a key: all codes, also before a letter or a figure is written.</param>
    public static CompletionList? At(string line, int caret, Dialect dialect, bool wire, bool asked, HelpBook help)
    {
        caret = Math.Clamp(caret, 0, line.Length);
        if (SettingsAt(line, caret, dialect, wire, asked, help) is { } settings)
            return settings;
        if (InComment(line, caret))
            return null;
        // In front of a figure a code would run into it.
        if (caret < line.Length && (char.IsAsciiLetterOrDigit(line[caret]) || line[caret] == '.'))
            return null;
        var code = Code().Match(line[..caret]);
        if (code.Success && (asked || code.Groups["number"].Length > 0))
        {
            string typed = code.Groups["letter"].Value.ToUpperInvariant(), number = code.Groups["number"].Value;
            string bare = number.TrimStart('0');
            bool zero = number.Length > bare.Length; // G01: written as the program writes it
            var items = Codes(dialect, wire).Where(c => c.Word.StartsWith(typed, StringComparison.Ordinal));
            if (zero)
            {
                var single = items.Where(c => Whole(c.Word).Length == 1 && c.Word[1..].StartsWith(bare, StringComparison.Ordinal))
                    .Select(c => c with { Word = $"{c.Word[0]}0{c.Word[1..]}" });
                items = number == "0" ? items.Where(c => c.Word[1..] == "0").Concat(single) : single;
            }
            return List(code.Groups["word"], [.. items]);
        }
        if (!asked || (caret > 0 && char.IsAsciiLetter(line[caret - 1])))
            return null;
        // On an empty line a comment can stand too.
        return new CompletionList(caret, 0, line.Trim().Length > 0 ? Codes(dialect, wire) : [.. Codes(dialect, wire), .. Settings(dialect, wire, help)]);

        static CompletionList? List(Group word, IReadOnlyList<Completion> items)
        {
            items = [.. items.Where(c => c.Word.StartsWith(word.Value, StringComparison.OrdinalIgnoreCase))];
            // Nothing is left to write when the only one is there already.
            return items.Count == 0 || (items.Count == 1 && items[0].Word.Equals(word.Value, StringComparison.OrdinalIgnoreCase)) ? null
                : new CompletionList(word.Index, word.Length, items);
        }
    }

    /// <summary>All codes of the control, G before M, by their number.</summary>
    public static IReadOnlyList<Completion> Codes(Dialect dialect, bool wire) =>
        [.. CodeReference.Names(dialect, wire).OrderBy(c => c.Key[0]).ThenBy(c => double.Parse(c.Key[1..], System.Globalization.CultureInfo.InvariantCulture))
            .Select(c => new Completion(c.Key, c.Value.Local))];

    // ---------------------------------------------------------------- CUTSIGHT comments

    /// <summary>All the CUTSIGHT comments that a program of this kind can use, each as a whole comment of its control.</summary>
    public static IReadOnlyList<Completion> Settings(Dialect dialect, bool wire, HelpBook help) =>
        [.. Examples(dialect, wire, help).Select(e => new Completion(SettingsComments.Comment(e.Example, dialect), e.Does, e.Example))];

    private static IEnumerable<(string Example, string Does)> Examples(Dialect dialect, bool wire, HelpBook help) =>
        help.For(wire ? ToolUse.Wire : dialect.Turning ? ToolUse.Turning : ToolUse.Milling).SelectMany(c => c.Examples.Select(e => (Example: e, Does: Plain(c.Short)))).DistinctBy(e => e.Example);

    /// <summary>
    /// A CUTSIGHT comment that is being written, from its first letters on, also without its bracket. What is there already stays, with its
    /// own numbers, and the rest comes from the examples: STOCK X-5 goes on with Y0 Z-20 X100 Y80 Z0.
    /// </summary>
    private static CompletionList? SettingsAt(string line, int caret, Dialect dialect, bool wire, bool asked, HelpBook help)
    {
        string rest = line[caret..].Trim();
        if (rest.Length > 0 && rest[0] != ')')
            return null;
        string before = line[..caret];
        string close = rest.Length > 0 ? "" : ")";
        if (Setting().Match(before) is { Success: true } setting)
        {
            var written = setting.Groups["text"];
            return List(written, written.Value, e => e + (setting.Value[0] == '(' ? close : ""));
        }
        if (OpenName().Match(before) is { Success: true } open && IsName(open.Groups["name"].Value, asked ? 0 : 1))
            return List(open.Groups["name"], "", e => $"CUTSIGHT {e}{(open.Value[0] == '(' ? close : "")}");
        if (rest.Length == 0 && BareName().Match(before) is { Success: true } bare && IsName(bare.Groups["name"].Value, bare.Groups["text"].Success ? 8 : 2))
            return List(bare.Groups["all"], bare.Groups["text"].Value, e => SettingsComments.Comment(e, dialect));
        return null;

        static bool IsName(string name, int least) => name.Length >= least && "CUTSIGHT".StartsWith(name, StringComparison.OrdinalIgnoreCase);

        CompletionList? List(Group place, string written, Func<string, string> whole)
        {
            var items = Examples(dialect, wire, help).Select(e => (Example: GoOn(written, e.Example), e.Does))
                // Nothing is left to write when all of it is there.
                .Where(e => e.Example is not null && !e.Example.Equals(written.Trim(), StringComparison.OrdinalIgnoreCase))
                .DistinctBy(e => e.Example).Select(e => new Completion(whole(e.Example!), e.Does, e.Example)).ToList();
            return items.Count == 0 ? null : new CompletionList(place.Index, place.Length, items, Settings: true);
        }
    }

    /// <summary>What is written, followed by what an example has after it; null when the example is of another kind.</summary>
    private static string? GoOn(string written, string example)
    {
        string[] there = written.ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries), words = example.Split(' ');
        if (there.Length > words.Length)
            return null;
        for (int i = 0; i < there.Length; i++)
        {
            string mine = there[i], its = words[i];
            bool last = i == there.Length - 1 && !written.EndsWith(' ');
            if (mine.Equals(its, StringComparison.OrdinalIgnoreCase))
                continue;
            var (word, like) = (Word().Match(mine), Word().Match(its));
            if (word.Success && word.Groups["number"].Length > 0 && like.Success && like.Groups["number"].Length > 0)
            {
                // Another number of the same: T5 is a tool as T1 is, but CHUCK2 is another thing than CHUCK, and G5 will be G54 or G55.
                string name = word.Groups["name"].Value;
                if (name != like.Groups["name"].Value || (i == 0 && name.Length > 1) || (i == 0 && name == "G" && !WorkOffset().IsMatch(mine)))
                {
                    if (last && its.StartsWith(mine, StringComparison.OrdinalIgnoreCase))
                        continue;
                    return null;
                }
                words[i] = mine;
            }
            else if (!last || !its.StartsWith(mine, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }
        return string.Join(' ', words);
    }

    /// <summary>The numbers of the CUTSIGHT comment in a line, to be gone through one after another; none when there is no such comment.</summary>
    public static IReadOnlyList<(int Start, int Length)> NumbersOf(string line)
    {
        if (ProgramSettings.Comment.Match(line) is not { Success: true } comment)
            return [];
        var text = comment.Groups["text"];
        var numbers = new List<(int Start, int Length)>();
        bool first = true;
        foreach (Match word in Sized().Matches(line[..(text.Index + text.Length)], text.Index))
        {
            // The 2 of CHUCK2 belongs to its name, and those of BT40-ER32-70 are not sizes.
            if (word.Groups["number"].Success && !(first && word.Groups["name"].Length > 1))
                numbers.AddRange(word.Groups["number"].Captures.Select(n => (n.Index, n.Length)));
            first = false;
        }
        return numbers;
    }

    private static string Whole(string code) => code[1..].Split('.')[0];

    /// <summary>What the CUTSIGHT comment at a place in a line takes, with an example; null when there is none.</summary>
    public static Completion? SettingAt(string line, int position, HelpBook help)
    {
        if (ProgramSettings.Comment.Match(line) is not { Success: true } comment || position < comment.Index || position > comment.Index + comment.Length)
            return null;
        string text = comment.Groups["text"].Value.Trim();
        if (ProgramSettings.KeyOf(text) is not { } key)
            return null;
        var all = help.Comments.Where(c => c.Key == key || (Numbered(key) is { } kind && Numbered(c.Key) == kind)).ToList();
        // The one that has the most words of this comment: CHUCK is another thing on a lathe than on a rotary table.
        var words = Letters().Matches(text.ToUpperInvariant()).Select(m => m.Value).ToHashSet();
        return all.OrderByDescending(c => c.Examples.Max(Alike)).FirstOrDefault() is { } best
            ? new Completion(best.Examples[0], Plain(best.Text)) : null;

        // Words of it that are here count, those that are not count against it.
        int Alike(string example) => Letters().Matches(example).Select(m => m.Value).Distinct().Sum(w => words.Contains(w) ? 2 : -1);

        static char? Numbered(string key) => key.Length > 1 && (key[0] is 'T' or 'G') && char.IsAsciiDigit(key[1]) ? key[0] : null;
    }

    /// <summary>Without the marks of the guide for code and for names.</summary>
    private static string Plain(string text) => text.Replace("`", "").Replace("**", "");

    private static bool InComment(string line, int caret)
    {
        var styles = CodeStyler.Style(line[..caret]);
        return styles.Length > 0 && styles[^1] == CodeStyle.Comment && !line[..caret].TrimEnd().EndsWith(')');
    }

    [GeneratedRegex(@"[A-Z][A-Z_-]*")]
    private static partial Regex Letters();

    [GeneratedRegex(@"(?<![A-Za-z])(?<word>(?<letter>[GMgm])(?<number>\d*(?:\.\d*)?))$", RegexOptions.CultureInvariant)]
    private static partial Regex Code();

    [GeneratedRegex(@"[(;]\s*CUTSIGHT[\s:]+(?<text>[^()]*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Setting();

    [GeneratedRegex(@"[(;]\s*(?<name>[A-Z]*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OpenName();

    [GeneratedRegex(@"^\s*(?<all>(?<name>[A-Z]+)(?:\s+(?<text>[^()]*))?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BareName();

    /// <summary>X-5, STOCK, CHUCK2 or .5: the letters and the number of a word.</summary>
    [GeneratedRegex(@"^(?<name>[A-Z_-]*?)(?<number>[-+]?[\d.]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    /// <summary>Any word; with its number, or the two of a cone, when it is one or two letters and a size.</summary>
    [GeneratedRegex(@"(?<!\S)(?:(?<name>[A-Z]{0,2})(?<number>[-+]?(?:\d+\.?\d*|\.\d+))(?:/(?<number>\d+\.?\d*))?(?!\S)|\S+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Sized();

    [GeneratedRegex(@"^G5(?:[4-9]|4\.1)$", RegexOptions.CultureInvariant)]
    private static partial Regex WorkOffset();
}
