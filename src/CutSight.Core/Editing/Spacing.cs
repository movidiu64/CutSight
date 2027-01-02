using System.Text.RegularExpressions;
using CutSight.Core.GCode;

namespace CutSight.Core.Editing;

/// <summary>One blank between the words of a block, or none. Comments, macros and what is not plain words stay as they are.</summary>
public static class Spacing
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    // Atomic groups: a line that is not only words is given up at once.
    private static readonly Regex Words = new(@"^(?<skip>(?:\s*/\d?)+)?(?>\s*(?<word>(?:,\s*)?[A-Z]\s*(?:[-+]\s*)?(?:\d+(?:\.\d*)?|\.\d+)))+\s*(?<end>[*;]?)\s*$", Options);
    private static readonly Regex Blanks = new(@"\s+", Options);

    /// <param name="blanks">A blank between the words; otherwise they stand one against the other, which takes less memory.</param>
    public static ProgramEdit Run(string program, bool blanks, InterpreterOptions? options = null)
    {
        string[] before = ProgramEdit.Split(program);
        if (ProgramEdit.IsKlartext(before))
            return ProgramEdit.Refuse(program, "Klartext is written by the control itself: its spacing stays.");
        string[] after = [.. before];
        for (int i = 0; i < before.Length; i++)
        {
            string code = ProgramEdit.Code(before[i], false).TrimEnd();
            string rest = before[i][code.Length..].Trim(); // a comment at the end
            var m = Words.Match(code);
            if (!m.Success)
                continue;
            // A comment between the words would be lost.
            if (before[i][..code.Length] != code)
                continue;
            var words = m.Groups["word"].Captures.Select(c => Blanks.Replace(c.Value, "")).ToList();
            string text = Blanks.Replace(m.Groups["skip"].Value, "");
            for (int k = 0; k < words.Count; k++)
                text += (blanks && k > 0 && words[k][0] != ',' ? " " : "") + words[k];
            text += (blanks && m.Groups["end"].Length > 0 ? " " : "") + m.Groups["end"].Value;
            after[i] = rest.Length == 0 ? text : text + (blanks ? " " : "") + rest;
        }
        var difference = PathCheck.Same(ProgramEdit.Read(before, options), ProgramEdit.Read(after, options));
        return difference is null ? ProgramEdit.Between(program, before, after, [])
            : ProgramEdit.Refuse(program, $"The program would not run the same path ({difference}): nothing is changed.");
    }
}
