namespace CutSight.Core.Toolpaths;

/// <summary>
/// A cylinder or a cone of the outline of a tool or its holder, at heights over the tip, for what can stand in its way. All pieces of an outline
/// together are as wide as it is at each height.
/// </summary>
/// <param name="End">
/// Up to here the tool stays as wide as the piece is at its upper end, so that what is told is how far something stands in all of it; infinite when nothing
/// thinner comes over it. A piece that gets thinner ends at its top.
/// </param>
internal readonly record struct OutlinePiece(double Bottom, double Top, double RadiusBottom, double RadiusTop, double End)
{
    public double Radius => Math.Max(RadiusBottom, RadiusTop);

    /// <summary>A cylinder that goes on without end.</summary>
    public static OutlinePiece From(double radius, double bottom) => new(bottom, double.PositiveInfinity, radius, radius, double.PositiveInfinity);

    /// <summary>How high over its lower end it reaches as far out as a distance from the axis, which is no larger than its radius.</summary>
    public double RiseAt(double distance) => distance <= RadiusBottom ? 0 : (distance - RadiusBottom) / (RadiusTop - RadiusBottom) * (Top - Bottom);

    /// <summary>Up to which height over the tip it reaches as far out.</summary>
    public double EndAt(double distance) => distance <= RadiusTop || RadiusTop >= RadiusBottom ? End : Bottom + (RadiusBottom - distance) / (RadiusBottom - RadiusTop) * (Top - Bottom);

    /// <summary>Its lower and its upper half.</summary>
    public (OutlinePiece Lower, OutlinePiece Upper) Halves()
    {
        double middle = (Bottom + Top) / 2, radius = (RadiusBottom + RadiusTop) / 2;
        return (this with { Top = middle, RadiusTop = radius, End = RadiusTop >= RadiusBottom ? End : middle }, this with { Bottom = middle, RadiusBottom = radius });
    }

    /// <summary>The pieces of an outline, from the tip up, without those that are inside another. What is above it is taken to be as wide as its end.</summary>
    /// <param name="thinner">All round, mm.</param>
    public static List<OutlinePiece> Of(IReadOnlyList<FormSlab> outline, double thinner = 0)
    {
        var pieces = new List<OutlinePiece>();
        for (int i = 0; i < outline.Count; i++)
        {
            var s = outline[i];
            double low = s.RadiusBottom - thinner, high = s.RadiusTop - thinner, end = s.Top;
            if (Math.Max(low, high) <= 0)
                continue;
            if (high >= low - 1e-9)
            {
                int k = i + 1;
                while (k < outline.Count && Math.Min(outline[k].RadiusBottom, outline[k].RadiusTop) >= s.RadiusTop - 1e-6)
                    k++;
                end = k < outline.Count ? outline[k].Bottom : double.PositiveInfinity;
            }
            var piece = new OutlinePiece(s.Bottom, s.Top, Math.Max(0, low), Math.Max(0, high), end);
            if (!pieces.Exists(p => p.RadiusTop >= p.RadiusBottom && p.RadiusTop >= piece.Radius - 1e-6 && p.Top <= piece.Bottom + 1e-9 && p.End >= piece.End))
                pieces.Add(piece);
        }
        return pieces;
    }
}
