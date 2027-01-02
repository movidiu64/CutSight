using CutSight.Core.Geometry;

namespace CutSight.Core.Machining;

using Triangle = SurfaceTiles.Triangle;

/// <summary>A part of the stock's surface that is one plane, cylinder and so on.</summary>
/// <param name="Hollow">Of what is round: the material is around it.</param>
/// <param name="Tolerance">How near to the model its points were allowed to be.</param>
internal sealed record StockRegion(FaceModel Model, bool Hollow, double Tolerance, IReadOnlyList<SurfaceTiles.Triangle> Triangles)
{
    public Vec3 Out(Vec3 p) => Hollow ? Model.Normal(p) * -1 : Model.Normal(p);
}

// For an export: the faces without their outlines, which there are common to two of them.
public sealed partial class StockFaces
{
    /// <summary>How near its points are to a face that is exactly what it is taken for, mm.</summary>
    internal static double Finest => Tolerances[0];

    internal SurfaceTiles Tiles => _tiles;

    internal StockProbe Probe => probe;

    /// <summary>The largest face that a triangle of the drawn surface is a part of; null where the surface is none of the known ones.</summary>
    internal StockRegion? RegionOf(Triangle start, CancellationToken cancel)
    {
        var normal = NormalOf(start);
        var middle = MiddleOf(start);
        return RegionAt(start, Exact(middle, normal) ?? middle, normal, out _, cancel) is { } r ? new(r.Model, r.Hollow, r.Tolerance, r.Triangles.All) : null;
    }

    /// <summary>The surface exactly beside a point that is drawn; null where there is none, as at an edge.</summary>
    internal Vec3? ExactAt(Vec3 near, Vec3 normal) => Exact(near, normal);

    /// <summary>A point of the surface at a triangle and the direction out of the material there, exact; null at an edge.</summary>
    internal (Vec3 At, Vec3 Normal)? SampleOf(Triangle t) => SampleAt(MiddleOf(t), NormalOf(t)) is { } s ? (s.At, s.Normal) : null;

    /// <summary>The same beside any point, in a direction that is known roughly; <paramref name="room"/> is how far the surface goes on round it.</summary>
    internal (Vec3 At, Vec3 Normal)? SampleOf(Vec3 near, Vec3 normal, double room) => SampleAt(near, normal, Math.Min(room, _beside)) is { } s ? (s.At, s.Normal) : null;

    /// <summary>Whether the material ends at a point, to a distance.</summary>
    internal bool EndsAt(Vec3 p, Vec3 outwards, double within) => Solid(p - outwards * within) && !Solid(p + outwards * within);

    /// <summary>Whether both material and free space are nearer to a point than some distance.</summary>
    internal bool IsOnSurface(Vec3 p, double within)
    {
        bool solid = false, free = false;
        for (int k = 0; k < 26 && !(solid && free); k++)
        {
            int n = k < 13 ? k : k + 1; // of 27 around it, without the middle
            var way = new Vec3(n % 3 - 1, n / 3 % 3 - 1, n / 9 - 1);
            if (Solid(p + way.Unit() * within)) solid = true;
            else free = true;
        }
        // A sharp edge, such as that of a wall that runs out at an angle, can lie between those: then more places, evenly all round.
        const int More = 96;
        for (int k = 0; k < More && !(solid && free); k++)
        {
            double z = 1 - (2 * k + 1.0) / More, r = Math.Sqrt(1 - z * z), turn = k * Math.PI * (3 - Math.Sqrt(5));
            if (Solid(p + new Vec3(r * Math.Cos(turn), r * Math.Sin(turn), z) * within)) solid = true;
            else free = true;
        }
        return solid && free;
    }
}
