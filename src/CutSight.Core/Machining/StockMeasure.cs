using CutSight.Core.Geometry;

namespace CutSight.Core.Machining;

/// <summary>What a measuring click landed on.</summary>
public enum ProbeKind
{
    /// <summary>A wall (the side of the material).</summary>
    Wall,

    /// <summary>A floor or another level below the top.</summary>
    Floor,

    /// <summary>The untouched top of the stock.</summary>
    Top,
}

/// <summary>A measured size, with what it is.</summary>
/// <param name="Label">E.g. "Gap along X", "Wall along Y".</param>
/// <param name="Axis">"X", "Y" or a direction like "(0.71, 0.71)".</param>
public readonly record struct Dimension(LocalText Label, string Axis, Span Span);

/// <summary>The result of one measuring click: the exact point and the sizes through it.</summary>
public sealed record ProbeResult(Vec3 Point, ProbeKind Kind, (double X, double Y) Normal, IReadOnlyList<Dimension> Dimensions);

/// <summary>
/// One-click measurements on the machined stock. A wall gives the free gap in front of it (to
/// the opposite wall) and the thickness of the material behind it, along the wall's normal and
/// at the clicked height. A floor gives the size of the pocket around it along X and Y, halfway
/// up its walls (clear of corner radii). The top gives the size of the material along X and Y
/// just under it.
/// </summary>
public static class StockMeasure
{
    /// <summary>How far from a surface the sizes are taken (above a floor, below the top), mm.</summary>
    public const double Clearance = 0.01;

    /// <param name="view">Direction of the click's ray, if known: a wall that was clicked faces the viewer.</param>
    public static ProbeResult Probe(StockProbe probe, Heightmap map, StockHit hit, Vec3? view = null)
    {
        var p = hit.Point;
        if (hit.OnSide)
        {
            var (nx, ny) = probe.WallNormal(p);
            if (view is Vec3 v && nx * v.X + ny * v.Y > 0)
                (nx, ny) = (-nx, -ny); // pointing away from the viewer: the other way round
            if (probe.ExactWall(p, nx, ny) is Vec3 wall)
            {
                string axis = AxisName(nx, ny);
                var dims = new List<Dimension>();
                const double off = 0.001;
                // In front of the wall: the free gap to the opposite wall.
                var gap = probe.Extent(new Vec3(wall.X + nx * off, wall.Y + ny * off, wall.Z), nx, ny);
                if (!gap.Material && gap.B is Vec3 opposite)
                    dims.Add(new Dimension("Gap", axis, new Span(wall, opposite, false)));
                // Behind it: the material, to its other face.
                var behind = probe.Extent(new Vec3(wall.X - nx * off, wall.Y - ny * off, wall.Z), nx, ny);
                if (behind.Material && behind.A is Vec3 back)
                    dims.Add(new Dimension("Wall", axis, new Span(back, wall, true)));
                return new ProbeResult(wall, ProbeKind.Wall, (nx, ny), dims);
            }
            // No clean wall there (an edge, a corner): measure as a surface below.
        }

        double z = probe.SurfaceAt(p.X, p.Y) ?? p.Z;
        var exact = new Vec3(p.X, p.Y, z);
        if (z >= map.Top - 1e-6)
        {
            var under = new Vec3(p.X, p.Y, z - Clearance);
            return new ProbeResult(exact, ProbeKind.Top, (0, 0),
                [.. Sizes(probe, under, "Material")]);
        }

        // A floor: find the walls just above it, then measure halfway up the lower of them.
        var dimsFloor = new List<Dimension>();
        foreach (var (dx, dy, name) in new[] { (1.0, 0.0, "X"), (0.0, 1.0, "Y") })
        {
            var low = probe.Extent(new Vec3(p.X, p.Y, z + Clearance), dx, dy);
            if (low.Material || low.A is not Vec3 a || low.B is not Vec3 b)
                continue; // open on a side: not a pocket in this direction
            double ha = probe.SurfaceAt(a.X - dx * 0.05, a.Y - dy * 0.05) ?? map.Top;
            double hb = probe.SurfaceAt(b.X + dx * 0.05, b.Y + dy * 0.05) ?? map.Top;
            double mid = z + (Math.Min(ha, hb) - z) / 2;
            var at = probe.Extent(new Vec3(p.X, p.Y, mid), dx, dy);
            if (!at.Material && at.A is Vec3 a2 && at.B is Vec3 b2)
                dimsFloor.Add(new Dimension("Pocket", name, new Span(a2, b2, false)));
        }
        return new ProbeResult(exact, ProbeKind.Floor, (0, 0), dimsFloor);
    }

    private static IEnumerable<Dimension> Sizes(StockProbe probe, Vec3 p, LocalText label)
    {
        foreach (var (dx, dy, name) in new[] { (1.0, 0.0, "X"), (0.0, 1.0, "Y") })
        {
            var e = probe.Extent(p, dx, dy);
            if (e.A is Vec3 a && e.B is Vec3 b)
                yield return new Dimension(label, name, new Span(a, b, e.Material));
        }
    }

    private static string AxisName(double nx, double ny) =>
        ny == 0 ? "X" : nx == 0 ? "Y"
        : string.Format(System.Globalization.CultureInfo.InvariantCulture, "({0:0.###}, {1:0.###})", nx, ny);

    /// <summary>
    /// Between two clicks: two walls give their distance along the first wall's normal (the
    /// size you would measure with a caliper); two surfaces give the step in Z; otherwise the
    /// straight distance.
    /// </summary>
    public static (LocalText Label, double Value) Between(ProbeResult first, ProbeResult second)
    {
        var d = second.Point - first.Point;
        if (first.Kind == ProbeKind.Wall && second.Kind == ProbeKind.Wall)
            return ($"Wall to wall along {AxisName(first.Normal.X, first.Normal.Y)}", Math.Abs(d.X * first.Normal.X + d.Y * first.Normal.Y));
        if (first.Kind != ProbeKind.Wall && second.Kind != ProbeKind.Wall)
            return ("Step in Z", d.Z);
        return ("Distance", d.Length);
    }
}
