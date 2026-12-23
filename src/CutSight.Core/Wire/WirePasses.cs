using System.Globalization;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Wire;

public enum WirePassKind
{
    /// <summary>The first cut round the contour.</summary>
    Rough,

    /// <summary>A trim cut over a contour that is cut already.</summary>
    Finish,

    /// <summary>A short piece of the contour on its own: the tab that held the part.</summary>
    Tab,
}

/// <summary>One time the wire goes along a contour.</summary>
/// <param name="Number">1, 2, 3… among the rough and finishing passes of the contour, or among its tabs.</param>
/// <param name="Register">H (Sodick) or D register.</param>
/// <param name="Offset">Value of the register in mm; null when the program does not give it.</param>
/// <param name="Condition">Cutting condition (C002, S2), when the program names one.</param>
/// <param name="Reversed">Cut the other way round than the first pass.</param>
/// <param name="FirstMove">Index in <see cref="Toolpath.ProgrammedMoves"/>.</param>
/// <param name="Takes">Taken off the wall since the pass before, mm; null for the first one, a tab or an unknown offset.</param>
/// <param name="Leaves">Left on the wall for the passes after it, mm: 0 for the last one.</param>
public sealed record WirePass(WirePassKind Kind, int Number, int Register, double? Offset, string? Condition, bool Reversed,
    int FirstMove, int LastMove, int FirstLine, int LastLine, double Length, double? Takes = null, double? Leaves = null)
{
    /// <summary>The pass with its way in from the start hole and back (<see cref="Toolpath.ProgrammedMoves"/> indexes).</summary>
    public (int First, int Last) Span { get; init; } = (FirstMove, LastMove);
}

/// <summary>A contour of the part with the passes that cut it, in the order of the program.</summary>
/// <param name="Length">Once round it, or along it when it is open, mm.</param>
public sealed record WireShape(int Number, bool Closed, double Length, IReadOnlyList<WirePass> Passes, IReadOnlyList<Diagnostic> Notes)
{
    /// <summary>Rough and finishing passes, without the tabs.</summary>
    public int Rounds => Passes.Count(p => p.Kind != WirePassKind.Tab);
}

/// <summary>
/// Finds the passes of a wire program: which stretches run along the same contour, whatever their order (each
/// contour with all its passes, or all the contours roughed first), their direction and whether the wire is
/// threaded again between them. The contour is the programmed one, which is the same for all the passes; the
/// H / D register makes the difference.
/// </summary>
public static class WirePasses
{
    /// <summary>How far apart two runs over the same contour may be programmed, mm (rounding of the CAM system).</summary>
    private const double Same = 0.02;

    /// <summary>A run shorter than this share of the contour is a tab, or the way in and out.</summary>
    private const double Short = 0.35;

    private const int Samples = 64;
    private const int MostMoves = 250;

    private sealed class Run(Toolpath toolpath, int first, int last)
    {
        public int First => first;
        public int Last => last;
        public IReadOnlyList<Move> Moves { get; } = [.. toolpath.ProgrammedMoves.Skip(first).Take(last - first + 1)];
        public double Length => _length ??= Moves.Sum(m => m.Length);
        private double? _length;
        public Vec3 Start => Moves[0].Start;
        public Vec3 End => Moves[^1].End;
        public bool Closed => Loop > 0;
        public CutterCompensation Side => Moves[0].Compensation;
        public int Register => RegisterOf(toolpath, Moves[0]);

        /// <summary>The length once round a closed contour, without the way in and out under the same register; 0 for an open one.</summary>
        public double Loop => _loop ??= Round();
        private double? _loop;

        /// <summary>The moves once round the contour; empty for an open one.</summary>
        public IReadOnlyList<Move> Ring => Closed ? [.. Moves.Skip(_ringFrom).Take(_ringTo - _ringFrom + 1)] : [];
        private int _ringFrom, _ringTo;

