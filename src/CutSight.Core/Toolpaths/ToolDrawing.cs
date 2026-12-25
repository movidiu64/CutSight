namespace CutSight.Core.Toolpaths;

/// <summary>A point of a drawing, mm: to the right and up.</summary>
public readonly record struct DrawingPoint(double X, double Y);

/// <summary>An outline of a drawing and the part of the tool that it is.</summary>
public sealed record DrawingShape(IReadOnlyList<DrawingPoint> Outline, ToolPart Part);

/// <summary>
/// A tool as it is drawn beside its values, to scale: a lathe tool from above with the spindle axis to the right and X up, a tool that turns
/// from the side, a wire across. What lies behind comes first.
/// </summary>
/// <param name="From">The lower left corner of what is worth looking at; the shank goes on past it.</param>
/// <param name="To">The upper right corner.</param>
public sealed record ToolDrawing(IReadOnlyList<DrawingShape> Shapes, DrawingPoint From, DrawingPoint To)
{
    /// <param name="alone">Of a tool that turns only what stands out of its holder: with the holder a small picture tells nothing.</param>
    public static ToolDrawing Of(ToolDefinition tool, bool alone = false)
    {
        if (tool.Turning is { } insert)
            return OfTurning(insert);
        return tool.Shape == ToolShape.Wire ? OfWire(tool) : OfMilling(tool, alone);
    }

    private static ToolDrawing OfTurning(TurningTool tool)
    {
        static DrawingShape Shape(IReadOnlyList<TurnPoint> outline, ToolPart part) => new([.. outline.Select(p => new DrawingPoint(p.Z, p.R))], part);
        var (insert, shank, head) = (Shape(TurningOutline.Insert(tool), ToolPart.Cutter), Shape(TurningOutline.Shank(tool), ToolPart.Shank), Shape(TurningOutline.Head(tool), ToolPart.Shank));
        var (from, to) = Bounds([insert, head]);
        // A piece of the shank with it, on the side where it begins.
        double piece = 0.3 * Math.Max(to.X - from.X, to.Y - from.Y);
        var (low, high) = Bounds([shank]);
        bool across = high.X - low.X > high.Y - low.Y; // a bar
        double beside = across ? piece : double.MaxValue, above = across ? double.MaxValue : piece;
        from = new(Math.Min(from.X, Math.Max(low.X, from.X - beside)), Math.Min(from.Y, Math.Max(low.Y, from.Y - above)));
        to = new(Math.Max(to.X, Math.Min(high.X, to.X + beside)), Math.Max(to.Y, Math.Min(high.Y, to.Y + above)));
        return new([shank, .. head.Outline.Count > 2 ? new[] { head } : [], insert], from, to);
    }

    private static ToolDrawing OfMilling(ToolDefinition tool, bool alone)
    {
        var shapes = new List<DrawingShape>();
        var profile = tool.Profile();
        foreach (var part in new[] { ToolPart.Holder, ToolPart.Shank, ToolPart.Cutter })
        {
            // A part begins where the one under it ends: with its own first point.
            var side = profile.Where(p => p.Part == part).ToList();
            if (side.Count > 1)
                shapes.Add(new([.. side.Select(p => new DrawingPoint(p.Radius, p.Z)), .. side.AsEnumerable().Reverse().Where(p => p.Radius > 0).Select(p => new DrawingPoint(-p.Radius, p.Z))], part));
        }
        if (!alone && tool.HeldBy is { } holder)
        {
            double widest = Math.Max(tool.Diameter / 2, holder.Steps.Max(s => Math.Max(s.Diameter, s.UpperDiameter)) / 2);
            return new(shapes, new(-widest, 0), new(widest, tool.EffectiveStickOut + holder.Length));
        }
        double top = tool.EffectiveStickOut, half = Math.Max(tool.Diameter / 2, shapes[0].Outline.Where(p => p.Y <= top + 1e-6).Select(p => p.X).DefaultIfEmpty(0).Max());
        return new(shapes, new(-half, 0), new(half, 1.15 * top));
    }

    private static ToolDrawing OfWire(ToolDefinition tool)
    {
        static DrawingShape Circle(double radius, ToolPart part) =>
            new([.. Enumerable.Range(0, 48).Select(i => new DrawingPoint(radius * Math.Cos(i * Math.PI / 24), radius * Math.Sin(i * Math.PI / 24)))], part);
        double cut = tool.CuttingRadius;
        return new([.. tool.WireGap > 0 ? new[] { Circle(cut, ToolPart.Holder) } : [], Circle(tool.Diameter / 2, ToolPart.Cutter)], new(-cut, -cut), new(cut, cut));
    }

    private static (DrawingPoint From, DrawingPoint To) Bounds(IEnumerable<DrawingShape> shapes)
    {
        var points = shapes.SelectMany(s => s.Outline).ToList();
        return (new(points.Min(p => p.X), points.Min(p => p.Y)), new(points.Max(p => p.X), points.Max(p => p.Y)));
    }
}
