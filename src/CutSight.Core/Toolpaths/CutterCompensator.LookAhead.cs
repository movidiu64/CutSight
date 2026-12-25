using CutSight.Core.GCode;
using CutSight.Core.Geometry;

namespace CutSight.Core.Toolpaths;

/// <summary>
/// Heidenhain M120 LA: the parts of a contour that the tool does not fit into are left out instead of an error (TNC 640 ISO 9/2016, p. 401).
/// The offsets of all moves and the arcs round outside corners are cut where they cross; what comes nearer than the radius to a contour
/// move at most LA blocks away is left out, and what is left has to join up from the first move to the last.
/// </summary>
internal static partial class CutterCompensator
{
    /// <summary>Nearer to the contour than the radius by no more than this (mm) is rounding of the program.</summary>
    private const double GougeTolerance = 0.003;

    /// <summary>A piece of the offset path: of contour move <paramref name="Of"/>, or the arc round the corner at its end.</summary>
    private sealed record OffsetPiece(int Of, bool Corner, Move Path)
    {
        /// <summary>Where the piece begins and ends on the whole offset, 0 to 1.</summary>
        public double From { get; init; }
        public double To { get; init; } = 1;
    }

    /// <summary>
    /// The contour that begins with the start-up move <paramref name="first"/>, or null when it is not one for looking ahead, or cannot be
    /// joined up; then it is compensated corner by corner, with its errors.
    /// </summary>
    private static (List<Move> Path, int Last)? LookAhead(IReadOnlyList<Move> moves, int first, Vec3 center, List<Diagnostic> diagnostics)
    {
        var entry = moves[first];
        if (entry.IsArc || PlanarLength(entry) < Eps)
            return null;
        int side = Side(entry);
        double r = entry.CompensationRadius;
        int ahead = entry.LookAhead;

        int last = first;
        var contour = new List<int>();
        for (int i = first + 1; i < moves.Count && IsCompensated(moves[i]); i++)
        {
            if (Side(moves[i]) != side || Math.Abs(moves[i].CompensationRadius - r) > Eps)
                return null;
            last = i;
            ahead = Math.Max(ahead, moves[i].LookAhead);
            if (PlanarLength(moves[i]) >= Eps)
                contour.Add(i);
        }
        if (contour.Count < 2)
            return null;

        var whole = Offsets(moves, contour, side, r);
        var kept = new List<OffsetPiece>();
        for (int i = 0; i < whole.Count; i++)
        {
            foreach (var part in Cut(whole, i, ahead))
            {
                if (!Clears(moves, contour, part, ahead, r))
                    continue;
                if (kept.Count > 0 && ReferenceEquals(kept[^1].Path, part.Path) && Math.Abs(kept[^1].To - part.From) < 1e-9)
                    kept[^1] = kept[^1] with { To = part.To };
                else
                    kept.Add(part);
            }
        }
        if (Join(kept) is not { Count: > 0 } path)
            return null;
        var begin = OffsetPoint(moves[contour[0]].Start, TangentStart(moves[contour[0]]), side * r);
        var finish = OffsetPoint(moves[contour[^1]].End, TangentEnd(moves[contour[^1]]), side * r);
        if (Distance2D(begin, path[0].Path.Start) > TangentTolerance || Distance2D(finish, path[^1].Path.End) > TangentTolerance)
            return null;

        var output = new List<Move>();
        void Emit(Move m, int source) => output.Add(m with { SourceIndex = source });
        var at = path[0].Path.Start;
        at = new Vec3(at.X, at.Y, entry.End.Z);
        Emit(entry with { Start = center, End = at, Source = MoveSource.Compensated }, first);
        int done = first;
        void Upright(int until)
        {
            // Moves of Z alone, where the tool then is.
            for (done++; done < until; done++)
            {
                if (PlanarLength(moves[done]) >= Eps)
                    continue;
                var end = new Vec3(at.X, at.Y, moves[done].End.Z);
                Emit(moves[done] with { Start = at, End = end, Source = MoveSource.Compensated }, done);
                at = end;
            }
        }
        foreach (var piece in path)
        {
            int source = contour[piece.Of];
            if (source > done)
                Upright(source);
            Emit(piece.Path with { Start = at }, source);
            at = piece.Path.End;
            done = source;
        }
        Upright(last + 1);

        SayLeftOut(moves, contour, path, r, diagnostics);
        return (output, last);
    }