        private double Round()
        {
            double before = 0;
            for (int i = 0; i < Moves.Count && before <= Short * Length; before += Moves[i++].Length)
            {
                double after = 0;
                for (int j = Moves.Count - 1; j >= i && before + after <= Short * Length; after += Moves[j--].Length)
                {
                    if (Distance(Moves[i].Start, Moves[j].End) < 1e-3)
                    {
                        (_ringFrom, _ringTo) = (i, j);
                        return Length - before - after;
                    }
                    if (Moves.Count - j > 6)
                        break;
                }
                if (i > 6)
                    break;
            }
            return 0;
        }
        public bool Tab { get; set; }
        public double Direction { get; set; } = 1; // +1 the way of the first pass, -1 against it
    }

    private sealed class Shape(Run first)
    {
        public List<Run> Runs { get; } = [first];
        public List<Move> Path { get; } = [.. first.Moves];
        public double Length { get; set; } = first.Length;
        public (double X0, double Y0, double X1, double Y1) Box { get; set; } = BoxOf(first.Moves);
    }

    public static IReadOnlyList<WireShape> Find(Toolpath toolpath)
    {
        if (!toolpath.IsWireEdm)
            return [];
        var shapes = new List<Shape>();
        foreach (var run in Runs(toolpath))
        {
            // Along a contour that is there already, for the most part; otherwise a contour of its own.
            Shape? shape = null;
            double best = 0.5, direction = 1;
            var box = BoxOf(run.Moves);
            foreach (var s in shapes)
            {
                if (box.X0 > s.Box.X1 + Same || box.X1 < s.Box.X0 - Same || box.Y0 > s.Box.Y1 + Same || box.Y1 < s.Box.Y0 - Same)
                    continue;
                var (share, way) = Along(run, s.Path);
                if (share > best)
                    (shape, best, direction) = (s, share, way);
            }
            if (shape is null)
            {
                // The piece between the ends of an open contour: the tab, cut on its own.
                shape = shapes.LastOrDefault(s => run.Length < Short * s.Length && !run.Closed && !s.Runs[0].Closed
                    && Joins(run, s.Path));
                best = 0;
            }
            if (shape is null)
            {
                shapes.Add(new Shape(run));
                continue;
            }
            run.Direction = direction;
            run.Tab = run.Length < Short * shape.Length;
            shape.Runs.Add(run);
            if (best < 0.98)
            {
                shape.Path.AddRange(run.Moves);
                shape.Box = BoxOf(shape.Path);
            }
            shape.Length = Math.Max(shape.Length, run.Length);
        }
        shapes.RemoveAll(s => IsWayIn(s, shapes));
        int most = shapes.Count == 0 ? 0 : shapes.Max(s => s.Runs.Count(r => !r.Tab));
        var spans = Spans(toolpath, [.. shapes.SelectMany(s => s.Runs).OrderBy(r => r.First)]);
        return [.. shapes.Select((s, i) => Describe(toolpath, s, i + 1, most, spans))];
    }

    /// <summary>What is cut between two passes belongs to them: the way back (without compensation) to the one before, the rest to the next.</summary>
    private static Dictionary<int, (int First, int Last)> Spans(Toolpath toolpath, List<Run> runs)
    {
        var moves = toolpath.ProgrammedMoves;
        var spans = new Dictionary<int, (int, int)>();
        int taken = -1;
        for (int i = 0; i < runs.Count; i++)
        {
            int next = i + 1 < runs.Count ? runs[i + 1].First : moves.Count;
            int first = runs[i].First, last = runs[i].Last;
            while (first - 1 > taken && Cuts(moves[first - 1]))
                first--;
            while (last + 1 < next && Cuts(moves[last + 1]) && moves[last + 1].Compensation == CutterCompensation.Off)
                last++;
            spans[runs[i].First] = (first, last);
            taken = last;
        }
        return spans;
    }

    private static bool Cuts(Move m) => !m.NotCutting && !m.IsRapid && m.Length > 1e-9;

