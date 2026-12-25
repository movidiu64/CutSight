using System.Globalization;
using System.Text;

namespace CutSight.Core.Editing;

/// <summary>
/// The name of a template in a program. What writes programs often leaves only capitals, digits and a few signs in a comment, so a name is
/// found by its letters and digits alone.
/// </summary>
public static class TemplateName
{
    /// <summary>The name as a comment can carry it: without accents and without brackets.</summary>
    public static string InProgram(string name) =>
        string.Join(' ', new string([.. WithoutAccents(name).Select(c => c is >= ' ' and <= '~' and not ('(' or ')' or ';') ? c : ' ')]).Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The saved name that is meant: the very same, or the only one with the same letters and digits. Null when none is, or more than one.</summary>
    public static string? Find(IEnumerable<string> names, string name)
    {
        var all = names.ToList();
        if (all.Find(n => n.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) is { } same)
            return same;
        string key = Key(name);
        return key.Length > 0 && all.Where(n => Key(n) == key).ToList() is [var one] ? one : null;
    }

    private static string Key(string name) => new([.. WithoutAccents(name).Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant)]);

    private static string WithoutAccents(string name) =>
        new([.. name.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)]);
}
