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
    public static IReadOnlyList<Move>? OtherFace(IReadOnlyList<Move> wirePath, double tableToProgram, double tableToNext)
    {
        double height = tableToNext - tableToProgram;
        if (Math.Abs(height) < 1e-9 || !wirePath.Any(m => m.Taper != 0))
            return null;
        // The wire's way round an outside corner, when the lean goes to the other side by more than its radius: nothing
        // is left of it there, and offset it would run backwards. The moves beside it meet where their offsets cross.
        var kept = Enumerable.Range(0, wirePath.Count).Where(i => !ClosesUp(wirePath[i], height)).ToList();
        var all = wirePath;
        if (kept.Count < all.Count)
            wirePath = kept.ConvertAll(i => all[i]);

        // The offset as a compensation (left = positive) on the wire-centre path, worked out by
        // the same code as G41 / G42; its own diagnostics are not the program's.
        var leaning = new List<Move>(wirePath.Count);
        foreach (var m in wirePath)
        {
            double left = height * Math.Tan(m.Taper * Math.PI / 180);
            leaning.Add(m with
            {
                Index = leaning.Count,
                SourceIndex = -1,
                Source = MoveSource.Program,
                Compensation = Math.Abs(left) < 1e-9 ? CutterCompensation.Off : left > 0 ? CutterCompensation.Left : CutterCompensation.Right,
                CompensationRadius = Math.Abs(left),
            });
        }
        // The taper sets in on the straight move before the first tapered one (as the wire
        // offset does on its lead-in), so the lean starts on the approach. The way back of the pass before is none:
        // there the wire comes upright again.
        for (int i = 0; i + 1 < leaning.Count; i++)
        {
            var next = leaning[i + 1];
            if (leaning[i].Compensation == CutterCompensation.Off && !leaning[i].IsArc && !leaning[i].NotCutting
                && next.Compensation != CutterCompensation.Off
                && !(i > 0 && wirePath[i - 1].Taper != 0 && wirePath[i - 1].Compensation != CutterCompensation.Off && wirePath[i].Compensation == CutterCompensation.Off))
                leaning[i] = leaning[i] with { Compensation = next.Compensation, CompensationRadius = next.CompensationRadius };
        }
        var offset = WithSameRadius(leaning) ?? CutterCompensator.Apply(leaning, new List<Diagnostic>());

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
    private static List<Move>? WithSameRadius(List<Move> moves)
    {
        if (!moves.Any(m => m.SameRadius))
            return null;
        var sharp = new List<Move>(moves.Count);
        var original = new List<int>(moves.Count);
        var rounds = new List<Round>();
        Vec3? corner = null;
        for (int i = 0; i < moves.Count; i++)
        {
            var m = moves[i];
            if (corner is null && i > 0 && i + 1 < moves.Count && RoundAt(moves[i - 1], m, moves[i + 1]) is var (point, shift))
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

        var offset = CutterCompensator.Apply(sharp, new List<Diagnostic>());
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
    /// arc is no such corner (it is not tangent to two straight moves, or the two lean differently).
    /// </summary>
    private static (Vec3 Point, Vec3 Shift)? RoundAt(Move before, Move arc, Move after)
    {
        if (!arc.SameRadius || !arc.IsArc || before.IsArc || after.IsArc || before.IsRapid || after.IsRapid
            || arc.Compensation == CutterCompensation.Off || before.Compensation != arc.Compensation || after.Compensation != arc.Compensation
            || Math.Abs(before.CompensationRadius - arc.CompensationRadius) > 1e-9 || Math.Abs(after.CompensationRadius - arc.CompensationRadius) > 1e-9)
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
        double left = arc.Compensation == CutterCompensation.Left ? arc.CompensationRadius : -arc.CompensationRadius;
        // The shift s that moves both sides by "left": s·n = left for both left normals.
        double k = left / (1 + dot);
        return (new Vec3(arc.Start.X + ux * toCorner, arc.Start.Y + uy * toCorner, arc.Start.Z),
            new Vec3(-(uy + vy) * k, (ux + vx) * k, 0));
    }

    private static bool Direction(Move m, out double x, out double y)
    {
        double dx = m.End.X - m.Start.X, dy = m.End.Y - m.Start.Y, length = Math.Sqrt(dx * dx + dy * dy);
        (x, y) = length > 1e-9 ? (dx / length, dy / length) : (0, 0);
        return length > 1e-9;
    }
}