    /// <summary>
    /// The stretches cut without a break under one register, on one side. A program without any compensation
    /// has the offset in its points: each stretch cut with the wire threaded is taken whole.
    /// </summary>
    private static IEnumerable<Run> Runs(Toolpath toolpath)
    {
        var moves = toolpath.ProgrammedMoves;
        bool compensated = moves.Any(m => Cuts(m) && m.Compensation != CutterCompensation.Off);
        int first = -1;
        for (int i = 0; i <= moves.Count; i++)
        {
            bool goesOn = i < moves.Count && Cuts(moves[i]) && (!compensated || moves[i].Compensation != CutterCompensation.Off);
            if (first >= 0 && (!goesOn || moves[i].Compensation != moves[first].Compensation || RegisterOf(toolpath, moves[i]) != RegisterOf(toolpath, moves[first])))
            {
                yield return new Run(toolpath, first, i - 1);
                first = -1;
            }
            if (goesOn && first < 0)
                first = i;
        }
    }

    /// <summary>The run leaves from a path and comes back to it, the way in and out under the same register aside.</summary>
    private static bool Joins(Run run, List<Move> path)
    {
        int from = run.Moves.Take(6).ToList().FindIndex(m => Nearest(path, m.Start).Distance < Same);
        return from >= 0 && run.Moves.Skip(from).TakeLast(6).Any(m => Nearest(path, m.End).Distance < Same);
    }

    /// <summary>A short run of its own that goes straight on into another contour, or comes from it: from the start hole to the contour and back.</summary>
    private static bool IsWayIn(Shape shape, List<Shape> all)
    {
        if (shape.Runs.Any(r => r.Closed))
            return false;
        return shape.Runs.All(r => all.Any(o => o != shape && r.Length < Short * o.Length
            && o.Runs.Any(n => n.First == r.Last + 1 || n.Last == r.First - 1)));
    }

