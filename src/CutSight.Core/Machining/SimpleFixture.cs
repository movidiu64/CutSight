using System.Globalization;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Parts;

namespace CutSight.Core.Machining;

/// <summary>A vise that holds the stock between two jaws, placed by the stock itself. Sizes in mm.</summary>
/// <param name="AlongX">The jaws press along X (on the left and right side of the stock); otherwise along Y (front and back).</param>
/// <param name="Top">Z of the top of the jaws, in program coordinates.</param>
/// <param name="Width">Length of a jaw along the side of the stock.</param>
/// <param name="Thickness">Size of a jaw away from the stock.</param>
/// <param name="Centre">Middle of the jaws along the side of the stock, in program coordinates; null: the middle of the stock.</param>
public sealed record Vise(bool AlongX, double Top, double Width, double Thickness, double? Centre = null)
{
    public bool IsValid => double.IsFinite(Top) && Width > 0 && Thickness > 0;

    /// <summary>
    /// What to say when the jaws stand beside the stock, or hold less than half of what they could: a wrong place of their middle.
    /// A stock longer than the jaws is normal. Null when they hold it, or stand under it (<see cref="Jaws"/>).
    /// </summary>
    public LocalText? Misplaced(StockBox stock)
    {
        if (Jaws(stock) is not [var jaw, _])
            return null;
        var (from, to, min, max) = AlongX ? (jaw.Min.Y, jaw.Max.Y, stock.Min.Y, stock.Max.Y) : (jaw.Min.X, jaw.Max.X, stock.Min.X, stock.Max.X);
        string axis = AlongX ? "Y" : "X";
        double held = Math.Min(to, max) - Math.Max(from, min), could = Math.Min(Width, max - min);
        // A round stock touches a jaw only at its middle.
        double touch = (min + max) / 2;
        if (held <= 1e-6 || (stock.Shape == StockShape.Cylinder && (touch < from || touch > to)))
            return $"The jaws of the vise do not touch the stock: they go from {axis}{from:0.###} to {axis}{to:0.###} mm, the stock from {axis}{min:0.###} to {axis}{max:0.###} mm. Is the middle of the jaws right (C in the VISE comment)?";
        return held < could / 2
            ? (LocalText)$"The jaws of the vise hold only {held:0.###} mm of the stock, and could hold {could:0.###} mm: they go from {axis}{from:0.###} to {axis}{to:0.###} mm. Is the middle of the jaws right (C in the VISE comment)?"
            : null;
    }

    /// <summary>The two jaws on a stock; none when their top is not above its bottom.</summary>
    public IReadOnlyList<StockBox> Jaws(StockBox stock)
    {
        var (min, max) = (stock.Min, stock.Max);
        if (!IsValid || Top <= min.Z + 1e-6)
            return [];
        if (AlongX)
        {
            double y = Centre ?? (min.Y + max.Y) / 2;
            return
            [
                new(new Vec3(min.X - Thickness, y - Width / 2, min.Z), new Vec3(min.X, y + Width / 2, Top)),
                new(new Vec3(max.X, y - Width / 2, min.Z), new Vec3(max.X + Thickness, y + Width / 2, Top)),
            ];
        }
        double x = Centre ?? (min.X + max.X) / 2;
        return
        [
            new(new Vec3(x - Width / 2, min.Y - Thickness, min.Z), new Vec3(x + Width / 2, min.Y, Top)),
            new(new Vec3(x - Width / 2, max.Y, min.Z), new Vec3(x + Width / 2, max.Y + Thickness, Top)),
        ];
    }
}

/// <summary>
/// A fixture from a few sizes, without a drawing of it: a vise and clamps, each clamp a block or a round piece (a bolt)
/// in program coordinates, mm.
/// </summary>
public sealed record SimpleFixture(Vise? Vise, IReadOnlyList<StockBox> Clamps)
{
    private const int Sides = 48;

    public static SimpleFixture None { get; } = new(null, []);

    /// <summary>What holds the part on a lathe.</summary>
    public Chuck? Chuck { get; init; }
    public Tailstock? Tailstock { get; init; }

    public bool IsEmpty => Vise is null && Clamps.Count == 0 && Chuck is null && Tailstock is null;

    /// <summary>Everything as one shape, with that of an STL when there is one. Null when there is nothing to show.</summary>
    /// <param name="stock">What the vise holds; without one the vise is left out.</param>
    public StlMesh? Mesh(StockBox? stock, StlMesh? more = null)
    {
        if (Chuck is not null || Tailstock is not null)
            return LatheFixture.Mesh(LatheFixture.Pieces(this, stock));
        IEnumerable<StockBox> pieces = Vise is not null && stock is not null ? Vise.Jaws(stock).Concat(Clamps) : Clamps;
        // Each piece by itself, also where two touch: one that is hit is marked without its neighbour.
        int own = more?.Triangles.Count ?? 0;
        var triangles = pieces.Where(p => p.IsValid).SelectMany((p, k) => Triangles(p).Select(t => (Triangle: t, Piece: own + k))).ToList();
        if (triangles.Count == 0)
            return more;
        return new StlMesh([.. more?.Triangles ?? [], .. triangles.Select(t => t.Triangle)], [.. more?.Pieces ?? [], .. triangles.Select(t => t.Piece)]);
    }

    /// <summary>In a few words, for the setup sheet.</summary>
    public IReadOnlyList<LocalText> Describe(bool inch)
    {
        var parts = new List<LocalText>();
        if (Vise is { } v)
        {
            double top = Math.Round(inch ? v.Top / 25.4 : v.Top, inch ? 4 : 3);
            parts.Add(v.AlongX ? (LocalText)$"vise along X, top of the jaws Z{top}" : $"vise along Y, top of the jaws Z{top}");
        }
        double unit = inch ? 25.4 : 1;
        if (Chuck is { } c)
            parts.Add($"chuck Ø{c.Diameter / unit:0.###}, jaws to Z{c.Face / unit:0.###}");
        if (Tailstock is { } t)
            parts.Add($"tailstock at Z{t.Rest / unit:0.###}");
        if (Clamps.Count > 0)
            parts.Add($"{Clamps.Count} {Clamps.Count:clamp|clamps}");
        return parts;
    }

    private static IEnumerable<(Vec3, Vec3, Vec3)> Triangles(StockBox piece)
    {
        double z0 = piece.Min.Z, z1 = piece.Max.Z;
        var outline = piece.Shape == StockShape.Cylinder
            ? Enumerable.Range(0, Sides).Select(k => Math.Tau * k / Sides)
                .Select(a => (X: piece.CentreX + piece.Diameter / 2 * Math.Cos(a), Y: piece.CentreY + piece.Diameter / 2 * Math.Sin(a))).ToArray()
            : [(X: piece.Min.X, Y: piece.Min.Y), (piece.Max.X, piece.Min.Y), (piece.Max.X, piece.Max.Y), (piece.Min.X, piece.Max.Y)];
        for (int k = 0; k < outline.Length; k++)
        {
            var (a, b) = (outline[k], outline[(k + 1) % outline.Length]);
            Vec3 a0 = new(a.X, a.Y, z0), b0 = new(b.X, b.Y, z0), a1 = new(a.X, a.Y, z1), b1 = new(b.X, b.Y, z1);
            yield return (a0, b0, b1);
            yield return (a0, b1, a1);
            if (k == 0 || k == outline.Length - 1)
                continue; // the top and the bottom are fans from the first corner
            yield return (new Vec3(outline[0].X, outline[0].Y, z1), a1, b1);
            yield return (new Vec3(outline[0].X, outline[0].Y, z0), b0, a0);
        }
    }
}
