using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>One part of a PATTERN DEF: its kind (POS, ROW, PAT, FRAME, CIRC, PITCHCIRC) and its values.</summary>
internal sealed record PatternPart(string Kind, IReadOnlyDictionary<string, QValue> Values, bool StepsX, bool StepsY)
{
    public double Get(string name, IReadOnlyDictionary<int, double> parameters, double missing = 0) =>
        Values.TryGetValue(name, out var value) ? value.In(parameters) : missing;
}

/// <summary>The points a cycle runs at with CYCL CALL PAT, from their line on: the parts of a PATTERN DEF, or a point table in mm.</summary>
internal sealed record PatternChoice(IReadOnlyList<PatternPart> Parts, PointTable? Table = null);

/// <summary>A point table (.PNT): the points to machine, in mm, and how many of its lines are hidden (FADE).</summary>
internal sealed record PointTable(string FileName, IReadOnlyList<Vec3> Points, int Hidden)
{
    private const int MaxPoints = 100_000;

    /// <summary>Reads "BEGIN NAME.PNT MM", the line with the columns (NR X Y Z …) and one line for each point, up to [END]; null when it is not a point table.</summary>
    public static PointTable? Read(string text, string fileName)
    {
        var lines = text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
        int head = Array.FindIndex(lines, l => l.TrimStart().StartsWith("NR", StringComparison.OrdinalIgnoreCase));
        if (head < 0)
            return null;
        bool isInch = lines.Take(head).Any(l => l.TrimStart().StartsWith("BEGIN", StringComparison.OrdinalIgnoreCase)
            && l.Contains("INCH", StringComparison.OrdinalIgnoreCase));
        double unit = isInch ? 25.4 : 1;
        var columns = Regex.Matches(lines[head], @"\S+").Select(m => (Name: m.Value.ToUpperInvariant(), m.Index)).ToList();
        if (!columns.Exists(c => c.Name is "X" or "Y"))
            return null;

        var points = new List<Vec3>();
        int hidden = 0;
        for (int i = head + 1; i < lines.Length && points.Count < MaxPoints; i++)
        {
            string line = lines[i];
            if (line.TrimStart().StartsWith("[END]", StringComparison.OrdinalIgnoreCase))
                break;
            if (line.Trim().Length == 0 || !char.IsAsciiDigit(line.TrimStart()[0]))
                continue;
            // A value for every column, or else each one stands under its column's name (some may be empty).
            var words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            string Cell(int column)
            {
                if (words.Length == columns.Count)
                    return words[column];
                int from = column == 0 ? 0 : columns[column].Index, to = column + 1 < columns.Count ? columns[column + 1].Index : line.Length;
                return from >= line.Length ? "" : line[from..Math.Min(Math.Max(to, from), line.Length)].Trim();
            }
            string Named(string name) => columns.FindIndex(c => c.Name == name) is >= 0 and int at ? Cell(at) : "";
            double Coordinate(string name) =>
                double.TryParse(Named(name).Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value * unit : 0;
            if (Named("FADE") is not ("" or "0" or "N" or "n" or "NO" or "no"))
                hidden++;
            else
                points.Add(new Vec3(Coordinate("X"), Coordinate("Y"), Coordinate("Z")));
        }
        return new PointTable(fileName, points, hidden);
    }
}

/// <summary>PATTERN DEF as written: POS1 (X+25 Y+33.5 Z+0) POS2 (…), ROW1 (X… Y… D… NUM… ROT… Z…) and the others.</summary>
internal static class PatternDefinition
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Part = new(@"\G\s*(?<kind>PITCHCIRC|CIRC|POS|ROW|PAT|FRAME)\s*\d*\s*\((?<values>[^()]*)\)", Options);
    private static readonly Regex Word = new(@"\G\s*(?<step>I?)(?<name>NUMX|NUMY|NUM|ROTX|ROTY|ROT|START|STEP|END|DX|DY|D|X|Y|Z)\s*(?<value>[+-]?\s*(?:Q\s*\d+|\d+\.?\d*|\.\d+))", Options);

