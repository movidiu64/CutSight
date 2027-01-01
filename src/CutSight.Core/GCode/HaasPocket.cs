using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// Haas G150, general purpose pocket milling. The outline is a subprogram (P): the main loop runs it
/// like any other, and when it returns its moves are taken out and the pocket is made from them.
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>Outline moves a Haas reads in the subprogram.</summary>
    private const int MaxPocketOutlineMoves = 40;

    /// <summary>Moves one G150 may give; a step of a hair would fill the memory.</summary>
    private const int MaxPocketMoves = 200_000;

    /// <summary>A G150 whose outline is being read.</summary>
    private sealed class HaasPocket
    {
        public required int Line { get; init; }

        /// <summary>The start point at the R plane, in program coordinates.</summary>
        public required Vec3 Start { get; init; }
        public required double Bottom { get; init; }
        public required double DepthStep { get; init; }

        /// <summary>I or J: the distance between strokes.</summary>
        public required double Step { get; init; }

        /// <summary>I: the strokes step along X, so they run along Y.</summary>
        public required bool StepsAlongX { get; init; }

        /// <summary>K: left on the walls for a finishing pass at the final depth.</summary>
        public required double Finish { get; init; }
        public required double Feed { get; init; }

        /// <summary>Calls open while the outline runs; 0 until the subprogram is found.</summary>
        public int Depth { get; set; }
        public int FirstMove { get; set; }
    }

    /// <summary>The G150 block: to the start point and the R plane, then the subprogram is asked for.</summary>
    private void GeneralPocket(Dictionary<char, Word> words, int line, State s)
    {
        void Refuse(LocalText reason) => s.Error(line, $"G150 (general pocket) {reason}; the pocket is left out.");

        if (s.Pocket is not null)
        {
            Refuse("inside the outline of another G150");
            return;
        }
        if (s.Plane != Plane.XY)
        {
            Refuse("works in the G17 (XY) plane only");
            return;
        }
        if (!words.TryGetValue('P', out var program))
        {
            Refuse("needs P, the subprogram with the outline");
            return;
        }
        if (!words.TryGetValue('Z', out var zw))
        {
            Refuse("needs Z, the final depth");
            return;
        }
        double depthStep = words.TryGetValue('Q', out var qw) ? Length(qw, s) : 0;
        if (depthStep <= 0)
        {
            Refuse("needs Q, the depth of each pass, also for a single one");
            return;
        }
        double i = words.TryGetValue('I', out var iw) ? Length(iw, s) : 0;
        double j = words.TryGetValue('J', out var jw) ? Length(jw, s) : 0;
        if (i > 0 == j > 0)
        {
            Refuse(i > 0 ? "takes I or J, not both" : "needs I or J, the step between strokes");
            return;
        }

        if (s.FeedMode == InverseTimeFeed)
            s.Warning(line, "G150 with G93 (inverse time feed): the time of its moves is not known; F is read as mm/min.");
        s.EndCycle();
        var compensation = s.Compensation;
        s.Compensation = CutterCompensation.Off;
        if (words.ContainsKey('X') || words.ContainsKey('Y'))
        {
            var start = Target(words, s);
            AddLinear(MoveKind.Rapid, new Vec3(start.X, start.Y, s.Position.Z), line, s);
        }
        double above = s.Position.Z;
        if (words.TryGetValue('R', out var rw))
            above = s.Absolute ? Length(rw, s) : above + Length(rw, s);
        else
            s.Warning(line, "G150 without R: the control uses the last R it read; here the pocket starts at the Z the tool is at.");
        double bottom = s.Absolute ? Length(zw, s) : above + Length(zw, s);
        if (bottom >= above)
        {
            s.Compensation = compensation;
            Refuse("has its depth Z above the R plane");
            return;
        }
        AddLinear(MoveKind.Rapid, new Vec3(s.Position.X, s.Position.Y, above), line, s);
        s.Compensation = compensation;
        RequireFeed(line, s);

        s.Pocket = new HaasPocket
        {
            Line = line,
            Start = s.Position,
            Bottom = bottom,
            DepthStep = depthStep,
            Step = i > 0 ? i : j,
            StepsAlongX = i > 0,
            Finish = words.TryGetValue('K', out var kw) ? Math.Max(0, Length(kw, s)) : 0,
            Feed = s.MinuteFeed(line),
        };
        s.Call = ((int)Math.Round(program.Value), 1);
        s.CallLocal = true; // N first, then O (2025 manual p. 399–400)
    }

    /// <summary>The outline has been read: its moves are replaced by the ones that mill the pocket.</summary>
    private void MillPocket(State s)
    {
        var pocket = s.Pocket!;
        s.Pocket = null;
        if (s.Moves.Count > pocket.FirstMove)
            CutCorners(s, pocket.FirstMove); // ,C and ,R in the outline
        var read = s.Moves.Skip(pocket.FirstMove).ToList();
        var mode = read.Count > 0 ? s.Modes[pocket.FirstMove] : null;
        var shift = read.Count > 0 ? s.MoveShifts[pocket.FirstMove] : Vec3.Zero;
        RemoveMoves(pocket.FirstMove, s);

        void Refuse(LocalText reason)
        {
            s.Error(pocket.Line, $"G150: {reason} (pocket definition error); the pocket is left out.");
            s.Position = pocket.Start;
        }

        // Only the shape in the plane counts.
        var outline = read.Where(m => m.IsArc || PlanarDistance(m.Start, m.End) > 1e-9)
            .Select(m => m.IsRapid ? m with { Kind = MoveKind.Linear, Feed = pocket.Feed } : m).ToList();
        if (outline.Count < 3)
        {
            Refuse("the subprogram has no closed outline");
            return;
        }
        if (outline.Count > MaxPocketOutlineMoves)
            s.Warning(pocket.Line, $"G150: the outline has {outline.Count} moves; the control takes at most {MaxPocketOutlineMoves}.");
        if (outline[0].IsArc)
        {
            Refuse("the subprogram must begin with a straight move from the start point to the outline");
            return;
        }
        var start = s.Transform.Apply(pocket.Start);
        var entry = outline[0].End;
        if (PlanarDistance(outline[^1].End, entry) > 0.01)
        {
            Refuse(PlanarDistance(outline[^1].End, start) < 0.01 && PlanarDistance(outline[^1].Start, entry) < 0.01
                ? "the subprogram goes back to the start point after the outline is closed; leave that move out"
                : "the outline in the subprogram is not closed");
            return;
        }

        var compensation = outline[0].Compensation;
        double toolRadius = outline[0].CompensationRadius;
        if (compensation == CutterCompensation.Off)
            s.Warning(pocket.Line, "G150 without G41 / G42 and D: the tool centre runs on the outline, so the pocket is larger by the tool radius.");
        double scale = CornerScale(s); // G51 makes the pocket and its steps bigger, not the tool
        double finish = pocket.Finish * scale;
        double roughRadius = compensation == CutterCompensation.Off ? 0 : toolRadius + finish;
        // I steps along X, so the strokes run along Y.
        var strokes = s.Transform.ApplyLinear(pocket.StepsAlongX ? new Vec3(0, 1, 0) : new Vec3(1, 0, 0));
        var area = new PocketClearing(outline.Skip(1),
            compensation switch { CutterCompensation.Left => 1, CutterCompensation.Right => -1, _ => 0 }, strokes, _options.CancellationToken);
        if (area.TooComplex)
        {
            Refuse("the outline is too long");
            return;
        }
        if (!area.IsInside(start))
        {
            Refuse(area.IsOnWrongSide(start)
                ? compensation == CutterCompensation.Left
                    ? "with G41 the outline must go counter-clockwise, so that the tool is inside it"
                    : "with G42 the outline must go clockwise, so that the tool is inside it"
                : "the start point is not inside the outline");
            return;
        }
        double levels = Math.Ceiling((pocket.Start.Z - pocket.Bottom) / pocket.DepthStep - 1e-6);
        var path = area.Strokes(roughRadius, pocket.Step * scale, start);
        if (path is null || (path.Count + outline.Count + 6.0) * levels > MaxPocketMoves)
        {
            Refuse(path is null ? "the step I or J gives too many strokes" : "Q gives too many passes");
            return;
        }

        s.InfoOnce("haas-g150", pocket.Line,
            $"G150: each depth is cut along the outline first, then cleared with strokes along {(pocket.StepsAlongX ? "Y, I" : "X, J")} apart{(pocket.Finish > 0 ? (LocalText)"; K is left on the wall until the finishing pass at the final depth" : "")}. "
            + $"The way between the strokes is an assumption; the finished pocket is the same.");

        double Shown(double z) => s.Transform.Apply(new Vec3(pocket.Start.X, pocket.Start.Y, z)).Z;
        void Emit(Move m)
        {
            s.Moves.Add(m with { Index = s.Moves.Count });
            s.MoveShifts.Add(shift);
            s.Modes.Add(mode!);
        }
        var like = outline[0] with { Line = pocket.Line, Compensation = CutterCompensation.Off, CompensationRadius = 0, Center = Vec3.Zero };
        double top = Shown(pocket.Start.Z), z = top;
        var at = new Vec3(start.X, start.Y, top);
        void Go(MoveKind kind, double x, double y, double to)
        {
            var end = new Vec3(x, y, to);
            if (!end.ApproximatelyEquals(at))
                Emit(like with { Kind = kind, Start = at, End = end, Feed = kind == MoveKind.Rapid ? 0 : pocket.Feed });
            at = end;
        }
        void Lift(double x, double y)
        {
            Go(MoveKind.Rapid, at.X, at.Y, top);
            Go(MoveKind.Rapid, x, y, top);
            Go(MoveKind.Linear, x, y, z);
        }
        // With K on the wall the tool may not fit in a corner that it does fit in at the end: it is a sharp corner until then.
        var rough = finish > 0 && toolRadius > 0 ? SharpCorners(outline, toolRadius, roughRadius, compensation) : outline;
        void Outline(double radius, bool back)
        {
            foreach (var m in back ? rough : outline)
            {
                Emit(m with
                {
                    Start = new Vec3(m.Start.X, m.Start.Y, z),
                    End = new Vec3(m.End.X, m.End.Y, z),
                    Center = m.IsArc ? new Vec3(m.Center.X, m.Center.Y, z) : Vec3.Zero,
                    CompensationRadius = compensation == CutterCompensation.Off ? 0 : radius,
                });
            }
            at = new Vec3(outline[^1].End.X, outline[^1].End.Y, z);
            if (back)
                Go(MoveKind.Linear, start.X, start.Y, z);
        }

        bool finished = false;
        for (int level = 1; level <= levels; level++)
        {
            bool last = level >= levels;
            z = Shown(last ? pocket.Bottom : pocket.Start.Z - level * pocket.DepthStep);
            Go(MoveKind.Linear, start.X, start.Y, z);
            Outline(roughRadius, back: true);
            foreach (var (point, lift) in path)
            {
                if (lift)
                    Lift(point.X, point.Y);
                else
                    Go(MoveKind.Linear, point.X, point.Y, z);
            }
            if (path.Count > 0)
            {
                if (area.Link(at, start, roughRadius) is { } way)
                {
                    foreach (var point in way)
                        Go(MoveKind.Linear, point.X, point.Y, z);
                }
                else
                {
                    Lift(start.X, start.Y);
                }
            }
            if (last && finish > 0 && compensation != CutterCompensation.Off)
            {
                Outline(toolRadius, back: false);
                finished = true;
            }
        }
        // After a finishing pass the program goes on from the end of the outline, compensation still on:
        // its G40 move takes the tool off the wall. Without one the tool is back at the start point.
        s.Position = finished
            ? new Vec3(s.Position.X, s.Position.Y, pocket.Bottom)
            : pocket.Start with { Z = pocket.Bottom };
    }

    /// <summary>Inside corners that are round enough for the tool, but not with what it leaves on the wall, as two lines.</summary>
    private static List<Move> SharpCorners(List<Move> outline, double toolRadius, double roughRadius, CutterCompensation side)
    {
        var moves = new List<Move>();
        foreach (var m in outline)
        {
            var (from, to) = (m.Start - m.Center, m.End - m.Center);
            double radius = Math.Sqrt(from.X * from.X + from.Y * from.Y);
            bool isInside = m.Kind == (side == CutterCompensation.Left ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise);
            double turn = (from.X * to.Y - from.Y * to.X) * (side == CutterCompensation.Left ? 1 : -1) / (radius * radius);
            double along = 1 + (from.X * to.X + from.Y * to.Y) / (radius * radius);
            if (!m.IsArc || !isInside || radius < toolRadius - 1e-6 || radius >= roughRadius - 1e-9 || turn <= 1e-6 || along < 0.02)
            {
                moves.Add(m);
                continue;
            }
            // Where the tangents at the two ends of the arc meet.
            var corner = m.Center + (from + to) * (1 / along);
            var middle = new Vec3(corner.X, corner.Y, m.Start.Z);
            moves.Add(m with { Kind = MoveKind.Linear, End = middle, Center = Vec3.Zero });
            moves.Add(m with { Kind = MoveKind.Linear, Start = middle, Center = Vec3.Zero });
        }
        if (moves.Count == outline.Count)
            return outline;
        // The pieces go on along the lines beside them; the first move only leads to the outline.
        for (int i = moves.Count - 1; i > 1; i--)
        {
            var (a, b) = (moves[i - 1], moves[i]);
            var (u, v) = (a.End - a.Start, b.End - b.Start);
            double lengths = Math.Sqrt((u.X * u.X + u.Y * u.Y) * (v.X * v.X + v.Y * v.Y));
            if (a.IsArc || b.IsArc || Math.Abs(u.X * v.Y - u.Y * v.X) > 1e-3 * lengths || u.X * v.X + u.Y * v.Y <= 0)
                continue;
            moves[i - 1] = a with { End = b.End };
            moves.RemoveAt(i);
        }
        return moves;
    }

    /// <summary>The moves of an outline read from a subprogram (and its pauses) are not part of the program's path.</summary>
    private static void RemoveMoves(int first, State s)
    {
        int extra = s.Moves.Count - first;
        if (extra <= 0)
            return;
        s.Moves.RemoveRange(first, extra);
        s.MoveShifts.RemoveRange(first, extra);
        s.Modes.RemoveRange(first, extra);
        foreach (int index in s.Corners.Keys.Where(k => k >= first).ToList())
            s.Corners.Remove(index);
        foreach (int index in s.Dwells.Keys.Where(k => k > first).ToList())
            s.Dwells.Remove(index);
    }

    private static double PlanarDistance(Vec3 a, Vec3 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