    private static WireShape Describe(Toolpath toolpath, Shape shape, int number, int most,
        Dictionary<int, (int First, int Last)> spans)
    {
        var passes = new List<WirePass>();
        var notes = new List<Diagnostic>();
        var rounds = shape.Runs.Where(r => !r.Tab).ToList();
        double? last = OffsetOf(toolpath, rounds[^1]);
        Run? before = null;
        int tabs = 0;
        var c = CultureInfo.InvariantCulture;
        string unit = toolpath.InchUnits ? "in" : "mm";
        double scale = toolpath.InchUnits ? 1 / 25.4 : 1;

        void Note(DiagnosticSeverity severity, Run run, LocalText text) =>
            notes.Add(new Diagnostic(run.Moves[0].Line, severity, text, DiagnosticKind.Check));

        foreach (var run in shape.Runs)
        {
            double? offset = OffsetOf(toolpath, run);
            string? condition = Condition(toolpath, run);
            int lastLine = run.Moves.Max(m => m.Line);
            string name = toolpath.WireRegister(run.Register);
            if (run.Tab)
            {
                passes.Add(new WirePass(WirePassKind.Tab, ++tabs, run.Register, offset, condition, run.Direction < 0,
                    run.First, run.Last, run.Moves[0].Line, lastLine, run.Length) { Span = spans[run.First] });
                continue;
            }
            int round = before is null ? 1 : rounds.IndexOf(run) + 1;
            double? takes = before is not null && OffsetOf(toolpath, before) is double previous && offset is double now ? previous - now : null;
            passes.Add(new WirePass(before is null ? WirePassKind.Rough : WirePassKind.Finish, round, run.Register, offset, condition,
                run.Direction < 0, run.First, run.Last, run.Moves[0].Line, lastLine, run.Length, takes, offset - last) { Span = spans[run.First] });

            if (before is not null)
            {
                // Left of the travel is the other side of the wall once the travel turns round.
                if (Side(run, offset) is int side && Side(rounds[0], OffsetOf(toolpath, rounds[0])) is int first && side != first)
                    Note(DiagnosticSeverity.Warning, run, $"Contour {number}, pass {round}: the wire is on the other side of the contour than on pass 1 ({(run.Side == CutterCompensation.Left ? "G41" : "G42")} going {(run.Direction < 0 ? (LocalText)"the other way" : "the same way")}).");
                else if (takes is < -1e-6)
                    Note(DiagnosticSeverity.Warning, run, $"Contour {number}, pass {round}: its offset {name} is {-takes.Value * scale:0.####} {unit} larger than the one before ({toolpath.WireRegister(before.Register)}), so it does not reach the wall.");
                if (condition is not null && condition == Condition(toolpath, rounds[0]) && run.Register != rounds[0].Register)
                    Note(DiagnosticSeverity.Info, run, $"Contour {number}, pass {round} finishes with the condition of the first pass ({condition}).");
            }
            before = run;
        }
        CheckStartHole();
        if (rounds.Count < most)
            Note(DiagnosticSeverity.Info, shape.Runs[0], $"Contour {number} has {rounds.Count} {rounds.Count:pass|passes}; another one in the program has {most}.");

        // The wire starts in the waste, on the side its centre runs on, with room for the hole.
        void CheckStartHole()
        {
            var run = rounds[0];
            bool closed = run.Closed;
            var ring = closed ? run.Ring : run.Moves;
            // An open one with a gap for the tab counts as closed by it.
            if (Side(run, OffsetOf(toolpath, run)) is not int side || (!closed && Distance(run.Start, run.End) > Short * run.Length))
                return;
            var hole = toolpath.ProgrammedMoves[spans[run.First].First].Start;
            double distance = Nearest([.. ring], hole).Distance;
            if (distance < 1e-3 && !closed)
                return; // the way in is under the register of the contour
            var points = ring.SelectMany(m => m.IsArc ? ArcMath.Tessellate(m, 0.01).Skip(1) : [m.End]).ToList();
            LocalText at = $"start hole X{hole.X * scale:0.###} Y{hole.Y * scale:0.###}";
            if (distance > 1e-3 && Inside(points, hole) != side * Area(points) > 0)
                Note(DiagnosticSeverity.Warning, run, $"Contour {number}: the {at} is on the side of the part, so the way in cuts through it. Check G41 / G42 or the hole.");
            else if (distance < NearHole)
                Note(DiagnosticSeverity.Info, run, distance < 1e-3
                    ? (LocalText)$"Contour {number}: the {at} is on the contour itself."
                    : $"Contour {number}: the {at} is {distance * scale:0.###} {unit} from the contour; a hole over Ø{2 * distance * scale:0.##} reaches into the part.");
        }
        return new WireShape(number, shape.Runs.Any(r => r.Closed), shape.Runs.Max(r => r.Closed ? r.Loop : 0) is > 0 and var loop ? loop : shape.Length, passes, notes);
    }

    /// <summary>A start hole nearer than this to the contour is named, mm.</summary>
    private const double NearHole = 1;

    /// <summary>Inside a closed line of points (X / Y).</summary>
    private static bool Inside(List<Vec3> ring, Vec3 p)
    {
        bool inside = false;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
        {
            var (a, b) = (ring[i], ring[j]);
            if (a.Y > p.Y != b.Y > p.Y && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X)
                inside = !inside;
        }
        return inside;
    }

    private static double Area(List<Vec3> ring)
    {
        double twice = 0;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            twice += ring[j].X * ring[i].Y - ring[i].X * ring[j].Y;
        return twice / 2;
    }

    private static int RegisterOf(Toolpath toolpath, Move move) => toolpath.ModeOf(move)?.Offset ?? move.Tool;

    private static double? OffsetOf(Toolpath toolpath, Run run) =>
        run.Side != CutterCompensation.Off && toolpath.Wire is { } wire && wire.Offsets.TryGetValue(run.Register, out var offset) ? offset.Value : null;

    private static string? Condition(Toolpath toolpath, Run run) => toolpath.ModeOf(run.Moves[run.Moves.Count / 2])?.Condition;

    /// <summary>+1 / -1: the side of the wall the wire is on, seen along the first pass; null without compensation.</summary>
    private static int? Side(Run run, double? offset) => run.Side == CutterCompensation.Off || offset is 0 ? null
        : (run.Side == CutterCompensation.Left ? 1 : -1) * (run.Direction < 0 ? -1 : 1) * (offset < 0 ? -1 : 1);

