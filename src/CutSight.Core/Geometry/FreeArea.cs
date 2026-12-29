namespace CutSight.Core.Geometry;

/// <summary>A rectangle of a view in its pixels, y down.</summary>
public readonly record struct ViewArea(double Left, double Top, double Right, double Bottom)
{
    public double Width => Right - Left;
    public double Height => Bottom - Top;

    private bool Meets(ViewArea other) => Left < other.Right && other.Left < Right && Top < other.Bottom && other.Top < Bottom;

    /// <summary>The place in this area, clear of what lies over it, where something of that width and height is seen largest; all of it where there is none.</summary>
    public ViewArea LargestFor(double width, double height, IReadOnlyCollection<ViewArea> covered)
    {
        var area = this;
        // The best place reaches on each side to an edge of the area or of something that lies over it.
        List<double> Edges(double from, double to, IEnumerable<double> all) => [.. all.Append(from).Append(to).Where(e => e >= from && e <= to).Distinct().Order()];
        var xs = Edges(Left, Right, covered.SelectMany(c => new[] { c.Left, c.Right }));
        var ys = Edges(Top, Bottom, covered.SelectMany(c => new[] { c.Top, c.Bottom }));
        var places =
            from l in Enumerable.Range(0, xs.Count) from r in Enumerable.Range(l + 1, xs.Count - l - 1)
            from t in Enumerable.Range(0, ys.Count) from b in Enumerable.Range(t + 1, ys.Count - t - 1)
            select new ViewArea(xs[l], ys[t], xs[r], ys[b]);
        return places.Where(p => !covered.Any(p.Meets))
            .OrderByDescending(p => Math.Min(p.Width / Math.Max(width, 1e-9), p.Height / Math.Max(height, 1e-9)))
            .ThenByDescending(p => p.Width * p.Height).Select(p => (ViewArea?)p).FirstOrDefault() ?? area;
    }
}
