using CutSight.Core.Geometry;

namespace CutSight.Core.Machining;

/// <summary>A line round a face or round a hole in it, closed: its last point is beside the first.</summary>
/// <param name="Points">On the edge as the tools left it.</param>
/// <param name="Sharp">For each point, whether the face ends there at an edge; false where it goes over smoothly into another.</param>
public sealed record FaceLoop(IReadOnlyList<Vec3> Points, IReadOnlyList<bool> Sharp)
{
    /// <summary>For a point that is not sharp: what the face goes over into there, and which way that is.</summary>
    internal IReadOnlyList<(SurfaceTiles.Triangle Beside, Vec3 Outwards)?> Smooth { get; init; } = [];
}

/// <summary>One face of the cut stock: a plane, the side of a hole, a rounded corner.</summary>
/// <param name="Point">Where it was pointed at, exactly on the surface.</param>
/// <param name="Normal">The direction out of the material there.</param>
/// <param name="Hollow">Of what is round: the material is around it, as at a hole or an inside corner.</param>
/// <param name="Deviation">How far the surface that was cut is from <paramref name="Model"/> at most, mm: short lines instead of an arc, rows of a ball mill.</param>
/// <param name="Low">Where it starts along the axis of the model, from its centre; for a plane 0.</param>
/// <param name="Turn">How much of the way round the axis it covers, degrees; 360 all round.</param>
/// <param name="Corners">Three points for each triangle that is drawn of it, to show it.</param>
public sealed record StockFace(FaceModel Model, Vec3 Point, Vec3 Normal, bool Hollow, double Deviation, double Low, double High, double Turn,
    IReadOnlyList<Vec3> Corners, IReadOnlyList<FaceLoop> Loops)
{
    public FaceShape Shape => Model.Shape;

    public double Length => High - Low;

    /// <summary>Where it starts round the axis, radians from the first direction of <see cref="Across"/>, going round to the second.</summary>
    public double From { get; init; }

    /// <summary>Two directions across the axis of its model, or along it when it is a plane.</summary>
    public (Vec3 U, Vec3 V) Across => FaceFit.Across(Model.Axis);

    public bool IsAllRound => Turn >= 360;

    /// <summary>The direction out of the material at a point of it.</summary>
    public Vec3 Out(Vec3 p) => Shape == FaceShape.Free ? Normal : Hollow ? Model.Normal(p) * -1 : Model.Normal(p);

    internal SurfaceTiles.Set? Triangles { get; init; }
    internal double Tolerance { get; init; }
}
