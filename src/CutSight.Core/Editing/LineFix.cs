using System.Text.RegularExpressions;
using CutSight.Core.GCode;

namespace CutSight.Core.Editing;

/// <summary>
/// What would put right a line that a message is about. Only where the message leaves no doubt what is missing; it is a
/// proposal, done when the user asks for it.
/// </summary>
/// <param name="Name">What the button says.</param>
/// <param name="Line">Zero-based line that changes; not always the one of the message.</param>
/// <param name="Text">Its new text. With \n in it, several lines take its place.</param>
public sealed partial record LineFix(LocalText Name, int Line, string Text)
{
    /// <param name="message">The message in English (<see cref="Diagnostic.Message"/>).</param>
    public static LineFix? For(IReadOnlyList<string> program, int line, string message)
    {
        if (line < 0 || line >= program.Count)
            return null;
        string text = program[line], code = ProgramEdit.Code(text, false);

        if (message.StartsWith("Comment is not closed", StringComparison.Ordinal))
            return new LineFix("Close the comment", line, text.TrimEnd() + ")");

        if (message.StartsWith("Address ", StringComparison.Ordinal))
        {
            string zero = LetterO().Replace(code, m => m.Value[..^1] + "0");
            return zero == code ? null : new LineFix("Write a zero in the place of the letter O", line, Merged(text, code, zero));
        }

        if (message.StartsWith("A decimal comma", StringComparison.Ordinal))
        {
            string point = Comma().Replace(code, ".");
            return point == code ? null : new LineFix("Write a point in the place of the comma", line, Merged(text, code, point));
        }

        if (message.Contains("has a space inside the number", StringComparison.Ordinal))
        {
            string closed = SpacedNumbers.Written(text);
            return closed == text ? null : new LineFix("Write the number without the space", line, closed);
        }

        // At the top of the program, with its other settings.
        if (message.StartsWith("The centres of the arcs look absolute", StringComparison.Ordinal))
        {
            var edit = SettingsComments.Set(string.Join('\n', program), Dialect.Generic, [SettingsComments.ForCentres(true)!.Value]);
            return edit is { Lines.Count: 1, Removed.Count: 0 } && edit.Lines.First() is var (at, added) ? new LineFix("Read the centres as absolute", at, added) : null;
        }

        // The spindle is started with the S of the tool, when it has one.
        if (message.Contains("cuts with the spindle stopped", StringComparison.Ordinal))
        {
            for (int i = line; i >= 0; i--)
            {
                string at = ProgramEdit.Code(program[i], false);
                if (SpindleOff().IsMatch(at))
                    return null;
                if (Speed().Match(at) is { Success: true } speed && !Dwell().IsMatch(at))
                {
                    int end = speed.Index + speed.Length;
                    return new LineFix($"Add M3 in line {i + 1}", i, program[i][..end] + " M3" + program[i][end..]);
                }
                if (CodeStyler.IsToolChange(program[i]))
                    return null;
            }
            return null;
        }

        if (WrongLength().Match(message) is { Success: true } length)
        {
            string tool = length.Groups["tool"].Value, wrong = length.Groups["length"].Value;
            for (int i = line; i >= 0; i--)
            {
                string at = ProgramEdit.Code(program[i], false);
                if (LengthWord().Match(at) is { Success: true } word && word.Groups["number"].Value.TrimStart('0') == wrong)
                {
                    var number = word.Groups["number"];
                    return new LineFix($"Write H{int.Parse(tool, System.Globalization.CultureInfo.InvariantCulture)} in line {i + 1}", i,
                        program[i][..number.Index] + tool.PadLeft(number.Length, '0') + program[i][(number.Index + number.Length)..]);
                }
                if (CodeStyler.IsToolChange(program[i]))
                    return null;
            }
            return null;
        }

        // A rapid into the material is a cut when the feed is known already.
        if (message.StartsWith("Rapid move cuts", StringComparison.Ordinal) && Rapid().Match(code) is { Success: true } rapid
            && !Special().IsMatch(code) && (Feed().IsMatch(code) || program.Take(line).Any(l => Feed().IsMatch(ProgramEdit.Code(l, false)))))
        {
            string written = rapid.Length == 3 ? "01" : "1";
            return new LineFix("Make it a cut at feed (G1)", line, text[..(rapid.Index + 1)] + written + text[(rapid.Index + rapid.Length)..]);
        }
        return null;
    }

    /// <summary>The changed code in the line, whose comments were blanked out for searching.</summary>
    private static string Merged(string line, string before, string after) =>
        string.Concat(line.Select((c, i) => before[i] == after[i] ? c : after[i]));

    [GeneratedRegex(@"(?<![A-Z])[A-Z][-+]?O(?=[\d.\s]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LetterO();

    [GeneratedRegex(@"(?<=\d),(?=\d)")]
    private static partial Regex Comma();

    [GeneratedRegex(@"(?<![A-Z\d])M\s*0*5(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpindleOff();

    [GeneratedRegex(@"(?<![A-Z#\d])S\s*\d+(?:\.\d*)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Speed();

    [GeneratedRegex(@"(?<![A-Z\d])(?:G\s*0*(?:4|10|50|65|92)|M\s*0*19)(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Dwell();

    [GeneratedRegex(@"^T(?<tool>\d+) works with H(?<length>\d+), the length of T")]
    private static partial Regex WrongLength();

    [GeneratedRegex(@"(?<![A-Z\d])H\s*(?<number>\d+)(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LengthWord();

    [GeneratedRegex(@"(?<![A-Z\d])G0{1,2}(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Rapid();

    /// <summary>Home, machine coordinates, length and cycles in the block: it is not only a move.</summary>
    [GeneratedRegex(@"(?<![A-Z\d])G\s*0*(?:28|30|53|43|44|49|7\d|8\d)(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Special();

    [GeneratedRegex(@"(?<![A-Z#\d.])F\s*(?:\d|\.\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Feed();
}