    /// <summary>The share of the run that lies on a path, and which way it goes along it (+1 / -1).</summary>
    private static (double Share, double Way) Along(Run run, List<Move> path)
    {
        double on = 0, way = 0, length = 0;
        int step = (run.Moves.Count + MostMoves - 1) / MostMoves; // a contour of very many short moves is tried in places
        for (int k = 0; k < run.Moves.Count; k += step)
        {
            var move = run.Moves[k];
            length += move.Length;
            int n = Math.Clamp((int)Math.Ceiling(Samples * move.Length / Math.Max(run.Length, 1e-9)), 1, Samples);
            for (int i = 0; i < n; i++)
            {
                double t = (i + 0.5) / n;
                var p = ToolpathTimeline.PointAt(move, t);
                var (distance, x, y) = Nearest(path, p);
                if (distance > Same)
                    continue;
                on += move.Length / n;
                var (dx, dy) = Direction(move, p);
                way += (dx * x + dy * y) * move.Length / n;
            }
        }
        return (length > 0 ? on / length : 0, way < 0 ? -1 : 1);
    }

    /// <summary>The distance from a point to a path in X / Y, and the path's direction there.</summary>
    private static (double Distance, double X, double Y) Nearest(List<Move> path, Vec3 p)
    {
        double best = double.MaxValue;
        Move? at = null;
        foreach (var m in path)
        {
            double d = DistanceTo(m, p);
            if (d < best)
                (best, at) = (d, m);
        }
        if (at is null)
            return (best, 0, 0);
        var (x, y) = Direction(at, p);
        return (best, x, y);
    }

    private static double DistanceTo(Move m, Vec3 p)
    {
        if (!m.IsArc)
        {
            double dx = m.End.X - m.Start.X, dy = m.End.Y - m.Start.Y, l = dx * dx + dy * dy;
            double t = l < 1e-18 ? 0 : Math.Clamp(((p.X - m.Start.X) * dx + (p.Y - m.Start.Y) * dy) / l, 0, 1);
            return Distance(new Vec3(m.Start.X + t * dx, m.Start.Y + t * dy, 0), p);
        }
        double sweep = ArcMath.Sweep(m);
        double turn = Math.Atan2(p.Y - m.Center.Y, p.X - m.Center.X) - Math.Atan2(m.Start.Y - m.Center.Y, m.Start.X - m.Center.X);
        turn %= 2 * Math.PI;
        if (sweep > 0 && turn < 0) turn += 2 * Math.PI;
        if (sweep < 0 && turn > 0) turn -= 2 * Math.PI;
        return Math.Abs(turn) <= Math.Abs(sweep) ? Math.Abs(Distance(m.Center, p) - Distance(m.Center, m.Start))
            : Math.Min(Distance(m.Start, p), Distance(m.End, p));
    }

    private static (double X, double Y) Direction(Move m, Vec3 p)
    {
        double x = m.End.X - m.Start.X, y = m.End.Y - m.Start.Y;
        if (m.IsArc)
        {
            double turn = ArcMath.Sweep(m) < 0 ? -1 : 1;
            (x, y) = (-(p.Y - m.Center.Y) * turn, (p.X - m.Center.X) * turn);
        }
        double l = Math.Sqrt(x * x + y * y);
        return l < 1e-12 ? (0, 0) : (x / l, y / l);
    }

    private static (double X0, double Y0, double X1, double Y1) BoxOf(IReadOnlyList<Move> moves)
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        foreach (var m in moves)
        {
            foreach (var p in m.IsArc ? (IEnumerable<Vec3>)ArcMath.Tessellate(m, 0.05) : [m.Start, m.End])
                (x0, y0, x1, y1) = (Math.Min(x0, p.X), Math.Min(y0, p.Y), Math.Max(x1, p.X), Math.Max(y1, p.Y));
        }
        return (x0 - 0.05, y0 - 0.05, x1 + 0.05, y1 + 0.05);
    }

    private static double Distance(Vec3 a, Vec3 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
