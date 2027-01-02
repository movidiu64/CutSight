using CutSight.Core.GCode;
using CutSight.Core.Geometry;

namespace CutSight.Core.Toolpaths;

/// <summary>
/// Where a tapered wire runs on the other face of the part. The wire passes through the
/// wire-centre path in the program plane (TP) and leans by the taper angle across the travel:
/// G51 to the left, G52 to the right, seen from above. On a face at TN that is an offset of the
/// path by (TN − TP)·tan A to the left for G51 (so to the right when TN is below TP). An arc grows or
/// shrinks with it (a cone), but a corner rounded with R on G01 keeps its radius (Sodick Mark 25, p. 5-5).
/// </summary>
public static class WireTaper
{
    /// <summary>An upright side between leaning ones is offset by this much, mm: nothing, but it has corners with them as any other side.</summary>
    private const double Upright = 1e-7;

    /// <param name="misfits">Gets a message for every place where the path does not fit on the other face: a corner that closes up there.</param>
    public static IReadOnlyList<Move>? OtherFace(IReadOnlyList<Move> wirePath, double tableToProgram, double tableToNext, List<Diagnostic>? misfits = null)
    {
        double height = tableToNext - tableToProgram;
        if (Math.Abs(height) < 1e-9 || !wirePath.Any(m => m.Taper != 0))
            return null;

        // The offset as a compensation (left = positive) on the wire-centre path, worked out by
        // the same code as G41 / G42.
        var all = new List<Move>(wirePath.Count);
        foreach (var m in wirePath)
        {
            double left = height * Math.Tan(m.Taper * Math.PI / 180);
            all.Add(m with
            {
                Index = all.Count,
                SourceIndex = -1,
                Source = MoveSource.Program,
                Compensation = Math.Abs(left) < 1e-9 ? CutterCompensation.Off : left > 0 ? CutterCompensation.Left : CutterCompensation.Right,
                CompensationRadius = Math.Abs(left),
            });
        }
        UprightSides(wirePath, all);

        // The wire's way round an outside corner, when the lean goes to the other side by more than its radius: nothing
        // is left of it there, and offset it would run backwards. The moves beside it meet where their offsets cross.
        var kept = Enumerable.Range(0, all.Count).Where(i => TurnsCorner(wirePath, all, i) || !ClosesUp(wirePath[i], height)).ToList();
        var leaning = kept.Count == all.Count ? all : kept.Select((i, k) => all[i] with { Index = k }).ToList();

        var found = new List<Diagnostic>();
        IReadOnlyList<Move>? offset = WithSameRadius(leaning, i => wirePath[kept[i]].Source == MoveSource.CornerArc, found);
        if (offset is null)
        {
            found.Clear();
            offset = CutterCompensator.Apply(WithLeanCorners(leaning), found);
        }
        misfits?.AddRange(found.Where(CutterCompensator.SaysNoFit));

        var result = new List<Move>(offset.Count);
        foreach (var m in offset)
        {
            result.Add(m with
            {
                Index = result.Count,
                SourceIndex = kept[m.ProgramIndex],
                Start = m.Start with { Z = tableToNext },
                End = m.End with { Z = tableToNext },
                Center = m.IsArc ? m.Center with { Z = tableToNext } : m.Center,
            });
        }
        return result;
    }

