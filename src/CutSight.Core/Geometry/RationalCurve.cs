namespace CutSight.Core.Geometry;

/// <summary>A rational B-spline (NURBS) with an even knot vector that starts and ends at its first and last control point.</summary>
public static class RationalCurve
{
    private const int MostPieces = 512;

    /// <summary>
    /// The curve as straight pieces, without its start point. The pieces of each span are made shorter until their
    /// middles are within <paramref name="tolerance"/> of the curve.
    /// </summary>
    /// <param name="points">Control points with their weights (above 0), at least <paramref name="order"/>.</param>
    /// <param name="order">The degree plus 1: 4 for a cubic; as many points as this give a Bézier curve.</param>
    public static List<Vec3> Flatten(IReadOnlyList<(Vec3 Point, double Weight)> points, int order, double tolerance)
    {
        int spans = points.Count - order + 1;
        var result = new List<Vec3>();
        for (int span = 0; span < spans; span++)
        {
            int pieces = 4;
            for (; pieces < MostPieces; pieces *= 2)
            {
                double worst = 0;
                for (int k = 0; k < pieces; k++)
                {
                    Vec3 a = At(points, order, span, (double)k / pieces), b = At(points, order, span, (k + 1.0) / pieces);
                    worst = Math.Max(worst, (At(points, order, span, (k + 0.5) / pieces) - (a + b) * 0.5).Length);
                }
                if (worst <= tolerance)
                    break;
            }
            for (int k = 1; k <= pieces; k++)
                result.Add(At(points, order, span, (double)k / pieces));
        }
        return result;
    }

    /// <summary>The point at <paramref name="t"/> (0 to 1) of a span, by de Boor's rule on weighted points.</summary>
    private static Vec3 At(IReadOnlyList<(Vec3 Point, double Weight)> points, int order, int span, double t)
    {
        int degree = order - 1, last = points.Count - degree;
        double Knot(int i) => Math.Clamp(i - degree, 0, last);
        double u = span + t;
        int k = span + degree;
        var p = new Vec3[order];
        var w = new double[order];
        for (int j = 0; j < order; j++)
        {
            var (point, weight) = points[span + j];
            (p[j], w[j]) = (point * weight, weight);
        }
        for (int r = 1; r < order; r++)
        {
            for (int j = degree; j >= r; j--)
            {
                double from = Knot(j + k - degree), to = Knot(j + 1 + k - r);
                double a = (u - from) / (to - from);
                p[j] = p[j - 1] * (1 - a) + p[j] * a;
                w[j] = w[j - 1] * (1 - a) + w[j] * a;
            }
        }
        return p[degree] * (1 / w[degree]);
    }
}
