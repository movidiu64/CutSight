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

    public bool IsEmpty => Vise is null && Clamps.Count == 0;

    /// <summary>Everything as one shape, with that of an STL when there is one. Null when there is nothing to show.</summary>
    /// <param name="stock">What the vise holds; without one the vise is left out.</param>
    public StlMesh? Mesh(StockBox? stock, StlMesh? more = null)
    {
        IEnumerable<StockBox> pieces = Vise is not null && stock is not null ? Vise.Jaws(stock).Concat(Clamps) : Clamps;
        var triangles = pieces.Where(p => p.IsValid).SelectMany(Triangles).ToList();
        if (triangles.Count == 0)
            return more;
        return new StlMesh(more is null ? triangles : [.. more.Triangles, .. triangles]);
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
        if (Clamps.Count > 0)
            parts.Add($"{Clamps.Count} {Clamps.Count:clamp|clamps}");
        return parts;
    }

    /// <summary>The comments that give this fixture, ready to paste into a program of this control and these units, a line for each piece.</summary>
    public IReadOnlyList<string> Comments(Dialect dialect, bool inch)
    {
        string N(double mm) => (inch ? mm / 25.4 : mm).ToString(inch ? "0.####" : "0.###", CultureInfo.InvariantCulture);
        var texts = new List<string>();
        if (Vise is { } v)
            texts.Add($"VISE {(v.AlongX ? "X" : "Y")} Z{N(v.Top)} W{N(v.Width)} T{N(v.Thickness)}" + (v.Centre is double c ? $" C{N(c)}" : ""));
        foreach (var clamp in Clamps)
        {
            texts.Add(clamp.Shape == StockShape.Cylinder
                ? $"CLAMP D{N(clamp.Diameter)} X{N(clamp.CentreX)} Y{N(clamp.CentreY)} Z{N(clamp.Min.Z)} Z{N(clamp.Max.Z)}"
                : $"CLAMP X{N(clamp.Min.X)} Y{N(clamp.Min.Y)} Z{N(clamp.Min.Z)} X{N(clamp.Max.X)} Y{N(clamp.Max.Y)} Z{N(clamp.Max.Z)}");
        }
        return [.. texts.Select(t => dialect.HeidenhainCycles ? $"; CUTSIGHT {t}" : $"(CUTSIGHT {t})")];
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
