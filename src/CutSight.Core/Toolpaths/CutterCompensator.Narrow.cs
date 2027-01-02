using CutSight.Core.GCode;
using CutSight.Core.Geometry;

namespace CutSight.Core.Toolpaths;

/// <summary>
/// Places where the contour comes back beside itself and leaves less room than the tool needs: a neck between two pockets, a slot whose
/// bottom is made of several moves. Each move on its own fits there, so neither the check of the directions nor a control that looks
/// only a few blocks ahead finds it, and the tool cuts into both sides.
/// </summary>
internal static partial class CutterCompensator
{
    /// <summary>A wall is cut when the tool goes into it by more than this (mm); less is rounding of the program.</summary>
    private const double NarrowTolerance = 0.01;

    /// <summary>Arcs are looked at as chords that are off by no more than this (mm).</summary>
    private const double ChordTolerance = 0.002;

    /// <summary>Two sides face each other when their free sides point at each other, within 60°.</summary>
    private const double Facing = -0.5;

    /// <summary>A short straight piece of the contour or of the tool's path, with the direction from the contour to the tool.</summary>
    private readonly record struct Chord(int Of, V2 Start, V2 End, V2 Free, double Low, double High);

    /// <param name="misfits">The moves that do not fit on their own: what belongs to them is told already.</param>
    private static void FindNarrowPlaces(IReadOnlyList<Move> moves, List<Move> output, List<int> misfits, List<Diagnostic> diagnostics)
    {
        int at = 0;
        for (int first = 0; first < moves.Count; first++)
        {
            if (!IsCompensated(moves[first]))
                continue;
            int end = first;
            while (end < moves.Count && IsCompensated(moves[end]))
                end++;
            // The ways in and out often lie beside each other, and are no walls: the move that starts compensation, the next one and the last.
            var contour = new List<int>();
            for (int i = first; i < end; i++)
            {
                if (PlanarLength(moves[i]) >= Eps)
                    contour.Add(i);
            }
            while (at < output.Count && output[at].SourceIndex < first)
                at++;
            int from = at;
            while (at < output.Count && output[at].SourceIndex < end)
                at++;
            if (contour.Count >= 7)
                FindNarrowPlaces(moves, contour.GetRange(2, contour.Count - 3), output.GetRange(from, at - from), misfits, diagnostics);
            first = end;
        }
    }

    private static void FindNarrowPlaces(IReadOnlyList<Move> moves, List<int> contour, List<Move> path, List<int> misfits, List<Diagnostic> diagnostics)
    {
        var rank = contour.Select((i, k) => (i, k)).ToDictionary(p => p.i, p => p.k);
        double radius = contour.Max(i => moves[i].CompensationRadius);
        double cell = Math.Max(4 * radius, 1);

        // The contour in squares, so that each piece of the path is held only against what is near.
        var near = new Dictionary<(long, long), List<Chord>>();
        static long Square(double v, double cell) => (long)Math.Floor(v / cell);
        foreach (int i in contour)
        {
            var m = moves[i];
            if (m.IsRapid || m.Corner == CompensationCorner.Open)
                continue;
            foreach (var chord in Chords(m, rank[i], cell, p => TangentAt(m, p).LeftNormal * Side(m)))
            {
                for (long x = Square(Math.Min(chord.Start.X, chord.End.X), cell); x <= Square(Math.Max(chord.Start.X, chord.End.X), cell); x++)
                {
                    for (long y = Square(Math.Min(chord.Start.Y, chord.End.Y), cell); y <= Square(Math.Max(chord.Start.Y, chord.End.Y), cell); y++)
                    {
                        if (!near.TryGetValue((x, y), out var list))
                            near[(x, y)] = list = [];
                        list.Add(chord);
                    }
                }
            }
        }

        // How deep the tool goes into another side while it follows one.
        var into = new Dictionary<(int At, int Side), double>();
        foreach (var m in path)
        {
            if (m.IsRapid || !rank.TryGetValue(m.SourceIndex, out int own) || PlanarLength(m) < Eps)
                continue;
            double r = moves[m.SourceIndex].CompensationRadius;
            var programmed = moves[m.SourceIndex];
            bool corner = m.Source == MoveSource.CornerArc && m.IsArc;
            V2 Free(Vec3 p) => corner ? (V2.Of(p) - V2.Of(m.Center)).Normalized : TangentAt(programmed, p).LeftNormal * Side(programmed);
            foreach (var c in Chords(m, own, cell, Free))
            {
                for (long x = Square(Math.Min(c.Start.X, c.End.X) - r, cell); x <= Square(Math.Max(c.Start.X, c.End.X) + r, cell); x++)
                {
                    for (long y = Square(Math.Min(c.Start.Y, c.End.Y) - r, cell); y <= Square(Math.Max(c.Start.Y, c.End.Y) + r, cell); y++)
                    {
                        if (!near.TryGetValue((x, y), out var list))
                            continue;
                        foreach (var wall in list)
                        {
                            if (Math.Abs(wall.Of - own) < 2 || Dot(c.Free, wall.Free) > Facing || c.Low > wall.High + MeetTolerance || wall.Low > c.High + MeetTolerance)
                                continue;
                            double distance = Distance(c, wall);
                            if (distance >= r)
                                continue;
                            // The centre may even be beyond the other side.
                            double side = Dot((c.Start + c.End) * 0.5 - (wall.Start + wall.End) * 0.5, wall.Free);
                            double depth = side < 0 ? r - side : r - distance;
                            if (depth > NarrowTolerance && depth > into.GetValueOrDefault((own, wall.Of)))
                                into[(own, wall.Of)] = depth;
                        }
                    }
                }
            }
        }

        // Both sides of a narrow place are cut. A later pass nearer to the wall cuts only the line of the earlier one; lines that cross leave no wall between them.
        var places = new List<(int A0, int A1, int B0, int B1, double Depth, int Line, int Other)>();
        foreach (var ((a, b), depth) in into.Where(p => p.Key.At < p.Key.Side).OrderBy(p => p.Key.At).ThenByDescending(p => p.Key.Side))
        {
            if (!into.TryGetValue((b, a), out double back) || Told(a, b) || Touch(moves[contour[a]], moves[contour[b]]))
                continue;
            double most = Math.Max(depth, back);
            var (line, other) = (moves[contour[a]].Line, moves[contour[b]].Line);
            int known = places.FindIndex(p => a >= p.A0 - 2 && a <= p.A1 + 2 && b >= p.B0 - 2 && b <= p.B1 + 2);
            if (known < 0)
            {
                places.Add((a, a, b, b, most, line, other));
                continue;
            }
            var place = places[known];
            bool worse = most > place.Depth + 1e-6;
            places[known] = (Math.Min(place.A0, a), Math.Max(place.A1, a), Math.Min(place.B0, b), Math.Max(place.B1, b),
                worse ? most : place.Depth, worse ? line : place.Line, worse ? other : place.Other);
        }
        foreach (var place in places)
        {
            double r = moves[contour[place.A0]].CompensationRadius;
            diagnostics.Add(new Diagnostic(place.Line, DiagnosticSeverity.Warning,
                $"The tool of radius {r:0.###} does not fit between this contour move and the one of line {place.Other + 1}: with cutter compensation it cuts up to {place.Depth:0.##} mm into the contour there. The two moves are not next to each other, so the control may not stop."));
        }

        bool Told(int a, int b) => misfits.Exists(i => rank.TryGetValue(i, out int k) && k >= a - 3 && k <= b + 3 && (k <= a + 3 || k >= b - 3));
    }

