using System.Text.RegularExpressions;
using CutSight.Core.GCode;
using CutSight.Core.Help;

namespace CutSight.Core.Editing;

/// <summary>Something that can be written at the caret: a code of the control, or a word of a CUTSIGHT comment.</summary>
/// <param name="Word">What is written.</param>
/// <param name="Text">What it does, in the language of the viewer.</param>
public sealed record Completion(string Word, string Text);

/// <summary>What fits at the caret.</summary>
/// <param name="Start">Where the word starts in the line that is being written.</param>
/// <param name="Length">Up to the caret.</param>
public sealed record CompletionList(int Start, int Length, IReadOnlyList<Completion> Items);

/// <summary>The codes of the program's control, and the words of CUTSIGHT comments, for the list that comes up while one writes.</summary>
public static partial class CodeCompletion
{
    /// <summary>What can stand at <paramref name="caret"/> in a line; null for nothing.</summary>
    /// <param name="asked">Asked for with a key: all codes, also before a letter or a figure is written.</param>
    public static CompletionList? At(string line, int caret, Dialect dialect, bool wire, bool asked, HelpBook help)
    {
        caret = Math.Clamp(caret, 0, line.Length);
        if (Setting().Match(line[..caret]) is { Success: true } setting)
        {
            // A whole example, whose numbers are then changed; the comment is closed when nothing does it yet.
            string close = setting.Value[0] == '(' && !line[caret..].Contains(')') ? ")" : "";
            return caret < line.Length && char.IsAsciiLetterOrDigit(line[caret]) ? null
                : List(setting.Groups["word"], [.. help.Comments.SelectMany(c => c.Examples.Select(e => new Completion(e + close, Plain(c.Short)))).DistinctBy(c => c.Word)]);
        }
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
        return new CompletionList(caret, 0, Codes(dialect, wire));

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

    [GeneratedRegex(@"[(;]\s*CUTSIGHT[\s:]+(?<word>[A-Z0-9]*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Setting();
}
