using CutSight.Core.Geometry;

namespace CutSight.Core.Machining;

/// <summary>What a face of the cut stock is.</summary>
public enum FaceShape
{
    Plane,
    Cylinder,
    Cone,
    Sphere,

    /// <summary>A round bent round an axis, such as the fillet at the floor of a round pocket.</summary>
    Torus,

    /// <summary>None of these.</summary>
    Free,
}

/// <summary>The whole surface a face is a piece of.</summary>
/// <param name="Axis">What it is round; of a plane the direction square to it. 1 long.</param>
/// <param name="Centre">A point on the axis, of a plane any point of it. Of a sphere and a torus the middle.</param>
/// <param name="Radius">Of a cone where <paramref name="Centre"/> is; of a torus that of the circle its round goes along.</param>
/// <param name="Slope">Of a cone, how it opens along the axis: the angle between its side and the axis, radians.</param>
/// <param name="Round">Of a torus: the radius of the round itself.</param>
public sealed record FaceModel(FaceShape Shape, Vec3 Axis, Vec3 Centre, double Radius = 0, double Slope = 0, double Round = 0)
{
    /// <summary>How far along the axis a point is from the centre, and how far from the axis, with the way there.</summary>
    private (double Along, double Away, Vec3 Out) Of(Vec3 p)
    {
        var d = p - Centre;
        double along = Vec3.Dot(d, Axis);
        var out_ = d - Axis * along;
        double away = out_.Length;
        return (along, away, away > 1e-12 ? out_ / away : Vec3.Zero);
    }

    /// <summary>How far a point is from it; positive on the side the axis of a plane points to, or outside of what is round.</summary>
    public double Distance(Vec3 p)
    {
        if (Shape == FaceShape.Plane)
            return Vec3.Dot(p - Centre, Axis);
        if (Shape == FaceShape.Sphere)
            return (p - Centre).Length - Radius;
        var (along, away, _) = Of(p);
        return Shape switch
        {
            FaceShape.Cylinder => away - Radius,
            FaceShape.Cone => (away - Radius) * Math.Cos(Slope) - along * Math.Sin(Slope),
            _ => Math.Sqrt((away - Radius) * (away - Radius) + along * along) - Round,
        };
    }

    /// <summary>The direction in which <see cref="Distance"/> grows.</summary>
    public Vec3 Normal(Vec3 p)
    {
        if (Shape == FaceShape.Plane)
            return Axis;
        if (Shape == FaceShape.Sphere)
            return (p - Centre).Unit();
        var (along, away, out_) = Of(p);
        return Shape switch
        {
            FaceShape.Cylinder => out_,
            FaceShape.Cone => out_ * Math.Cos(Slope) - Axis * Math.Sin(Slope),
            _ => (out_ * (away - Radius) + Axis * along).Unit(),
        };
    }

    /// <summary>The nearest point on it.</summary>
    public Vec3 Foot(Vec3 p) => p - Normal(p) * Distance(p);

    /// <summary>The point of the axis beside another.</summary>
    public Vec3 OnAxis(Vec3 p) => Centre + Axis * Vec3.Dot(p - Centre, Axis);
}

/// <summary>Finds the surface that goes through points of a face, whose directions out of the material are known too.</summary>
internal static class FaceFit
{
    public readonly record struct Sample(Vec3 At, Vec3 Normal);

    /// <summary>Flatter than this over the points, it is a plane: how far it bends off, as a part of their width.</summary>
    private const double Flat = 1e-4;

