using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Core.Setup;

/// <summary>Changes a block or a bar by one size, one face or its zero point. Axes: 0 X, 1 Y, 2 Z. Sizes in mm.</summary>
public static class StockEdit
{
    /// <summary>The thinnest that a face can be moved to.</summary>
    public const double Least = 0.5;

    public static double On(Vec3 p, int axis) => axis switch { 0 => p.X, 1 => p.Y, _ => p.Z };

    public static Vec3 With(Vec3 p, int axis, double value) => axis switch { 0 => p with { X = value }, 1 => p with { Y = value }, _ => p with { Z = value } };

    /// <summary>One face goes to a place, the others stay. A side of a round bar changes its diameter, about its centre.</summary>
    public static StockBox MoveFace(StockBox stock, int axis, bool upper, double to)
    {
        if (stock.Shape == StockShape.Cylinder && axis < 2)
        {
            double centre = axis == 0 ? stock.CentreX : stock.CentreY;
            return WithDiameter(stock, 2 * (upper ? to - centre : centre - to));
        }
        if (stock.Shape == StockShape.Bar && axis > 0)
        {
            double centre = axis == 1 ? stock.CentreY : stock.CentreZ;
            return WithDiameter(stock, 2 * (upper ? to - centre : centre - to));
        }
        return upper ? stock with { Max = With(stock.Max, axis, Math.Max(to, On(stock.Min, axis) + Least)) }
            : stock with { Min = With(stock.Min, axis, Math.Min(to, On(stock.Max, axis) - Least)) };
    }

    public static StockBox WithDiameter(StockBox bar, double diameter)
    {
        diameter = Math.Max(diameter, Math.Max(Least, bar.Bore + Least));
        return (bar.Shape == StockShape.Bar ? StockBox.Lying(bar.CentreY, bar.CentreZ, diameter, bar.Min.X, bar.Max.X)
            : StockBox.Cylinder(bar.CentreX, bar.CentreY, diameter, bar.Min.Z, bar.Max.Z)) with { Bore = bar.Bore };
    }

    /// <summary>Another size along an axis; the point at <paramref name="anchor"/> (0 = lower face, 0.5 = middle, 1 = upper face) stays.</summary>
    public static StockBox Resize(StockBox stock, int axis, double size, double anchor)
    {
        if ((stock.Shape == StockShape.Cylinder && axis < 2) || (stock.Shape == StockShape.Bar && axis > 0))
            return WithDiameter(stock, size);
        double from = On(stock.Min, axis), to = On(stock.Max, axis), still = from + (to - from) * anchor;
        size = Math.Max(size, Least);
        return stock with { Min = With(stock.Min, axis, still - size * anchor), Max = With(stock.Max, axis, still + size * (1 - anchor)) };
    }

    /// <summary>
    /// The stock moved so that the program zero lies in a point of it, seen from above (0 = left or front, 0.5 = middle, 1 = right or back),
    /// or away from that point by an offset.
    /// </summary>
    public static StockBox ZeroAt(StockBox stock, double anchorX, double anchorY, double offsetX = 0, double offsetY = 0)
    {
        var size = stock.Size;
        return MovedTo(stock, new Vec3(-size.X * anchorX - offsetX, -size.Y * anchorY - offsetY, stock.Min.Z));
    }

    /// <summary>Where the program zero lies, from a point of the stock.</summary>
    public static (double X, double Y) ZeroFrom(StockBox stock, double anchorX, double anchorY) =>
        (0.0 - (stock.Min.X + stock.Size.X * anchorX), 0.0 - (stock.Min.Y + stock.Size.Y * anchorY));

    /// <summary>The point of the stock, of the nine at its corners, edges and middle, that the program zero is nearest to.</summary>
    public static (double X, double Y) NearestAnchor(StockBox stock)
    {
        return (Nearest(stock.Min.X, stock.Size.X), Nearest(stock.Min.Y, stock.Size.Y));

        static double Nearest(double from, double size) => new[] { 0, 0.5, 1 }.MinBy(a => Math.Abs(from + size * a));
    }

    public static StockBox MovedTo(StockBox stock, Vec3 min)
    {
        var size = stock.Size;
        return stock with { Min = min, Max = min + size };
    }

    /// <summary>A block round what a bar or a mesh takes, to go on from.</summary>
    public static StockBox AsBlock(StockBox stock) => new(stock.Min, stock.Max);
}
