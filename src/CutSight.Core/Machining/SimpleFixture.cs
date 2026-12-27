using System.Globalization;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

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
    /// <summary>The corners of a round piece: at least so many, and more where the flats between them would lie over 0.01 mm inside the circle.</summary>
    private static int Sides(double radius) => (int)Math.Clamp(Math.Ceiling(Math.PI / Math.Acos(1 - Math.Min(0.01 / radius, 0.5))), 48, 720);

    public static SimpleFixture None { get; } = new(null, []);

    /// <summary>What holds the part on a lathe, or the chuck of a rotary table (<see cref="Chuck.AlongX"/>).</summary>
    public Chuck? Chuck { get; init; }
    public Tailstock? Tailstock { get; init; }

    /// <summary>The chuck of the second spindle of a lathe: it holds the part from the right, and its face is where its jaws end, towards the main one.</summary>
    public Chuck? SecondChuck { get; init; }

    public bool IsEmpty => Vise is null && Clamps.Count == 0 && Chuck is null && Tailstock is null && SecondChuck is null;

    /// <summary>With the jaws of the second spindle closed on the part as the program has turned it by then.</summary>
    public SimpleFixture On(Toolpath path, StockBox? stock) =>
        SecondChuck is { IsValid: true } second ? this with { SecondChuck = second with { Holds = SecondHold.Diameter(path, stock, second) } } : this;

    /// <summary>A lathe with a second spindle: what stands at one of the two at a stage of the program, at its first place, and which triangles of it a tool runs into.</summary>
    /// <param name="struck">The same in the shape of the whole fixture.</param>
    public (StlMesh? Mesh, IReadOnlySet<int> Struck) MeshAt(SpindleStage stage, bool second, StockBox? stock, IReadOnlySet<int>? struck = null) =>
        !LatheFixture.IsThere(second ? LatheFixture.Part.SecondChuck : LatheFixture.Part.Chuck, stage) ? (null, new HashSet<int>())
            : LatheFixture.MeshOf(LatheFixture.Pieces(this, stock), second, LatheFixture.IsThere(LatheFixture.Part.Tailstock, stage), struck);

    /// <summary>Everything as one shape, with that of an STL when there is one. Null when there is nothing to show.</summary>
    /// <param name="stock">What the vise holds; without one the vise is left out.</param>
    /// <param name="table">The rotary table that a chuck along X stands on; null: such a chuck is about the bar.</param>
    public StlMesh? Mesh(StockBox? stock, StlMesh? more = null, RotaryTable? table = null)
    {
        if (Chuck is { AlongX: true })
            return Join(OnTable.Mesh(stock, more), TableChuck.Mesh(Chuck, stock, table));
        if (Chuck is not null || Tailstock is not null || SecondChuck is not null)
            return LatheFixture.Mesh(LatheFixture.Pieces(this, stock));
        IEnumerable<StockBox> pieces = Vise is not null && stock is not null ? Vise.Jaws(stock).Concat(Clamps) : Clamps;
        // Each piece by itself, also where two touch: one that is hit is marked without its neighbour.
        int own = more?.Triangles.Count ?? 0;
        var triangles = pieces.Where(p => p.IsValid).SelectMany((p, k) => Triangles(p).Select(t => (Triangle: t, Piece: own + k))).ToList();
        if (triangles.Count == 0)
            return more;
        return new StlMesh([.. more?.Triangles ?? [], .. triangles.Select(t => t.Triangle)], [.. more?.Pieces ?? [], .. triangles.Select(t => t.Piece)]);
    }

    /// <summary>What of it stands on the table by itself: all but the chuck.</summary>
    internal SimpleFixture OnTable => this with { Chuck = null };

    /// <summary>What holds the part, with the disc of a table C under it as the last piece.</summary>
    public static StlMesh? OnDisc(StlMesh? fixture, StockBox? disc) => Join(fixture, DiscMesh(disc));

    internal static StlMesh? DiscMesh(StockBox? disc) => disc is null ? null : new SimpleFixture(null, [disc]).Mesh(null);

    private static StlMesh? Join(StlMesh? first, StlMesh? second)
    {
        if (first is null || second is null)
            return first ?? second;
        int own = first.Pieces.Max() + 1;
        return new StlMesh([.. first.Triangles, .. second.Triangles], [.. first.Pieces, .. second.Pieces.Select(p => p + own)]);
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
            parts.Add(c.AlongX ? (LocalText)$"chuck Ø{c.Diameter / unit:0.###}, jaws to X{c.Face / unit:0.###}" : $"chuck Ø{c.Diameter / unit:0.###}, jaws to Z{c.Face / unit:0.###}");
        if (SecondChuck is { } c2)
            parts.Add($"chuck of the second spindle Ø{c2.Diameter / unit:0.###}, jaws to Z{c2.Face / unit:0.###}");
        if (Tailstock is { } t)
            parts.Add($"tailstock at Z{t.Rest / unit:0.###}");
        if (Clamps.Count > 0)
            parts.Add($"{Clamps.Count} {Clamps.Count:clamp|clamps}");
        return parts;
    }

    private static IEnumerable<(Vec3, Vec3, Vec3)> Triangles(StockBox piece)
    {
        double z0 = piece.Min.Z, z1 = piece.Max.Z;
        int sides = Sides(Math.Max(piece.Diameter / 2, 0.01));
        var outline = piece.Shape == StockShape.Cylinder
            ? Enumerable.Range(0, sides).Select(k => Math.Tau * k / sides)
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