    /// <summary>
    /// The moves without a lean. The taper sets in on the straight move into the contour (as the wire offset does on its
    /// lead-in), so the lean starts on the approach. Inside the contour an upright side is a side as the others, with nothing to offset.
    /// The way back after G40 or G50 is none: there the wire comes upright again.
    /// </summary>
    private static void UprightSides(IReadOnlyList<Move> path, List<Move> leaning)
    {
        bool inContour = false;
        Move? last = null; // the last one that leans, in this contour
        int looked = 0;
        Move? next = null;
        for (int i = 0; i < path.Count; i++)
        {
            var m = path[i];
            if (m.NotCutting || m.IsRapid)
                (inContour, last) = (false, null);
            if (m.NotCutting)
                continue;
            if (leaning[i].Compensation != CutterCompensation.Off)
            {
                (inContour, last) = (true, leaning[i]);
                continue;
            }
            bool offset = m.Compensation != CutterCompensation.Off;
            if (inContour && !offset && !m.UprightSide)
            {
                (inContour, last) = (false, null); // the way back
                continue;
            }
            bool first = !inContour;
            inContour = !m.IsRapid && (offset || m.UprightSide);
            var following = Following(i);
            if (following is null && !(m.UprightSide && last is not null))
                continue;
            bool leansNext = following is not null && ReferenceEquals(following, leaning[i + 1]);
            if (m.IsArc && first)
                continue; // the lean cannot set in on an arc
            if (leansNext && last is null && (first || (!offset && StraightOn(m, path[i + 1]))))
                leaning[i] = leaning[i] with { Compensation = following!.Compensation, CompensationRadius = following.CompensationRadius };
            else if (inContour)
                leaning[i] = leaning[i] with { Compensation = (following ?? last)!.Compensation, CompensationRadius = Upright };
        }

        // The next one that leans, in the same contour. What was found holds for all the moves up to it.
        Move? Following(int from)
        {
            if (from >= looked)
                next = Look(from);
            return next;
        }

        Move? Look(int from)
        {
            looked = path.Count;
            for (int k = from + 1; k < path.Count && !path[k].NotCutting && !path[k].IsRapid; k++)
            {
                looked = k;
                if (path[k].Taper != 0)
                    return leaning[k];
                if (path[k].Compensation == CutterCompensation.Off && !path[k].UprightSide && path[from].Compensation != CutterCompensation.Off)
                    return null;
            }
            return null;
        }

        static bool StraightOn(Move a, Move b)
        {
            if (b.IsArc || !Direction(a, out double ux, out double uy) || !Direction(b, out double vx, out double vy))
                return false;
            return Math.Abs(ux * vy - uy * vx) < 0.05 && ux * vx + uy * vy > 0;
        }
    }

    /// <summary>How far a move is offset to the left.</summary>
    private static double LeftOf(Move m) => m.Compensation == CutterCompensation.Left ? m.CompensationRadius : m.Compensation == CutterCompensation.Right ? -m.CompensationRadius : 0;

    private static bool LeanDiffers(Move a, Move b) =>
        a.Compensation != CutterCompensation.Off && b.Compensation != CutterCompensation.Off && Math.Abs(LeftOf(a) - LeftOf(b)) > 1e-9;

    /// <summary>The corners where two sides lean differently are where the sides meet.</summary>
    private static List<Move> WithLeanCorners(List<Move> moves) =>
        [.. moves.Select((m, i) => i + 1 < moves.Count && LeanDiffers(m, moves[i + 1]) ? m with { Corner = CompensationCorner.Lean } : m)];

    /// <summary>The wire's way round a sharp corner of the part whose two sides lean differently: it keeps its radius and goes along with the corner.</summary>
    private static bool TurnsCorner(IReadOnlyList<Move> path, List<Move> leaning, int i) =>
        path[i].Source == MoveSource.CornerArc && i > 0 && i + 1 < leaning.Count && LeanDiffers(leaning[i - 1], leaning[i + 1])
        && RoundAt(leaning[i - 1], leaning[i], leaning[i + 1]) is not null;

    /// <summary>Whether a move goes round an outside corner that is a sharp inside one on the other face.</summary>
    private static bool ClosesUp(Move m, double height)
    {
        double left = height * Math.Tan(m.Taper * Math.PI / 180);
        return m.Source == MoveSource.CornerArc && m.Compensation != CutterCompensation.Off
            && (m.Compensation == CutterCompensation.Left ? -left : left) > m.CompensationRadius - 1e-9;
    }

    /// <summary>A round corner between two straight moves, in the list without the arcs.</summary>
    /// <param name="Before">Index of the move before the arc in that list; the move after it is the next one.</param>
    /// <param name="Shift">From the arc on the program plane to the one on the other face.</param>
    private readonly record struct Round(int Before, int Arc, Vec3 Shift);

