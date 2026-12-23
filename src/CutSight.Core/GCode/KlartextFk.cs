using System.Globalization;
using System.Text.RegularExpressions;

namespace CutSight.Core.GCode;

/// <summary>An FK block as its line is written for the ISO reader: the words that stay (RL, F, M), and an arc's direction where it gives one.</summary>
internal sealed record FkBlock(bool IsArc, char Turn, string Rest);

/// <summary>A worked-out FK block: a straight line, or an arc with its centre.</summary>
internal readonly record struct FkMove(int Line, double X, double Y, double CentreX, double CentreY);

/// <summary>What the FK blocks of one contour come to: the moves, up to a block that cannot be worked out, and what to say about it.</summary>
internal sealed record FkContour(IReadOnlyList<FkMove> Moves, IReadOnlyDictionary<int, LocalText> Notes);

/// <summary>
/// HEIDENHAIN FK free contour programming (FL, FLT, FC, FCT, FPOL, FSELECT): lines and arcs given by what the drawing
/// tells. The blocks of a contour that follow each other are worked out together by <see cref="FkSolver"/> when the
/// program comes to the first of them, as the tool's position and the Q parameters are known then; the moves read their
/// coordinates from variables of their own (<see cref="Variable"/>). The blocks before them are followed for the
/// direction the tool arrives in and for the relative data (RX, RAN, PAR …). Written after the TNC 640 Klartext manual
/// (3/2014, section 6.6).
/// </summary>
internal sealed class KlartextFk
{
    /// <summary>The variables of the FK blocks: four for each line.</summary>
    public const int VariableBase = 10_000_000;

    /// <summary>Contours with other Q values each time that are worked out in one run.</summary>
    private const int MaxContours = 2000;

    /// <summary>Blocks looked at before the contours, all of them together.</summary>
    private const long MaxBlocksRead = 2_000_000;

    /// <summary>Tries for one contour that cannot be worked out; each may take a second.</summary>
    private const int MaxFailures = 3;

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Value = @"[+-]?\s*(?:Q\s*\d+|\d+\.?\d*|\.\d+)";

    private static readonly Regex Number = new(@"^\s*/?\s*(\d+)(?=\s|$)\s*/?", Options);
    private static readonly Regex StatementWord = new(@"^(BEGIN\s+PGM|FPOL|FSELECT|FLT|FCT|FL|FC|CYCL\s+CALL|CYCL\s+DEF|CALL|LBL|APPR|DEP|RND|CHF|CC|CP|CR|CTP|CT|LP|L|C|M)(?![A-Z])\s*", Options);

    private static readonly Regex FkWord = new(
        @"\G\s*(?:(?<rest>RL(?![A-Z])|RR(?![A-Z])|R0(?![\d.])|F\s*(?:MAX|AUTO)|F\s*" + Value + @"|M\s*\d+)|DR\s*(?<dr>[+-])(?![\d.])|CLSD\s*(?<closed>[+-])"
        + @"|(?<ref>RCCX|RCCY|RCCPR|RCCPA|RAN|RPR|RPA|RX|RY|PAR)\s*N?\s*(?<block>\d+)"
        + @"|(?<name>I?CCX|I?CCY|I?CCPR|I?CCPA|CCA|LEN|I?AN|DP|PDX|PDY|P[123]\s*[XY]|I?PR|I?PA|I?X|I?Y|R|D)\s*(?<value>" + Value + "))", Options);

    private static readonly Regex PathWord = new(@"(?<![A-Z])(?<name>IPR|IPA|PR|PA|I[XY]|[XYR])\s*(?<value>" + Value + @")|DR\s*(?<dr>[+-])(?![\d.])", Options);

    private sealed record Statement(int Line, int Number, string Word, string Rest);

    /// <summary>One run of FK blocks: where it is among the statements, and what it came to.</summary>
    private sealed class Run(int first, int program)
    {
        public int First { get; } = first;

        /// <summary>The first statement of the program (file) it is in.</summary>
        public int Program { get; } = program;
        public int Failures { get; set; }
        public List<Known> Known { get; } = [];
    }

    /// <summary>A contour worked out before, for the same start and the same Q parameters.</summary>
    private sealed record Known(double X, double Y, (double X, double Y)? Direction, Dictionary<int, double?> Q, FkContour Contour, List<FkElement> Elements);

