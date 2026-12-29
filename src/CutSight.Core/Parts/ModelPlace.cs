using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Core.Parts;

/// <summary>
/// Where a model lies in a program, when its own zero is another one: the side that is up, how it is turned, and the point of the box round it
/// from which the zero of the program is counted. The same words as for the part of a program before (<see cref="PartPlace"/>), without a file.
/// </summary>
public static class ModelPlace
{
    /// <summary>What points are chosen on before anything else is said.</summary>
    /// <param name="stock">The stock of the program: the zero is taken to be on the same point of the model as of the stock.</param>
    /// <param name="lathe">The axis of the model is the axis of the lathe then.</param>
    /// <param name="model">The box round the model: on a lathe it lies along the direction that it can be round about.</param>
    public static PartPlace Usual(StockBox? stock, bool lathe = false, Bounds3? model = null)
    {
        if (lathe)
            return new("", model is { } box ? AlongTheAxis(box.Max - box.Min) : PartFace.Top, 0, new ZeroPoint(0, 0, 1));
        var zero = ZeroPoint.Usual;
        if (stock is { Size: { X: > 0, Y: > 0, Z: > 0 } size })
            zero = new(Side(stock.Min.X, size.X), Side(stock.Min.Y, size.Y), Side(stock.Min.Z, size.Z));
        return new("", PartFace.Top, 0, zero);

        static int Side(double min, double size) => -min / size is var at && at < 0.25 ? -1 : at > 0.75 ? 1 : 0;

        static PartFace AlongTheAxis(Vec3 size)
        {
            return Same(size.X, size.Y) ? PartFace.Top : Same(size.Y, size.Z) ? PartFace.Right : Same(size.X, size.Z) ? PartFace.Front : PartFace.Top;

            static bool Same(double a, double b) => Math.Abs(a - b) < 0.002 * Math.Max(a, b);
        }
    }

    /// <summary>The model as it lies in the program.</summary>
    public static StlMesh Placed(StlMesh model, PartPlace? place) => place is null ? model : model.Moved(place.From(model.Bounds));

    /// <summary>
    /// Where the model lies in a later clamping, when it was placed in an earlier one: it goes along with the part.
    /// </summary>
    /// <param name="place">Its place in the program before; null when it lies there as in its file.</param>
    /// <param name="next">How the part of that program stands in the later one, from its STOCK FROM comment.</param>
    /// <param name="left">The box round what that program leaves.</param>
    public static PartPlace Carried(StlMesh model, PartPlace? place, PartPlace next, Bounds3 left) =>
        PartPlace.Of((place?.From(model.Bounds) ?? Affine3.Identity).Then(next.From(left)), model.Bounds, next.IsSame ? place?.Zero : next.Zero);
}
