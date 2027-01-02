using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.Core.Analysis;

/// <summary>Limits of the program check, in millimetres.</summary>
public sealed record AnalyzerOptions
{
    /// <summary>A cutting move shorter than this is reported as very short.</summary>
    public double ShortMove { get; init; } = 0.002;

    /// <summary>A wire contour whose end is this close to its start (but not on it) "nearly closes".</summary>
    public double NearlyClosed { get; init; } = 0.05;

    /// <summary>How many lines a finding lists before it only counts.</summary>
    public int MaxLinesListed { get; init; } = 5;
}

/// <summary>The program check: findings, plus the interpreter's messages counted by kind.</summary>
public sealed record AnalysisReport(IReadOnlyList<Diagnostic> Findings, IReadOnlyDictionary<DiagnosticKind, int> MessagesByKind)
{
    /// <summary>The interpreter's messages and the findings together, ordered by line.</summary>
    public IReadOnlyList<Diagnostic> All { get; init; } = [];
}

/// <summary>
/// Checks a program after it has been read, for what the interpreter does not flag on its own:
/// very short moves, moves that go straight back over the one before, wire contours
/// that nearly close or cross themselves, wire passes on the wrong side or that do not reach the wall, tools without a definition, units and G90 / G91 switched
/// in the middle, and code after the end that is never run. Findings are of kind <see cref="DiagnosticKind.Check"/>
/// (a tool without a definition: <see cref="DiagnosticKind.Assumption"/>).
/// </summary>
public static class ProgramAnalyzer
{
    // Codes are often written without spaces (N20G91G28Z0, M98P1000): no \b, only "not after a letter".
    private static readonly Regex Code = new(@"(?<![A-Z])([GM])\s*0*(\d+(?:\.\d+)?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Target = new(@"(?:(?<![A-Z])(?:M\s*0*9[789]|G\s*150)(?![\d.])[^P]*P\s*(\d+)|\bGOTO\s*(\d+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LabelEnd = new(@"\bG\s*0*98\s*L\s*0(?!\d)|^\s*(?:\d+\s+)?LBL\s+0(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Sequence = new(@"^\s*(?:/\d?\s*)*N\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ProgramStart = new(@"^\s*(?:/\d?\s*)*(?:O\s*\d+|:\s*\d+|<|%\s*[^\s%]|N\s*\d+\s*%)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Label = new(@"\bG\s*0*98\s*L\s*[1-9]|^\s*(?:\d+\s+)?(?:LBL\s*(?:[1-9]|"")|END\s+PGM\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private const int MaxCrossingMoves = 20_000;

    public static AnalysisReport Analyze(Toolpath toolpath, IReadOnlyList<string> lines, AnalyzerOptions? options = null)
    {
        options ??= new AnalyzerOptions();
        var findings = new List<Diagnostic>();
        var c = CultureInfo.InvariantCulture;

        void Report(DiagnosticSeverity severity, List<int> at, Func<int, string, LocalText> what)
        {
            if (at.Count == 0)
                return;
            var shown = at.Take(options.MaxLinesListed).Select(l => (l + 1).ToString(c));
            string list = string.Join(", ", shown) + (at.Count > options.MaxLinesListed ? ", …" : "");
            findings.Add(new Diagnostic(at[0], severity, what(at.Count, list), DiagnosticKind.Check));
        }

        CheckMoves(toolpath, options, Report);
        if (toolpath.IsWireEdm)
        {
            CheckWireContours(toolpath, options, findings);
            findings.AddRange(WirePasses.Find(toolpath).SelectMany(s => s.Notes).Except(toolpath.Diagnostics)); // the warnings came with the program
        }
        CheckTools(toolpath, findings);
        CheckSwitches(lines, toolpath, Report);
        CheckAfterEnd(lines, toolpath.Dialect.HeidenhainCycles, Report);

        var byKind = Enum.GetValues<DiagnosticKind>().ToDictionary(k => k, k => toolpath.Diagnostics.Count(d => d.Kind == k));
        var all = toolpath.Diagnostics.Concat(findings).OrderBy(d => d.Line).ThenByDescending(d => d.Severity).ToList();
        return new AnalysisReport(findings, byKind) { All = all };
    }

    private static void CheckMoves(Toolpath toolpath, AnalyzerOptions options, Action<DiagnosticSeverity, List<int>, Func<int, string, LocalText>> report)
    {
        var shortMoves = new List<int>();
        var back = new List<int>();
        Move? previous = null;
        foreach (var m in toolpath.ProgrammedMoves)
        {
            // (Moves that end where they start are not kept by the interpreter, so there are none here.)
            if (!m.IsRapid && m.Length < options.ShortMove && m.Axes is not { Turns: true } // the tool may turn about its tip
                && !(m.Other is { } other && other.On(m).Length >= options.ShortMove)) // the wire may only lean
            {
                AddLine(shortMoves, m.Line);
            }
            else if (previous is { } p && !m.IsRapid && !p.IsRapid && !m.IsArc && !p.IsArc && p.Line != m.Line && !StartsPass(p, m)
                && PlanarLength(p) > 1e-6 && PlanarLength(m) > 1e-6 // in and out of a hole is not this
                && m.Start.ApproximatelyEquals(p.End, 1e-6) && m.End.ApproximatelyEquals(p.Start, 1e-6))
            {
                AddLine(back, m.Line);
            }
            previous = m;
        }
        report(DiagnosticSeverity.Info, shortMoves,
            (count, list) => $"{count} cutting move(s) shorter than {options.ShortMove:0.###} mm, lines {list}.");
        report(DiagnosticSeverity.Warning, back, (count, list) => $"{count} move(s) go straight back over the move before, lines {list}.");
    }

    private static void AddLine(List<int> lines, int line)
    {
        if (lines.Count == 0 || lines[^1] != line)
            lines.Add(line);
    }

    /// <summary>Each stretch cut with the wire threaded: does it nearly close, does it cross itself.</summary>
    private static void CheckWireContours(Toolpath toolpath, AnalyzerOptions options, List<Diagnostic> findings)
    {
        var c = CultureInfo.InvariantCulture;
        foreach (var contour in WireContours(toolpath.ProgrammedMoves))
        {
            var first = contour[0];
            var last = contour[^1];
            double gap = Distance2D(first.Start, last.End);
            if (gap > 0.0005 && gap < options.NearlyClosed)
            {
                findings.Add(new Diagnostic(last.Line, DiagnosticSeverity.Warning, $"The wire contour from line {first.Line + 1} ends {gap:0.####} mm from where it started (line {last.Line + 1}): nearly closed, check the last point.", DiagnosticKind.Check));
            }
            if (contour.Count > MaxCrossingMoves)
            {
                findings.Add(new Diagnostic(first.Line, DiagnosticSeverity.Info, $"The wire contour from line {first.Line + 1} has {contour.Count} moves: too many to check whether it crosses itself.",
                    DiagnosticKind.Check));
            }
            else if (FirstCrossing(contour) is (Move a, Move b))
            {
                findings.Add(new Diagnostic(b.Line, DiagnosticSeverity.Warning, $"The wire contour crosses itself: line {b.Line + 1} crosses line {a.Line + 1}.", DiagnosticKind.Check));
            }
        }
    }

    /// <summary>Compensation comes on again, or changes side: another pass over the same contour (rough, then trim cuts).</summary>
    private static bool StartsPass(Move before, Move m) =>
        m.Compensation != CutterCompensation.Off && before.Compensation != m.Compensation;

    private static IEnumerable<List<Move>> WireContours(IReadOnlyList<Move> moves)
    {
        var current = new List<Move>();
        foreach (var m in moves)
        {
            bool cutting = !m.NotCutting && !m.IsRapid && PlanarLength(m) > 1e-9;
            if (cutting)
            {
                if (current.Count > 0 && StartsPass(current[^1], m) && current.Any(c => c.Compensation != CutterCompensation.Off))
                {
                    if (current.Count > 1)
                        yield return current;
                    current = new List<Move>();
                }
                current.Add(m);
            }
            else if (m.NotCutting || m.IsRapid)
            {
                if (current.Count > 1)
                    yield return current;
                current = new List<Move>();
            }
        }
        if (current.Count > 1)
            yield return current;
    }

    /// <summary>The first pair of moves of a contour that cross (not neighbours), on a fine polyline.</summary>
    private static (Move, Move)? FirstCrossing(List<Move> contour)
    {
        var segments = new List<(V2 A, V2 B, int Move)>();
        for (int i = 0; i < contour.Count; i++)
        {
            V2? previous = null;
            foreach (var p in ArcMath.Tessellate(contour[i], 0.01))
            {
                var point = new V2(p.X, p.Y);
                if (previous is V2 q)
                    segments.Add((q, point, i));
                previous = point;
            }
        }
        if (segments.Count < 4 || segments.Count > 200_000)
            return null;

        // A grid of buckets so only nearby segments are compared.
        double minX = segments.Min(s => Math.Min(s.A.X, s.B.X)), minY = segments.Min(s => Math.Min(s.A.Y, s.B.Y));
        double maxX = segments.Max(s => Math.Max(s.A.X, s.B.X)), maxY = segments.Max(s => Math.Max(s.A.Y, s.B.Y));
        double cell = Math.Max(Math.Max(maxX - minX, maxY - minY) / Math.Sqrt(segments.Count), 1e-3);
        var buckets = new Dictionary<(int, int), List<int>>();
        for (int k = 0; k < segments.Count; k++)
        {
            var (a, b, _) = segments[k];
            int x0 = (int)((Math.Min(a.X, b.X) - minX) / cell), x1 = (int)((Math.Max(a.X, b.X) - minX) / cell);
            int y0 = (int)((Math.Min(a.Y, b.Y) - minY) / cell), y1 = (int)((Math.Max(a.Y, b.Y) - minY) / cell);
            for (int x = x0; x <= x1; x++)
            {
                for (int y = y0; y <= y1; y++)
                {
                    if (!buckets.TryGetValue((x, y), out var list))
                        buckets[(x, y)] = list = new List<int>();
                    list.Add(k);
                }
            }
        }

        bool closed = Distance2D(contour[0].Start, contour[^1].End) < 1e-6;
        int last = segments.Count - 1;
        (int, int)? found = null;
        foreach (var list in buckets.Values)
        {
            for (int i = 0; i < list.Count; i++)
            {
                for (int j = i + 1; j < list.Count; j++)
                {
                    int s = Math.Min(list[i], list[j]), t = Math.Max(list[i], list[j]);
                    if (t - s <= 1 || (closed && s == 0 && t == last))
                        continue; // neighbours share an end point
                    if (!Cross(segments[s].A, segments[s].B, segments[t].A, segments[t].B))
                        continue;
                    if ((found is not (int fs, int ft) || t < ft || (t == ft && s < fs)) && GoesAcross(contour, segments[s].Move, segments[t].Move, Meeting(s, t)))
                        found = (s, t);
                }
            }
        }
        return found is (int u, int v) ? (contour[segments[u].Move], contour[segments[v].Move]) : null;

        Vec3 Meeting(int s, int t)
        {
            var ((a, b, _), (c, d, _)) = (segments[s], segments[t]);
            double denominator = (b.X - a.X) * (d.Y - c.Y) - (b.Y - a.Y) * (d.X - c.X);
            double along = ((c.X - a.X) * (d.Y - c.Y) - (c.Y - a.Y) * (d.X - c.X)) / denominator;
            return new Vec3(a.X + along * (b.X - a.X), a.Y + along * (b.Y - a.Y), 0);
        }
    }

    /// <summary>Two lines that stay within this of each other only touch, mm.</summary>
    private const double Touching = 0.01;

    /// <summary>How long a stretch on which one line goes over to the other side of another may be, mm. Where they run beside each other for longer, the contour is cut a little past its start.</summary>
    private const double Across = 0.15;

    /// <summary>
    /// Whether the later move of a contour really goes over the earlier one where their lines meet. A contour that is cut a little past its start
    /// runs on its first move for a while, a hair to one side or the other, and then leaves.
    /// </summary>
    private static bool GoesAcross(List<Move> contour, int earlier, int later, Vec3 meeting)
    {
        // Never so far along the contour that one line would be held against itself.
        double loop = 0;
        for (int k = earlier + 1; k < later; k++)
            loop += PlanarLength(contour[k]);
        loop += (1 - PlaceOn(contour[earlier], meeting)) * PlanarLength(contour[earlier]) + PlaceOn(contour[later], meeting) * PlanarLength(contour[later]);
        double most = Math.Min(20, loop / 3);
        if (Leaves(-1) is not var (wayBack, before, sideBefore) || Leaves(1) is not var (wayOn, after, sideAfter) || sideBefore == sideAfter)
            return false;
        return wayBack + wayOn <= Across || (before && after);

        // Along the later move from where they meet, and on: where it is off the earlier line, on which side, and whether both are still on the same two moves.
        (double Way, bool SameMoves, int Side)? Leaves(int direction)
        {
            int move = later;
            double at = PlaceOn(contour[later], meeting) * PlanarLength(contour[later]), way = 0;
            for (double step = Touching / 4; way < most; step *= 1.1)
            {
                way += step;
                at += direction * step;
                while (at < 0 || at > PlanarLength(contour[move]))
                {
                    at -= direction > 0 ? PlanarLength(contour[move]) : 0;
                    move += direction;
                    if (move <= earlier || move >= contour.Count)
                        return null; // it ends here
                    at += direction < 0 ? PlanarLength(contour[move]) : 0;
                }
                var point = PointOn(contour[move], at / PlanarLength(contour[move]));
                var (distance, side, nearest) = Beside(point, way);
                bool same = move == later && nearest == earlier;
                if (distance > Touching)
                    return (way, same, side);
                if (way > Across && !same)
                    return null; // the two run beside each other
            }
            return null;
        }

        // How far a point is from the earlier line, near the place where they meet, and on which side of it.
        (double Distance, int Side, int Move) Beside(Vec3 point, double way)
        {
            (double Distance, int Side, int Move) best = (double.MaxValue, 0, earlier);
            double reach = Math.Min(2 * way + 2 * Touching, most);
            double back = PlaceOn(contour[earlier], meeting) * PlanarLength(contour[earlier]), on = PlanarLength(contour[earlier]) - back;
            Look(earlier);
            for (int k = earlier - 1; k >= 0 && back < reach; back += PlanarLength(contour[k--]))
                Look(k);
            for (int k = earlier + 1; k < later && on < reach; on += PlanarLength(contour[k++]))
                Look(k);
            return best;

            void Look(int k)
            {
                double place = PlaceOn(contour[k], point);
                var nearest = PointOn(contour[k], place);
                double distance = Distance2D(nearest, point);
                if (distance > best.Distance + 1e-9)
                    return;
                var (x, y) = Heading(contour[k], place);
                // At a corner of the line both of its sides count.
                if (place >= 1 && k + 1 < later && Heading(contour[k + 1], 0) is var (nx, ny))
                    (x, y) = (x + nx, y + ny);
                else if (place <= 0 && k > 0 && Heading(contour[k - 1], 1) is var (px, py))
                    (x, y) = (x + px, y + py);
                best = (distance, Math.Sign(x * (point.Y - nearest.Y) - y * (point.X - nearest.X)), k);
            }
        }
    }

    private static Vec3 PointOn(Move m, double place) => m.IsArc ? ArcMath.PointAt(m, place) : Vec3.Lerp(m.Start, m.End, place);

    /// <summary>Where on a move (0 to 1) it is nearest to a point, in the plane.</summary>
    private static double PlaceOn(Move m, Vec3 p)
    {
        if (!m.IsArc)
        {
            double dx = m.End.X - m.Start.X, dy = m.End.Y - m.Start.Y, square = dx * dx + dy * dy;
            return square < 1e-18 ? 0 : Math.Clamp(((p.X - m.Start.X) * dx + (p.Y - m.Start.Y) * dy) / square, 0, 1);
        }
        double sweep = ArcMath.Sweep(m);
        double turned = Math.Atan2(p.Y - m.Center.Y, p.X - m.Center.X) - Math.Atan2(m.Start.Y - m.Center.Y, m.Start.X - m.Center.X);
        turned *= Math.Sign(sweep);
        turned -= 2 * Math.PI * Math.Floor(turned / (2 * Math.PI));
        double size = Math.Abs(sweep);
        return turned <= size ? turned / size : turned - size < 2 * Math.PI - turned ? 1 : 0;
    }

    /// <summary>The direction of a move at a place on it (0 to 1), in the plane.</summary>
    private static (double X, double Y) Heading(Move m, double place)
    {
        if (!m.IsArc)
        {
            double length = Math.Max(Distance2D(m.Start, m.End), 1e-12);
            return ((m.End.X - m.Start.X) / length, (m.End.Y - m.Start.Y) / length);
        }
        var at = ArcMath.PointAt(m, place);
        double x = at.X - m.Center.X, y = at.Y - m.Center.Y, radius = Math.Max(Math.Sqrt(x * x + y * y), 1e-12);
        int turn = ArcMath.Sweep(m) > 0 ? 1 : -1;
        return (-turn * y / radius, turn * x / radius);
    }

    /// <summary>Proper crossing of two segments (touching at an end does not count).</summary>
    private static bool Cross(V2 a, V2 b, V2 c, V2 d)
    {
        const double eps = 1e-9;
        static double Orient(V2 p, V2 q, V2 r) => (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);
        double d1 = Orient(c, d, a), d2 = Orient(c, d, b), d3 = Orient(a, b, c), d4 = Orient(a, b, d);
        return ((d1 > eps && d2 < -eps) || (d1 < -eps && d2 > eps)) && ((d3 > eps && d4 < -eps) || (d3 < -eps && d4 > eps));
    }

    /// <summary>Tools that cut without a definition are drawn with a guessed shape.</summary>
    private static void CheckTools(Toolpath toolpath, List<Diagnostic> findings)
    {
        if (toolpath.IsWireEdm)
            return;
        var seen = new HashSet<int>();
        foreach (var m in toolpath.ProgrammedMoves)
        {
            if (m.IsRapid || toolpath.Tools.ContainsKey(m.Tool) || !seen.Add(m.Tool))
                continue;
            var guess = toolpath.ToolFor(m);
            findings.Add(new Diagnostic(m.Line, DiagnosticSeverity.Warning, $"{(m.Tool == 0 ? (LocalText)"The program" : $"T{m.Tool}")} cuts without a definition (no tool comment or tool table entry): a Ø{guess.Diameter:0.###} flat end mill is assumed.", DiagnosticKind.Assumption));
        }
    }

    /// <summary>Units and G90 / G91 switched after the first move (G91 for a return home does not count).</summary>
    private static void CheckSwitches(IReadOnlyList<string> lines, Toolpath toolpath, Action<DiagnosticSeverity, List<int>, Func<int, string, LocalText>> report)
    {
        int firstMove = toolpath.ProgrammedMoves.Count > 0 ? toolpath.ProgrammedMoves.Min(m => m.Line) : int.MaxValue;
        var dialect = toolpath.Dialect;
        var (inch, metric) = dialect.UnitsG70G71 ? ("G70", "G71") : ("G20", "G21");
        var units = new List<int>();
        var incremental = new List<int>();
        string? unitCode = null;
        for (int i = 0; i < lines.Count; i++)
        {
            string code = StripComments(lines[i]);
            var codes = Code.Matches(code).Select(m => char.ToUpperInvariant(m.Groups[1].Value[0]) + m.Groups[2].Value).ToList();
            foreach (string g in codes)
            {
                if (g == inch || g == metric)
                {
                    if (unitCode is not null && unitCode != g && i > firstMove)
                        units.Add(i);
                    unitCode = g;
                }
            }
            bool home = codes.Any(g => g is "G28" or "G30" or "G53");
            if (i > firstMove && codes.Contains("G91") && !home && !toolpath.IsWireEdm)
                AddLine(incremental, i);
        }
        report(DiagnosticSeverity.Warning, units, (count, list) => $"The units change ({inch} / {metric}) after the program has started moving, {count} time(s), lines {list}.");
        report(DiagnosticSeverity.Info, incremental, (count, list) => $"Incremental moves (G91) after the start, {count} line(s): {list}. Check the G90 that follows.");
    }

    /// <summary>Code after the first M30 / M02 that no call (M97 / M98 / M99 P, G150 P, GOTO) or label reaches.</summary>
    private static void CheckAfterEnd(IReadOnlyList<string> lines, bool heidenhain, Action<DiagnosticSeverity, List<int>, Func<int, string, LocalText>> report)
    {
        int end = -1;
        for (int i = 0; i < lines.Count && end < 0; i++)
        {
            string code = StripComments(lines[i]);
            if (Code.Matches(code).Any(m => char.ToUpperInvariant(m.Groups[1].Value[0]) == 'M' && m.Groups[2].Value is "30" or "2"))
                end = i;
        }
        if (end < 0)
            return;

        var targets = new HashSet<string>();
        foreach (string line in lines)
        {
            foreach (Match m in Target.Matches(StripComments(line)))
                targets.Add((m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).TrimStart('0'));
        }

        var never = new List<int>();
        bool reachable = false;
        for (int i = end + 1; i < lines.Count; i++)
        {
            string code = StripComments(lines[i]).Trim();
            if (code.Length == 0 || code == "%")
                continue; // a bare % ends the file: neither code nor the start of another program
            if (ProgramStart.IsMatch(code) || Label.IsMatch(code))
            {
                reachable = true; // a program or a label of its own: called by name
                continue;
            }
            var n = Sequence.Match(code);
            if (n.Success && targets.Contains(n.Groups[1].Value.TrimStart('0')))
                reachable = true;
            if (!reachable && !OnlySequence(code))
                never.Add(i);
            if (LabelEnd.IsMatch(code)
                || Code.Matches(code).Any(m => char.ToUpperInvariant(m.Groups[1].Value[0]) == 'M' && (m.Groups[2].Value is "30" or "2" || !heidenhain && m.Groups[2].Value is ("99" or "17"))))
                reachable = false; // the called part ends here (M99 calls a cycle on Heidenhain)
        }
        report(DiagnosticSeverity.Warning, never, (count, list) => $"{count} line(s) after the end of the program are never run (no call reaches them), lines {list}.");
    }

    private static bool OnlySequence(string code) => Regex.IsMatch(code, @"^/?\s*N?\s*\d+\s*$", RegexOptions.IgnoreCase);

    private static string StripComments(string line)
    {
        line = Regex.Replace(line, @"\([^)]*\)?", " "); // parentheses first: a ';' inside them is text
        int semicolon = line.IndexOf(';');
        return semicolon >= 0 ? line[..semicolon] : line;
    }

    private readonly record struct V2(double X, double Y);

    private static double Distance2D(Vec3 a, Vec3 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static double PlanarLength(Move m) => m.IsArc ? m.Length : Distance2D(m.Start, m.End);
}
