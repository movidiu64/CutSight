namespace CutSight.Core.Geometry;

/// <summary>The working plane for circular interpolation (G17, G18, G19).</summary>
public enum Plane
{
    /// <summary>G17: arcs in X/Y, helix along Z.</summary>
    XY,

    /// <summary>G18: arcs in Z/X, helix along Y.</summary>
    ZX,

    /// <summary>G19: arcs in Y/Z, helix along X.</summary>
    YZ,
}

/// <summary>
/// Maps points to plane coordinates (u, v, w) so that u × v = w. In these coordinates a
/// counter-clockwise arc (G3) always has a positive sweep, seen from the positive w axis,
/// which is how ISO 6983 / Fanuc define the direction in all three planes.
/// </summary>
public static class PlaneMap
{
    public static (double U, double V, double W) ToUvw(Vec3 p, Plane plane) => plane switch
    {
        Plane.XY => (p.X, p.Y, p.Z),
        Plane.ZX => (p.Z, p.X, p.Y),
        Plane.YZ => (p.Y, p.Z, p.X),
        _ => throw new ArgumentOutOfRangeException(nameof(plane)),
    };

    public static Vec3 FromUvw(double u, double v, double w, Plane plane) => plane switch
    {
        Plane.XY => new Vec3(u, v, w),
        Plane.ZX => new Vec3(v, w, u),
        Plane.YZ => new Vec3(w, u, v),
        _ => throw new ArgumentOutOfRangeException(nameof(plane)),
    };
}
