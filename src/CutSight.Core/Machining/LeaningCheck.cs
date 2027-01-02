using CutSight.Core.Geometry;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>
/// A tool that leans against the fixture. As for an upright one the fixture is solid from its lowest point up to its top: a prism under each of
/// its triangles. The tool on a straight piece of its way and such a prism are both convex, so whether they meet is worked out from their
/// shapes, not looked for on a grid: how thin the tool is and how large the fixture is changes nothing.
/// </summary>
internal sealed class LeaningCheck(StlMesh fixture, FixtureSolid solid)
{
    /// <summary>A ramp goes in steps no higher than this, mm: how finely the places along it are told.</summary>
    private const double Step = 0.25;

    /// <summary>How exactly the depth is found, mm.</summary>
    private const double Fine = 1e-4;

    private readonly double _bottom = fixture.Bounds.Min.Z;
    private readonly double _size = fixture.Bounds.Size.Length;
    private readonly int _pieces = fixture.Pieces.Distinct().Count();
    private readonly HashSet<int> _met = []; // pieces, over all moves

    /// <summary>How deep the fixture stands in the tool along a move, along its axis, and which part it meets; null when it is clear.</summary>
    /// <param name="met">Gets a triangle of each piece that stands in the tool.</param>
    /// <param name="places">Gets the places along the move, with what stands in the fixture there.</param>
    public (double Depth, ToolPart Part)? Along(Move move, PlaneFrame frame, ToolDefinition tool, HashSet<int> met, List<(double At, ToolPart? Part)> places)
    {
        var profile = new ToolProfile(tool);
        (double Depth, ToolPart Part)? worst = null, here = null;
        var previous = move.Start;
        var points = Heightmap.Polyline(move, 1).ToList();
        for (int k = 0; k < points.Count; k++)
        {
            var point = points[k];
            int steps = TiltedSweep.Steps(previous, point, frame, Step);
            var from = previous;
            for (int s = 1; s <= steps; s++)
            {
                var to = Vec3.Lerp(previous, point, (double)s / steps);
                if (profile.Form is { } form)
                {
                    foreach (var piece in form.Cutter)
                        Check(LeaningTool.Of(from, to, frame.Z, piece), ToolPart.Cutter);
                }
                else
                {
                    Check(LeaningTool.Cutter(from, to, frame.Z, tool), ToolPart.Cutter);
                }
                if (move.Probes && here is not null)
                    return worst; // the tip touches the fixture here: the probe stops
                if (profile.Form is null && Math.Abs(profile.ShankRadius - profile.Radius) > 1e-6)
                    Check(LeaningTool.Cylinder(from, to, frame.Z, profile.ShankRadius, profile.FluteLength), ToolPart.Shank);
                foreach (var piece in profile.Shank)
                    Check(LeaningTool.Of(from, to, frame.Z, piece), ToolPart.Shank);
                foreach (var piece in profile.Holder)
                    Check(LeaningTool.Of(from, to, frame.Z, piece), ToolPart.Holder);
                if (here is null && tool.Nose is var (nose, above))
                    Check(LeaningTool.Cylinder(from, to, frame.Z, nose, above), ToolPart.Spindle);
                places.Add(((k + (s - 0.5) / steps) / points.Count, here?.Part));
                if (here is { } now && (worst is null || now.Depth > worst.Value.Depth))
                    worst = now;
                here = null;
                from = to;
            }
            previous = point;
        }
        return worst;

        void Check(LeaningTool part, ToolPart name)
        {
            // As long as it takes to be past the whole fixture, or as it is.
            part.Length = Math.Min(part.End, 2 * _size + (part.From - fixture.Bounds.Center).Length + (part.To - part.From).Length + part.Radius);
            foreach (int index in solid.Near(box => part.Meets(new Prism(box, _bottom), _met.Count == _pieces ? Deepest() : ToolReach.Along)))
            {
                var (a, b, c) = fixture.Triangles[index];
                var prism = new Prism(a, b, c, _bottom);
                if (!_met.Contains(fixture.Pieces[index]) && part.Meets(prism, ToolReach.Along))
                {
                    _met.Add(fixture.Pieces[index]);
                    met.Add(index);
                }
                // Drawn back along its axis the tool leaves the prism after as much as it is deep in it.
                // One that ends can also be drawn into what stands over it: that does not count.
                double inside = Deepest();
                if (!part.Meets(prism, inside) || (part.End < double.PositiveInfinity && !part.Meets(prism, ToolReach.Along)))
                    continue;
                double clear = part.Past(prism);
                while (clear - inside > Fine)
                {
                    double middle = (inside + clear) / 2;
                    if (part.Meets(prism, middle))
                        inside = middle;
                    else
                        clear = middle;
                }
                here = (inside, name);
            }

            double Deepest() => here is { } now ? now.Depth + Fine : ToolReach.Along;
        }
    }
}

