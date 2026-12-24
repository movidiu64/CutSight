using System.Text;
using System.Text.RegularExpressions;

namespace CutSight.Core.GCode;

/// <summary>
/// MAHO / Philips 432 with the vertical head: the tool is along the machine's Y axis (Y up) and
/// the working plane is G18. CutSight draws the tool along Z, so the program is turned into that
/// frame before it is read: X stays, Y becomes Z and Z becomes −Y (I J K the same way) and G18
/// becomes G17. That is a rotation about X, so arcs keep their direction and G41 / G42 their side.
/// Cycle definitions (G81–G89: Y is the set-up clearance, Z the depth, I J K the pecks) and block
/// repeats, calls and jumps (G14, G22, G23, G29) keep their words; in G77 and G11 J and K are no axis words.
/// </summary>
public static class PhilipsVerticalHead
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex PlaneCode = new(@"(?<![A-Z])G\s*0*1([789])(?!\d)", Options);
    private static readonly Regex G18 = new(@"(?<![A-Z])G\s*0*18(?!\d)", Options);
    private static readonly Regex SpecialCode = new(@"(?<![A-Z])G\s*0*(8[1-9]|1[14]|2[239]|7[37])(?![\d.])", Options);
    private static readonly Regex AxisWord = new(@"(?<![A-Z])([YZJK])(\s*)([+-]?)(\d+\.?\d*|\.\d+)(?![\d.]*\s*[+-]?\s*=)", Options);

    /// <summary>Which words of a line are turned into the frame with the tool along Z.</summary>
    internal enum Turning
    {
        None,

        /// <summary>Y Z and J K.</summary>
        All,

        /// <summary>Y and Z only: J and K are a number of holes, an angle, a chamfer.</summary>
        AxesOnly,

        /// <summary>G73: Y-1 and Z-1 choose the axis to mirror.</summary>
        Exchange,

        /// <summary>G88: the sign of Y says on which side of the tool the groove lies.</summary>
        Groove,
    }

    /// <summary>True when the program works in G18 only (no G17 or G19 anywhere).</summary>
    public static bool Detect(IReadOnlyList<string> lines)
    {
        bool g18 = false;
        foreach (string line in lines)
        {
            foreach (Match m in PlaneCode.Matches(Code(line)))
            {
                if (m.Groups[1].Value != "8")
                    return false;
                g18 = true;
            }
        }
        return g18;
    }

    /// <summary>Rewrites the lines in place, in the frame with the tool along Z (words with "=": <see cref="PhilipsWords"/>).</summary>
    public static void Rewrite(string[] lines)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            var turning = TurnOf(line);
            lines[i] = OutsideComments(line, code => AxisWord.Replace(G18.Replace(code, "G17"), m => TurnWord(m, turning)));
        }
    }

    internal static Turning TurnOf(string line)
    {
        var special = SpecialCode.Match(Code(line));
        if (!special.Success)
            return Turning.All;
        return special.Groups[1].Value switch
        {
            "88" => Turning.Groove,
            "73" => Turning.Exchange,
            "11" or "77" => Turning.AxesOnly,
            _ => Turning.None,
        };
    }

    private static string TurnWord(Match m, Turning turning)
    {
        char letter = char.ToUpperInvariant(m.Groups[1].Value[0]);
        string gap = m.Groups[2].Value, sign = m.Groups[3].Value, number = m.Groups[4].Value;
        if (!Turned(turning, ref letter, out bool negate))
            return m.Value;
        return letter + gap + (!negate ? sign : sign == "-" ? "" : "-") + number;
    }

    /// <summary>The same for a word with "="; <paramref name="index"/> is its own number (X1=, B1=), or −1.</summary>
    internal static void Turn(Turning turning, ref char letter, int index, ref Expr value)
    {
        if (index > 0 && letter is ('J' or 'K'))
            return; // K1= a chamfer, J1= an intersection: no axis words
        if (Turned(turning, ref letter, out bool negate) && negate)
            value = new UnaryExpr('-', value);
    }

    private static bool Turned(Turning turning, ref char letter, out bool negate)
    {
        negate = false;
        if (turning == Turning.None || letter is not ('Y' or 'Z' or 'J' or 'K') || (turning != Turning.All && letter is ('J' or 'K')))
            return false;
        if (turning == Turning.Groove)
        {
            negate = true;
            return letter == 'Y';
        }
        negate = turning != Turning.Exchange && letter is ('Z' or 'K');
        letter = letter switch { 'Y' => 'Z', 'Z' => 'Y', 'J' => 'K', _ => 'J' };
        return true;
    }

    /// <summary>The line without its ( … ) comments.</summary>
    private static string Code(string line) => OutsideComments(line, code => code, keepComments: false);

    private static string OutsideComments(string line, Func<string, string> change, bool keepComments = true)
    {
        var result = new StringBuilder(line.Length);
        int start = 0;
        while (start < line.Length)
        {
            int open = line.IndexOf('(', start);
            if (open < 0)
            {
                result.Append(change(line[start..]));
                break;
            }
            result.Append(change(line[start..open]));
            int close = line.IndexOf(')', open);
            int end = close < 0 ? line.Length : close + 1;
            if (keepComments)
                result.Append(line, open, end - open);
            start = end;
        }
        return result.ToString();
    }
}
