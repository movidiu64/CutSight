using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Core.Solids;

/// <summary>A corner of a solid, common to all the edges that end there.</summary>
public sealed class SolidCorner(Vec3 at)
{
    public Vec3 At { get; } = at;
}

public abstract record SolidCurve;

public sealed record SolidLine : SolidCurve
{
    public static readonly SolidLine Straight = new();
}

/// <summary>It runs from the first corner of its edge to the second one counterclockwise round the axis; all round when they are the same.</summary>
public sealed record SolidCircle(Vec3 Centre, Vec3 Axis, double Radius) : SolidCurve;

/// <summary>Any other curve: through points, with its direction at each (1 long), and how far along the curve they are.</summary>
public sealed record SolidSpline(IReadOnlyList<Vec3> Points, IReadOnlyList<Vec3> Directions, IReadOnlyList<double> Along) : SolidCurve
{
    /// <summary>The curve between the points as one of degree 3: its poles, and its knots, each to be taken as often as told.</summary>
    public (List<Vec3> Poles, List<(double At, int Times)> Knots) Bent()
    {
        var poles = new List<Vec3> { Points[0] };
        var knots = new List<(double, int)>();
        for (int k = 0; k < Points.Count; k++)
        {
            bool isEnd = k == 0 || k == Points.Count - 1;
            if (k > 0) poles.Add(Points[k] - Directions[k] * ((Along[k] - Along[k - 1]) / 3));
            if (k < Points.Count - 1) poles.Add(Points[k] + Directions[k] * ((Along[k + 1] - Along[k]) / 3));
            knots.Add((Along[k], isEnd ? 4 : 2));
        }
        poles.Add(Points[^1]);
        return (poles, knots);
    }

    /// <summary>The place in the middle of a stretch.</summary>
    public Vec3 Middle(int k) => (Points[k] + Points[k + 1]) * 0.5 + (Directions[k] - Directions[k + 1]) * ((Along[k + 1] - Along[k]) / 8);
}

/// <summary>The line where two faces meet.</summary>
public sealed class SolidEdge(SolidCorner a, SolidCorner b, SolidCurve curve)
{
    public SolidCorner A { get; } = a;
    public SolidCorner B { get; } = b;
    public SolidCurve Curve { get; } = curve;
}

/// <summary>A face of a solid.</summary>
/// <param name="Hollow">The direction out of the material is against that of the model.</param>
/// <param name="Loops">The lines round it, each counterclockwise seen from outside: its edges, and whether they are gone along from A to B.</param>
public sealed record SolidFace(FaceModel Model, bool Hollow, IReadOnlyList<IReadOnlyList<(SolidEdge Edge, bool Forward)>> Loops)
{
    /// <summary>The point of a cone, or of a round that is larger than the circle it goes along, where that is on the face: it has no edge there.</summary>
    public SolidCorner? Tip { get; init; }
}

/// <summary>A body: the faces round it, and those round each space that is closed in it.</summary>
public sealed record SolidBody(IReadOnlyList<SolidFace> Faces, IReadOnlyList<IReadOnlyList<SolidFace>> Hollows);

/// <summary>What is left of the stock as solid bodies with real faces.</summary>
/// <param name="Within">How far an edge may be from the faces it lies on, mm.</param>
/// <param name="Facets">How many of the faces are small flat pieces of a freely curved surface.</param>
/// <param name="FacetsWithin">How far these may be from that surface, mm.</param>
public sealed record SolidShape(IReadOnlyList<SolidBody> Bodies, double Within, int Facets, double FacetsWithin)
{
    public IEnumerable<SolidFace> Faces => Bodies.SelectMany(b => b.Hollows.Prepend(b.Faces)).SelectMany(f => f);
}