    /// <summary>A move in the plane as short straight pieces.</summary>
    private static IEnumerable<Chord> Chords(Move m, int of, double longest, Func<Vec3, V2> free)
    {
        int count = Math.Max(1, (int)Math.Ceiling(Distance2D(m.Start, m.End) / longest));
        if (m.IsArc)
        {
            double radius = (V2.Of(m.Start) - V2.Of(m.Center)).Length;
            if (radius < PointTolerance)
                yield break;
            double sweep = Math.Abs(ArcMath.Sweep(m));
            double step = Math.Min(Math.PI / 8, 2 * Math.Acos(Math.Max(0, 1 - ChordTolerance / radius)));
            count = Math.Max(1, (int)Math.Ceiling(Math.Max(sweep / step, sweep * radius / longest)));
        }
        var from = m.Start;
        for (int k = 1; k <= count; k++)
        {
            var to = PointOn(m, (double)k / count);
            yield return new Chord(of, V2.Of(from), V2.Of(to), free(PointOn(m, (k - 0.5) / count)), Math.Min(from.Z, to.Z), Math.Max(from.Z, to.Z));
            from = to;
        }
    }

    private static double Distance(Chord a, Chord b)
    {
        if (Cross(a.End - a.Start, b.Start - a.Start) * Cross(a.End - a.Start, b.End - a.Start) < 0
            && Cross(b.End - b.Start, a.Start - b.Start) * Cross(b.End - b.Start, a.End - b.Start) < 0)
        {
            return 0;
        }
        return Math.Min(Math.Min(FromPiece(a.Start, b), FromPiece(a.End, b)), Math.Min(FromPiece(b.Start, a), FromPiece(b.End, a)));
    }

    private static double FromPiece(V2 p, Chord piece)
    {
        var way = piece.End - piece.Start;
        double square = Dot(way, way);
        double t = square < Eps * Eps ? 0 : Math.Clamp(Dot(p - piece.Start, way) / square, 0, 1);
        return (p - (piece.Start + way * t)).Length;
    }

    /// <summary>Whether two contour moves cross or touch.</summary>
    private static bool Touch(Move a, Move b) =>
        Crossings(ShapeOf(a), ShapeOf(b)).Exists(p => ParameterOf(a, p) is not null && ParameterOf(b, p) is not null)
        || Near2D(a.Start, b.End) || Near2D(a.End, b.Start) || Near2D(a.Start, b.Start) || Near2D(a.End, b.End);

    private static bool Near2D(Vec3 a, Vec3 b) => Distance2D(a, b) < MeetTolerance;
}
