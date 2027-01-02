using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;

namespace CutSight.Core.Editing;

/// <summary>
/// Writes X, Y and Z as distances (G91) instead of places (G90), or the other way. A line stays as it is where the
/// place before it is not known, and in a cycle; the program then changes between G90 and G91 there.
/// </summary>
public static class DistanceForm
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex Code = new(@"(?<![A-Z])G\s*(?<number>\d+(?:\.\d+)?)", Options);
    private static readonly Regex ModeWord = new(@"(?<![A-Z])G\s*9[01](?![\d.])", Options);
    private static readonly Regex Place = new(@"(?<![A-Z,]|,\s)(?<letter>[XYZ])\s*(?<value>[-+]?(?:\d+\.?\d*|\.\d+))", Options);
    private static readonly Regex Variable = new(@"[#\[]", Options);
    private static readonly Regex Jump = new(@"(?<![A-Z])(?:M\s*0*9[78](?!\d)|M\s*99\s*P|GOTO|WHILE|G\s*6[56](?![\d.]))", Options);
    private static readonly Regex End = new(@"(?<![A-Z])M\s*0*(?:2|30|99)(?!\d)", Options);
    private static readonly Regex ToolChange = new(@"(?<![A-Z])(?:M\s*0*6(?!\d))", Options);
    private static readonly Regex Head = new(@"^\s*(?:/\d?\s*)*(?:N\s*\d+\s*)?", Options);

    /// <summary>After these the place of the tool in the program is not the one written before.</summary>
    private static readonly string[] Moved = ["92", "52", "10", "15", "16", "50", "51", "50.1", "51.1",
        "54", "54.1", "55", "56", "57", "58", "59", "68", "69"];

    /// <summary>Home, machine coordinates and probing: the axes that they name end somewhere else.</summary>
    private static readonly string[] Away = ["28", "30", "28.1", "30.1", "53", "31", "38.2", "38.3", "38.4", "38.5"];

    /// <summary>What stands behind X, Y and Z here is not a place of the part.</summary>
    private static readonly string[] NotPlaces = [.. Away, "10", "52", "92", "68", "50", "51", "50.1", "51.1"];

    /// <summary>Distances (G90 to G91).</summary>
    public static ProgramEdit ToIncremental(string program, InterpreterOptions? options = null) => Run(program, false, options);

    /// <summary>Places (G91 to G90).</summary>
    public static ProgramEdit ToAbsolute(string program, InterpreterOptions? options = null) => Run(program, true, options);

    private static ProgramEdit Run(string program, bool wanted, InterpreterOptions? options)
    {
        string[] before = ProgramEdit.Split(program);
        if (ProgramEdit.IsKlartext(before))
            return ProgramEdit.Refuse(program, "Klartext has no G90 and G91: there a distance is written IX, IY, IZ.");
        // The same start and home for both: without them, they come from the highest Z written in the program.
        options = (options ?? new InterpreterOptions()) with { InitialPosition = new Vec3(-1234.5, -2345.6, 987.6), HomeHeight = 1000 };
        var path = ProgramEdit.Read(before, options);
        if (path.IsWireEdm || path.IsTurning || path.Dialect.HeidenhainCycles || path.Dialect.PhilipsCycles)
            return ProgramEdit.Refuse(program, "This is only done for milling programs of Fanuc, Haas and LinuxCNC.");
        if (ProgramEdit.SpacedNumber(path) is { } spaced)
            return ProgramEdit.Refuse(program, spaced);
        string[] after = [.. before];
        var notes = new List<EditNote>();
        var at = new Dictionary<char, decimal?> { ['X'] = null, ['Y'] = null, ['Z'] = null };
        // As it is in the source, and as it is in the changed program; null where that hangs on the skip switch.
        bool absolute = true, cycle = false;
        bool? written = true;
        var optional = ProgramEdit.Optional(before, path.Dialect, false);
        for (int i = 0; i < before.Length; i++)
        {
            string code = ProgramEdit.Code(before[i], false);
            bool mayBeSkipped = optional?[i] == true;
            if (Jump.IsMatch(code))
                return ProgramEdit.Refuse(program, $"Line {i + 1} calls a subprogram or jumps: such a program is not changed.");
            var g = Code.Matches(code).Select(m => m.Groups["number"].Value.TrimStart('0') is { Length: > 0 } n ? n : "0").ToHashSet();
            if (g.Contains("90")) absolute = true;
            if (g.Contains("91")) absolute = false;
            bool wasCycle = cycle;
            foreach (string n in g)
            {
                if (n is "0" or "1" or "2" or "3" or "80") cycle = false;
                if (n is "73" or "74" or "76" || (n.Length == 2 && n[0] == '8' && n[1] is >= '1' and <= '9')) cycle = true;
            }
            if (wasCycle && !cycle)
                at['Z'] = null; // at the start height or at R
            if (g.Overlaps(Moved) || ToolChange.IsMatch(code))
                at['X'] = at['Y'] = at['Z'] = null;

            if (g.Overlaps(["43", "44", "49"]))
                at['Z'] = null;

            var words = g.Contains("4") ? [] : Place.Matches(code).ToList(); // G04 X is a time
            bool end = End.IsMatch(code), places = words.Count > 0 && !g.Overlaps(NotPlaces);
            bool variable = Variable.IsMatch(code);
            bool twice = words.Select(m => Axis(m)).Distinct().Count() != words.Count;
            bool mode; // of this line in the changed program
            if (words.Count == 0 && !variable && !end && !g.Overlaps(Away))
            {
                // Only a G90 or G91 on its own: the first line that needs one gets it, so this one is left unless it can go along.
                if (g.Contains("90") || g.Contains("91"))
                {
                    if (wanted)
                        after[i] = ModeWord.Replace(before[i], "G90", 1, ModeWord.Match(code).Index);
                    written = mayBeSkipped ? null : wanted || absolute;
                }
                continue;
            }
            if (places && !cycle && !variable && !twice && !end && absolute != wanted && words.All(m => at[Axis(m)] is not null))
            {
                mode = wanted;
                foreach (var m in Enumerable.Reverse(words))
                {
                    decimal value = Number(m), old = at[Axis(m)]!.Value;
                    var part = m.Groups["value"];
                    after[i] = after[i][..part.Index] + Text(absolute ? value - old : value + old) + after[i][(part.Index + part.Length)..];
                }
            }
            else
            {
                mode = absolute;
                if (absolute != wanted && words.Count > 0 && !g.Overlaps(NotPlaces))
                    notes.Add(new EditNote(i, cycle ? "Stays as it is: a drilling cycle." : variable ? "Stays as it is: it has a variable or a formula."
                        : "Stays as it is: the place before this line is not known."));
            }

            if (places && !variable && !twice)
            {
                foreach (var m in words)
                    at[Axis(m)] = absolute ? Number(m) : at[Axis(m)] + Number(m);
                if (cycle)
                    at['Z'] = null;
            }
            else if (g.Overlaps(Away) && words.Count > 0 && !variable)
            {
                foreach (var m in words)
                    at[Axis(m)] = null;
            }
            else if (words.Count > 0 || variable || g.Overlaps(Away))
            {
                at['X'] = at['Y'] = at['Z'] = null;
            }

            string word = mode ? "G90" : "G91";
            var stands = ModeWord.Match(ProgramEdit.Code(after[i], false));
            if (stands.Success)
            {
                after[i] = after[i][..stands.Index] + word + after[i][(stands.Index + stands.Length)..];
            }
            else if (mode != written)
            {
                int head = Head.Match(code).Length;
                bool tight = Regex.IsMatch(code[head..], @"[\d.][A-Z]", Options);
                after[i] = after[i][..head] + word + (tight ? "" : " ") + after[i][head..];
            }
            if (!mayBeSkipped)
            {
                written = mode;
                continue;
            }
            // The next line has to be right with this one and without it.
            written = stands.Success || mode != written ? null : written;
            foreach (var m in words)
                at[Axis(m)] = null;
        }
        // The proof: the changed program runs the same path.
        return (PathCheck.Same(path, ProgramEdit.Read(after, options)) ?? ProgramEdit.CheckSkipped(before, after, path, options, options, PathCheck.Same)) is { } difference
            ? ProgramEdit.Refuse(program, $"The program would not run the same path ({difference}): nothing is changed.")
            : ProgramEdit.Between(program, before, after, notes);

        static char Axis(Match m) => char.ToUpperInvariant(m.Groups["letter"].Value[0]);

        decimal Number(Match m)
        {
            string text = m.Groups["value"].Value;
            decimal value = decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            return text.Contains('.') || !path.Dialect.NumbersWithoutPointAreIncrements ? value
                : value * (decimal)(path.InchUnits ? path.Dialect.LeastIncrementInch : path.Dialect.LeastIncrementMetric);
        }

        static string Text(decimal value) => ProgramEdit.Number((double)value, 6);
    }
}