    /// <summary>The directions of least and most spread of some vectors, the least first.</summary>
    private static (Vec3 Least, Vec3 Middle, Vec3 Most) Spread(IEnumerable<Vec3> vectors)
    {
        double xx = 0, yy = 0, zz = 0, xy = 0, xz = 0, yz = 0;
        foreach (var v in vectors)
            (xx, yy, zz, xy, xz, yz) = (xx + v.X * v.X, yy + v.Y * v.Y, zz + v.Z * v.Z, xy + v.X * v.Y, xz + v.X * v.Z, yz + v.Y * v.Z);
        double[,] m = { { xx, xy, xz }, { xy, yy, yz }, { xz, yz, zz } }, e = { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
        for (int round = 0; round < 30; round++)
        {
            double off = Math.Abs(m[0, 1]) + Math.Abs(m[0, 2]) + Math.Abs(m[1, 2]);
            if (off <= 1e-18 * (m[0, 0] + m[1, 1] + m[2, 2]) || off == 0)
                break;
            for (int p = 0; p < 2; p++)
            {
                for (int q = p + 1; q < 3; q++)
                {
                    if (m[p, q] == 0)
                        continue;
                    double theta = (m[q, q] - m[p, p]) / (2 * m[p, q]), t = (theta >= 0 ? 1 : -1) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                    for (int k = 0; k < 3; k++)
                        (m[k, p], m[k, q]) = (c * m[k, p] - s * m[k, q], s * m[k, p] + c * m[k, q]);
                    for (int k = 0; k < 3; k++)
                        (m[p, k], m[q, k]) = (c * m[p, k] - s * m[q, k], s * m[p, k] + c * m[q, k]);
                    for (int k = 0; k < 3; k++)
                        (e[k, p], e[k, q]) = (c * e[k, p] - s * e[k, q], s * e[k, p] + c * e[k, q]);
                }
            }
        }
        var order = new[] { 0, 1, 2 }.OrderBy(k => m[k, k]).ToArray();
        Vec3 Of(int k) => new Vec3(e[0, k], e[1, k], e[2, k]).Unit();
        return (Of(order[0]), Of(order[1]), Of(order[2]));
    }

    private static Vec3 Mean(IReadOnlyList<Vec3> points)
    {
        var sum = Vec3.Zero;
        foreach (var p in points)
            sum += p;
        return sum / points.Count;
    }

    /// <summary>The plane through points; towards the side they look to.</summary>
    public static FaceModel? Plane(IReadOnlyList<Sample> samples, IReadOnlyList<Vec3> axes)
    {
        if (samples.Count < 3)
            return null;
        var middle = Mean([.. samples.Select(s => s.At)]);
        var normal = Spread(samples.Select(s => s.At - middle)).Least;
        if (samples.Sum(s => Vec3.Dot(s.Normal, normal)) < 0)
            normal *= -1;
        var model = new FaceModel(FaceShape.Plane, normal, middle);
        // Square to a direction that a tool stood in, or along one, when that is as good: rounding does not tilt it.
        double worst = Worst(model, samples), width = samples.Max(s => (s.At - middle).Length);
        foreach (var axis in axes)
        {
            double along = Vec3.Dot(normal, axis);
            var straight = Math.Abs(along) > 1 - 1e-4 ? axis * Math.Sign(along) : Math.Abs(along) < 0.01 ? (normal - axis * along).Unit() : (Vec3?)null;
            if (straight is { } n && model with { Axis = n } is var better && Worst(better, samples) <= Math.Max(1.5 * worst, 2e-4 + 1e-5 * width))
                (model, normal) = (better, n);
        }
        return model;
    }

    public static double Worst(FaceModel model, IReadOnlyList<Sample> samples) => samples.Count == 0 ? 0 : samples.Max(s => Math.Abs(model.Distance(s.At)));

    /// <summary>Two directions square to one and to each other.</summary>
    public static (Vec3 U, Vec3 V) Across(Vec3 axis)
    {
        // Level and upright, where there is such a choice.
        var u = Math.Abs(axis.Z) > 1 - 1e-9 ? new Vec3(1, 0, 0) : Vec3.Cross(new(0, 0, 1), axis).Unit();
        return (u, Vec3.Cross(axis, u).Unit());
    }

    /// <summary>The round surfaces that most of the points can be on, the simple ones first.</summary>
    /// <param name="axes">The directions that tools stood in: tried first, and then kept as they are.</param>
    public static IEnumerable<FaceModel> Round(IReadOnlyList<Sample> samples, IReadOnlyList<Vec3> axes)
    {
        if (samples.Count < 6)
            yield break;
        var normals = samples.Select(s => s.Normal).ToList();
        var mean = Mean(normals);
        var known = axes.Select(a => (Axis: a, IsKnown: true)).ToList();
        var free = new[] { (Spread(normals).Least, false), (Spread(normals.Select(n => n - mean)).Least, false) };

        foreach (var shape in new[] { FaceShape.Cylinder, FaceShape.Sphere, FaceShape.Cone, FaceShape.Torus })
        {
            foreach (var (axis, isKnown) in shape == FaceShape.Sphere ? [known[0]] : known.Concat(free))
            {
                if (First(shape, samples, axis) is { } first && Improve(first, samples, freeAxis: !isKnown) is { } model && IsRound(model, samples))
                    yield return model;
            }
        }
    }

    /// <summary>Whether it bends enough over the points for its radius to say anything.</summary>
    private static bool IsRound(FaceModel model, IReadOnlyList<Sample> samples)
    {
        double width = samples.Max(s => (s.At - samples[0].At).Length), least = model.Shape switch
        {
            FaceShape.Cone => Math.Abs(model.Radius),
            FaceShape.Torus => model.Round,
            _ => model.Radius,
        };
        return least > 1e-4 && least < width / Flat && model.Shape switch
        {
            FaceShape.Cone => Math.Abs(model.Slope) is > 0.002 and < 1.56,
            FaceShape.Torus => model.Radius > 0.02 * model.Round && model.Radius < width / Flat, // else a sphere, or a cylinder
            _ => true,
        };
    }

    /// <summary>A first guess for a surface round an axis with this direction: the lines out of the points all go through it.</summary>
    private static FaceModel? First(FaceShape shape, IReadOnlyList<Sample> samples, Vec3 axis)
    {
        var (u, v) = Across(axis);
        var from = samples[0].At;
        // (p − c) × n = 0, seen along the axis.
        double a = 0, b = 0, c = 0, d = 0, e = 0;
        foreach (var s in samples)
        {
            var p = s.At - from;
            double x = Vec3.Dot(p, u), y = Vec3.Dot(p, v), nx = Vec3.Dot(s.Normal, u), ny = Vec3.Dot(s.Normal, v), k = x * ny - y * nx;
            (a, b, c, d, e) = (a + ny * ny, b - nx * ny, c + nx * nx, d + k * ny, e - k * nx);
        }
        double det = a * c - b * b;
        if (det <= 1e-9 * (a + c) * (a + c) || det <= 0)
            return null;
        var centre = from + u * ((d * c - e * b) / det) + v * ((a * e - b * d) / det);
        var points = samples.Select(s =>
        {
            var q = s.At - centre;
            double z = Vec3.Dot(q, axis);
            var out_ = q - axis * z;
            return (Z: z, R: out_.Length, NZ: Vec3.Dot(s.Normal, axis), NR: out_.Length > 1e-9 ? Vec3.Dot(s.Normal, out_) / out_.Length : 0);
        }).ToList();
        double mz = points.Average(p => p.Z), mr = points.Average(p => p.R);
        switch (shape)
        {
            case FaceShape.Cylinder:
                return new(shape, axis, centre, mr);
            case FaceShape.Cone:
            {
                // By the directions: along the side of a cone they lean all as much.
                double nz = points.Average(p => p.NZ), nr = points.Average(p => p.NR);
                double slope = -Math.Atan(nz / (Math.Abs(nr) < 1e-9 ? 1e-9 : nr));
                return new(shape, axis, centre + axis * mz, mr, slope);
            }
            default:
            {
                // The middle of the round, in the plane through the axis: the point that all the lines go through.
                double aa = 0, bb = 0, cc = 0, dd = 0, ee = 0;
                foreach (var (z, r, nz, nr) in points)
                {
                    double k = r * nz - z * nr;
                    (aa, bb, cc, dd, ee) = (aa + nz * nz, bb - nr * nz, cc + nr * nr, dd + k * nz, ee - k * nr);
                }
                double dt = aa * cc - bb * bb;
                if (dt <= 1e-9 * (aa + cc) * (aa + cc) || dt <= 0)
                    return null;
                double r0 = (dd * cc - ee * bb) / dt, z0 = (aa * ee - bb * dd) / dt;
                double round = points.Average(p => Math.Sqrt((p.R - r0) * (p.R - r0) + (p.Z - z0) * (p.Z - z0)));
                return shape == FaceShape.Sphere ? new(shape, axis, centre + axis * z0, round)
                    : r0 <= 0 ? null : new(shape, axis, centre + axis * z0, r0, Round: round);
            }
        }
    }

    /// <summary>The same surface moved until it is as near to the points as it can be; null when that leads nowhere.</summary>
    public static FaceModel? Improve(FaceModel model, IReadOnlyList<Sample> samples, bool freeAxis)
    {
        if (model.Shape == FaceShape.Plane)
            return model;
        int own = model.Shape switch { FaceShape.Cylinder => 1, FaceShape.Cone => 2, FaceShape.Sphere => 2, _ => 3 };
        int count = 2 + own + (freeAxis && model.Shape != FaceShape.Sphere ? 2 : 0);
        if (samples.Count < count + 1)
            return null;
        var (error, damping) = (Error(model), 1e-6);
        for (int round = 0; round < 40; round++)
        {
            var (u, v) = Across(model.Axis);
            const double h = 1e-6;
            var step = new FaceModel[count];
            for (int k = 0; k < count; k++)
                step[k] = Moved(model, u, v, k, h);
            var normal = new double[count, count + 1];
            var slope = new double[count];
            foreach (var s in samples)
            {
                double at = model.Distance(s.At);
                for (int k = 0; k < count; k++)
                    slope[k] = (step[k].Distance(s.At) - at) / h;
                for (int i = 0; i < count; i++)
                {
                    for (int j = 0; j < count; j++)
                        normal[i, j] += slope[i] * slope[j];
                    normal[i, count] -= slope[i] * at;
                }
            }
            bool better = false;
            for (int tries = 0; tries < 8 && !better; tries++)
            {
                if (Solve(normal, count, damping) is not { } by)
                    return null;
                var next = model;
                for (int k = 0; k < count; k++)
                    next = Moved(next, u, v, k, by[k]);
                double after = Error(next);
                if (double.IsFinite(after) && after < error)
                {
                    better = after < error * (1 - 1e-6);
                    (model, error, damping) = (next, after, damping / 10);
                    if (!better)
                        return model;
                }
                else
                {
                    damping = Math.Max(damping, 1e-9) * 30;
                }
            }
            if (!better)
                break;
        }
        return model;

        double Error(FaceModel m)
        {
            double sum = 0;
            foreach (var s in samples)
                sum += m.Distance(s.At) is var d ? d * d : 0;
            return sum;
        }
    }

    /// <summary>One of the numbers of a surface changed a little: its place across the axis, its own sizes, the direction of the axis.</summary>
    private static FaceModel Moved(FaceModel m, Vec3 u, Vec3 v, int number, double by)
    {
        int own = m.Shape switch { FaceShape.Cylinder => 1, FaceShape.Cone or FaceShape.Sphere => 2, _ => 3 };
        return number switch
        {
            0 => m with { Centre = m.Centre + u * by },
            1 => m with { Centre = m.Centre + v * by },
            2 => m with { Radius = m.Radius + by },
            3 when own > 1 => m.Shape == FaceShape.Cone ? m with { Slope = m.Slope + by } : m with { Centre = m.Centre + m.Axis * by },
            4 when own > 2 => m with { Round = m.Round + by },
            _ => m with { Axis = (m.Axis + (number == 2 + own ? u : v) * by).Unit() },
        };
    }

    private static double[]? Solve(double[,] from, int n, double damping)
    {
        var m = (double[,])from.Clone();
        for (int k = 0; k < n; k++)
            m[k, k] = m[k, k] * (1 + damping) + 1e-14;
        for (int k = 0; k < n; k++)
        {
            int best = k;
            for (int i = k + 1; i < n; i++)
            {
                if (Math.Abs(m[i, k]) > Math.Abs(m[best, k]))
                    best = i;
            }
            if (Math.Abs(m[best, k]) < 1e-18)
                return null;
            for (int j = k; best != k && j <= n; j++)
                (m[k, j], m[best, j]) = (m[best, j], m[k, j]);
            for (int i = k + 1; i < n; i++)
            {
                double f = m[i, k] / m[k, k];
                for (int j = k; j <= n; j++)
                    m[i, j] -= f * m[k, j];
            }
        }
        var x = new double[n];
        for (int k = n - 1; k >= 0; k--)
        {
            x[k] = m[k, n];
            for (int j = k + 1; j < n; j++)
                x[k] -= m[k, j] * x[j];
            x[k] /= m[k, k];
        }
        return x;
    }
}
