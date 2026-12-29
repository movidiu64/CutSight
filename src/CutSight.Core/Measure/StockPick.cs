using CutSight.Core.Geometry;
using CutSight.Core.Languages;
using CutSight.Core.Machining;

namespace CutSight.Core.Measure;

/// <summary>What is picked on the cut stock: a face, or an edge or corner of one.</summary>
/// <param name="Point">Where it was pointed at, on the face or the edge.</param>
/// <param name="Edge">The edge or corner; null when the face itself is meant.</param>
public sealed record StockPick(Vec3 Point, StockFace Face, StockEdge? Edge = null)
{
    /// <summary>What it is called; <paramref name="top"/> is the highest place left of the stock.</summary>
    public LocalText Name(double top) => Edge switch
    {
        { IsCorner: true, IsSmooth: true } => "End of the edge",
        { IsCorner: true } => "Corner",
        { IsCircle: true } => "Circle edge",
        { IsRound: true } => "Round edge",
        not null => "Edge",
        _ => Face.Shape switch
        {
            FaceShape.Plane when Face.Normal.Z > 0.9999 => Point.Z >= top - 1e-3 ? "Top" : "Floor",
            FaceShape.Plane when Face.Normal.Z < -0.9999 => "Underside",
            FaceShape.Plane when Math.Abs(Face.Normal.Z) < 1e-4 => "Wall",
            FaceShape.Plane => "Slope",
            FaceShape.Cylinder when Face.Hollow => IsHole ? "Hole" : "Inside radius",
            FaceShape.Cylinder => IsHole ? "Outside diameter" : "Outside radius",
            FaceShape.Cone => Face.Hollow ? "Inside cone" : "Outside cone",
            FaceShape.Sphere => "Sphere",
            FaceShape.Torus => Face.Hollow ? "Fillet" : "Rounded edge",
            _ => "Free surface",
        },
    };

    /// <summary>Its main size: a radius or a diameter, or how long a straight edge is; null when it has no single one.</summary>
    public (string Sign, double Value)? Size => Edge switch
    {
        { IsCorner: true } => null,
        { IsCircle: true } e => ("Ø", 2 * e.Radius),
        { IsRound: true } e => ("R", e.Radius),
        { } e => ("", e.Length),
        _ => Face.Shape switch
        {
            FaceShape.Cylinder => IsHole ? ("Ø", 2 * Face.Model.Radius) : ("R", Face.Model.Radius),
            FaceShape.Sphere => ("R", Face.Model.Radius),
            FaceShape.Torus => ("R", Face.Model.Round),
            _ => null,
        },
    };

    /// <summary>More than half round, a drawing gives its diameter.</summary>
    internal bool IsHole => Face.Turn > 200;
}
