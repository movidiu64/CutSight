using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Editing;

/// <summary>
/// Turns a millimetre program into an inch one or back: G21 / G20, every length and feed, and the sizes that
/// CutSight reads from comments. Then the program is read again: every move has to end where it did, but for the rounding.
/// </summary>
public static class UnitForm
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Value = @"(?<value>[-+]?(?:\d+\.?\d*|\.\d+))";

    /// <summary>A number of an inch program has 4 decimals: each is off by up to 0.0013 mm. Distances add up.</summary>
    private const double Tolerance = 0.005, Rounding = 0.0013;

    private static readonly Regex Code = new(@"(?<![A-Z])G\s*(?<number>\d+(?:\.\d+)?)", Options);
    private static readonly Regex UnitWord = new(@"(?<![A-Z])G\s*0*2(?<unit>[01])(?![\d.])", Options);
    private static readonly Regex Word = new(@"(?<![A-Z])(?<letter>[A-Z])\s*" + Value, Options);
    private static readonly Regex Variable = new(@"[#\[]", Options);
    private static readonly Regex OrientSpindle = new(@"(?<![A-Z])M\s*19(?!\d)", Options);
    private static readonly Regex Comment = new(@"\((?<text>[^()]*)\)|;(?<text>.*)$", Options);
    private static readonly Regex SettingLength = new(@"(?:(?<![A-Z])(?:X|Y|Z|D|R|CR|FL|SO|SH|L|J|W|T|C)\s*=?|(?<=D\s*[\d.,]+\s*)/)\s*" + SettingsPlaces.Value, Options);
    private static readonly Regex ToolSetting = new(@"^\s*CUTSIGHT[\s:]+(?:STOCK|VISE|CLAMP|CHUCK|ROTARY|AXES|T\s*\d+|G\s*(?:54\.1|154|5[4-9])\s*(?:P\s*\d+)?)\b", Options);

    public static ProgramEdit ToInch(string program, InterpreterOptions? options = null) => Run(program, true, options);

    public static ProgramEdit ToMillimetres(string program, InterpreterOptions? options = null) => Run(program, false, options);

    /// <summary>Into the other units, whichever the program has.</summary>
    public static ProgramEdit Swap(string program, InterpreterOptions? options = null) =>
        Run(program, !ProgramEdit.Split(program).Any(l => UnitWord.Match(ProgramEdit.Code(l, false)) is { Success: true } m && m.Groups["unit"].Value == "0"), options);

    private static ProgramEdit Run(string program, bool toInch, InterpreterOptions? options)
    {
        string[] before = ProgramEdit.Split(program);
        if (ProgramEdit.IsKlartext(before))
            return ProgramEdit.Refuse(program, "This is only done for milling programs of Fanuc, Haas and LinuxCNC.");
        // The same start and home for both: without them, they come from the highest Z written in the program.
        options = (options ?? new InterpreterOptions()) with { InitialPosition = new Vec3(-1234.5, -2345.6, 987.6), HomeHeight = 1000 };
        var path = ProgramEdit.Read(before, options);
        var dialect = path.Dialect;
        if (path.IsWireEdm || path.IsTurning || dialect.HeidenhainCycles || dialect.PhilipsCycles || dialect.UnitsG70G71)
            return ProgramEdit.Refuse(program, "This is only done for milling programs of Fanuc, Haas and LinuxCNC.");
        if (ProgramEdit.SpacedNumber(path) is { } spaced)
            return ProgramEdit.Refuse(program, spaced);
        var units = before.SelectMany(l => UnitWord.Matches(ProgramEdit.Code(l, false))).Select(m => m.Groups["unit"].Value == "0").Distinct().ToList();
        if (units.Count == 0)
            return ProgramEdit.Refuse(program, "The program does not say its units: write G21 (mm) or G20 (inch) at its beginning first.");
        if (units.Count > 1)
            return ProgramEdit.Refuse(program, "The program has both G20 and G21: it is not changed.");
        if (units[0] == toInch)
            return ProgramEdit.Refuse(program, toInch ? "The program is in inches already (G20)." : "The program is in millimetres already (G21).");

        string[] codes = [.. before.Select(l => ProgramEdit.Code(l, false))];
        int parameter = Array.IndexOf(ProgramEdit.ParameterLines(codes), true);
        if (parameter >= 0)
            return ProgramEdit.Refuse(program, $"Line {parameter + 1} writes a parameter of the control (G10 L50 or L52), and nothing says if it is a length: the program is not changed.");

        double factor = toInch ? 1 / 25.4 : 25.4;
        int decimals = toInch ? 4 : 3;
        string[] after = [.. before];
        bool cycle = false, tapping = false, inverseTime = false;
        var cycles = new HashSet<int>(); // the lines that drill
        for (int i = 0; i < before.Length; i++)
        {
            string code = codes[i];
            after[i] = Comments(before[i]);
            if (Variable.IsMatch(code))
                return ProgramEdit.Refuse(program, $"Line {i + 1} has a variable or a formula, and nothing says if it is a length: the program is not changed.");
            var g = Code.Matches(code).Select(m => m.Groups["number"].Value.TrimStart('0') is { Length: > 0 } n ? n : "0").ToHashSet();
            if (g.Overlaps(["65", "66", "16", "51"]))
                return ProgramEdit.Refuse(program, $"Line {i + 1} has a macro call, polar coordinates or a scale: not all its numbers are lengths, so the program is not changed.");
            foreach (string n in g)
            {
                if (n is "0" or "1" or "2" or "3" or "80") cycle = false;
                if (n is "73" or "74" or "76" || (n.Length == 2 && n[0] == '8' && n[1] is >= '1' and <= '9')) cycle = true;
                if (n is "0" or "1" or "2" or "3" or "73" or "76" || (n.Length == 2 && n[0] == '8')) tapping = false;
                if (n is "74" or "84") tapping = true;
                if (n is "93" or "94" or "95") inverseTime = n == "93";
            }
            if (cycle)
                cycles.Add(i);
            foreach (var m in Word.Matches(code).Reverse())
            {
                char letter = char.ToUpperInvariant(m.Groups["letter"].Value[0]);
                var part = m.Groups["value"];
                string? text = letter switch
                {
                    'G' when UnitWord.IsMatch(m.Value) => toInch ? "20" : "21",
                    'F' when !inverseTime => Feed(part.Value),
                    'X' or 'U' when g.Contains("4") => null, // a dwell
                    'R' when g.Contains("68") || OrientSpindle.IsMatch(code) => null, // an angle
                    'P' or 'Q' when g.Contains("64") && dialect.LinuxCnc => Length(part.Value, false), // how far from the path
                    'E' when g.Contains("187") => Length(part.Value, false), // the same on Haas
                    'R' when g.Contains("5.1") => null, // the level of smoothness
                    'J' when dialect.HaasRules != false && tapping => null, // how many times faster it goes back
                    'D' when dialect.LinuxCnc && g.Overlaps(["41.1", "42.1"]) => Length(part.Value, false),
                    'Q' when !cycle && !g.Overlaps(["12", "13", "150"]) => null,
                    // The number of holes; a depth has a point.
                    'K' when cycle && !part.Value.Contains('.') => null,
                    'X' or 'Y' or 'Z' or 'I' or 'J' or 'K' or 'R' or 'Q' or 'U' or 'V' or 'W' => Length(part.Value, dialect.NumbersWithoutPointAreIncrements),
                    'C' when code[..m.Index].TrimEnd().EndsWith(',') => Length(part.Value, dialect.NumbersWithoutPointAreIncrements),
                    _ => null,
                };
                if (text is not null)
                    after[i] = after[i][..part.Index] + text + after[i][(part.Index + part.Length)..];
            }
        }
        var changed = ProgramEdit.Read(after, options);
        if ((Check(path, changed, cycles) ?? ProgramEdit.CheckSkipped(before, after, path, options, options, (a, b) => Check(a, b, cycles))) is { } wrong)
            return ProgramEdit.Refuse(program, wrong);
        var notes = new List<EditNote>();
        foreach (var (number, tool) in path.Tools)
        {
            if (!changed.Tools.TryGetValue(number, out var now) || Math.Abs(now.Diameter - tool.Diameter) > 0.01)
                notes.Add(new EditNote(Math.Max(0, path.ProgrammedMoves.FirstOrDefault(m => m.Tool == number)?.Line ?? 0), $"T{number}: the size in its comment is not read the same any more: check it."));
        }
        return ProgramEdit.Between(program, before, after, notes);

        string Comments(string line)
        {
            if (SettingsComments.NamesPart(line))
                return SettingsComments.WithPart(line, !toInch, toInch, p => p);
            foreach (var m in Comment.Matches(line).Reverse())
            {
                var text = m.Groups["text"];
                IEnumerable<Capture> sizes = ToolSetting.Match(text.Value) is { Success: true } setting
                    ? SettingLength.Matches(text.Value, setting.Length).Select(s => (Capture)s.Groups["value"])
                    : path.Tools.Values.Any(t => t.Description?.Trim() == text.Value.Trim()) ? ToolDefinition.Sizes(text.Value) : [];
                foreach (var size in sizes.OrderByDescending(s => s.Index))
                    line = line[..(text.Index + size.Index)] + Length(size.Value, false).TrimEnd('.') + line[(text.Index + size.Index + size.Length)..];
            }
            return line;
        }

        string Length(string text, bool increments)
        {
            double value = SettingsPlaces.Number(text);
            if (value == 0)
                return text;
            if (increments && !text.Contains('.'))
                value *= toInch ? dialect.LeastIncrementMetric : dialect.LeastIncrementInch;
            return (text[0] == '+' ? "+" : "") + ProgramEdit.Number(value * factor, decimals);
        }

        // Four figures: a feed of a thread or of a revolution is small.
        string Feed(string text)
        {
            double value = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture) * factor;
            return value == 0 ? text : ProgramEdit.Number(value, Math.Clamp(3 - (int)Math.Floor(Math.Log10(value)), 1, 6));
        }
    }

    /// <param name="cycles">The lines of drilling cycles. The pecks of a hole are steps, so their roundings add up; the bottom of the hole does not.</param>
    private static LocalText? Check(Toolpath before, Toolpath after, HashSet<int> cycles)
    {
        LocalText advice = "The program is not changed.";
        if (before.ProgrammedMoves.Count == 0)
            return "There are no moves in this program.";
        if (before.ProgrammedMoves.Count != after.ProgrammedMoves.Count)
            return $"The changed program would not run the same number of moves. {advice}";
        int pecks = 0;
        double bottom = double.MaxValue, bottomAfter = double.MaxValue; // of the hole
        for (int i = 0; i < before.ProgrammedMoves.Count; i++)
        {
            var (a, b) = (before.ProgrammedMoves[i], after.ProgrammedMoves[i]);
            if (i == 0 || before.ProgrammedMoves[i - 1].Line != a.Line || Math.Abs(a.End.X - a.Start.X) + Math.Abs(a.End.Y - a.Start.Y) > 0)
                (pecks, bottom, bottomAfter) = (0, double.MaxValue, double.MaxValue);
            double deep = Tolerance;
            if (cycles.Contains(a.Line))
            {
                deep += pecks++ * Rounding;
                (bottom, bottomAfter) = (Math.Min(bottom, a.End.Z), Math.Min(bottomAfter, b.End.Z));
            }
            bool last = i == before.ProgrammedMoves.Count - 1 || before.ProgrammedMoves[i + 1].Line != a.Line;
            bool same = a.Line == b.Line && a.Kind == b.Kind && a.Plane == b.Plane && a.Tool == b.Tool && a.Compensation == b.Compensation
                && Math.Abs(a.Feed - b.Feed) <= 0.002 * Math.Max(1, a.Feed)
                && Near(a.Start, b.Start, deep) && Near(a.End, b.End, deep) && (!last || Math.Abs(bottom - bottomAfter) <= Tolerance)
                && (!a.IsArc || PathCheck.Near(ArcMath.PointAt(a, 0.5), ArcMath.PointAt(b, 0.5), 4 * Tolerance));
            if (!same)
                return $"Line {a.Line + 1} would not run the same move in the other units (more than {Tolerance.ToString(CultureInfo.InvariantCulture)} mm off, or another feed). {advice}";
        }
        if (after.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error) > before.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error))
            return $"The changed program would have new errors. {advice}";
        return null;

        static bool Near(Vec3 a, Vec3 b, double deep) => PathCheck.Near(a with { Z = 0 }, b with { Z = 0 }, Tolerance) && Math.Abs(a.Z - b.Z) <= deep;
    }
}
