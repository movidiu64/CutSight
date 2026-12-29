using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>Shape of the raw material.</summary>
public enum StockShape
{
    /// <summary>Rectangular block, the box itself.</summary>
    Box,

    /// <summary>Round bar standing on its axis (parallel to Z), inscribed in the box in XY.</summary>
    Cylinder,

    /// <summary>Round bar lying along X, inscribed in the box in YZ, as a rotary table A holds it.</summary>
    Bar,

    /// <summary>A part already shaped (casting, earlier operation) from an STL: its top seen from above.</summary>
    Mesh,

    /// <summary>What other programs have left of their stock, in another clamping or in this one.</summary>
    Part,
}

/// <summary>
/// The raw material in program coordinates (mm): a block, or a round bar, standing or lying along X, whose
/// bounding box is <see cref="Min"/>–<see cref="Max"/>.
/// </summary>
public sealed record StockBox(Vec3 Min, Vec3 Max, StockShape Shape = StockShape.Box)
{
    /// <summary>Margin added around the cutting area by <see cref="Auto"/>, mm.</summary>
    public const double AutoMargin = 2;

    public Vec3 Size => Max - Min;

    public bool IsValid => Max.X - Min.X > 1e-6 && Max.Y - Min.Y > 1e-6 && Max.Z - Min.Z > 1e-6
        && (Shape != StockShape.Cylinder || Math.Abs((Max.X - Min.X) - (Max.Y - Min.Y)) < 1e-6)
        && (Shape != StockShape.Bar || Math.Abs((Max.Y - Min.Y) - (Max.Z - Min.Z)) < 1e-6)
        && (Shape != StockShape.Mesh || Mesh is not null) && (Shape != StockShape.Part || Part is not null) && Bore >= 0 && (Bore == 0 || Bore < Diameter);

    /// <summary>For <see cref="StockShape.Mesh"/>: the shape, in program coordinates.</summary>
    public CutSight.Core.Parts.StlMesh? Mesh { get; init; }

    /// <summary>For <see cref="StockShape.Part"/>: what the programs before have made of it.</summary>
    public CutPart? Part { get; init; }

    /// <summary>Stock shaped like a mesh (only its top, seen from above, counts).</summary>
    public static StockBox FromMesh(CutSight.Core.Parts.StlMesh mesh) =>
        new(mesh.Bounds.Min, mesh.Bounds.Max, StockShape.Mesh) { Mesh = mesh };

    /// <summary>A vertical round bar: centre in XY, diameter, and its Z range.</summary>
    public static StockBox Cylinder(double centreX, double centreY, double diameter, double zMin, double zMax) =>
        new(new Vec3(centreX - diameter / 2, centreY - diameter / 2, zMin),
            new Vec3(centreX + diameter / 2, centreY + diameter / 2, zMax), StockShape.Cylinder);

    /// <summary>A round bar lying along X: the middle in YZ, diameter, and its X range.</summary>
    public static StockBox Lying(double centreY, double centreZ, double diameter, double xMin, double xMax) =>
        new(new Vec3(xMin, centreY - diameter / 2, centreZ - diameter / 2),
            new Vec3(xMax, centreY + diameter / 2, centreZ + diameter / 2), StockShape.Bar);

    /// <summary>Diameter of the hole along the axis of a round bar; 0 for a full one.</summary>
    public double Bore { get; init; }

    public double CentreX => (Min.X + Max.X) / 2;

    public double CentreY => (Min.Y + Max.Y) / 2;

    public double CentreZ => (Min.Z + Max.Z) / 2;

    /// <summary>A round bar, standing or lying.</summary>
    public bool IsRound => Shape is StockShape.Cylinder or StockShape.Bar;

    /// <summary>Diameter of a round bar (its box is square across it).</summary>
    public double Diameter => Shape == StockShape.Bar ? Max.Z - Min.Z : Max.X - Min.X;

    /// <summary>Length of a round bar along its axis.</summary>
    public double Length => Shape == StockShape.Bar ? Max.X - Min.X : Max.Z - Min.Z;

    /// <summary>Whether a point in XY lies inside the material's outline.</summary>
    public bool ContainsXY(double x, double y)
    {
        if (x < Min.X || x > Max.X || y < Min.Y || y > Max.Y)
            return false;
        if (Shape != StockShape.Cylinder)
            return true; // the footprint of a mesh or of a cut part is worked out on the grid
        double dx = x - CentreX, dy = y - CentreY, r = Diameter / 2;
        return dx * dx + dy * dy <= r * r;
    }