    /// <param name="unread">What is not read, or null.</param>
    public static List<PatternPart> Read(string text, out string? unread)
    {
        var parts = new List<PatternPart>();
        unread = null;
        int at = 0;
        for (var m = Part.Match(text); m.Success; m = Part.Match(text, at))
        {
            at = m.Index + m.Length;
            string inside = m.Groups["values"].Value;
            var values = new Dictionary<string, QValue>();
            string steps = "";
            int end = 0;
            for (var w = Word.Match(inside); w.Success; w = Word.Match(inside, end))
            {
                end = w.Index + w.Length;
                string name = w.Groups["name"].Value.ToUpperInvariant();
                if (QValue.Read(Regex.Replace(w.Groups["value"].Value, @"\s+", "")) is { } value)
                    values[name] = value;
                if (w.Groups["step"].Length > 0)
                    steps += name;
            }
            if (inside[end..].Trim() is { Length: > 0 } left)
                unread = left;
            parts.Add(new PatternPart(m.Groups["kind"].Value.ToUpperInvariant(), values, steps.Contains('X'), steps.Contains('Y')));
        }
        if (text[at..].Trim() is { Length: > 0 } rest)
            unread = rest;
        return parts;
    }
}

/// <summary>
/// Heidenhain CYCL CALL PAT: the cycle defined last runs at every point of a PATTERN DEF or of a point table
/// (SEL PATTERN). Written after the TNC 640 Cycle Programming manual (3/2014, 2.3 and 2.4).
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>An SL cycle that runs at several points, one after the other.</summary>
    private sealed class PatternRun
    {
        public required IReadOnlyList<Vec3> Points { get; init; }
        public required int Cycle { get; init; }
        public required int Line { get; init; }

        /// <summary>The datum shift of the program, without the point's.</summary>
        public required Vec3 Shift { get; init; }

        public int Next { get; set; }
    }

    private static void ChoosePattern(PatternChoice choice, int line, State s)
    {
        if (choice.Table is { } table)
        {
            LocalText hidden = table.Hidden > 0 ? (LocalText)$"; {table.Hidden} hidden in the table (FADE) are left out" : "";
            s.InfoOnce($"hh-pnt-{table.FileName}", line, $"{table.Points.Count} points read from {table.FileName}{hidden}.");
            s.Pattern = table.Points;
        }
        else
        {
            s.Pattern = PatternPoints(choice.Parts, line, s);
        }
    }

    private static List<Vec3> PatternPoints(IReadOnlyList<PatternPart> parts, int line, State s)
    {
        var points = new List<Vec3>();
        double unit = s.Inch ? 25.4 : 1;
        double x = 0, y = 0;
        foreach (var part in parts)
        {
            double Value(string name, double missing = 0) => part.Get(name, s.Q, missing);
            double z = Value("Z"), startX = Value("X", x), startY = Value("Y", y);
            if (part.Kind == "POS")
            {
                // IX, IY: from the position before.
                (x, y) = (part.StepsX ? x + Value("X") : startX, part.StepsY ? y + Value("Y") : startY);
                points.Add(new Vec3(x, y, z) * unit);
                continue;
            }

            bool isGrid = part.Kind is "PAT" or "FRAME";
            double columns = Math.Round(Value(isGrid ? "NUMX" : "NUM")), rows = isGrid ? Math.Round(Value("NUMY")) : 1;
            if (!(columns >= 1 && rows >= 1 && columns * rows <= MaxPatternPoints))
            {
                s.Error(line, $"PATTERN DEF {part.Kind}: the number of positions must be from 1 to {MaxPatternPoints}; it is left out.");
                continue;
            }
            if (part.Kind is "CIRC" or "PITCHCIRC")
            {
                double step = part.Kind == "CIRC" ? 360 / columns
                    : part.Values.ContainsKey("STEP") || columns < 2 ? Value("STEP") : (Value("END") - Value("START")) / (columns - 1);
                for (int i = 0; i < columns; i++)
                {
                    double a = (Value("START") + i * step) * Math.PI / 180, r = Math.Abs(Value("D")) / 2;
                    points.Add(new Vec3(startX + r * Math.Cos(a), startY + r * Math.Sin(a), z) * unit);
                }
                continue;
            }

            // Each axis of a pattern may be turned further on its own (a sheared pattern).
            double alongX = (Value("ROT") + Value("ROTX")) * Math.PI / 180, alongY = (Value("ROT") + Value("ROTY")) * Math.PI / 180;
            double dx = Value(isGrid ? "DX" : "D"), dy = Value("DY");
            void Add(double column, double row) => points.Add(new Vec3(
                startX + column * dx * Math.Cos(alongX) - row * dy * Math.Sin(alongY),
                startY + column * dx * Math.Sin(alongX) + row * dy * Math.Cos(alongY), z) * unit);
            if (part.Kind == "FRAME" && columns > 1 && rows > 1)
            {
                for (int i = 0; i < columns; i++)
                    Add(i, 0);
                for (int j = 1; j < rows; j++)
                    Add(columns - 1, j);
                for (int i = (int)columns - 2; i >= 0; i--)
                    Add(i, rows - 1);
                for (int j = (int)rows - 2; j > 0; j--)
                    Add(0, j);
                continue;
            }
            for (int j = 0; j < rows; j++)
            {
                for (int i = 0; i < columns; i++)
                    Add(j % 2 == 0 ? i : columns - 1 - i, j);
            }
        }
        return points;
    }

    /// <summary>CYCL CALL PAT: the cycle at each point, with the tool between them at the height of the call or at the cycle's Q204, whichever is higher.</summary>
    private void HeidenhainAtPattern(bool rapid, int line, State s)
    {
        if (s.Pattern is not { Count: > 0 } points)
        {
            s.Error(line, "CYCL CALL PAT without points: there is no PATTERN DEF or SEL PATTERN before it, or it has no points; nothing is machined.");
            return;
        }
        if (s.HeidenhainCycle is not int cycle)
        {
            s.Error(line, "CYCL CALL PAT without a cycle defined before it; nothing is machined.");
            return;
        }
        if (s.Plane != Plane.XY)
        {
            s.Error(line, "CYCL CALL PAT works with the tool axis Z only; nothing is machined.");
            return;
        }
        if (cycle == ProgramCycle)
        {
            s.Warning(line, "A program as a cycle at the points of a pattern is not simulated: the call is left out.");
            return;
        }
        if (IsContourCycle(cycle))
        {
            s.PatternRun = new PatternRun { Points = points, Cycle = cycle, Line = line, Shift = s.LocalShift };
            NextPatternPoint(s, failed: false);
            return;
        }

        double call = s.Position.Z;
        var given = s.Q.TryGetValue(203, out double q) ? q : (double?)null;
        double surface = CycleLength(s, 203), second = Math.Max(Math.Abs(CycleLength(s, 200)), Math.Abs(CycleLength(s, 204)));
        int before = s.Moves.Count;
        var travel = rapid || s.Feed <= 0 ? MoveKind.Rapid : MoveKind.Linear;
        foreach (var point in points)
        {
            if (s.Moves.Count - before > MaxPatternMoves)
            {
                s.Error(line, $"CYCL CALL PAT: more than {MaxPatternMoves:N0} moves; the rest of the points are left out.");
                break;
            }
            double high = Math.Max(call, surface + point.Z + second);
            if (s.Position.Z < high - 1e-9)
                AddLinear(MoveKind.Rapid, s.Position with { Z = high }, line, s);
            AddLinear(travel, new Vec3(point.X, point.Y, s.Position.Z), line, s);
            // The point's Z is added to the surface of the cycle.
            s.Q[203] = (surface + point.Z) / (s.Inch ? 25.4 : 1);
            HeidenhainDrill(line, s);
        }
        if (given is double old)
            s.Q[203] = old;
        else
            s.Q.Remove(203);
    }

    /// <summary>The SL cycle at the next point of the pattern, which shifts the datum there. False when there is none left (or no pattern).</summary>
    /// <param name="failed">The contour cannot be machined: no more points.</param>
    private static bool NextPatternPoint(State s, bool failed)
    {
        if (s.PatternRun is not { } run)
            return false;
        if (!failed && run.Next < run.Points.Count)
        {
            s.ShiftDatum(run.Shift + s.Transform.ApplyLinear(run.Points[run.Next++]));
            StartContourCycle(run.Cycle, run.Line, s);
            if (s.ContourCycle is not null)
                return true;
        }
        s.ShiftDatum(run.Shift);
        s.PatternRun = null;
        return false;
    }
}
