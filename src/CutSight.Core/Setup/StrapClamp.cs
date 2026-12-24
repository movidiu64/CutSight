using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Core.Setup;

/// <summary>The side of the stock that a clamp comes from, seen from above.</summary>
public enum ClampSide
{
    Left,
    Right,
    Front,
    Back,
}

/// <summary>
/// A strap clamp: a bar on the edge of the stock, a block under its other end and a bolt between them. In the program it is three CLAMP
/// comments, which <see cref="ClampItem.Read"/> puts together again. Sizes in mm.
/// </summary>
/// <param name="At">Its middle along the side, in program coordinates.</param>
/// <param name="Over">How far it reaches over the stock.</param>
/// <param name="Height">Of the bar, above the stock.</param>
public sealed record StrapClamp(ClampSide Side, double At, double Over = 16, double Width = 30, double Length = 70, double Height = 14, double Bolt = 12)
{
    /// <summary>How deep the block under the far end is, and how far the bolt stands out above the bar.</summary>
    private const double Heel = 16, BoltAbove = 12;

    /// <summary>Along X at the left and right side, along Y at the front and back.</summary>
    public bool AlongX => Side is ClampSide.Left or ClampSide.Right;

    private bool AtLower => Side is ClampSide.Left or ClampSide.Front;

    public bool IsValid => Over > 0 && Width > 0 && Height > 0 && Bolt > 0 && Length >= Over + Heel + Bolt;

    /// <summary>Where the side of the stock is, at the middle of the clamp.</summary>
    public double Edge(StockBox stock)
    {
        double from = AlongX ? stock.Min.X : stock.Min.Y, to = AlongX ? stock.Max.X : stock.Max.Y;
        if (stock.Shape == StockShape.Cylinder)
        {
            double off = At - (AlongX ? stock.CentreY : stock.CentreX), r = stock.Diameter / 2, half = Math.Sqrt(Math.Max(0, r * r - off * off));
            (from, to) = ((from + to) / 2 - half, (from + to) / 2 + half);
        }
        return AtLower ? from : to;
    }

    /// <summary>The bar, the block and the bolt.</summary>
    public IReadOnlyList<StockBox> Pieces(StockBox stock)
    {
        double edge = Edge(stock), way = AtLower ? 1 : -1; // towards the stock
        double tip = edge + way * Over, end = tip - way * Length, bolt = edge - way * ((Length - Over - Heel) / 2), low = stock.Min.Z, top = stock.Max.Z;
        // The bolt between the block and the edge of the stock.
        return
        [
            Block(tip, end, top, top + Height), Block(end, end + way * Heel, low, top),
            StockBox.Cylinder(AlongX ? bolt : At, AlongX ? At : bolt, Bolt, low, top + Height + BoltAbove),
        ];

        StockBox Block(double a, double b, double z0, double z1)
        {
            var (from, to) = (Math.Min(a, b), Math.Max(a, b));
            return AlongX ? new(new Vec3(from, At - Width / 2, z0), new Vec3(to, At + Width / 2, z1)) : new(new Vec3(At - Width / 2, from, z0), new Vec3(At + Width / 2, to, z1));
        }
    }

    /// <summary>The same clamp at the opposite side.</summary>
    public StrapClamp Mirrored(StockBox stock)
    {
        var side = Side switch { ClampSide.Left => ClampSide.Right, ClampSide.Right => ClampSide.Left, ClampSide.Front => ClampSide.Back, _ => ClampSide.Front };
        return this with { Side = side, At = Within(stock, At) };
    }

    /// <summary>A place along the side at which the whole width of the clamp is on the stock, where that can be.</summary>
    public double Within(StockBox stock, double at)
    {
        double from = AlongX ? stock.Min.Y : stock.Min.X, to = AlongX ? stock.Max.Y : stock.Max.X, half = Width / 2;
        return to - from <= Width ? (from + to) / 2 : Math.Clamp(at, from + half, to - half);
    }