    /// <summary>The smallest round bar, to whole mm, around a block (for "take the auto size").</summary>
    public StockBox AsCylinder()
    {
        if (Shape == StockShape.Cylinder)
            return this;
        double diameter = Math.Ceiling(Math.Sqrt(Size.X * Size.X + Size.Y * Size.Y));
        return Cylinder(CentreX, CentreY, diameter, Min.Z, Max.Z);
    }

    /// <summary>The same for a bar that lies along X, round the axis of the rotary table that holds it when there is one.</summary>
    public StockBox AsLyingBar(RotaryTable? table = null)
    {
        if (Shape == StockShape.Bar)
            return this;
        double y = table?.Y ?? CentreY, z = table?.Z ?? CentreZ;
        double farY = Math.Max(Max.Y - y, y - Min.Y), farZ = Math.Max(Max.Z - z, z - Min.Z);
        return Lying(y, z, Math.Ceiling(2 * Math.Sqrt(farY * farY + farZ * farZ)), Min.X, Max.X);
    }

    /// <summary>
    /// Feed rate from which feed moves are taken as linking ("high feed" instead of G0, as some
    /// CAM systems write): four times the usual feed (median, weighted by length) or more. They are left out
    /// of the automatic stock, as rapids are.
    /// </summary>
    internal static double LinkingFeed(Toolpath toolpath)
    {
        var feeds = new List<(double Feed, double Length)>();
        double total = 0;
        foreach (var move in toolpath.Moves)
        {
            if (move.NotCutting || move.IsRapid || move.Feed <= 0)
                continue;
            double length = move.Length;
            feeds.Add((move.Feed, length));
            total += length;
        }
        if (feeds.Count == 0 || total <= 0)
            return double.PositiveInfinity;
        feeds.Sort((a, b) => a.Feed.CompareTo(b.Feed));
        double half = total / 2, run = 0, median = feeds[^1].Feed;
        foreach (var (feed, length) in feeds)
        {
            run += length;
            if (run >= half)
            {
                median = feed;
                break;
            }
        }
        return median * 4;
    }

    /// <summary>
    /// The stock when none is set by hand: none when it is to come from another program and that one does not give it, the one the program gives (cut down by <see cref="Fitted"/> when it is far
    /// larger than what is cut, unless <paramref name="wholeBlank"/>), otherwise <see cref="Auto"/>.
    /// </summary>
    public static StockBox? Automatic(Toolpath toolpath, bool wholeBlank = false) =>
        toolpath.Settings?.StockIsMissing == true ? null
        : toolpath.IsTurning ? toolpath.Settings?.Stock is { Shape: StockShape.Cylinder } bar ? bar : TurnedStock.Automatic(toolpath)
        : (wholeBlank ? null : Fitted(toolpath)) ?? FromProgram(toolpath) ?? Auto(toolpath);

    /// <summary>The automatic stock as if the program had no CUTSIGHT comment for it: what is there when the comment is taken away.</summary>
    public static StockBox? WithoutComment(Toolpath toolpath, bool wholeBlank = false) =>
        toolpath.IsTurning ? TurnedStock.Automatic(toolpath) : (wholeBlank ? null : FittedBlank(toolpath)) ?? WrittenBlank(toolpath) ?? Auto(toolpath);

    /// <summary>That stock is a guess from what is cut.</summary>
    public static bool IsEstimatedWithoutComment(Toolpath toolpath, bool wholeBlank = false) =>
        toolpath.IsTurning || WrittenBlank(toolpath) is null || (!wholeBlank && FittedBlank(toolpath) is not null);

    /// <summary>How many times larger than the cuts, both ways, the blank of a program is taken for a size that every program gets.</summary>
    private const double OversizedRatio = 4;

    /// <summary>… and by how many mm at least: a small part with a single hole keeps its blank.</summary>
    private const double OversizedBy = 200;

    /// <summary>
    /// The part of the program's blank round the cuts, when the blank is so much larger, in X and in Y, that it
    /// can only be a size that every program gets; null when the blank is taken as it is. The top stays
    /// the one written. A stock from a CUTSIGHT comment is never changed.
    /// </summary>
    public static StockBox? Fitted(Toolpath toolpath) => toolpath.Settings?.Stock is null ? FittedBlank(toolpath) : null;

