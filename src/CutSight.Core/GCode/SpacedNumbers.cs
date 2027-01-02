namespace CutSight.Core.GCode;

/// <summary>
/// Spaces inside a number: <c>Y- 5</c>, <c>X1 0.5</c>. Fanuc takes every space outside comments out of a program
/// (B-64604EN/01, J.3, p. 1698), so these are Y-5 and X10.5 there.
/// </summary>
internal static class SpacedNumbers
{
    /// <summary>A number that was written with spaces in it.</summary>
    /// <param name="Letter">Its address.</param>
    /// <param name="Written">As it stands in the program.</param>
    /// <param name="Number">As it is read.</param>
    /// <param name="BetweenDigits">Not only after the sign: a letter may be missing there.</param>
    public readonly record struct Found(char Letter, string Written, string Number, bool BetweenDigits);

    /// <summary>
    /// The line with the spaces of such a number moved behind it, so that what follows keeps its column; the line itself when it has
    /// none. Comments, text for a printer and expressions in [ ] stay. So do N and O: the number of a block or a program is a name.
    /// </summary>
    public static string Close(string line, ICollection<Found>? found = null) => Close(line, ' ', found);

    /// <summary>The line as it should have been written: without those spaces, and without others in their place.</summary>
    public static string Written(string line) => Close(line, '\0', null).Replace("\0", "");

    private static string Close(string line, char inPlace, ICollection<Found>? found)
    {
        char[]? closed = null;
        int depth = 0;
        for (int i = 0; i < line.Length; i++)
        {
            switch (line[i])
            {
                case ';' or '%':
                    return Result();
                case '(':
                    i = line.IndexOf(')', i);
                    if (i < 0)
                        return Result();
                    continue;
                case '<': // the name of a program
                    i = line.IndexOf('>', i);
                    if (i < 0)
                        return Result();
                    continue;
                case '[': depth++; continue;
                case ']': depth--; continue;
            }
            char letter = char.ToUpperInvariant(line[i]);
            if (depth > 0 || !char.IsAsciiLetter(letter) || letter is 'N' or 'O' || (i > 0 && char.IsAsciiLetter(line[i - 1])))
                continue;
            int start = i + 1;
            while (start < line.Length && IsSpace(line[start]))
                start++;
            if (End(line, start) is not var (end, number, between) || number.Length == end - start)
                continue;
            closed ??= line.ToCharArray();
            number.CopyTo(0, closed, start, number.Length);
            Array.Fill(closed, inPlace, start + number.Length, end - start - number.Length);
            found?.Add(new Found(letter, line[start..end], number, between));
            i = end - 1;
        }
        return Result();

        string Result() => closed is null ? line : new string(closed);
    }

    /// <summary>Where the number that starts here ends, and what it is without its spaces; null when there is none.</summary>
    private static (int End, string Number, bool BetweenDigits)? End(string line, int start)
    {
        var number = new System.Text.StringBuilder();
        int end = start;
        bool point = false, digits = false, between = false;
        for (int i = start; i < line.Length; i++)
        {
            char c = line[i];
            if (IsSpace(c))
                continue;
            if (char.IsAsciiDigit(c))
                digits = true;
            else if (c == '.' && !point)
                point = true;
            else if (c is not ('+' or '-') || number.Length > 0)
                break;
            between |= i > end && number.Length > 0 && number[^1] is not ('+' or '-');
            number.Append(c);
            end = i + 1;
        }
        return digits ? (end, number.ToString(), between) : null;
    }

    private static bool IsSpace(char c) => c is ' ' or '\t';
}