/// <summary>What stands under a triangle, or under a box round some of them, down to the bottom of the fixture.</summary>
internal readonly struct Prism
{
    private readonly Vec3 _a, _b, _c, _d;
    private readonly double _bottom;

    public Prism(Vec3 a, Vec3 b, Vec3 c, double bottom) => (_a, _b, _c, _d, _bottom) = (a, b, c, c, bottom);

    public Prism(in Bounds3 box, double bottom) =>
        (_a, _b, _c, _d, _bottom) = (box.Max, box.Max with { X = box.Min.X }, box.Min with { Z = box.Max.Z }, box.Max with { Y = box.Min.Y }, bottom);

    /// <summary>Its farthest point in a direction.</summary>
    public Vec3 Farthest(Vec3 way)
    {
        var best = _a;
        double most = double.NegativeInfinity;
        foreach (var corner in (ReadOnlySpan<Vec3>)[_a, _b, _c, _d])
        {
            var p = way.Z < 0 ? corner with { Z = _bottom } : corner;
            double far = LeaningTool.Dot(p, way);
            if (far > most)
                (most, best) = (far, p);
        }
        return best;
    }
}

/// <summary>
/// A part of a leaning tool along a straight piece of its way, going on along its axis: a convex body. It is <see cref="ToolReach.Side"/> less
/// wide than the tool, so that what only touches it is outside.
/// </summary>
internal struct LeaningTool
{
    private Vec3 _axis;
    private double _flat, _corner, _cone; // the end: flat out to a radius, then round, or a cone that is so high
    private double _upper; // the radius at the upper end

    /// <summary>The middle of the end where the piece starts, and where it stops.</summary>
    public Vec3 From { get; private init; }

    public Vec3 To { get; private init; }

    public double Radius { get; private init; }

    /// <summary>How long it is when something thinner comes over it; else infinite.</summary>
    public double End { get; private init; }

    /// <summary>How far it goes on along its axis.</summary>
    public double Length { get; set; }

    public static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    /// <summary>A cylinder about the axis that starts at a height above the tip.</summary>
    public static LeaningTool Cylinder(Vec3 from, Vec3 to, Vec3 axis, double radius, double height)
    {
        double less = radius - Math.Min(ToolReach.Side, radius / 4);
        return new LeaningTool { From = from + axis * height, To = to + axis * height, _axis = axis, Radius = less, _flat = less, _upper = less, End = double.PositiveInfinity };
    }

    /// <summary>A cylinder or a cone of its outline.</summary>
    public static LeaningTool Of(Vec3 from, Vec3 to, Vec3 axis, in OutlinePiece piece)
    {
        double side = Math.Min(ToolReach.Side, piece.Radius / 4), low = Math.Max(0, piece.RadiusBottom - side), high = Math.Max(0, piece.RadiusTop - side);
        return new LeaningTool
        {
            From = from + axis * piece.Bottom, To = to + axis * piece.Bottom, _axis = axis, Radius = Math.Max(low, high), _flat = low, _upper = high,
            _cone = high > low ? piece.Top - piece.Bottom : 0, End = piece.End - piece.Bottom,
        };
    }

    /// <summary>The cutting part with the shape of its end; not for custom shapes.</summary>
    public static LeaningTool Cutter(Vec3 from, Vec3 to, Vec3 axis, ToolDefinition tool)
    {
        var whole = new ToolProfile(tool);
        var part = Cylinder(from, to, axis, whole.Radius, 0);
        double corner = tool.EffectiveCornerRadius;
        part._flat = Math.Max(0, whole.Radius - corner - (whole.Radius - part.Radius));
        part._corner = part.Radius - part._flat;
        if (tool.Shape == ToolShape.Drill)
            (part._flat, part._corner, part._cone) = (0, 0, whole.HeightAt(part.Radius));
        // Over the flutes there is only its neck.
        return whole.ShankRadius < whole.Radius - 1e-6 ? part with { End = Math.Max(whole.FluteLength, whole.HeightAt(whole.Radius)) } : part;
    }

