namespace CutSight.Core.Geometry;

/// <summary>An axis-aligned bounding box. <see cref="Empty"/> contains nothing until a point is added.</summary>
public readonly record struct Bounds3(Vec3 Min, Vec3 Max)
{
    public static readonly Bounds3 Empty = new(
        new Vec3(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity),
        new Vec3(double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity));

    public bool IsEmpty => Min.X > Max.X || Min.Y > Max.Y || Min.Z > Max.Z;

    public Vec3 Center => IsEmpty ? Vec3.Zero : (Min + Max) * 0.5;

    public Vec3 Size => IsEmpty ? Vec3.Zero : Max - Min;

    public Bounds3 Include(Vec3 p) => IsEmpty ? new Bounds3(p, p) : new Bounds3(Vec3.Min(Min, p), Vec3.Max(Max, p));

    public Bounds3 Union(Bounds3 other) =>
        other.IsEmpty ? this : IsEmpty ? other : new Bounds3(Vec3.Min(Min, other.Min), Vec3.Max(Max, other.Max));
}
