namespace CutSight.Core.Toolpaths;

/// <summary>Changes one thing of a lathe tool and lets the rest follow: another shape takes a holder that it goes into, another holder its shank.</summary>
public static class TurningToolEdit
{
    /// <summary>A common tool of a kind, to start from.</summary>
    public static TurningTool New(TurningToolKind kind, bool inside, bool face = false)
    {
        if (kind != TurningToolKind.Insert)
        {
            return kind == TurningToolKind.Groove
                ? new TurningTool(kind, 0.2, inside ? 2 : null, Width: 3) { Inside = inside, Face = face, Shank = inside ? 16 : 20, StickOut = inside ? 40 : 15 }
                : new TurningTool(kind, Angle: 60) { Inside = inside, Shank = inside ? 16 : 20, StickOut = inside ? 40 : null };
        }
        var insert = InsertCode.Usual('C', clearance: inside);
        return new TurningTool(kind, Tip: inside ? 2 : null) { Inside = inside, StickOut = inside ? 50 : null }
            .WithInsert(insert).WithHolder(UsualStyle(insert, inside), 'R', inside ? 16 : 25);
    }

    /// <summary>Another insert. The holder keeps its style where the insert can cut in it, and gets the usual one where it cannot.</summary>
    public static TurningTool WithInsert(this TurningTool tool, InsertCode insert)
    {
        bool same = tool.Insert?.Shape == insert.Shape;
        tool = tool with { Insert = insert, Angle = insert.Angle, Edge = insert.Edge, NoseRadius = insert.NoseRadius, Approach = same ? tool.Approach : null };
        if (tool.Holder is not { } holder || (holder.Shape == insert.Shape && holder.Clearance == insert.Clearance && holder.InsertSize == insert.Size))
            return tool;
        return tool.WithHolder(InsertHolder.Fits(holder.Style, insert.Angle, holder.IsBar) ? holder.Style : UsualStyle(insert, holder.IsBar), holder.Hand, tool.Shank ?? holder.Shank);
    }

    /// <summary>The nose radius: in the code of the insert where it has one, which goes in tenths of a millimetre.</summary>
    public static TurningTool WithNose(this TurningTool tool, double? radius) => tool with
    {
        NoseRadius = radius,
        Insert = tool.Insert is { Shape: not 'R' } insert && radius is > 0 and < 9.9 && Math.Abs(insert.NoseRadius - radius.Value) > 1e-6 ? insert.WithRadius(radius.Value) : tool.Insert,
    };

    /// <summary>The holder in a style, null for one that is not known. An angle and lengths given by hand were those of the holder before.</summary>
    public static TurningTool WithHolder(this TurningTool tool, HolderStyle? style, char hand, double? shank)
    {
        tool = tool with { Approach = null, HeadOffset = null, HeadLength = null, Shank = shank };
        if (style is null || tool.Insert is not { } insert)
            return tool with { Holder = null };
        double size = shank ?? (tool.Inside ? 16 : 25);
        return tool with { Holder = InsertHolder.For(insert, style, hand, tool.Inside, size), Shank = size };
    }

    /// <summary>The styles of holders that this insert can cut in.</summary>
    public static IReadOnlyList<HolderStyle> StylesFor(TurningTool tool) =>
        [.. InsertHolder.Styles.Where(s => InsertHolder.Fits(s, tool.Angle ?? TurningOutline.AssumedAngle, tool.Inside))];

    /// <summary>The style that an insert of this shape is mostly held in.</summary>
    public static HolderStyle UsualStyle(InsertCode insert, bool bar)
    {
        string letters = insert.Shape switch
        {
            'C' or 'W' or 'A' or 'B' or 'E' or 'M' => "L", 'D' or 'V' or 'K' => "JU", 'T' => "JF", 'R' => "DS", _ => "",
        } + "SDFK";
        return letters.Select(l => InsertHolder.Styles.First(s => s.Letter == l)).FirstOrDefault(s => InsertHolder.Fits(s, insert.Angle, bar))
            ?? InsertHolder.Styles.First(s => s.Letter == 'S');
    }
}