    /// <summary>Its farthest point in a direction.</summary>
    private readonly Vec3 Farthest(Vec3 way)
    {
        double up = Dot(way, _axis), size = way.Length;
        var tip = Dot(way, To) > Dot(way, From) ? To : From;
        var aside = way - _axis * up;
        double across = aside.Length;
        aside = across > 1e-12 * size ? aside * (1 / across) : Vec3.Zero;
        if (up > 0)
            return across * (Radius - _upper) > up * Length ? tip + aside * Radius : tip + _axis * Length + aside * _upper;
        if (_cone > 0)
            return across * (Radius - _flat) + up * _cone > 0 ? tip + aside * Radius + _axis * _cone : tip + aside * _flat;
        return _corner <= 0 ? tip + aside * _flat : tip + aside * _flat + _axis * _corner + way * (_corner / size);
    }

    /// <summary>How far it can be drawn back at the most until it is clear.</summary>
    public readonly double Past(in Prism prism) => Dot(prism.Farthest(_axis), _axis) - Math.Min(Dot(From, _axis), Dot(To, _axis));

    /// <summary>Whether it stands in the prism when it is drawn back by a length along its axis.</summary>
    /// <remarks>
    /// After Gilbert, Johnson and Keerthi: the differences between the points of the one and of the other are a convex body too, which has zero in
    /// it when the two meet. Up to four of its corners are kept, always towards zero, until they are round it or a plane is found that has all on one side.
    /// </remarks>
    public readonly bool Meets(in Prism prism, double back)
    {
        var offset = _axis * back;
        Vec3 a = Vec3.Zero, b = a, c = a, d = a;
        var way = _axis * -1;
        int count = 0;
        for (int k = 0; k < 100; k++)
        {
            var next = Farthest(way) + offset - prism.Farthest(way * -1);
            if (Dot(next, way) <= 0)
                return false; // the plane square to this way is between them
            (d, c, b, a) = (c, b, a, next);
            count++;
            if (Enclosed(ref a, ref b, ref c, ref d, ref count, out way))
                return true;
            double size = way.Length;
            if (size < 1e-14)
                return true; // zero lies on a side of it
            way *= 1 / size;
        }
        return true; // as good as touching: rather told than not
    }

    /// <summary>Leaves out the corners that are not nearest to zero, the newest is a; gives the way from the others to zero, or true when they are round it.</summary>
    private static bool Enclosed(ref Vec3 a, ref Vec3 b, ref Vec3 c, ref Vec3 d, ref int count, out Vec3 way)
    {
        var home = a * -1;
        if (count == 4)
        {
            Vec3 ab = b - a, ac = c - a, ad = d - a;
            Vec3 abc = Outside(Cross(ab, ac), ad), acd = Outside(Cross(ac, ad), ab), adb = Outside(Cross(ad, ab), ac);
            if (Dot(abc, home) > 0)
                count = 3;
            else if (Dot(acd, home) > 0)
                (b, c, count) = (c, d, 3);
            else if (Dot(adb, home) > 0)
                (b, c, count) = (d, b, 3);
            else
            {
                way = default;
                return true;
            }
        }
        if (count == 3)
        {
            Vec3 ab = b - a, ac = c - a, normal = Cross(ab, ac);
            if (Dot(Cross(normal, ac), home) > 0)
            {
                if (Dot(ac, home) > 0)
                {
                    (b, count) = (c, 2);
                    way = Cross(Cross(ac, home), ac);
                    return false;
                }
                count = 2; // a and b are left
            }
            else if (Dot(Cross(ab, normal), home) > 0)
            {
                count = 2;
            }
            else
            {
                way = Dot(normal, home) > 0 ? normal : normal * -1;
                return false;
            }
        }
        if (count == 2)
        {
            var ab = b - a;
            if (Dot(ab, home) > 0)
            {
                way = Cross(Cross(ab, home), ab);
                return false;
            }
        }
        count = 1;
        way = home;
        return false;

        // Away from the fourth corner.
        static Vec3 Outside(Vec3 normal, Vec3 other) => Dot(normal, other) > 0 ? normal * -1 : normal;
    }

    private static Vec3 Cross(Vec3 a, Vec3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
}