    /// <summary>The offsets of the contour moves, whole, with the arcs round the outside corners; an arc smaller than the tool has none.</summary>
    private static List<OffsetPiece> Offsets(IReadOnlyList<Move> moves, List<int> contour, int side, double r)
    {
        var pieces = new List<OffsetPiece>();
        for (int k = 0; k < contour.Count; k++)
        {
            var m = moves[contour[k]];
            var end = OffsetPoint(m.End, TangentEnd(m), side * r);
            if (!m.IsArc || OffsetArcRadius(m, side * r) > PointTolerance)
            {
                pieces.Add(new OffsetPiece(k, false,
                    m with { Start = OffsetPoint(m.Start, TangentStart(m), side * r), End = end, Source = MoveSource.Compensated }));
            }
            if (k + 1 == contour.Count)
                break;
            var n = moves[contour[k + 1]];
            var (tEnd, tStart) = (TangentEnd(m), TangentStart(n));
            var start = OffsetPoint(m.End, tStart, side * r);
            double cross = Cross(tEnd, tStart);
            bool back = Math.Abs(cross) <= Eps && Dot(tEnd, tStart) < 0;
            if ((side * cross < 0 || back) && Distance2D(end, start) >= Math.Min(TangentTolerance, 0.1 * r))
            {
                bool ccw = back ? side < 0 : cross > 0;
                pieces.Add(new OffsetPiece(k, true, m with
                {
                    Kind = ccw ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise,
                    Start = end,
                    End = start,
                    Center = m.End,
                    Plane = Plane.XY,
                    Source = MoveSource.CornerArc,
                }));
            }
        }
        return pieces;
    }

    /// <summary>A piece cut where the others within reach cross it.</summary>
    private static IEnumerable<OffsetPiece> Cut(List<OffsetPiece> whole, int index, int ahead)
    {
        var piece = whole[index];
        var cuts = new List<double> { 0, 1 };
        void With(OffsetPiece other)
        {
            foreach (var p in Crossings(ShapeOf(piece.Path), ShapeOf(other.Path)))
            {
                if (ParameterOf(piece.Path, p) is double t && ParameterOf(other.Path, p) is not null)
                    cuts.Add(t);
            }
        }
        for (int i = index - 1; i >= 0 && piece.Of - whole[i].Of <= ahead; i--)
            With(whole[i]);
        for (int i = index + 1; i < whole.Count && whole[i].Of - piece.Of <= ahead; i++)
            With(whole[i]);
        cuts.Sort();
        for (int i = 1; i < cuts.Count; i++)
        {
            if (cuts[i] - cuts[i - 1] > 1e-9)
                yield return piece with { From = cuts[i - 1], To = cuts[i] };
        }
    }

    /// <summary>Whether the middle of a piece keeps the radius from the contour moves within reach.</summary>
    private static bool Clears(IReadOnlyList<Move> moves, List<int> contour, OffsetPiece piece, int ahead, double r)
    {
        var p = V2.Of(PointOn(piece.Path, (piece.From + piece.To) / 2));
        for (int k = Math.Max(0, piece.Of - ahead); k <= Math.Min(contour.Count - 1, piece.Of + ahead); k++)
        {
            if (DistanceTo(moves[contour[k]], p) < r - GougeTolerance)
                return false;
        }
        return true;
    }

    /// <summary>The pieces one after the other, each ending where the next begins; null when they do not meet.</summary>
    private static List<OffsetPiece>? Join(List<OffsetPiece> kept)
    {
        var path = new List<OffsetPiece>();
        foreach (var next in kept)
        {
            var (from, to) = (next.From, next.To);
            if (path.Count > 0)
            {
                var before = path[^1];
                var (end, start) = (PointOn(before.Path, before.To), PointOn(next.Path, from));
                if (Distance2D(end, start) > TangentTolerance)
                {
                    // Moves that turn by very little overlap by less than the tolerance: they are cut at their crossing.
                    var middle = new V2((end.X + start.X) / 2, (end.Y + start.Y) / 2);
                    if (Intersect(ShapeOf(before.Path), ShapeOf(next.Path), middle) is not V2 hit
                        || ParameterOf(before.Path, hit) is not double a || ParameterOf(next.Path, hit) is not double b
                        || a <= before.From || a > before.To + 1e-9 || b < from - 1e-9 || b >= to)
                    {
                        return null;
                    }
                    path[^1] = before with { To = a };
                    from = b;
                }
            }
            path.Add(next with { From = from, To = to });
        }
        for (int i = 0; i < path.Count; i++)
        {
            var whole = path[i].Path;
            var start = i == 0 ? PointOn(whole, path[i].From) : path[i - 1].Path.End;
            path[i] = path[i] with { Path = whole with { Start = start, End = PointOn(whole, path[i].To) } };
        }
        return path;
    }

