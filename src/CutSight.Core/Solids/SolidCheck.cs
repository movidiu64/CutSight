using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Core.Solids;

/// <summary>Whether a solid is closed and its edges lie on its faces, before it is given to anyone.</summary>
internal static class SolidCheck
{
    /// <summary>Places all along an edge, from A to B.</summary>
    public static IEnumerable<Vec3> Places(SolidEdge edge)
    {
        switch (edge.Curve)
        {
            case SolidCircle c:
                return Export.StepWriter.Places(edge, c);
            case SolidSpline s:
                return Enumerable.Range(0, s.Points.Count - 1).SelectMany(k => new[] { s.Points[k], s.Middle(k) }).Append(s.Points[^1]);
            default:
                return Enumerable.Range(0, 5).Select(k => Vec3.Lerp(edge.A.At, edge.B.At, k / 4.0));
        }
    }

    /// <summary>The farthest that an edge is from one of its faces, mm, and which one.</summary>
    public static (double Off, SolidEdge? Edge, SolidFace? Face) Worst(SolidShape shape)
    {
        (double Off, SolidEdge? Edge, SolidFace? Face) worst = (0, null, null);
        foreach (var face in shape.Faces)
        {
            foreach (var (edge, _) in face.Loops.SelectMany(l => l))
            {
                double off = Places(edge).Max(p => Math.Abs(face.Model.Distance(p)));
                if (off > worst.Off)
                    worst = (off, edge, face);
            }
        }
        return worst;
    }

    /// <summary>
    /// Where the lines round a face cross each other or run back on themselves, as they can beside flat facets in a narrow place. Each place is looked at from outside:
    /// two lines that cross there, though they only pass each other by some thousandths of a millimetre, make a face that is no face.
    /// </summary>
    public static List<Vec3> Crossings(SolidFace face)
    {
        var lines = new List<(Vec3 A, Vec3 B, SolidCorner? First, SolidCorner? Last)>();
        foreach (var (edge, _) in face.Loops.SelectMany(l => l))
        {
            var places = edge.Curve is SolidLine ? [edge.A.At, edge.B.At] : Places(edge).ToList();
            for (int k = 1; k < places.Count; k++)
                lines.Add((places[k - 1], places[k], k == 1 ? edge.A : null, k == places.Count - 1 ? edge.B : null));
        }
        var found = new List<Vec3>();
        // Straight back along the same line.
        foreach (var loop in face.Loops)
        {
            for (int k = 0; k < loop.Count; k++)
            {
                var ((one, forward), (two, onwards)) = (loop[k], loop[(k + 1) % loop.Count]);
                if (one.Curve is not SolidLine || two.Curve is not SolidLine || ReferenceEquals(one, two))
                    continue;
                var (from, at, to) = (forward ? one.A.At : one.B.At, forward ? one.B.At : one.A.At, onwards ? two.B.At : two.A.At);
                if (Vec3.Dot((from - at).Unit(), (to - at).Unit()) > 1 - 1e-9)
                    found.Add(at);
            }
        }
        if (lines.Count < 4)
            return found;
        // Sorted along X, each is compared with those that begin before it ends.
        lines.Sort((p, q) => Math.Min(p.A.X, p.B.X).CompareTo(Math.Min(q.A.X, q.B.X)));
        for (int k = 0; k < lines.Count; k++)
        {
            var p = lines[k];
            double end = Math.Max(p.A.X, p.B.X);
            for (int n = k + 1; n < lines.Count && Math.Min(lines[n].A.X, lines[n].B.X) <= end; n++)
            {
                var q = lines[n];
                if (Math.Max(p.A.Y, p.B.Y) < Math.Min(q.A.Y, q.B.Y) || Math.Max(q.A.Y, q.B.Y) < Math.Min(p.A.Y, p.B.Y)
                    || Math.Max(p.A.Z, p.B.Z) < Math.Min(q.A.Z, q.B.Z) - Passing || Math.Max(q.A.Z, q.B.Z) < Math.Min(p.A.Z, p.B.Z) - Passing
                    || Shares(p.First, q) || Shares(p.Last, q) || p.B == q.A || p.A == q.B)
                    continue;
                if (CrossingOf(p.A, p.B, q.A, q.B) is { } at)
                    found.Add(at);
            }
        }
        return found;

        static bool Shares(SolidCorner? corner, (Vec3 A, Vec3 B, SolidCorner? First, SolidCorner? Last) line) =>
            corner is not null && (ReferenceEquals(corner, line.First) || ReferenceEquals(corner, line.Last));

        Vec3? CrossingOf(Vec3 a, Vec3 b, Vec3 c, Vec3 d)
        {
            var normal = face.Model.Normal((a + b + c + d) * 0.25);
            double one = Side(a, b, c), two = Side(a, b, d), three = Side(c, d, a), four = Side(c, d, b);
            if (!(one * two < 0) || !(three * four < 0))
                return null;
            var (at, over) = (Vec3.Lerp(a, b, three / (three - four)), Vec3.Lerp(c, d, one / (one - two)));
            return Vec3.Distance(at, over) < Passing ? at : null;

            double Side(Vec3 from, Vec3 to, Vec3 p) => Vec3.Dot(Vec3.Cross(to - from, p - from), normal);
        }
    }

    /// <summary>Farther from each other than this where they cross, two lines are on different sides of the material, mm.</summary>
    private const double Passing = 0.05;

    /// <summary>Whether each edge is gone along once each way, and each loop comes back to where it began.</summary>
    public static bool IsClosed(SolidShape shape)
    {
        var used = new Dictionary<SolidEdge, int>(); // 1 forwards, 2 backwards
        foreach (var loop in shape.Faces.SelectMany(f => f.Loops))
        {
            for (int k = 0; k < loop.Count; k++)
            {
                var (edge, forward) = loop[k];
                int bit = forward ? 1 : 2, before = used.GetValueOrDefault(edge);
                if ((before & bit) != 0)
                    return false;
                used[edge] = before | bit;
                var (next, nextForward) = loop[(k + 1) % loop.Count];
                if (!ReferenceEquals(forward ? edge.B : edge.A, nextForward ? next.A : next.B))
                    return false;
            }
        }
        return used.Values.All(u => u == 3);
    }
}