    private static StockBox? FittedBlank(Toolpath toolpath)
    {
        if (toolpath.IsTurning || WrittenBlank(toolpath) is not { } blank || Auto(toolpath) is not { } cuts)
            return null;
        if (!Oversized(blank.Size.X, cuts.Size.X) || !Oversized(blank.Size.Y, cuts.Size.Y))
            return null;
        var fitted = new StockBox(
            new Vec3(Math.Max(blank.Min.X, cuts.Min.X), Math.Max(blank.Min.Y, cuts.Min.Y), Math.Max(blank.Min.Z, cuts.Min.Z)),
            new Vec3(Math.Min(blank.Max.X, cuts.Max.X), Math.Min(blank.Max.Y, cuts.Max.Y), blank.Max.Z));
        return fitted.IsValid ? fitted : null;

        static bool Oversized(double blank, double cuts) => blank >= OversizedRatio * cuts && blank - cuts >= OversizedBy;
    }

    /// <summary>
    /// The stock of its CUTSIGHT comment, otherwise the blank written in the program. Null when there is none, or
    /// the program never cuts into the blank (it was written for another datum, or left over from another part).
    /// </summary>
    public static StockBox? FromProgram(Toolpath toolpath) => toolpath.Settings?.Stock ?? WrittenBlank(toolpath);

    private static StockBox? WrittenBlank(Toolpath toolpath)
    {
        if (toolpath.Blank is not { } blank || toolpath.IsWireEdm)
            return null;
        foreach (var move in toolpath.Moves)
        {
            if (move.NotCutting || move.IsRapid)
                continue;
            var reach = ArcMath.Bounds(move);
            double r = toolpath.ToolFor(move).CuttingRadius;
            if (reach.Min.Z < blank.Max.Z - 1e-6 && reach.Max.Z > blank.Min.Z - 1e-6
                && reach.Min.X - r < blank.Max.X && reach.Max.X + r > blank.Min.X
                && reach.Min.Y - r < blank.Max.Y && reach.Max.Y + r > blank.Min.Y)
                return new StockBox(blank.Min, blank.Max);
        }
        return null;
    }

    /// <summary>
    /// Enclose feed moves with room for the tool and a margin. For mills, use Z0 when
    /// cutting below zero, otherwise use the highest cutting level. Add backing below
    /// the deepest cut so even a flat drawing produces a valid stock box.
    /// </summary>
    public static StockBox? Auto(Toolpath toolpath)
    {
        // With the table never turned from A0 it is a program as any other.
        if (toolpath.TurnedTable is not null)
            return OnTable(toolpath);
        var reach = Bounds3.Empty;
        double radius = 0;
        double levelTop = double.NegativeInfinity, sideTop = double.NegativeInfinity;
        double linkingFeed = LinkingFeed(toolpath);
        foreach (var move in toolpath.Moves)
        {
            if (move.NotCutting || move.IsRapid || move.Feed >= linkingFeed)
                continue;
            reach = reach.Union(ArcMath.Bounds(move));
            radius = Math.Max(radius, toolpath.ToolFor(move).CuttingRadius);

            // Where the cutting is: moves that go sideways. A plunge or ramp starts above the material.
            double dx = move.End.X - move.Start.X, dy = move.End.Y - move.Start.Y;
            bool sideways = move.IsArc || dx * dx + dy * dy > 1e-12;
            if (!sideways || move is { Axes: not null, Frame: not null }) // with the tool leaning, its tip does not tell the height of a face
                continue;
            if (Math.Abs(move.End.Z - move.Start.Z) < 1e-6)
                levelTop = Math.Max(levelTop, move.End.Z);
            sideTop = Math.Max(sideTop, Math.Min(move.Start.Z, move.End.Z));
        }
        if (reach.IsEmpty)
            return null;

        if (toolpath.Wire is { } wire)
        {
            // A plate between the taper heights (TP / TN); 20 mm thick when they are not set.
            double z0 = wire.TableToProgram ?? reach.Min.Z, z1 = wire.TableToNext ?? z0;
            double bottomZ = Math.Min(z0, z1), topZ = Math.Max(z0, z1);
            if (topZ - bottomZ <= 1e-6)
                topZ = bottomZ + 20;
            // With taper the wire also reaches out on the other face.
            if (toolpath.TaperPath is { } taper)
            {
                foreach (var move in taper)
                {
                    if (!move.IsRapid && !move.NotCutting)
                        reach = reach.Union(ArcMath.Bounds(move));
                }
            }
            double margin = radius + 5;
            return new StockBox(new Vec3(reach.Min.X - margin, reach.Min.Y - margin, bottomZ),
                new Vec3(reach.Max.X + margin, reach.Max.Y + margin, topZ));
        }

        double low = reach.Min.Z;
        // Z0 on top of the part (the usual) when the program goes below it; otherwise (Z0 at the
        // bottom) the top is the highest level cut sideways.
        double top = low < -1e-6 ? 0
            : double.IsFinite(levelTop) ? levelTop
            : double.IsFinite(sideTop) ? sideTop
            : reach.Max.Z;
        // Raising the surface to enforce a minimum depth would put a rapid at Z0
        // inside the material and would also exaggerate real shallow cuts.
        double depth = top - low;
        double bottom = low - Math.Max(2, depth * 0.1);
        double grow = radius + AutoMargin;
        return new StockBox(
            new Vec3(reach.Min.X - grow, reach.Min.Y - grow, bottom),
            new Vec3(reach.Max.X + grow, reach.Max.Y + grow, top));
    }

