namespace CutSight.Core.Geometry;

/// <summary>
/// An affine map p ↦ L·p + T: the programmable coordinate transforms (mirror, scaling,
/// rotation, axis exchange) put together.
/// </summary>
public readonly record struct Affine3(
    double M00, double M01, double M02,
    double M10, double M11, double M12,
    double M20, double M21, double M22,
    Vec3 T)
{
    public static Affine3 Identity { get; } = new(1, 0, 0, 0, 1, 0, 0, 0, 1, Vec3.Zero);

    public bool IsIdentity => this == Identity;

    public Vec3 Apply(Vec3 p) => new(
        M00 * p.X + M01 * p.Y + M02 * p.Z + T.X,
        M10 * p.X + M11 * p.Y + M12 * p.Z + T.Y,
        M20 * p.X + M21 * p.Y + M22 * p.Z + T.Z);

    /// <summary>The linear part only (directions, no translation).</summary>
    public Vec3 ApplyLinear(Vec3 v) => new(
        M00 * v.X + M01 * v.Y + M02 * v.Z,
        M10 * v.X + M11 * v.Y + M12 * v.Z,
        M20 * v.X + M21 * v.Y + M22 * v.Z);

    /// <summary>The map back; the linear part must not be flat.</summary>
    public Affine3 Inverse()
    {
        double c00 = M11 * M22 - M12 * M21, c01 = M12 * M20 - M10 * M22, c02 = M10 * M21 - M11 * M20;
        double d = 1 / (M00 * c00 + M01 * c01 + M02 * c02);
        var linear = new Affine3(
            c00 * d, (M02 * M21 - M01 * M22) * d, (M01 * M12 - M02 * M11) * d,
            c01 * d, (M00 * M22 - M02 * M20) * d, (M02 * M10 - M00 * M12) * d,
            c02 * d, (M01 * M20 - M00 * M21) * d, (M00 * M11 - M01 * M10) * d, Vec3.Zero);
        return linear with { T = linear.ApplyLinear(T) * -1 };
    }

    /// <summary>This map, then <paramref name="next"/>.</summary>
    public Affine3 Then(Affine3 next)
    {
        var a = next;
        var t = a.Apply(T);
        return new Affine3(
            a.M00 * M00 + a.M01 * M10 + a.M02 * M20, a.M00 * M01 + a.M01 * M11 + a.M02 * M21, a.M00 * M02 + a.M01 * M12 + a.M02 * M22,
            a.M10 * M00 + a.M11 * M10 + a.M12 * M20, a.M10 * M01 + a.M11 * M11 + a.M12 * M21, a.M10 * M02 + a.M11 * M12 + a.M12 * M22,
            a.M20 * M00 + a.M21 * M10 + a.M22 * M20, a.M20 * M01 + a.M21 * M11 + a.M22 * M21, a.M20 * M02 + a.M21 * M12 + a.M22 * M22,
            t);
    }

    /// <summary>A linear map (given by what it does to a direction) that keeps <paramref name="centre"/> where it is.</summary>
    public static Affine3 About(Vec3 centre, Func<Vec3, Vec3> linear)
    {
        var x = linear(new Vec3(1, 0, 0));
        var y = linear(new Vec3(0, 1, 0));
        var z = linear(new Vec3(0, 0, 1));
        var m = new Affine3(x.X, y.X, z.X, x.Y, y.Y, z.Y, x.Z, y.Z, z.Z, Vec3.Zero);
        return m with { T = centre - m.ApplyLinear(centre) };
    }

    /// <summary>Scaling by a factor per axis about a centre; a factor of -1 is a mirror.</summary>
    public static Affine3 Scaling(Vec3 factors, Vec3 centre) =>
        About(centre, v => new Vec3(v.X * factors.X, v.Y * factors.Y, v.Z * factors.Z));

    /// <summary>Rotation in a plane (counter-clockwise from its first axis towards its second) about a centre.</summary>
    public static Affine3 Rotation(double degrees, Vec3 centre, Plane plane)
    {
        double a = degrees * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
        return About(centre, v =>
        {
            var (u, w, n) = PlaneMap.ToUvw(v, plane);
            return PlaneMap.FromUvw(c * u - s * w, s * u + c * w, n, plane);
        });
    }

    /// <summary>X and Y swapped about a centre.</summary>
    public static Affine3 ExchangeXY(Vec3 centre) => About(centre, v => new Vec3(v.Y, v.X, v.Z));

    /// <summary>Determinant of the map within a plane: negative when it mirrors (arcs turn the other way).</summary>
    public double PlaneDeterminant(Plane plane)
    {
        var u = ApplyLinear(PlaneMap.FromUvw(1, 0, 0, plane));
        var v = ApplyLinear(PlaneMap.FromUvw(0, 1, 0, plane));
        var (uu, uv, _) = PlaneMap.ToUvw(u, plane);
        var (vu, vv, _) = PlaneMap.ToUvw(v, plane);
        return uu * vv - uv * vu;
    }

    /// <summary>Whether the map stretches a plane by the same amount in every direction (arcs stay circles).</summary>
    public bool IsConformalIn(Plane plane)
    {
        var u = ApplyLinear(PlaneMap.FromUvw(1, 0, 0, plane));
        var v = ApplyLinear(PlaneMap.FromUvw(0, 1, 0, plane));
        var (uu, uv, un) = PlaneMap.ToUvw(u, plane);
        var (vu, vv, vn) = PlaneMap.ToUvw(v, plane);
        double lu = uu * uu + uv * uv, lv = vu * vu + vv * vv;
        return Math.Abs(un) < 1e-9 && Math.Abs(vn) < 1e-9
            && Math.Abs(lu - lv) < 1e-9 * Math.Max(1, lu)
            && Math.Abs(uu * vu + uv * vv) < 1e-9 * Math.Max(1, lu);
    }
}
