using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Editing;

/// <summary>
/// Adds a distance to the coordinates of a program, as if its zero had been put somewhere else on the part. Only
/// absolute coordinates change: X Y Z, the R level of drilling cycles, arc centres where the control writes them as
/// places, the surface and the centre in Heidenhain cycles, and the blank.
/// </summary>
public static class OriginShift
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Value = @"(?<value>[-+]?(?:\d+\.?\d*|\.\d+))";

    private static readonly Regex Code = new(@"(?<![A-Z])G\s*(?<number>\d+(?:\.\d+)?)", Options);
    private static readonly Regex Word = new(@"(?<![A-Z,]|,\s)(?<letter>[XYZIJKR])\s*" + Value, Options);
    private static readonly Regex Parameter = new(@"(?<![A-Z])Q\s*(?<number>203|216|217|225|226|227)\s*=\s*" + Value, Options);
    /// <summary>Contour data (cycle 20, G120): the surface and the clearance height.</summary>
    private static readonly Regex ContourData = new(@"(?<![A-Z])Q\s*(?<number>[57])\s*=\s*" + Value, Options);
    private static readonly Regex VariableWord = new(@"(?<![A-Z])(?<letter>[XYZ])\s*[-+]?\s*(?:[#\[]|Q\s*L?R?\d)", Options);

    // Klartext: IX, IY, IZ are distances; the words of a block that takes places.
    private static readonly Regex KlartextWord = new(@"(?<![A-Z])(?<letter>[XYZ])\s*" + Value, Options);
    private static readonly Regex KlartextPlaces = new(@"^\s*/?\s*\d*\s*/?\s*(?:L|C|CC|CR|CT|APPR|DEP|BLK\s+FORM|PATTERN\s+DEF|CYCL\s+CALL\s+POS)(?![A-Z])", Options);
    private static readonly Regex KlartextCycle = new(@"^\s*\d*\s*(?:CYCL\s+DEF\s+(?<number>\d+)|PLANE(?<plane>))", Options);

    private static readonly Regex StockComment = new(@"(?<=CUTSIGHT[\s:]+(?:STOCK|CLAMP|CHUCK|ROTARY)\b)[^();]*", Options);
    private static readonly Regex ViseComment = new(@"(?<=CUTSIGHT[\s:]+VISE\s+(?<along>[XY])\s)[^();]*", Options);
    private static readonly Regex ViseWord = new(@"(?<![A-Z])(?<letter>[ZC])\s*" + Value, Options);

    /// <param name="shift">What is added to X, Y and Z, in the program's units.</param>
    public static ProgramEdit Run(string program, Vec3 shift, InterpreterOptions? options = null)
    {
        if (shift == Vec3.Zero)
            return ProgramEdit.Refuse(program, "The distances are all 0: there is nothing to shift.");
        string[] before = ProgramEdit.Split(program);
        bool klartext = ProgramEdit.IsKlartext(before);
        // The start is moved too, away from any place of the program: a first move to X0 Y0 is then a move in both.
        var start = new Vec3(-1234.5, -2345.6, 987.6);
        var path = ProgramEdit.Read(before, (options ?? new InterpreterOptions()) with { InitialPosition = start });
        if (path.IsTurning)
            return ProgramEdit.Refuse(program, ProgramEdit.NotForLathes);
        string[] after = [.. before];
        var edited = new Dictionary<int, HashSet<char>>();
        var notes = new List<EditNote>();
        LocalText? refusal = klartext ? Klartext() : Iso();
        if (refusal is not null)
            return ProgramEdit.Refuse(program, refusal);
        for (int i = 0; i < after.Length; i++)
        {
            if (after[i].Contains("CUTSIGHT", StringComparison.OrdinalIgnoreCase))
            {
                if (ProgramEdit.NamesTemplate(after[i]))
                    notes.Add(new EditNote(i, ProgramEdit.TemplateStays));
                if (SettingsComments.NamesPart(after[i]))
                {
                    // It says where the zero is on the part, and that goes the other way.
                    after[i] = SettingsComments.WithPart(after[i], path.InchUnits, path.InchUnits, p => p with { Shift = p.Shift - shift * (path.InchUnits ? 25.4 : 1) });
                    continue;
                }
                after[i] = StockComment.Replace(after[i], m => KlartextWord.Replace(m.Value, w => Shifted(w, shift, path.Dialect)));
                // C is the middle of the jaws along the side of the stock.
                after[i] = ViseComment.Replace(after[i], m => ViseWord.Replace(m.Value, w => Shifted(w,
                    w.Groups["letter"].Value is "Z" or "z" ? shift.Z : m.Groups["along"].Value is "X" or "x" ? shift.Y : shift.X, path.Dialect)));
            }
        }

        double unit = path.InchUnits ? 25.4 : 1;
        var moved = ProgramEdit.Read(after, (options ?? new InterpreterOptions()) with { InitialPosition = start + shift * unit });
        LocalText? wrong = Check(path, moved, shift * unit, edited);
        if (wrong is not null)
            return ProgramEdit.Refuse(program, wrong);
        return ProgramEdit.Between(program, before, after, notes);

        LocalText? Iso()
        {
            bool absolute = true, cycle = false, arc = false;
            for (int i = 0; i < before.Length; i++)
            {
                string code = ProgramEdit.Code(before[i], false);
                var g = Code.Matches(code).Select(m => m.Groups["number"].Value.TrimStart('0') is { Length: > 0 } n ? n : "0").ToHashSet();
                if (g.Contains("90")) absolute = true;
                if (g.Contains("91")) absolute = false;
                foreach (string n in g)
                {
                    if (n is "0" or "1" or "2" or "3" or "80") cycle = false;
                    if (n is "0" or "1") arc = false;
                    if (n is "2" or "3") arc = true;
                    if (n is "73" or "74" or "76" || (n.Length == 2 && n[0] == '8' && n[1] is >= '1' and <= '9')) cycle = true;
                }
                if (g.Contains("16") && !path.Dialect.HeidenhainCycles && !path.Dialect.PhilipsCycles)
                    return $"Line {i + 1}: polar coordinates (G16) are taken from the zero, so it cannot be shifted.";
                if (g.Contains("92") || g.Contains("52"))
                    return $"Line {i + 1} moves the zero itself ({(g.Contains("92") ? "G92" : "G52")}): change the values there instead.";
                // Not places of the part: a dwell, machine coordinates, an offset table, arguments of a macro.
                if (g.Overlaps(["4", "53", "10", "65", "66", "28.1", "30.1"]))
                    continue;
                // Philips: sizes of a pocket or the depths of a cycle, not places.
                if (path.Dialect.PhilipsCycles && g.Any(n => n.Length == 2 && n[0] == '8' && n[1] is >= '1' and <= '9'))
                    continue;
                if (!absolute)
                    continue;
                if (VariableWord.Matches(code).FirstOrDefault(m => Along(shift, m.Groups["letter"].Value[0]) != 0) is { } variable)
                    return $"Line {i + 1}: {variable.Groups["letter"].Value} takes its value from a variable, so the program cannot be shifted.";

                bool centres = path.Dialect.ArcCentersAbsolute && (arc || !path.Dialect.PhilipsCycles) && !g.Overlaps(["77", "78", "99"]);
                bool level = cycle && !path.Dialect.HeidenhainCycles && !path.Dialect.PhilipsCycles;
                string line = Replace(before[i], Word, code, m => m.Groups["letter"].Value.ToUpperInvariant()[0] switch
                {
                    'R' => level ? 'Z' : null,
                    'I' => centres ? 'X' : null,
                    'J' => centres ? 'Y' : null,
                    'K' => centres ? 'Z' : null,
                    var axis => axis,
                }, i);
                after[i] = path.Dialect.HeidenhainCycles ? Parameters(line, false, g.Contains("120"), i) : line;
            }
            return null;
        }

        LocalText? Klartext()
        {
            bool places = false, contourData = false;
            for (int i = 0; i < before.Length; i++)
            {
                string code = ProgramEdit.Code(before[i], true);
                bool goesOn = i > 0 && before[i - 1].TrimEnd().EndsWith('~');
                if (!goesOn)
                {
                    places = KlartextPlaces.IsMatch(code);
                    var cycle = KlartextCycle.Match(code);
                    contourData = cycle.Groups["number"].Value == "20";
                    if (cycle.Groups["plane"].Success || cycle.Groups["number"].Value is "7" or "8" or "10" or "19" or "26" or "247")
                        return $"Line {i + 1} moves, turns or scales the zero itself: shift the zero there instead.";
                }
                if (places && !Regex.IsMatch(code, @"M\s*0*9[12](?!\d)", Options)) // M91 / M92: machine coordinates
                {
                    if (VariableWord.Matches(code).FirstOrDefault(m => Along(shift, m.Groups["letter"].Value[0]) != 0) is { } variable)
                        return $"Line {i + 1}: {variable.Groups["letter"].Value} takes its value from a Q parameter, so the program cannot be shifted.";
                    // The Z of a pattern and of CYCL CALL POS is counted from the surface of the cycle (Q203), which is shifted already.
                    bool pattern = code.Contains("PATTERN", StringComparison.OrdinalIgnoreCase) || code.Contains("CYCL", StringComparison.OrdinalIgnoreCase);
                    after[i] = Replace(before[i], KlartextWord, code, m => m.Groups["letter"].Value.ToUpperInvariant()[0] is var axis && pattern && axis == 'Z' ? null : axis, i);
                }
                after[i] = Parameters(after[i], true, contourData, i);
            }
            return null;
        }

        string Parameters(string line, bool isKlartext, bool contourData, int i) => Replace(line, contourData ? ContourData : Parameter, ProgramEdit.Code(line, isKlartext),
            m => m.Groups["number"].Value switch { "216" or "225" => 'X', "217" or "226" => 'Y', _ => 'Z' }, i);

        string Replace(string line, Regex words, string code, Func<Match, char?> axisOf, int number)
        {
            foreach (var m in words.Matches(code).Reverse())
            {
                if (axisOf(m) is not char axis || Along(shift, axis) == 0)
                    continue;
                var value = m.Groups["value"];
                line = line[..value.Index] + Add(value.Value, Along(shift, axis), path.Dialect) + line[(value.Index + value.Length)..];
                if (!edited.TryGetValue(number, out var axes))
                    edited[number] = axes = [];
                axes.Add(axis);
            }
            return line;
        }
    }

    private static double Along(Vec3 v, char axis) => char.ToUpperInvariant(axis) switch { 'X' => v.X, 'Y' => v.Y, _ => v.Z };

    private static string Shifted(Match word, Vec3 shift, Dialect dialect) => Shifted(word, Along(shift, word.Groups["letter"].Value[0]), dialect);

    private static string Shifted(Match word, double by, Dialect dialect)
    {
        var value = word.Groups["value"];
        return by == 0 ? word.Value : word.Value[..(value.Index - word.Index)] + Add(value.Value, by, dialect with { NumbersWithoutPointAreIncrements = false }, inComment: true);
    }

    /// <summary>A number with something added, written the way it was: its sign, its digits after the point.</summary>
    internal static string Add(string number, double by, Dialect dialect, bool inComment = false)
    {
        bool hasPoint = number.Contains('.'), plus = number.StartsWith('+');
        double value = double.Parse(number, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (!hasPoint && dialect.NumbersWithoutPointAreIncrements)
            value *= dialect.LeastIncrementMetric; // checked by reading the program again
        int digits = hasPoint ? number.Length - number.IndexOf('.') - 1 : 0;
        double sum = (double)((decimal)value + (decimal)by);
        string text = sum.ToString("0." + new string('0', digits) + new string('#', Math.Max(0, 6 - digits)), CultureInfo.InvariantCulture);
        if (sum == 0) text = text.TrimStart('-');
        // A 0 without a point says nothing of how the program writes numbers, and "X5" is 0.005 mm on some machines.
        if ((hasPoint || dialect.NumbersWithoutPointAreIncrements || (value == 0 && sum != 0 && !inComment && !dialect.HeidenhainCycles)) && !text.Contains('.'))
            text += ".";
        return plus && sum >= 0 ? "+" + text : text;
    }

    /// <summary>The proof: every move is where it was, plus the shift. What was never programmed (the start, a reference point) stays.</summary>
    private static LocalText? Check(Toolpath before, Toolpath after, Vec3 shift, Dictionary<int, HashSet<char>> edited)
    {
        LocalText advice = "The program is not changed; the zero can be shifted on the control instead.";
        if (edited.Count == 0)
            return "There are no absolute coordinates to shift in this program.";
        if (before.ProgrammedMoves.Count != after.ProgrammedMoves.Count)
            return $"With the new coordinates the program would not run the same moves. {advice}";
        var known = new HashSet<char>();
        for (int i = 0; i < before.ProgrammedMoves.Count; i++)
        {
            var (a, b) = (before.ProgrammedMoves[i], after.ProgrammedMoves[i]);
            edited.TryGetValue(a.Line, out var axes);
            foreach (char axis in "XYZ")
            {
                double by = Along(shift, axis), moved = Along(b.End, axis) - Along(a.End, axis);
                bool here = axes?.Contains(axis) == true;
                if (here) known.Add(axis);
                if (Math.Abs(moved - by) <= PathCheck.Tolerance)
                    continue;
                // Never given so far, or a rapid to a place that is not the part's (a reference point).
                if (Math.Abs(moved) <= PathCheck.Tolerance && !here && (a.IsRapid || !known.Contains(axis)))
                    continue;
                return $"Line {a.Line + 1} would not move along with the rest in {axis}. {advice}";
            }
            if (a.Kind != b.Kind || a.Frame != b.Frame || (a.IsArc && a.Frame is null && !PathCheck.Near(Middle(a) - a.End, Middle(b) - b.End, 2 * PathCheck.Tolerance)))
                return $"Line {a.Line + 1} would not run the same arc. {advice}";
        }
        return null;

        static Vec3 Middle(Move move) => ArcMath.PointAt(move, 0.5);
    }
}
