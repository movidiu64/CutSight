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
            if (!m.IsRapid && m.Length < options.ShortMove && m.Axes is not { Turns: true }) // the tool may turn about its tip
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
                    if (found is not (int fs, int ft) || t < ft || (t == ft && s < fs))
                        found = (s, t);
                }
            }
        }
        return found is (int u, int v) ? (contour[segments[u].Move], contour[segments[v].Move]) : null;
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