    /// <summary>
    /// The stock on a rotary table: a bar round the axis when the table turns while it is cut, or when it is cut at odd angles, otherwise
    /// a block that is cut from its sides. Where the axis lies under Z0, the zero is on top of each side, as it is usual; otherwise a side
    /// is as high as the highest level that is cut sideways there. A side that is not cut lets in all the cuts.
    /// </summary>
    private static StockBox? OnTable(Toolpath toolpath)
    {
        var table = toolpath.TurnedTable!;
        var reach = Bounds3.Empty;
        double radius = 0, linkingFeed = LinkingFeed(toolpath), deepest = double.PositiveInfinity;
        bool turning = false;
        // Heights over the axis at A0, A90, A180, A270 and at all other angles: the highest level cut sideways, and the highest at all.
        double[] sideways = [.. Enumerable.Repeat(double.NegativeInfinity, 5)], highest = [.. sideways];
        foreach (var move in toolpath.Moves)
        {
            if (move.NotCutting || move.IsRapid || move.Feed >= linkingFeed)
                continue;
            reach = reach.Union(ArcMath.Bounds(move));
            radius = Math.Max(radius, toolpath.ToolFor(move).CuttingRadius);
            var rotary = move.Rotary;
            bool turns = rotary is { Turns: true };
            turning |= turns;
            double quarter = (rotary?.EndA ?? 0) / 90;
            int side = turns || Math.Abs(quarter - Math.Round(quarter)) > 1e-6 ? 4 : (int)(((long)Math.Round(quarter) % 4 + 4) % 4);
            var (a, b) = rotary is null ? (move.Start, move.End) : (rotary.OnMachine(move.Start, 0).Point, rotary.OnMachine(move.End, 1).Point);
            double low = Math.Min(a.Z, b.Z) - table.Z;
            deepest = Math.Min(deepest, low);
            highest[side] = Math.Max(highest[side], Math.Max(a.Z, b.Z) - table.Z);
            if (move.IsArc || turns || Math.Abs(b.X - a.X) + Math.Abs(b.Y - a.Y) > 1e-6)
                sideways[side] = Math.Max(sideways[side], low);
        }
        if (reach.IsEmpty)
            return null;
        double[] level = [.. sideways.Zip(highest, (s, h) => !double.IsFinite(h) ? h : table.Z < -1e-6 ? -table.Z : double.IsFinite(s) ? s : h)];
        double grow = radius + AutoMargin, from = reach.Min.X - grow, to = reach.Max.X + grow, most = Math.Round(level.Max(), 6);
        bool round = turning || (double.IsFinite(level[4]) && level.Take(4).Count(double.IsFinite) < 3);
        if (round && most > 1e-6)
            return Lying(table.Y, table.Z, 2 * most, from, to);
        // The sides as they stand at A0: above, in front, below, behind.
        double Side(int side, double otherwise) => double.IsFinite(level[side]) && level[side] > 0 ? level[side] : otherwise;
        double under = double.IsFinite(level[0]) ? Math.Max(2, (level[0] - deepest) * 0.1) : 2;
        double top = Side(0, reach.Max.Z - table.Z + grow), bottom = Side(2, Math.Max(table.Z - reach.Min.Z + under, 0));
        double front = Side(table.Reversed ? 3 : 1, table.Y - reach.Min.Y + grow), back = Side(table.Reversed ? 1 : 3, reach.Max.Y - table.Y + grow);
        var block = new StockBox(new Vec3(from, table.Y - front, table.Z - bottom), new Vec3(to, table.Y + back, table.Z + top));
        return block.IsValid ? block : null;
    }
}
