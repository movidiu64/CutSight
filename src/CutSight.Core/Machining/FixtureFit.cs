using CutSight.Core.Geometry;
using CutSight.Core.Parts;

namespace CutSight.Core.Machining;

/// <summary>What holds the stock when the stock gets another size or place: jaws go with the side they stand at.</summary>
public static class FixtureFit
{
    private const double Near = 0.01;

    /// <summary>
    /// How far a piece of a fixture goes when <paramref name="from"/> becomes <paramref name="to"/>. What stands at one side of the stock,
    /// or over its edge, goes with that side. What lies along it from end to end, or under it, stays, unless the whole stock is moved.
    /// Up and down it goes with the bottom that the stock stands on; what lies on the top goes with the top.
    /// </summary>
    public static Vec3 Shift(Bounds3 piece, StockBox from, StockBox to) => new(
        Side(piece.Min.X, piece.Max.X, from.Min.X, from.Max.X, to.Min.X, to.Max.X),
        Side(piece.Min.Y, piece.Max.Y, from.Min.Y, from.Max.Y, to.Min.Y, to.Max.Y),
        piece.Min.Z >= from.Max.Z - Near ? to.Max.Z - from.Max.Z : to.Min.Z - from.Min.Z);

    private static double Side(double min, double max, double fromLow, double fromHigh, double toLow, double toHigh)
    {
        double low = toLow - fromLow, high = toHigh - fromHigh;
        if (Math.Abs(low - high) < 1e-9)
            return low;
        bool overLow = min < fromLow - Near, overHigh = max > fromHigh + Near;
        return overLow == overHigh ? 0 : overLow ? low : high;
    }

    /// <summary>A fixture that was made for one stock, at another: each of its pieces goes by itself. The same one when nothing moves.</summary>
    public static StlMesh Follow(StlMesh fixture, StockBox from, StockBox to)
    {
        if (from.Min == to.Min && from.Max == to.Max)
            return fixture;
        var bounds = new Dictionary<int, Bounds3>();
        for (int t = 0; t < fixture.Triangles.Count; t++)
        {
            var (a, b, c) = fixture.Triangles[t];
            bounds[fixture.Pieces[t]] = bounds.GetValueOrDefault(fixture.Pieces[t], Bounds3.Empty).Include(a).Include(b).Include(c);
        }
        var shifts = bounds.ToDictionary(b => b.Key, b => Shift(b.Value, from, to));
        if (shifts.Values.All(s => s.Length < 1e-9))
            return fixture;
        return new StlMesh([.. fixture.Triangles.Select((t, i) => shifts[fixture.Pieces[i]] is var by ? (t.A + by, t.B + by, t.C + by) : t)], [.. fixture.Pieces]);
    }

    /// <summary>
    /// How deep the stock stands in the fixture, mm: how far the piece that is deepest in it would have to go to be beside it. Zero when they
    /// only touch, and for a stock that is not a simple shape: from an STL, or cut by an earlier program.
    /// </summary>
    public static double Overlap(StlMesh fixture, StockBox stock)
    {
        if (stock.Shape is StockShape.Mesh or StockShape.Part || !stock.IsValid)
            return 0;
        var depth = new Dictionary<int, (double X0, double X1, double Y0, double Y1, double Z0, double Z1, double Round)>();
        var polygon = new List<Vec3>();
        for (int t = 0; t < fixture.Triangles.Count; t++)
        {
            var (a, b, c) = fixture.Triangles[t];
            polygon.Clear();
            polygon.AddRange([a, b, c]);
            Clip(polygon, p => p.X - stock.Min.X);
            Clip(polygon, p => stock.Max.X - p.X);
            Clip(polygon, p => p.Y - stock.Min.Y);
            Clip(polygon, p => stock.Max.Y - p.Y);
            Clip(polygon, p => p.Z - stock.Min.Z);
            Clip(polygon, p => stock.Max.Z - p.Z);
            if (polygon.Count == 0)
                continue;
            var d = depth.GetValueOrDefault(fixture.Pieces[t]);
            foreach (var p in polygon)
            {
                d = (Math.Max(d.X0, p.X - stock.Min.X), Math.Max(d.X1, stock.Max.X - p.X), Math.Max(d.Y0, p.Y - stock.Min.Y), Math.Max(d.Y1, stock.Max.Y - p.Y),
                    Math.Max(d.Z0, p.Z - stock.Min.Z), Math.Max(d.Z1, stock.Max.Z - p.Z), d.Round);
            }
            if (stock.Shape == StockShape.Cylinder)
                d.Round = Math.Max(d.Round, stock.Diameter / 2 - FromAxis(polygon, stock.CentreX, stock.CentreY));
            else if (stock.Shape == StockShape.Bar)
                d.Round = Math.Max(d.Round, stock.Diameter / 2 - FromAxis([.. polygon.Select(p => new Vec3(p.Y, p.Z, p.X))], stock.CentreY, stock.CentreZ));
            depth[fixture.Pieces[t]] = d;
        }
        return depth.Values.Select(d => new[] { d.X0, d.X1, d.Y0, d.Y1, d.Z0, d.Z1, stock.IsRound ? d.Round : double.MaxValue }.Min()).DefaultIfEmpty(0).Max();
    }

    /// <summary>What of a polygon is on the side where <paramref name="inside"/> is not below zero.</summary>
    private static void Clip(List<Vec3> polygon, Func<Vec3, double> inside)
    {
        if (polygon.Count == 0)
            return;
        var kept = new List<Vec3>(polygon.Count + 1);
        for (int i = 0; i < polygon.Count; i++)
        {
            var (p, q) = (polygon[i], polygon[(i + 1) % polygon.Count]);
            double a = inside(p), b = inside(q);
            if (a >= 0)
                kept.Add(p);
            if (a >= 0 != b >= 0)
                kept.Add(p + (q - p) * (a / (a - b)));
        }
        polygon.Clear();
        polygon.AddRange(kept);
    }

    /// <summary>The nearest that a polygon comes to an axis along Z, by its edges.</summary>
    private static double FromAxis(List<Vec3> polygon, double x, double y)
    {
        double best = double.MaxValue;
        for (int i = 0; i < polygon.Count; i++)
        {
            var (p, q) = (polygon[i], polygon[(i + 1) % polygon.Count]);
            double dx = q.X - p.X, dy = q.Y - p.Y, size = dx * dx + dy * dy;
            double t = size < 1e-18 ? 0 : Math.Clamp(((x - p.X) * dx + (y - p.Y) * dy) / size, 0, 1);
            best = Math.Min(best, Math.Sqrt(Math.Pow(p.X + dx * t - x, 2) + Math.Pow(p.Y + dy * t - y, 2)));
        }
        return best;
    }
}
