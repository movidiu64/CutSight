using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Editing;

/// <summary>
/// Mirrors a program, turns it about Z or scales it in X and Y, all from the zero of the program. The words are changed
/// where they stand; then the program is read again, and every move has to be the changed one, or nothing is done.
/// </summary>
public static class PathTransform
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Value = @"(?<value>[-+]?(?:\d+\.?\d*|\.\d+))";

    private static readonly Regex Code = new(@"(?<![A-Z])G\s*(?<number>\d+(?:\.\d+)?)", Options);
    private static readonly Regex Place = new(@"(?<![A-Z,]|,\s)(?<letter>[XY])\s*" + Value, Options);
    private static readonly Regex Centre = new(@"(?<![A-Z,]|,\s)(?<letter>[IJ])\s*" + Value, Options);
    private static readonly Regex Radius = new(@"(?<![A-Z,]|,\s)R\s*" + Value, Options);
    private static readonly Regex Corner = new(@",\s*[RCA]?\s*(?<letter>[RC])\s*" + Value, Options);
    private static readonly Regex VariableWord = new(@"(?<![A-Z])(?<letter>[XYIJ])\s*[-+]?\s*(?:[#\[]|Q\s*L?R?\d)", Options);
    private static readonly Regex Direction = new(@"(?<![A-Z])G\s*0*(?<number>[23]|[45][12])(?![\d.])", Options);

    private static readonly Regex KlartextPlaces = new(@"^\s*/?\s*\d*\s*/?\s*(?:L|LP|C|CC|CP|CR|CT|CTP|RND|CHF|APPR|DEP|PATTERN\s+DEF|CYCL\s+CALL\s+POS)(?![A-Z])", Options);
    private static readonly Regex KlartextTool = new(@"^\s*\d*\s*(?:TOOL|CYCL\s+DEF|FN)(?![A-Z])", Options);
    private static readonly Regex KlartextZero = new(@"^\s*\d*\s*(?:CYCL\s+DEF\s+(?:7|8|10|19|26|247)(?!\d)|PLANE|TRANS)", Options);
    private static readonly Regex KlartextSide = new(@"(?<![A-Z])(?:R(?<side>[LR])|DR\s*(?<side>[-+]))(?![A-Z0-9.])", Options);
    private static readonly Regex KlartextStep = new(@"(?<![A-Z])I(?<letter>[XY])\s*" + Value, Options);
    private static readonly Regex KlartextPolar = new(@"(?<![A-Z])(?<step>I?)PA\s*" + Value, Options);
    private static readonly Regex KlartextSize = new(@"(?<=(?<![A-Z])(?:RND|CR|CHF|LP|APPR|DEP)(?![A-Z]).*)(?<![A-Z])(?:I?PR|R|LEN)\s*" + Value + @"|(?<=(?<![A-Z])CHF\s+)" + Value, Options);

    private static readonly Regex BlankLine = new(@"BLK\s+FORM\s+0\.(?<corner>[12])", Options);
    private static readonly Regex StockComment = new(@"(?<=CUTSIGHT[\s:]+(?:STOCK|CLAMP)\b)[^();]*", Options);
    private static readonly Regex RoundPiece = new(@"(?<![A-Z])D\s*=?\s*[\d.,]", Options);
    private static readonly Regex RotaryComment = new(@"CUTSIGHT[\s:]+(?:ROTARY|AXES)\b", Options);
    private static readonly Regex ViseComment = new(@"CUTSIGHT[\s:]+VISE\b", Options);
    private static readonly Regex ChuckComment = new(@"CUTSIGHT[\s:]+CHUCK\b", Options);

    /// <summary>x' = A x + B y, y' = C x + D y.</summary>
    private readonly record struct Map(double A, double B, double C, double D)
    {
        public bool Mirrors => A * D - B * C < 0;

        /// <summary>Each axis for itself: a word can be changed without knowing the other one.</summary>
        public bool Apart => B == 0 && C == 0;

        public double Size => Math.Sqrt(Math.Abs(A * D - B * C));

        public (double X, double Y) Of(double x, double y) => (A * x + B * y, C * x + D * y);

        public Vec3 Of(Vec3 p) => new(A * p.X + B * p.Y, C * p.X + D * p.Y, p.Z);
    }

    /// <summary>Mirrors the program: with <paramref name="alongX"/> X changes its sign, otherwise Y.</summary>
    public static ProgramEdit Mirror(string program, bool alongX, InterpreterOptions? options = null) =>
        Run(program, alongX ? new Map(-1, 0, 0, 1) : new Map(1, 0, 0, -1), 0, options);

    /// <summary>Turns the program about the zero, counter-clockwise seen from above.</summary>
    public static ProgramEdit Rotate(string program, double degrees, InterpreterOptions? options = null)
    {
        degrees = Math.IEEERemainder(degrees, 360);
        if (!double.IsFinite(degrees) || degrees == 0)
            return ProgramEdit.Refuse(program, "The angle is 0: there is nothing to turn.");
        var (sin, cos) = degrees switch { 90 => (1, 0), -90 => (-1, 0), 180 or -180 => (0, -1), _ => Math.SinCos(degrees * Math.PI / 180) };
        return Run(program, new Map(cos, -sin, sin, cos), degrees, options);
    }

    /// <summary>Makes the program larger or smaller in X and Y. Depths, tools and feeds stay.</summary>
    public static ProgramEdit Scale(string program, double factor, InterpreterOptions? options = null)
    {
        if (!double.IsFinite(factor) || factor is < 0.01 or > 100)
            return ProgramEdit.Refuse(program, "The factor must be between 0.01 and 100.");
        return factor == 1 ? ProgramEdit.Refuse(program, "The factor is 1: there is nothing to scale.")
            : Run(program, new Map(factor, 0, 0, factor), 0, options);
    }

    private static ProgramEdit Run(string program, Map map, double degrees, InterpreterOptions? options)
    {
        string[] before = ProgramEdit.Split(program);
        bool klartext = ProgramEdit.IsKlartext(before);
        options ??= new InterpreterOptions();
        // Away from any place of the program, so that a first move to X0 Y0 is a move in both.
        var start = new Vec3(-1234.5, -2345.6, 987.6);
        var path = ProgramEdit.Read(before, options with { InitialPosition = start });
        if (path.IsTurning)
            return ProgramEdit.Refuse(program, ProgramEdit.NotForLathes);
        if (ProgramEdit.SpacedNumber(path) is { } spaced)
            return ProgramEdit.Refuse(program, spaced);
        var writer = new Writer([.. before], map, degrees, path, klartext);
        LocalText? refusal = ProgramEdit.MissingCall(path, before, writer.Notes) ?? (klartext ? writer.Klartext() : writer.Iso());
        if (refusal is not null)
            return ProgramEdit.Refuse(program, refusal);
        writer.Blank();
        var changed = ProgramEdit.Read(writer.Lines, options with { InitialPosition = map.Of(start) });
        var wrong = Check(path, changed, map)
            ?? ProgramEdit.CheckSkipped(before, writer.Lines, path, options with { InitialPosition = start }, options with { InitialPosition = map.Of(start) }, (a, b) => Check(a, b, map));
        return wrong is not null ? ProgramEdit.Refuse(program, wrong)
            : ProgramEdit.Between(program, before, writer.Lines, writer.Notes);
    }

    /// <summary>The proof: every move of the changed program is the move before, mirrored, turned or scaled.</summary>
    private static LocalText? Check(Toolpath before, Toolpath after, Map map)
    {
        LocalText advice = "The program is not changed.";
        if (before.ProgrammedMoves.Count == 0)
            return "There are no moves in this program.";
        if (before.ProgrammedMoves.Count != after.ProgrammedMoves.Count)
            return $"The changed program would not run the same number of moves. {advice}";
        double tolerance = PathCheck.Tolerance * Math.Max(1, map.Size);
        for (int i = 0; i < before.ProgrammedMoves.Count; i++)
        {
            var (a, b) = (before.ProgrammedMoves[i], after.ProgrammedMoves[i]);
            if (a.Rotary is { } table && (table.Turns || a.Frame is not null))
                return $"Line {a.Line + 1} is cut with the rotary table turned: such programs are not changed.";
            if (a.Axes is { } axes && !(axes.Start.IsNear(default) && axes.End.IsNear(default)))
                return $"Line {a.Line + 1} is cut with the rotary axes turned: such programs are not changed.";
            if (a.Frame is not null || a.Other is not null)
                return $"Line {a.Line + 1} is in a tilted plane or has a shape of its own on the other face: such programs are not changed.";
            var side = !map.Mirrors ? a.Compensation : a.Compensation switch
            {
                CutterCompensation.Left => CutterCompensation.Right,
                CutterCompensation.Right => CutterCompensation.Left,
                var off => off,
            };
            bool turns = !a.IsArc || (map.Mirrors && (a.Plane == Plane.XY || (map.A < 0) == (a.Plane == Plane.ZX))) == (a.Kind != b.Kind);
            bool same = a.Line == b.Line && a.IsArc == b.IsArc && a.IsRapid == b.IsRapid && turns && a.Plane == b.Plane && a.Tool == b.Tool && b.Compensation == side
                && Math.Abs(a.Feed - b.Feed) < 1e-6 && Math.Abs(b.Taper - (map.Mirrors ? -a.Taper : a.Taper)) < 1e-9
                && PathCheck.Near(map.Of(a.Start), b.Start, tolerance) && PathCheck.Near(map.Of(a.End), b.End, tolerance)
                && (!a.IsArc || PathCheck.Near(map.Of(ArcMath.PointAt(a, 0.5)), ArcMath.PointAt(b, 0.5), 2 * tolerance));
            if (!same)
                return $"Line {a.Line + 1} would not run the changed move (a cycle, a shifted or turned zero, or a code that is not changed here). {advice}";
        }
        int errors = before.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error);
        if (after.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error) > errors)
            return $"The changed program would have new errors. {advice}";
        return null;
    }

    private sealed class Writer(string[] lines, Map map, double degrees, Toolpath path, bool klartext)
    {
        private readonly Dialect _dialect = path.Dialect;
        private double? _x, _y; // the last place written, for a turn: it needs both
        private readonly bool[]? _optional = ProgramEdit.Optional(lines, path.Dialect, klartext);
        private bool _unsure; // a place was given by a block that the skip switch may leave out

        public string[] Lines { get; } = lines;

        public List<EditNote> Notes { get; } = [];

        public LocalText? Iso()
        {
            bool absolute = true, arc = false, cycle = false;
            char plane = 'Z';
            bool[] parameters = ProgramEdit.ParameterLines([.. Lines.Select(l => ProgramEdit.Code(l, false))]);
            for (int i = 0; i < Lines.Length; i++)
            {
                if (parameters[i])
                    continue;
                string code = ProgramEdit.Code(Lines[i], false);
                var g = Code.Matches(code).Select(m => m.Groups["number"].Value.TrimStart('0') is { Length: > 0 } n ? n : "0").ToHashSet();
                foreach (string n in g)
                {
                    (absolute, plane) = (n == "90" || (n != "91" && absolute), n switch { "17" => 'Z', "18" => 'Y', "19" => 'X', _ => plane });
                    if (n is "0" or "1") (arc, cycle) = (false, false);
                    if (n is "2" or "3") (arc, cycle) = (true, false);
                    if (n == "80") cycle = false;
                    if (n is "73" or "74" or "76" || (n.Length == 2 && n[0] == '8' && n[1] is >= '1' and <= '9')) cycle = true;
                }
                if (map.Mirrors)
                {
                    // An arc in the plane of the mirrored axis runs the other way; the tool is on the other side of the contour.
                    bool flips = plane == 'Z' || (map.A < 0 ? plane == 'Y' : plane == 'X');
                    Lines[i] = Replace(Lines[i], code, Direction, "number", m => m.Groups["number"].Value switch
                    {
                        "2" when flips => "3", "3" when flips => "2", "41" => "42", "42" => "41",
                        "51" when path.IsWireEdm => "52", "52" when path.IsWireEdm => "51", // the lean of the wire
                        var same => same,
                    });
                }
                if (IsBlank(g))
                    continue;
                // Not places of the part: a dwell, machine coordinates, an offset table, arguments of a macro, the way home.
                if (g.Overlaps(["4", "53", "10", "65", "66", "28", "30", "28.1", "30.1"]))
                    continue;
                // Philips: the sizes of a pocket or the depths of a cycle, not places.
                if (_dialect.PhilipsCycles && g.Any(n => n.Length == 2 && n[0] == '8' && n[1] is >= '1' and <= '9'))
                    continue;
                if (VariableWord.Match(code) is { Success: true } variable)
                    return $"Line {i + 1}: {variable.Groups["letter"].Value} takes its value from a variable, so the program is not changed.";

                code = ProgramEdit.Code(Lines[i], false);
                if (Places(i, code, Place, absolute) is { } unknown)
                    return unknown;
                code = ProgramEdit.Code(Lines[i], false);
                if (g.Contains("52") && !path.IsWireEdm)
                    _x = _y = null; // a shift of the zero, not a place of the tool
                bool centresArePlaces = path.ArcCentresAbsolute;
                if ((arc || (centresArePlaces && !_dialect.PhilipsCycles)) && Vector(i, code, Centre, centresArePlaces) is { } half)
                    return half;
                if (map.Size != 1)
                {
                    if (arc && !cycle)
                        Lines[i] = Replace(Lines[i], ProgramEdit.Code(Lines[i], false), Radius, "value", m => Scaled(m, map.Size));
                    Lines[i] = Replace(Lines[i], ProgramEdit.Code(Lines[i], false), Corner, "value", m => Scaled(m, map.Size));
                }
            }
            return null;
        }

        public LocalText? Klartext()
        {
            bool places = false, other = false;
            for (int i = 0; i < Lines.Length; i++)
            {
                string code = ProgramEdit.Code(Lines[i], true);
                if (i == 0 || !Lines[i - 1].TrimEnd().EndsWith('~'))
                    (places, other) = (KlartextPlaces.IsMatch(code), KlartextTool.IsMatch(code) || BlankLine.IsMatch(code));
                if (KlartextZero.IsMatch(code))
                    return $"Line {i + 1} moves, turns or scales the zero itself: such a program is not changed.";
                if (map.Mirrors && !other)
                {
                    Lines[i] = Replace(Lines[i], code, KlartextSide, "side", m => m.Groups["side"].Value switch
                    {
                        "L" or "l" => "R", "R" or "r" => "L", "+" => "-", _ => "+",
                    });
                }
                if (!places || Regex.IsMatch(code, @"M\s*0*9[12](?!\d)", Options)) // M91 / M92: machine coordinates
                    continue;
                if (VariableWord.Match(code) is { Success: true } variable)
                    return $"Line {i + 1}: {variable.Groups["letter"].Value} takes its value from a Q parameter, so the program is not changed.";
                bool centre = Regex.IsMatch(code, @"^\s*/?\s*\d*\s*/?\s*CC(?![A-Z])", Options);
                var (x, y) = (_x, _y);
                bool steps = KlartextStep.IsMatch(code);
                if (!map.Apart && steps && Place.IsMatch(code))
                    return $"Line {i + 1} has a place in one axis and a distance in the other: the program is not turned.";
                LocalText? unknown = steps ? Places(i, code, KlartextStep, false) : null;
                if ((unknown ??= Places(i, ProgramEdit.Code(Lines[i], true), Place, true)) is not null)
                    return unknown;
                if (centre)
                    (_x, _y) = (x, y); // the tool does not go to a centre
                Lines[i] = Replace(Lines[i], ProgramEdit.Code(Lines[i], true), KlartextPolar, "value", m =>
                {
                    double angle = Number(m.Groups["value"].Value);
                    bool step = m.Groups["step"].Length > 0;
                    double turned = map.Mirrors ? (step || map.A > 0 ? -angle : 180 - angle) : step ? angle : angle + degrees;
                    return turned == angle ? m.Groups["value"].Value : Write(turned, m.Groups["value"].Value);
                });
                if (map.Size != 1)
                    Lines[i] = Replace(Lines[i], ProgramEdit.Code(Lines[i], true), KlartextSize, "value", m => Scaled(m, map.Size));
            }
            return null;
        }

        /// <summary>X and Y of a line, as places or as distances.</summary>
        private LocalText? Places(int i, string code, Regex words, bool absolute)
        {
            var found = words.Matches(code);
            if (found.Count == 0)
                return null;
            if (map.Apart)
            {
                Lines[i] = Replace(Lines[i], code, words, "value", m => Along(m, 'X'));
                return null;
            }
            Match? x = Of(found, 'X'), y = Of(found, 'Y');
            if (found.Count > (x is null ? 0 : 1) + (y is null ? 0 : 1))
                return $"Line {i + 1} has more than one X or Y: the program is not turned.";
            double? toX = x is null ? (absolute ? _x : 0) : Number(x.Groups["value"].Value);
            double? toY = y is null ? (absolute ? _y : 0) : Number(y.Groups["value"].Value);
            string known = toX is null ? "Y" : "X";
            if (toX is not double px || toY is not double py)
            {
                if (_unsure)
                    return $"Line {i + 1} goes to a place in {known}, and where the other axis stands hangs on a block before it that the skip switch (/) may leave out: the program is not turned.";
                return $"Line {i + 1} goes to a place in {known} while the other axis is not known yet: the program is not turned.";
            }
            (_x, _y) = absolute ? (px, py) : (_x + px, _y + py);
            if (_optional?[i] == true)
                (_x, _y, _unsure) = (x is null ? _x : null, y is null ? _y : null, true);
            string step = ReferenceEquals(words, KlartextStep) ? "I" : "";
            Pair(i, code, x, y, map.Of(px, py), step + "X", step + "Y", both: absolute);
            return null;
        }

        /// <summary>I and J: a distance from the start of the arc, or a place.</summary>
        private LocalText? Vector(int i, string code, Regex words, bool isPlace)
        {
            var found = words.Matches(code);
            if (found.Count == 0)
                return null;
            if (map.Apart)
            {
                Lines[i] = Replace(Lines[i], code, words, "value", m => Along(m, 'I'));
                return null;
            }
            Match? x = Of(found, 'I'), y = Of(found, 'J');
            if (isPlace && (x is null || y is null))
                return $"Line {i + 1} gives only one coordinate of a centre: the program is not turned.";
            double a = x is null ? 0 : Number(x.Groups["value"].Value), b = y is null ? 0 : Number(y.Groups["value"].Value);
            Pair(i, code, x, y, map.Of(a, b), "I", "J", both: isPlace);
            return null;
        }

        private static Match? Of(MatchCollection found, char letter) => found.FirstOrDefault(m => char.ToUpperInvariant(m.Groups["letter"].Value[0]) == letter);

        /// <summary>Writes both words of a pair where at least one stands; one that is 0 and was not there is left out unless both are needed.</summary>
        private void Pair(int i, string code, Match? x, Match? y, (double X, double Y) to, string nameX, string nameY, bool both)
        {
            string line = Lines[i], like = (x ?? y)!.Groups["value"].Value;
            string gap = Regex.IsMatch(code, @"[\d.][A-Z]", Options) ? "" : " ";
            string wordX = Write(to.X, x?.Groups["value"].Value ?? like), wordY = Write(to.Y, y?.Groups["value"].Value ?? like);
            bool Needed(double value) => both || Math.Abs(value) >= 0.0005;
            // From the right, so that what stands before keeps its place.
            var edits = new List<(int At, int Length, string Text)>();
            if (x is not null)
                edits.Add((x.Groups["value"].Index, x.Groups["value"].Length, wordX + (y is null && Needed(to.Y) ? gap + nameY + wordY : "")));
            if (y is not null)
                edits.Add(x is null && Needed(to.X) ? (y.Index, y.Length, nameX + wordX + gap + nameY + wordY)
                    : (y.Groups["value"].Index, y.Groups["value"].Length, wordY));
            foreach (var (at, length, text) in edits.OrderByDescending(e => e.At))
                line = line[..at] + text + line[(at + length)..];
            Lines[i] = line;
        }

        private string Along(Match word, char first)
        {
            string value = word.Groups["value"].Value;
            double factor = char.ToUpperInvariant(word.Groups["letter"].Value[0]) == first ? map.A : map.D;
            if (factor == 1 || Number(value) == 0)
                return value;
            if (factor == -1) // only the sign: the digits stay as they were written
                return value[0] == '-' ? (Signed ? "+" : "") + value[1..] : "-" + value.TrimStart('+');
            return Write(Number(value) * factor, value);
        }

        private string Scaled(Match word, double factor) => Write(Number(word.Groups["value"].Value) * factor, word.Groups["value"].Value);

        private bool Signed => klartext || _dialect.HeidenhainCycles;

        private double Number(string text)
        {
            double value = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            return !text.Contains('.') && _dialect.NumbersWithoutPointAreIncrements ? value * (path.InchUnits ? _dialect.LeastIncrementInch : _dialect.LeastIncrementMetric) : value;
        }

        /// <summary>A number in the style of the one that was there: its sign, its point, at least its digits.</summary>
        private string Write(double value, string like, bool inComment = false)
        {
            int point = like.IndexOf('.'), digits = Math.Max(path.InchUnits ? 4 : 3, point < 0 ? 0 : like.Length - point - 1);
            value = Math.Round(value, digits, MidpointRounding.AwayFromZero) + 0.0;
            string text = value.ToString("0." + new string('#', digits), CultureInfo.InvariantCulture);
            // A 0 without a point says nothing of how the program writes numbers, and "X5" is 0.005 mm on some machines.
            bool plainZero = !Signed && !inComment && double.Parse(like, NumberStyles.Float, CultureInfo.InvariantCulture) == 0;
            if ((point >= 0 || plainZero || _dialect.NumbersWithoutPointAreIncrements) && value != 0 && !text.Contains('.'))
                text += ".";
            if (value == 0 && point >= 0)
                text = "0.";
            return value >= 0 && (like[0] == '+' || (like[0] == '-' && Signed)) ? "+" + text : text;
        }

        private static string Replace(string line, string code, Regex words, string group, Func<Match, string> with)
        {
            foreach (var m in words.Matches(code).Reverse())
            {
                var part = m.Groups[group];
                line = line[..part.Index] + with(m) + line[(part.Index + part.Length)..];
            }
            return line;
        }

        // ------------------------------------------------------------ the blank

        private bool IsBlank(HashSet<string> g) => (_dialect.HeidenhainCycles && (g.Contains("30") || g.Contains("31"))) || (_dialect.PhilipsCycles && g.Contains("99"));

        /// <summary>The blank and the stock of a CUTSIGHT comment: the box round the changed one.</summary>
        public void Blank()
        {
            int low = -1;
            for (int i = 0; i < Lines.Length; i++)
            {
                string code = ProgramEdit.Code(Lines[i], klartext);
                if (Lines[i].Contains("CUTSIGHT", StringComparison.OrdinalIgnoreCase) && SettingsComments.NamesPart(Lines[i]))
                {
                    Notes.Add(new EditNote(i, "The part of the program before stays as it is: check how it stands here."));
                }
                else if (Lines[i].Contains("CUTSIGHT", StringComparison.OrdinalIgnoreCase) && StockComment.Match(Lines[i]) is { Success: true } stock)
                {
                    string only = new string(' ', stock.Index) + stock.Value;
                    var x = SettingsPlaces.Place.Matches(only).Where(m => char.ToUpperInvariant(m.Groups["letter"].Value[0]) == 'X').ToList();
                    var y = SettingsPlaces.Place.Matches(only).Where(m => char.ToUpperInvariant(m.Groups["letter"].Value[0]) == 'Y').ToList();
                    if (x.Count == 2 && y.Count == 2)
                        Box((i, x[0]), (i, y[0]), (i, x[1]), (i, y[1]));
                    else if (x.Count > 0 || y.Count > 0 || (map.Size != 1 && RoundPiece.IsMatch(only)))
                        Notes.Add(new EditNote(i, "The stock of this comment stays as it is: check it."));
                }
                else if (ProgramEdit.NamesTemplate(Lines[i]))
                {
                    Notes.Add(new EditNote(i, ProgramEdit.TemplateStays));
                }
                else if (ViseComment.IsMatch(Lines[i]))
                {
                    Notes.Add(new EditNote(i, "The vise of this comment stays as it is: check it."));
                }
                else if (ChuckComment.IsMatch(Lines[i]))
                {
                    Notes.Add(new EditNote(i, "The chuck of this comment stays as it is: check it."));
                }
                else if (RotaryComment.IsMatch(Lines[i]))
                {
                    Notes.Add(new EditNote(i, "The rotary axes of this comment stay as they are: check them."));
                }
                else if (klartext && OriginShift.OtherBlank.Match(code) is { Success: true } other && (map.Size != 1 || other.Groups["kind"].Value.Equals("FILE", StringComparison.OrdinalIgnoreCase)))
                {
                    Notes.Add(new EditNote(i, "The blank stays as it is: check it."));
                }
                else if (klartext ? BlankLine.IsMatch(code) : _dialect.HeidenhainCycles && Regex.IsMatch(code, @"(?<![A-Z])G\s*3[01](?!\d)", Options))
                {
                    bool first = klartext ? BlankLine.Match(code).Groups["corner"].Value == "1" : Regex.IsMatch(code, @"G\s*30", Options);
                    if (first)
                    {
                        low = i;
                        continue;
                    }
                    var a = low < 0 ? null : Place.Matches(ProgramEdit.Code(Lines[low], klartext));
                    var b = Place.Matches(code);
                    if (a is not null && Of(a, 'X') is { } x0 && Of(a, 'Y') is { } y0 && Of(b, 'X') is { } x1 && Of(b, 'Y') is { } y1)
                        Box((low, x0), (low, y0), (i, x1), (i, y1));
                    else
                        Notes.Add(new EditNote(i, "The blank stays as it is: check it."));
                }
                else if (_dialect.PhilipsCycles && Regex.IsMatch(code, @"(?<![A-Z])G\s*99(?!\d)", Options))
                {
                    Notes.Add(new EditNote(i, "The blank stays as it is: check it."));
                }
            }
        }

        private void Box((int Line, Match Word) x0, (int Line, Match Word) y0, (int Line, Match Word) x1, (int Line, Match Word) y1)
        {
            var words = new[] { x0, y0, x1, y1 };
            // In a comment and in a blank a number without a point is a size, on every control.
            double[] v = [.. words.Select(w => SettingsPlaces.Number(w.Word.Groups["value"].Value))];
            var corners = new[] { map.Of(v[0], v[1]), map.Of(v[2], v[1]), map.Of(v[0], v[3]), map.Of(v[2], v[3]) };
            double[] to = [corners.Min(c => c.X), corners.Min(c => c.Y), corners.Max(c => c.X), corners.Max(c => c.Y)];
            foreach (var (word, value) in words.Zip(to).OrderByDescending(p => p.First.Word.Index))
            {
                var part = word.Word.Groups["value"];
                Lines[word.Line] = Lines[word.Line][..part.Index] + Write(value, part.Value.Replace(',', '.'), inComment: true) + Lines[word.Line][(part.Index + part.Length)..];
            }
            if (degrees != 0 && degrees % 90 != 0)
                Notes.Add(new EditNote(x1.Line, "The blank is now the box round the turned one."));
        }
    }
}
