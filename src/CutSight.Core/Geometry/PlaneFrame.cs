namespace CutSight.Core.Geometry;

/// <summary>The axes of a tilted working plane as directions in the part, at right angles and of length 1; the tool stands along <see cref="Z"/>.</summary>
public sealed record PlaneFrame(Vec3 X, Vec3 Y, Vec3 Z)
{
    /// <summary>The coordinates of a point along the axes, from the part's zero.</summary>
    public Vec3 ToPlane(Vec3 p) => new(Dot(X, p), Dot(Y, p), Dot(Z, p));

    public Vec3 ToPart(Vec3 p) => X * p.X + Y * p.Y + Z * p.Z;

    private static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
}
