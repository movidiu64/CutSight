namespace CutSight.Desktop;

/// <summary>Short ways to draw and to reckon with places on the screen.</summary>
internal static class Drawings
{
    /// <summary>A closed line through all these points.</summary>
    public static void Outline(this StreamGeometryContext geometry, IReadOnlyList<Point> points, bool filled = true)
    {
        geometry.BeginFigure(points[0], filled);
        foreach (var point in points.Skip(1))
            geometry.LineTo(point);
        geometry.EndFigure(true);
    }

    public static double DistanceTo(this Point from, Point to) => from.To(to).Length;

    /// <summary>The way from one place to another.</summary>
    public static Vector To(this Point from, Point to) => new(to.X - from.X, to.Y - from.Y);
}