    /// <summary>
    /// The offset path when some corners keep their radius: those are taken out first, so that the straight moves are
    /// offset from corner to corner, and put back where they touch both. Null when there are none, or one does not fit.
    /// </summary>
    /// <param name="isCorner">Whether a move is the wire's way round a sharp corner of the part.</param>
    private static List<Move>? WithSameRadius(List<Move> moves, Func<int, bool> isCorner, List<Diagnostic> found)
    {
        bool Keeps(int i) => i > 0 && i + 1 < moves.Count && (moves[i].SameRadius || (isCorner(i) && LeanDiffers(moves[i - 1], moves[i + 1])));
        if (!Enumerable.Range(0, moves.Count).Any(Keeps))
            return null;
        var sharp = new List<Move>(moves.Count);
        var original = new List<int>(moves.Count);
        var rounds = new List<Round>();
        Vec3? corner = null;
        for (int i = 0; i < moves.Count; i++)
        {
            var m = moves[i];
            if (corner is null && Keeps(i) && RoundAt(moves[i - 1], m, moves[i + 1]) is var (point, shift))
            {
                rounds.Add(new Round(sharp.Count - 1, i, shift));
                sharp[^1] = sharp[^1] with { End = point };
                corner = point;
                continue;
            }
            sharp.Add(m with { Index = sharp.Count, Start = corner ?? m.Start });
            original.Add(i);
            corner = null;
        }
        if (rounds.Count == 0)
            return null;

        var offset = CutterCompensator.Apply(WithLeanCorners(sharp), found);
        var result = new List<Move>(offset.Count + rounds.Count);
        int k = 0, next = 0;
        while (k < offset.Count)
        {
            var m = offset[k++];
            int source = m.ProgramIndex;
            if (next < rounds.Count && source == rounds[next].Before && !m.IsCorner)
            {
                var round = rounds[next++];
                while (k < offset.Count && offset[k].IsCorner)
                    k++; // what joined the two at the sharp corner
                if (k == offset.Count || offset[k].ProgramIndex != source + 1)
                    return null;
                var arc = moves[round.Arc];
                var (start, end) = (arc.Start + round.Shift, arc.End + round.Shift);
                if (!Forward(sharp[source], m.Start, start))
                    return null;
                result.Add(m with { End = start, SourceIndex = original[source] });
                result.Add(arc with { Start = start, End = end, Center = arc.Center + round.Shift, Source = MoveSource.Compensated, SourceIndex = round.Arc });
                // The move after it starts where the arc ends; it may lead into another round corner itself.
                var after = offset[k];
                if (!Forward(sharp[source + 1], end, after.End))
                    return null;
                offset = Replace(offset, k, after with { Start = end });
                continue;
            }
            result.Add(m with { SourceIndex = original[source] });
        }
        return next == rounds.Count ? result : null;
    }

    private static List<Move> Replace(IReadOnlyList<Move> moves, int index, Move move)
    {
        var list = moves as List<Move> ?? [.. moves];
        list[index] = move;
        return list;
    }

    /// <summary>Whether a straight move cut to these ends still runs its own way.</summary>
    private static bool Forward(Move move, Vec3 start, Vec3 end)
    {
        double dx = move.End.X - move.Start.X, dy = move.End.Y - move.Start.Y;
        return (end.X - start.X) * dx + (end.Y - start.Y) * dy > 0;
    }

    /// <summary>
    /// The sharp corner a rounding arc stands in, and how far the arc moves when both sides are offset; null when the
    /// arc is no such corner (it is not tangent to two straight moves).
    /// </summary>
    private static (Vec3 Point, Vec3 Shift)? RoundAt(Move before, Move arc, Move after)
    {
        if (!arc.IsArc || before.IsArc || after.IsArc || before.IsRapid || after.IsRapid
            || before.Compensation == CutterCompensation.Off || after.Compensation == CutterCompensation.Off)
            return null;
        if (!Direction(before, out double ux, out double uy) || !Direction(after, out double vx, out double vy))
            return null;
        double cross = ux * vy - uy * vx, dot = ux * vx + uy * vy;
        double radius = ArcMath.Radii(arc).Item1;
        double tolerance = 1e-4 + 1e-6 * radius;
        if (Math.Abs(cross) < 1e-6
            || Math.Abs((arc.Start.X - arc.Center.X) * ux + (arc.Start.Y - arc.Center.Y) * uy) > tolerance
            || Math.Abs((arc.End.X - arc.Center.X) * vx + (arc.End.Y - arc.Center.Y) * vy) > tolerance)
            return null;
        double toCorner = radius * Math.Abs(cross) / (1 + dot); // R·tan(turn / 2)
        // The shift s that moves each side by its own offset to the left: s·n = left for both left normals.
        double a = LeftOf(before), b = LeftOf(after);
        return (new Vec3(arc.Start.X + ux * toCorner, arc.Start.Y + uy * toCorner, arc.Start.Z),
            new Vec3((a * vx - b * ux) / cross, (a * vy - b * uy) / cross, 0));
    }

    private static bool Direction(Move m, out double x, out double y)
    {
        double dx = m.End.X - m.Start.X, dy = m.End.Y - m.Start.Y, length = Math.Sqrt(dx * dx + dy * dy);
        (x, y) = length > 1e-9 ? (dx / length, dy / length) : (0, 0);
        return length > 1e-9;
    }
}