    private static void SayLeftOut(IReadOnlyList<Move> moves, List<int> contour, List<OffsetPiece> path, double r, List<Diagnostic> diagnostics)
    {
        var there = path.Where(p => !p.Corner).Select(p => p.Of).ToHashSet();
        for (int k = 0; k < contour.Count; k++)
        {
            if (there.Contains(k))
                continue;
            int until = k;
            while (until + 1 < contour.Count && !there.Contains(until + 1))
                until++;
            var (from, to) = (moves[contour[k]].Line, moves[contour[until]].Line);
            diagnostics.Add(new Diagnostic(from, DiagnosticSeverity.Warning, from == to
                ? (LocalText)$"M120: the tool of radius {r:0.###} does not fit into the contour of this line: it is left out and material stays there, as on the control. The way past it may differ a little."
                : $"M120: the tool of radius {r:0.###} does not fit into the contour of lines {from + 1} to {to + 1}: they are left out and material stays there, as on the control. The way past them may differ a little."));
            k = until;
        }
    }

    // ---------------------------------------------------------------- geometry of a piece

    private static OffsetShape ShapeOf(Move m) => m.IsArc
        ? new OffsetShape(true, V2.Of(m.Center), default, (V2.Of(m.End) - V2.Of(m.Center)).Length)
        : new OffsetShape(false, V2.Of(m.Start), (V2.Of(m.End) - V2.Of(m.Start)).Normalized, 0);

    private static Vec3 PointOn(Move m, double t) => m.IsArc
        ? ArcMath.PointAt(m, t)
        : new Vec3(m.Start.X + (m.End.X - m.Start.X) * t, m.Start.Y + (m.End.Y - m.Start.Y) * t, m.Start.Z + (m.End.Z - m.Start.Z) * t);

    /// <summary>Where along a move, 0 to 1, a point on its line or circle is; null when it is beyond the ends.</summary>
    private static double? ParameterOf(Move m, V2 p)
    {
        double t, length;
        if (m.IsArc)
        {
            double sweep = ArcMath.Sweep(m);
            var (a, b) = (V2.Of(m.Start) - V2.Of(m.Center), p - V2.Of(m.Center));
            double angle = Math.Atan2(Cross(a, b), Dot(a, b)) * Math.Sign(sweep);
            length = Math.Abs(sweep) * a.Length;
            double over = PointTolerance / Math.Max(a.Length, PointTolerance);
            if (angle < -over)
                angle += 2 * Math.PI;
            t = angle / Math.Abs(sweep);
        }
        else
        {
            var way = V2.Of(m.End) - V2.Of(m.Start);
            length = way.Length;
            t = length < Eps ? 0 : Dot(p - V2.Of(m.Start), way) / (length * length);
        }
        double slack = PointTolerance / Math.Max(length, PointTolerance);
        return t < -slack || t > 1 + slack ? null : Math.Clamp(t, 0, 1);
    }

    private static double DistanceTo(Move m, V2 p)
    {
        double ends = Math.Min((p - V2.Of(m.Start)).Length, (p - V2.Of(m.End)).Length);
        if (m.IsArc)
        {
            var c = V2.Of(m.Center);
            double radius = (V2.Of(m.End) - c).Length;
            return ParameterOf(m, p) is null ? ends : Math.Min(ends, Math.Abs((p - c).Length - radius));
        }
        var t = TangentStart(m);
        double along = Dot(p - V2.Of(m.Start), t);
        return along <= 0 || along >= Distance2D(m.Start, m.End) ? ends : Math.Abs(Cross(t, p - V2.Of(m.Start)));
    }
}