    /// <summary>A new clamp where the stock was clicked: on the side that is nearest.</summary>
    public static StrapClamp Near(StockBox stock, double x, double y)
    {
        var side = new[] { (ClampSide.Left, x - stock.Min.X), (ClampSide.Right, stock.Max.X - x), (ClampSide.Front, y - stock.Min.Y), (ClampSide.Back, stock.Max.Y - y) }.MinBy(s => s.Item2).Item1;
        var clamp = new StrapClamp(side, 0);
        double at = Math.Round(clamp.AlongX ? y : x);
        double least = Math.Min(stock.Size.X, stock.Size.Y);
        clamp = clamp with { Over = Math.Min(16, Math.Max(3, Math.Round(least / 5))) };
        return clamp with { At = clamp.Within(stock, at) };
    }

    /// <summary>The clamp that has these three pieces, or null. The stock tells how far it reaches over it.</summary>
    internal static StrapClamp? From(StockBox bar, StockBox heel, StockBox bolt, StockBox stock)
    {
        if (bar.Shape != StockShape.Box || heel.Shape != StockShape.Box || bolt.Shape != StockShape.Cylinder || !Same(bar.Min.Z, heel.Max.Z))
            return null;
        bool alongX = Same(bar.Min.Y, heel.Min.Y) && Same(bar.Max.Y, heel.Max.Y), alongY = Same(bar.Min.X, heel.Min.X) && Same(bar.Max.X, heel.Max.X);
        if (alongX == alongY)
            return null;
        bool lower = alongX ? Same(bar.Min.X, heel.Min.X) : Same(bar.Min.Y, heel.Min.Y);
        var side = alongX ? lower ? ClampSide.Left : ClampSide.Right : lower ? ClampSide.Front : ClampSide.Back;
        var clamp = new StrapClamp(side, alongX ? (bar.Min.Y + bar.Max.Y) / 2 : (bar.Min.X + bar.Max.X) / 2, 0, alongX ? bar.Size.Y : bar.Size.X, alongX ? bar.Size.X : bar.Size.Y,
            bar.Size.Z, bolt.Diameter);
        double edge = clamp.Edge(stock), over = side switch { ClampSide.Left => bar.Max.X - edge, ClampSide.Right => edge - bar.Min.X, ClampSide.Front => bar.Max.Y - edge, _ => edge - bar.Min.Y };
        clamp = clamp with { Over = Math.Round(over, 3) };
        return clamp.IsValid && clamp.Pieces(stock).Zip([bar, heel, bolt]).All(p => p.First.Shape == p.Second.Shape && Near(p.First.Min, p.Second.Min) && Near(p.First.Max, p.Second.Max)) ? clamp : null;

        // The comments have three decimals (four in inches).
        static bool Same(double a, double b) => Math.Abs(a - b) < 0.005;
        static bool Near(Vec3 a, Vec3 b) => Same(a.X, b.X) && Same(a.Y, b.Y) && Same(a.Z, b.Z);
    }
}

/// <summary>One clamp of the setup: a strap clamp, which stays on the edge of the stock, or a block or bolt of its own.</summary>
public sealed record ClampItem(StrapClamp? Strap, IReadOnlyList<StockBox> Pieces)
{
    public static ClampItem Of(StrapClamp strap, StockBox stock) => new(strap, strap.Pieces(stock));

    /// <summary>The clamps of a program: three pieces that make a strap clamp are one.</summary>
    public static IReadOnlyList<ClampItem> Read(IReadOnlyList<StockBox> pieces, StockBox? stock)
    {
        var items = new List<ClampItem>();
        for (int i = 0; i < pieces.Count; i++)
        {
            if (stock is not null && i + 2 < pieces.Count && StrapClamp.From(pieces[i], pieces[i + 1], pieces[i + 2], stock) is { } strap)
            {
                items.Add(new(strap, [pieces[i], pieces[i + 1], pieces[i + 2]]));
                i += 2;
                continue;
            }
            items.Add(new(null, [pieces[i]]));
        }
        return items;
    }

    /// <summary>On another stock: a clamp goes with the edge or the side it stands at.</summary>
    public ClampItem On(StockBox stock, StockBox from) =>
        Strap is null ? Moved(FixtureFit.Shift(Bounds, from, stock)) : Of(Strap with { At = Strap.Within(stock, Strap.At) }, stock);

    /// <summary>A block of its own moved along the axes.</summary>
    public ClampItem Moved(Vec3 by) => new(null, [.. Pieces.Select(p => p with { Min = p.Min + by, Max = p.Max + by })]);

    public Bounds3 Bounds => Pieces.Aggregate(Bounds3.Empty, (b, p) => b.Union(new Bounds3(p.Min, p.Max)));
}