    private readonly List<Statement> _statements = [];
    private readonly Dictionary<int, Run> _runs = new(); // first line → the run
    private readonly Dictionary<int, FkElement> _solved = new(); // line → its element, for the relative data
    private long _read;
    private int _contours;

    /// <summary>The FK lines; null for FPOL and FSELECT, which draw nothing.</summary>
    public Dictionary<int, FkBlock?> Blocks { get; } = new();

    /// <summary>X, Y, centre X and centre Y (0–3) of an FK line, as a variable's number.</summary>
    public static int Variable(int line, int word) => VariableBase + 4 * line + word;

    public bool IsStart(int line) => _runs.ContainsKey(line);

    /// <summary>The lines of the contour that starts on a line.</summary>
    public IEnumerable<int> LinesOf(int start)
    {
        for (int at = _runs[start].First; at < _statements.Count && IsFk(_statements[at].Word); at++)
            yield return _statements[at].Line;
    }

    private static bool IsFk(string word) => word is "FL" or "FLT" or "FC" or "FCT" or "FPOL" or "FSELECT";

    /// <summary>The FK blocks of a Klartext program, or null when it has none.</summary>
    public static KlartextFk? Find(string[] lines)
    {
        if (!lines.Any(l => Regex.IsMatch(l, @"^\s*/?\s*(?:\d+\s+)?/?\s*F(?:L|C|POL)", Options)))
            return null;
        var fk = new KlartextFk();
        int program = 0;
        bool isOpen = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string code = lines[i];
            int comment = code.IndexOf(';');
            code = (comment < 0 ? code : code[..comment]).Replace('~', ' ');
            int number = -1;
            var n = Number.Match(code);
            if (n.Success)
            {
                code = code[n.Length..];
                if (!int.TryParse(n.Groups[1].Value, out number))
                    number = -1;
            }
            code = code.Trim();
            if (code.Length == 0 || code.StartsWith('*'))
                continue;
            var match = StatementWord.Match(code);
            string word = match.Success ? Regex.Replace(match.Groups[1].Value.ToUpperInvariant(), @"\s+", " ") : "", rest = code[match.Length..];
            if (word is "RND" or "CHF" or "M")
                continue; // a corner between two elements: cut later
            if (word is "FPOL" or "FSELECT")
            {
                fk.Blocks[i] = null;
            }
            else if (word is "FL" or "FLT" or "FC" or "FCT")
            {
                var element = new FkElement(i, word[1] == 'C', word.Length == 3) { Turn = ' ' };
                Words(rest, element, null, _ => 0);
                fk.Blocks[i] = new FkBlock(element.IsArc, element.Turn, element.Rest);
                if (!isOpen)
                    fk._runs[i] = new Run(fk._statements.Count, program);
                isOpen = true;
            }
            else
            {
                isOpen = false;
                if (word.Length == 0)
                    continue;
                if (word == "BEGIN PGM")
                    program = fk._statements.Count;
            }
            fk._statements.Add(new Statement(i, number, word, rest));
        }
        return fk;
    }

    /// <summary>
    /// Works out the contour that starts on a line, from where the tool is (in the program's coordinates and units).
    /// </summary>
    /// <param name="arriving">The direction of the last move, used where the blocks before do not tell it.</param>
    public FkContour Solve(int line, double x, double y, (double X, double Y)? arriving, Func<int, double?> parameters)
    {
        var run = _runs[line];
        var known = run.Known.Find(k => k.X == x && k.Y == y && k.Direction == arriving && k.Q.All(q => parameters(q.Key) == q.Value));
        if (known is null)
        {
            if (run.Failures >= MaxFailures)
            {
                known = run.Known[^1];
            }
            else if (_contours >= MaxContours || _read >= MaxBlocksRead)
            {
                return new FkContour([], new Dictionary<int, LocalText> { [line] = "FK contour: the program has too many FK contours with other Q parameters each time; from here on they are left out." });
            }
            else
            {
                _contours++;
                known = WorkOut(run, x, y, arriving, parameters);
                if (known.Elements.Count == 0 || known.Elements.Any(e => !e.Done))
                    run.Failures++;
                if (run.Known.Count >= 50)
                    run.Known.RemoveAt(0);
                run.Known.Add(known);
            }
        }
        foreach (var e in known.Elements)
            _solved[e.Line] = e;
        return known.Contour;
    }

    private Known WorkOut(Run run, double x, double y, (double X, double Y)? arriving, Func<int, double?> parameters)
    {
        var used = new Dictionary<int, double?>();
        double? Q(int number) => used.TryGetValue(number, out var value) ? value : used[number] = parameters(number);

        var before = Follow(run, Q);
        // Where the blocks before lead here, they tell the direction too (not after an APPR); otherwise the last move does.
        bool isHere = before.X is double bx && before.Y is double by && Math.Abs(bx - x) < 1e-3 && Math.Abs(by - y) < 1e-3;
        var direction = isHere ? before.Direction : arriving;

        var elements = new List<FkElement>();
        var (pole, turn) = (before.Pole, before.Turn);
        int at = run.First;
        for (; at < _statements.Count && IsFk(_statements[at].Word); at++)
        {
            var statement = _statements[at];
            if (statement.Word == "FPOL")
            {
                pole = Pole(statement.Rest, Q);
                continue;
            }
            if (statement.Word == "FSELECT")
            {
                elements[^1].Selected = true;
                continue;
            }
            var element = new FkElement(statement.Line, statement.Word[1] == 'C', statement.Word.Length == 3) { Pole = pole, Turn = turn };
            element.Problem = Words(statement.Rest, element, before.Blocks, Q);
            if (element.Problem is null && element.IsArc)
                turn = element.Turn;
            elements.Add(element);
            if (statement.Number >= 0)
                before.Blocks[statement.Number] = element;
        }
        _read += at - run.Program;
        return new Known(x, y, arriving, used, Solve(elements, x, y, direction), elements);
    }

    private static (double X, double Y)? Pole(string rest, Func<int, double?> q)
    {
        var values = PathValues(rest, q, out _);
        return values.GetValueOrDefault("X") is double x && values.GetValueOrDefault("Y") is double y ? (x, y) : null;
    }

    private static Dictionary<string, double?> PathValues(string rest, Func<int, double?> q, out char turn)
    {
        var values = new Dictionary<string, double?>(StringComparer.OrdinalIgnoreCase);
        turn = ' ';
        foreach (Match m in PathWord.Matches(rest))
        {
            if (m.Groups["dr"].Success)
                turn = m.Groups["dr"].Value[0];
            else
                values[m.Groups["name"].Value.ToUpperInvariant()] = Parse(m.Groups["value"].Value, q);
        }
        return values;
    }

    /// <summary>What the blocks before a contour leave: the position and direction where they are known, the pole, and the numbered blocks.</summary>
    private sealed class Before
    {
        public double? X { get; set; }
        public double? Y { get; set; }
        public (double X, double Y)? Direction { get; set; }
        public (double X, double Y)? Pole { get; set; }
        public char Turn { get; set; } = '+';
        public Dictionary<int, FkElement> Blocks { get; } = new();
    }

    /// <summary>The usual path blocks before a contour: where the tool goes and in which direction it arrives.</summary>
    private Before Follow(Run run, Func<int, double?> q)
    {
        var result = new Before();
        double? x = null, y = null;
        (double X, double Y)? pole = null, direction = null;
        for (int at = run.Program; at < run.First; at++)
        {
            var (line, number, word, rest) = _statements[at];
            if (word is "FL" or "FLT" or "FC" or "FCT")
            {
                // Worked out when the program came to it, if it did.
                var before = _solved.GetValueOrDefault(line);
                if (number >= 0 && before is not null)
                    result.Blocks[number] = before;
                if (before is { IsArc: true })
                    result.Turn = before.Turn;
                var end = before is { Done: true } ? before : null;
                (x, y, direction) = (end?.EndX, end?.EndY, end?.EndDirection);
                continue;
            }
            if (word == "FPOL")
            {
                result.Pole = Pole(rest, q);
                continue;
            }
            if (word is "FSELECT" or "BEGIN PGM" or "CYCL DEF")
                continue;
            var values = PathValues(rest, q, out char turn);
            double? Along(char axis, double? from) => values.TryGetValue(axis.ToString(), out var v) ? v
                : values.TryGetValue("I" + axis, out var step) ? from + step : from;
            // PR / PA from the pole; without one of them it stays as it is.
            (double?, double?) Polar()
            {
                if (pole is not (double qx, double qy) || x is not double fromX || y is not double fromY)
                    return (null, null);
                double? radius = values.TryGetValue("PR", out var pr) ? pr : Math.Sqrt((fromX - qx) * (fromX - qx) + (fromY - qy) * (fromY - qy)) + (values.TryGetValue("IPR", out var ipr) ? ipr : 0);
                double? angle = values.TryGetValue("PA", out var pa) ? pa : Math.Atan2(fromY - qy, fromX - qx) * 180 / Math.PI + (values.TryGetValue("IPA", out var ipa) ? ipa : 0);
                return radius is double r && angle is double a ? (qx + r * Math.Cos(a * Math.PI / 180), qy + r * Math.Sin(a * Math.PI / 180)) : (null, null);
            }
            var (sx, sy) = (x, y);
            char way = turn == ' ' ? result.Turn : turn;
            switch (word)
            {
                case "CC":
                    pole = values.Count == 0 ? (x is double cx0 && y is double cy0 ? (cx0, cy0) : null)
                        : Along('X', x) is double cx && Along('Y', y) is double cy ? (cx, cy) : null;
                    continue;
                case "L":
                    (x, y) = (Along('X', x), Along('Y', y));
                    direction = Direction(sx, sy, x, y) ?? direction;
                    break;
                case "LP" or "CP" or "CTP":
                    (x, y) = Polar();
                    direction = word switch
                    {
                        "LP" => Direction(sx, sy, x, y) ?? direction,
                        "CP" => Tangent(pole, x, y, way),
                        _ => Reflected(sx, sy, x, y, direction),
                    };
                    break;
                case "C":
                    (x, y) = (Along('X', x), Along('Y', y));
                    direction = Tangent(pole, x, y, way);
                    break;
                case "CR":
                    (x, y) = (Along('X', x), Along('Y', y));
                    direction = Tangent(Centre(sx, sy, x, y, values.GetValueOrDefault("R"), way), x, y, way);
                    break;
                case "CT":
                    (x, y) = (Along('X', x), Along('Y', y));
                    direction = Reflected(sx, sy, x, y, direction);
                    break;
                case "APPR":
                    (x, y) = rest.StartsWith("P", StringComparison.OrdinalIgnoreCase) ? Polar() : (Along('X', x), Along('Y', y));
                    direction = null;
                    break;
                case "DEP" or "CYCL CALL":
                    if (values.Count > 0 && (word == "CYCL CALL" || Regex.IsMatch(rest, @"^LCT\b", Options)))
                        (x, y, direction) = (Along('X', x), Along('Y', y), null);
                    else if (word == "DEP")
                        (x, y, direction) = (null, null, null);
                    continue;
                default: // CALL, LBL: the program may come from elsewhere
                    (x, y, direction) = (null, null, null);
                    continue;
            }
            if (turn != ' ')
                result.Turn = turn;
            if (number >= 0 && x is double ex && y is double ey)
                result.Blocks[number] = new FkElement(line, false, false) { StartX = sx ?? ex, StartY = sy ?? ey, EndX = ex, EndY = ey, EndDirection = direction, StartDirection = word is "L" or "LP" ? direction : null, Done = true };
        }
        (result.X, result.Y, result.Direction) = (x, y, direction);
        return result;
    }

    /// <summary>The words of an FK block; the reason when one of them is not read. Without the blocks before, only the words that stay.</summary>
    private static LocalText? Words(string text, FkElement element, Dictionary<int, FkElement>? blocks, Func<int, double?> q)
    {
        var kept = new List<string>();
        for (int at = 0; at < text.Length;)
        {
            var m = FkWord.Match(text, at);
            if (!m.Success)
                return text[at..].Trim().Length == 0 ? Done() : (LocalText)$"\"{text[at..].Trim()}\" in this FK block is not read";
            at = m.Index + m.Length;
            if (m.Groups["rest"].Success)
            {
                kept.Add(m.Groups["rest"].Value);
            }
            else if (m.Groups["dr"].Success)
            {
                element.Turn = m.Groups["dr"].Value[0];
            }
            else if (m.Groups["closed"].Success)
            {
                element.Closed = m.Groups["closed"].Value[0];
            }
            else if (m.Groups["ref"].Success)
            {
                if (blocks is null)
                    continue;
                if (!int.TryParse(m.Groups["block"].Value, out int block) || !blocks.TryGetValue(block, out var other))
                    return $"block {m.Groups["block"].Value}, which this FK block refers to, is not a path block before it";
                element.References[m.Groups["ref"].Value.ToUpperInvariant()] = other;
            }
            else
            {
                if (Parse(m.Groups["value"].Value, q) is not double value)
                    return $"{m.Value.Trim()} has no value here";
                element.Values[Regex.Replace(m.Groups["name"].Value.ToUpperInvariant(), @"\s+", "")] = value;
            }
        }
        return Done();

        LocalText? Done()
        {
            element.Rest = string.Join(" ", kept);
            return null;
        }
    }

    private static FkContour Solve(List<FkElement> run, double x, double y, (double X, double Y)? direction)
    {
        var moves = new List<FkMove>();
        var notes = new Dictionary<int, LocalText>();
        int bad = run.FindIndex(e => e.Problem is not null);
        LocalText? problem = bad >= 0 ? run[bad].Problem : null;
        var solved = FkSolver.Solve(bad < 0 ? run : run[..bad], x, y, direction, out int failed, out int ambiguous);
        foreach (var e in solved)
        {
            moves.Add(new FkMove(e.Line, e.EndX, e.EndY, e.CentreX, e.CentreY));
            if (e.Line == ambiguous)
            {
                notes[e.Line] = $"FK: the data allow more than one contour from here; the simplest is drawn (it does not cross itself, and is the shortest). "
                    + $"{(run.Any(r => r.Selected) ? (LocalText)"The control numbers them for FSELECT in an order of its own: check the drawing." : "The control asks for FSELECT here.")}";
            }
        }
        if (failed >= 0)
            (problem, bad) = ("the data are not enough, or do not fit together", failed);
        if (problem is not null)
            notes[run[bad].Line] = $"FK contour: {problem}. This block and the FK blocks after it are left out.";
        return new FkContour(moves, notes);
    }

    /// <summary>A number, or ±Q n through the function; null when it has no value.</summary>
    private static double? Parse(string text, Func<int, double?> q)
    {
        text = Regex.Replace(text, @"\s+", "");
        int at = text.IndexOfAny(['Q', 'q']);
        double? value = at >= 0
            ? int.TryParse(text[(at + 1)..], out int number) ? (text[0] == '-' ? -1 : 1) * q(number) : null
            : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;
        return value is double d && Math.Abs(d) < 1e6 ? value : null;
    }

    private static (double X, double Y)? Direction(double? x0, double? y0, double? x1, double? y1)
    {
        if (x0 is not double a || y0 is not double b || x1 is not double c || y1 is not double d)
            return null;
        double length = Math.Sqrt((c - a) * (c - a) + (d - b) * (d - b));
        return length < 1e-9 ? null : ((c - a) / length, (d - b) / length);
    }

    private static (double X, double Y)? Tangent((double X, double Y)? centre, double? x, double? y, char turn)
    {
        if (centre is not (double cx, double cy) || Direction(cx, cy, x, y) is not (double nx, double ny))
            return null;
        return turn == '+' ? (-ny, nx) : (ny, -nx);
    }

    /// <summary>The direction an arc ends in that begins in a direction: the other side of its chord.</summary>
    private static (double X, double Y)? Reflected(double? x0, double? y0, double? x1, double? y1, (double X, double Y)? start)
    {
        if (start is not (double tx, double ty) || Direction(x0, y0, x1, y1) is not (double cx, double cy))
            return null;
        double along = 2 * (tx * cx + ty * cy);
        return (along * cx - tx, along * cy - ty);
    }

    private static (double X, double Y)? Centre(double? x0, double? y0, double? x1, double? y1, double? radius, char turn)
    {
        if (x0 is not double a || y0 is not double b || x1 is not double c || y1 is not double d || radius is not double r)
            return null;
        double dx = c - a, dy = d - b, chord = Math.Sqrt(dx * dx + dy * dy);
        double high = r * r - chord * chord / 4;
        if (chord < 1e-9 || high < -1e-6)
            return null;
        // R > 0 the shorter arc, R < 0 the longer one.
        double side = Math.Sqrt(Math.Max(0, high)) * (turn == '+' ? 1 : -1) * (r > 0 ? 1 : -1);
        return ((a + c) / 2 - dy / chord * side, (b + d) / 2 + dx / chord * side);
    }
}
