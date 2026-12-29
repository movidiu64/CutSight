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
                return Export.StepWriter.Round(edge, c);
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
