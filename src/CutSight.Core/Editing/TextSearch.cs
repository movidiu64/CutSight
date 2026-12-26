using System.Text;
using System.Text.RegularExpressions;

namespace CutSight.Core.Editing;

/// <param name="MatchCase">X is not x.</param>
/// <param name="WholeWord">G1 is not found in G10, nor X1 in X1.5.</param>
/// <param name="Regex">What is searched is a regular expression; ^ and $ are the ends of a line.</param>
public sealed record SearchOptions(bool MatchCase = false, bool WholeWord = false, bool Regex = false);

/// <summary>A place where the text was found.</summary>
public readonly record struct Found(int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>Finds and replaces text in a program.</summary>
public sealed class TextSearch
{
    /// <summary>An expression that takes longer than this is given up, so that the window does not stand still.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    private readonly Regex _regex;
    private readonly bool _pattern;

    private TextSearch(Regex regex, bool pattern) => (_regex, _pattern) = (regex, pattern);

    /// <summary>The search, or why the expression cannot be used.</summary>
    public static (TextSearch? Search, LocalText? Problem) For(string what, SearchOptions options)
    {
        if (what.Length == 0)
            return (null, null);
        string pattern = options.Regex ? WithLineEnds(what) : Regex.Escape(what);
        if (options.WholeWord)
        {
            // The point belongs to a number, so X1 is no word of its own in X1.5; a word that ends in something else needs no end.
            string before = !options.Regex && !IsWord(what[0]) ? "" : @"(?<![\w.])", after = !options.Regex && !IsWord(what[^1]) ? "" : @"(?!\w|\.\d)";
            pattern = $"{before}(?:{pattern}){after}";
        }
        try
        {
            var how = RegexOptions.CultureInvariant | RegexOptions.Multiline | (options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
            return (new TextSearch(new Regex(pattern, how, Patience), options.Regex), null);
        }
        catch (ArgumentException)
        {
            return (null, "This is not a regular expression that can be read.");
        }
    }

    /// <summary>"$" is before the \r of a line end too, and "." does not take it along.</summary>
    private static string WithLineEnds(string pattern)
    {
        var text = new StringBuilder(pattern.Length + 16);
        bool inside = false; // of [ ]
        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c == '\\' && i + 1 < pattern.Length)
                text.Append(c).Append(pattern[++i]);
            else if (inside || c is not ('$' or '.'))
                text.Append(c);
            else
                text.Append(c == '$' ? @"(?=\r?$)" : @"[^\r\n]");
            if (c is '[' or ']')
                inside = c == '[';
        }
        return text.ToString();
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>All places, from the first on. Empty ones (^, $) are left out.</summary>
    /// <exception cref="RegexMatchTimeoutException">The expression takes too long.</exception>
    public IReadOnlyList<Found> All(string text, int start = 0, int end = int.MaxValue, int most = int.MaxValue)
    {
        var found = new List<Found>();
        foreach (var place in Matches(text, start, end))
        {
            found.Add(new Found(place.Index, place.Length));
            if (found.Count >= most)
                break;
        }
        return found;
    }

    /// <summary>What comes in the place of each, from the first on.</summary>
    /// <exception cref="RegexMatchTimeoutException">The expression takes too long.</exception>
    public IReadOnlyList<(Found Place, string Text)> Replacements(string text, string with, int start = 0, int end = int.MaxValue) =>
        [.. Matches(text, start, end).Select(m => (new Found(m.Index, m.Length), Filled(m, with)))];

    /// <summary>What comes in the place of one that was found; null when it is not there any more.</summary>
    public string? Replacement(string text, Found place, string with)
    {
        var match = _regex.Match(text, place.Start);
        return match.Success && match.Index == place.Start && match.Length == place.Length ? Filled(match, with) : null;
    }

    private IEnumerable<Match> Matches(string text, int start, int end)
    {
        for (var m = _regex.Match(text, Math.Min(start, text.Length)); m.Success; m = m.NextMatch())
        {
            if (m.Index >= end)
                yield break;
            if (m.Length > 0 && m.Index + m.Length <= end)
                yield return m;
        }
    }

    /// <summary>In an expression $1 or \1 is what its first group found, as in Notepad++; \n, \r and \t are the signs.</summary>
    private string Filled(Match match, string with)
    {
        if (!_pattern)
            return with;
        var text = new StringBuilder(with.Length);
        for (int i = 0; i < with.Length; i++)
        {
            char c = with[i], next = i + 1 < with.Length ? with[i + 1] : '\0';
            if ((c is '$' or '\\') && char.IsAsciiDigit(next))
                text.Append(match.Groups[next - '0'].Value);
            else if (c == '$' && next == '&')
                text.Append(match.Value);
            else if (c == '\\' && (next is 'n' or 'r' or 't' or '\\'))
                text.Append(next switch { 'n' => '\n', 'r' => '\r', 't' => '\t', _ => '\\' });
            else if (c == '$' && next == '$')
                text.Append('$');
            else
            {
                text.Append(c);
                continue;
            }
            i++;
        }
        return text.ToString();
    }
}
