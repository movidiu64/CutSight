using CutSight.Core.Geometry;
using CutSight.Core.Languages;
using CutSight.Core.Machining;

namespace CutSight.Core.Measure;

/// <summary>
/// The sizes of what is picked on the cut stock, and what is between two picks. A plane gives its sizes, the free space in front of it and the
/// material behind it; what is round its radius, its axis and how far it goes round.
/// </summary>
public static class StockFaceMeasure
{
    /// <summary>A surface that is less exact than this says so, mm.</summary>
    public const double Exact = 0.002;

    /// <summary>Directions that differ by less are the same one, degrees.</summary>
    private const double Parallel = 0.02;

    public static PathMeasureResult Of(StockPick pick, StockProbe probe)
    {
        var values = new List<MeasureValue>();
        var dimensions = new List<Dimension>();
        if (pick.Edge is { } edge)
            Edge(edge, values, dimensions);
        else if (pick.Face.Shape == FaceShape.Plane)
            Plane(pick, probe, values, dimensions);
        else if (pick.Face.Shape != FaceShape.Free)
            Round(pick, values, dimensions);
        double deviation = pick.Edge?.Deviation ?? pick.Face.Deviation;
        if (deviation > Exact)
            values.Add(new("Deviation", deviation));
        // A short piece of an arc hardly bends: a little off there is a lot at its centre.
        double turn = pick.Edge is { IsRound: true } arc ? arc.Turn : pick.Edge is null && pick.Face.Shape == FaceShape.Cylinder ? pick.Face.Turn : 360;
        if (turn < 180 && deviation / (1 - Math.Cos(turn * Math.PI / 360)) is > 0.005 and var unsure)
            values.Add(new("Radius sure to ±", unsure));
        if (pick.Edge is null && pick.Face.Shape is FaceShape.Plane or FaceShape.Free)
            Beside(pick, probe, values, dimensions);
        values.AddRange([new("X", pick.Point.X), new("Y", pick.Point.Y), new("Z", pick.Point.Z)]);
        return new(pick.Name(probe.Highest), values, dimensions);
    }

    private static Dimension Line(Vec3 a, Vec3 b) => new(DimensionKind.Linear, a, b, b, Vec3.Distance(a, b));

    private static void Edge(StockEdge edge, List<MeasureValue> values, List<Dimension> dimensions)
    {
        if (edge.IsCorner)
            return;
        if (!edge.IsRound)
        {
            values.Add(new("Length", edge.Length));
            dimensions.Add(Line(edge.A, edge.B));
            return;
        }
        Circle(edge.Radius, edge.IsCircle, edge.Centre, edge.Axis, edge.Nearest(edge.Points[edge.Points.Count / 2]), values, dimensions);
        if (!edge.IsCircle)
        {
            values.Add(new("Arc angle", edge.Turn, true));
            values.Add(new("Arc length", edge.Length));
        }
    }

    private static void Circle(double radius, bool whole, Vec3 centre, Vec3 axis, Vec3 on, List<MeasureValue> values, List<Dimension> dimensions)
    {
        values.AddRange(whole ? [new("Ø", 2 * radius), new("R", radius)] : [new("R", radius), new("Ø", 2 * radius)]);
        // Where its axis is: along one of X, Y and Z the other two say it.
        if (Math.Abs(axis.X) < 1 - 1e-9) values.Add(new("Centre X", centre.X));
        if (Math.Abs(axis.Y) < 1 - 1e-9) values.Add(new("Centre Y", centre.Y));
        if (Math.Abs(axis.Z) < 1 - 1e-9) values.Add(new("Centre Z", centre.Z));
        dimensions.Add(whole ? new(DimensionKind.Diameter, centre * 2 - on, on, centre, 2 * radius) : new(DimensionKind.Radius, centre, on, on, radius));
    }

    private static void Round(StockPick pick, List<MeasureValue> values, List<Dimension> dimensions)
    {
        var (face, model, p) = (pick.Face, pick.Face.Model, pick.Face.Model.Foot(pick.Point));
        var beside = model.OnAxis(p);
        switch (model.Shape)
        {
            case FaceShape.Cylinder:
                Circle(model.Radius, pick.IsHole, beside, model.Axis, p, values, dimensions);
                Goes(face.IsAllRound ? null : model.Radius);
                break;
            case FaceShape.Sphere:
                values.AddRange([new("R", model.Radius), new("Ø", 2 * model.Radius),
                    new("Centre X", model.Centre.X), new("Centre Y", model.Centre.Y), new("Centre Z", model.Centre.Z)]);
                dimensions.Add(new(DimensionKind.Radius, model.Centre, p, p, model.Radius));
                break;
            case FaceShape.Torus:
            {
                // The middle of the round, beside the point.
                var out_ = p - beside;
                var middle = model.Centre + (out_.Length < 1e-9 ? face.Across.U : out_.Unit()) * model.Radius;
                values.AddRange([new("R", model.Round), new("Ø of its circle", 2 * model.Radius),
                    new("Centre X", model.Centre.X), new("Centre Y", model.Centre.Y), new("Centre Z", model.Centre.Z)]);
                if (!face.IsAllRound)
                    values.Add(new("Arc angle", face.Turn, true));
                dimensions.Add(new(DimensionKind.Radius, middle, p, p, model.Round));
                break;
            }
            default:
            {
                double RadiusAt(double along) => Math.Abs(model.Radius + along * Math.Tan(model.Slope));
                double here = (p - beside).Length, one = RadiusAt(face.Low), other = RadiusAt(face.High);
                values.AddRange([new("Angle between its sides", Math.Abs(model.Slope) * 360 / Math.PI, true), new("Ø here", 2 * here),
                    new("Largest Ø", 2 * Math.Max(one, other))]);
                if (Math.Min(one, other) > 1e-3)
                    values.Add(new("Smallest Ø", 2 * Math.Min(one, other)));
                dimensions.Add(new(DimensionKind.Diameter, beside * 2 - p, p, beside, 2 * here));
                Goes(null);
                break;
            }
        }

        // How far it goes round and along its axis.
        void Goes(double? radius)
        {
            if (radius is { } r)
            {
                values.Add(new("Arc angle", face.Turn, true));
                values.Add(new("Arc length", r * face.Turn * Math.PI / 180));
            }
            if (face.Length < 1e-4)
                return;
            values.Add(new("Length along its axis", face.Length));
            if (model.Shape == FaceShape.Cylinder)
            {
                // At the end of the round that is farther from the point, clear of the radius drawn there.
                var out_ = (p - beside).Unit();
                var (u, v) = face.Across;
                Vec3 At(double angle) => u * Math.Cos(angle) + v * Math.Sin(angle);
                var side = At(face.From);
                if (face.IsAllRound)
                    side = Vec3.Cross(model.Axis, out_);
                else if (At(face.From + face.Turn * Math.PI / 180) is var end && Vec3.Dot(end, out_) < Vec3.Dot(side, out_))
                    side = end;
                var on = model.Centre + side * model.Radius;
                dimensions.Add(Line(on + model.Axis * face.Low, on + model.Axis * face.High));
            }
        }
    }

    private static void Plane(StockPick pick, StockProbe probe, List<MeasureValue> values, List<Dimension> dimensions)
    {
        var face = pick.Face;
        var normal = face.Normal;
        bool level = Math.Abs(normal.Z) > 0.9999, upright = Math.Abs(normal.Z) < 1e-4;
        var (u, v) = face.Across;
        if (level && normal.Z < 0)
            v *= -1;
        // The pocket round it, clear of a round at the floor.
        const double over = 0.01;
        (Vec3 Way, LocalText Label, (Vec3? A, Vec3? B, bool Material) Low)[] round = !level || normal.Z < 0 ? []
            : [.. new (Vec3 Way, LocalText Label)[] { (new(1, 0, 0), "Pocket along X"), (new(0, 1, 0), "Pocket along Y") }
                .Select(w => (w.Way, w.Label, probe.Extent(pick.Point + new Vec3(0, 0, over), w.Way.X, w.Way.Y)))];
        // A wall too thin to be drawn divides it: its outline goes on behind that, and its sizes would be those of both parts.
        bool isDivided = Array.Exists(round, r => !r.Low.Material && (IsWellInside(face, r.Low.A, probe.Map.Cell) || IsWellInside(face, r.Low.B, probe.Map.Cell)));
        var points = face.Loops.SelectMany(l => l.Points).Select(p => p - face.Model.Centre).ToList();
        if (points.Count > 2 && !isDivided)
        {
            var straight = Box(face, u, v);
            var (turned, tu, tv) = Smallest(points, u, v);
            turned = Box(face, tu, tv);
            LocalText first = "Length", second = "Width";
            if (turned.Area < 0.97 * straight.Area)
            {
                (straight, u, v) = (turned, tu, tv);
            }
            else
            {
                first = Math.Abs(u.X) > 0.9999 ? "Along X" : Math.Abs(u.Y) > 0.9999 ? "Along Y" : first;
                second = Math.Abs(v.Y) > 0.9999 ? "Along Y" : upright ? "Height" : second;
            }
            Vec3 At(double a, double b) => face.Model.Centre + u * a + v * b;
            var (a0, a1, b0, b1) = (straight.U0, straight.U1, straight.V0, straight.V1);
            values.Add(new(first, a1 - a0));
            values.Add(new(second, b1 - b0));
            dimensions.Add(Line(At(a0, b0), At(a1, b0)));
            dimensions.Add(Line(At(a0, b0), At(a0, b1)));
        }
        if (!level && !upright)
            values.Add(new("Angle to the horizontal", Math.Acos(Math.Clamp(Math.Abs(normal.Z), 0, 1)) * 180 / Math.PI, true));
        if (!level || normal.Z < 0)
            return;
        if (probe.Highest - pick.Point.Z is > 1e-3 and var deep)
            values.Add(new("Depth from the top", deep));

        // Halfway up its walls.
        var sizes = values.ToList();
        foreach (var (way, label, low) in round)
        {
            if (low.Material || low.A is not { } a || low.B is not { } b)
                continue; // open on a side
            double up = Math.Min(probe.TopOfWall(a, -way.X, -way.Y) ?? probe.Highest, probe.TopOfWall(b, way.X, way.Y) ?? probe.Highest);
            var middle = probe.Extent(pick.Point with { Z = pick.Point.Z + (up - pick.Point.Z) / 2 }, way.X, way.Y);
            if (!middle.Material && middle.A is { } from && middle.B is { } to && !sizes.Exists(x => Math.Abs(x.Value - Vec3.Distance(from, to)) < 0.002))
            {
                values.Add(new(label, Vec3.Distance(from, to)));
                dimensions.Add(Line(from, to));
            }
        }
    }

    /// <summary>Whether a place is over a level face, some cells from all of its edges.</summary>
    private static bool IsWellInside(StockFace face, Vec3? place, double cell)
    {
        if (place is not { } p)
            return false;
        bool inside = false;
        foreach (var points in face.Loops.Select(l => l.Points))
        {
            for (int k = 0; k < points.Count; k++)
            {
                var (a, b) = (points[k] with { Z = p.Z }, points[(k + 1) % points.Count] with { Z = p.Z });
                var way = b - a;
                if (Vec3.Distance(p, a + way * Math.Clamp(Vec3.Dot(p - a, way) / Math.Max(Vec3.Dot(way, way), 1e-20), 0, 1)) < 3 * cell)
                    return false;
                if (a.Y > p.Y != b.Y > p.Y && p.X < a.X + way.X * (p.Y - a.Y) / way.Y)
                    inside = !inside;
            }
        }
        return inside;
    }

    /// <summary>The free space in front of a surface and the material behind it, square to it.</summary>
    private static void Beside(StockPick pick, StockProbe probe, List<MeasureValue> values, List<Dimension> dimensions)
    {
        double off = Math.Max(0.002, 2 * pick.Face.Deviation);
        var way = pick.Face.Normal;
        if (OnFace() is not { } p)
            return;
        if (probe.Next(p + way * off, way) is { } wall)
        {
            values.Add(new("Gap in front", Vec3.Distance(p, wall)));
            dimensions.Add(Line(p, wall));
        }
        if (probe.Next(p - way * off, way * -1) is { } back)
        {
            values.Add(new(way.Z > 0.9999 ? "Material under it" : "Material behind", Vec3.Distance(p, back)));
            dimensions.Add(Line(p, back));
        }

        // Picked at its edge, the place can lie a hair beside the face, over what is lower there. Null where the face is not found close by either.
        Vec3? OnFace()
        {
            var (u, v) = FaceFit.Across(way);
            foreach (double aside in new[] { 0, 0.01, 0.03, 0.1 })
            {
                for (int k = 0; k < (aside > 0 ? 8 : 1); k++)
                {
                    var (sin, cos) = Math.SinCos(k * Math.PI / 4);
                    var at = pick.Point + (u * cos + v * sin) * aside;
                    if (probe.IsMaterial(at - way * off) && !probe.IsMaterial(at + way * off))
                        return at;
                }
            }
            return null;
        }
    }

    private readonly record struct Rectangle(double U0, double U1, double V0, double V1)
    {
        public double Area => (U1 - U0) * (V1 - V0);
    }

    private static Rectangle Box(List<Vec3> points, Vec3 u, Vec3 v) =>
        new(points.Min(p => Vec3.Dot(p, u)), points.Max(p => Vec3.Dot(p, u)), points.Min(p => Vec3.Dot(p, v)), points.Max(p => Vec3.Dot(p, v)));

    private static Rectangle Box(StockFace face, Vec3 u, Vec3 v) => new(-Reach(face, u * -1, v), Reach(face, u, v), -Reach(face, v * -1, u), Reach(face, v, u));

    /// <summary>How far a face goes one way. On a round edge that is between two points of it: where the curve through its points turns back.</summary>
    private static double Reach(StockFace face, Vec3 way, Vec3 across)
    {
        double most = double.NegativeInfinity;
        foreach (var loop in face.Loops)
        {
            var (points, n) = (loop.Points, loop.Points.Count);
            int far = 0;
            for (int k = 1; k < n; k++)
            {
                if (Vec3.Dot(points[k], way) > Vec3.Dot(points[far], way))
                    far = k;
            }
            (double Along, double Out) At(int by) => points[(far + by + n) % n] - face.Model.Centre is var p ? (Vec3.Dot(p, across), Vec3.Dot(p, way)) : default;
            var (a, b, c) = (At(-1), At(0), At(1));
            double reach = b.Out;
            if (n > 8 && (c.Along - b.Along) * (b.Along - a.Along) > 1e-9)
            {
                double left = (b.Out - a.Out) / (b.Along - a.Along), bend = ((c.Out - b.Out) / (c.Along - b.Along) - left) / (c.Along - a.Along);
                double Curve(double x) => a.Out + (x - a.Along) * (left + bend * (x - b.Along));
                // A corner is no such curve: the next points are far from it.
                if (bend < -1e-6 && new[] { At(-2), At(2) }.All(p => Math.Abs(Curve(p.Along) - p.Out) < 1e-3))
                    reach = Math.Max(reach, Curve((a.Along + b.Along) / 2 - left / (2 * bend)));
            }
            most = Math.Max(most, reach);
        }
        return most;
    }

    /// <summary>The smallest rectangle round points: one of its sides lies along two of their hull.</summary>
    private static (Rectangle Box, Vec3 U, Vec3 V) Smallest(List<Vec3> points, Vec3 u, Vec3 v)
    {
        var flat = points.Select(p => (X: Vec3.Dot(p, u), Y: Vec3.Dot(p, v))).Order().ToList();
        var hull = new List<(double X, double Y)>();
        for (int side = 0; side < 2; side++, flat.Reverse())
        {
            int from = hull.Count;
            foreach (var p in flat)
            {
                while (hull.Count >= from + 2 && Cross(hull[^2], hull[^1], p) <= 1e-9)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            hull.RemoveAt(hull.Count - 1);
        }
        var best = (Box(points, u, v), u, v);
        for (int k = 0; k < hull.Count; k++)
        {
            var (a, b) = (hull[k], hull[(k + 1) % hull.Count]);
            double x = b.X - a.X, y = b.Y - a.Y, length = Math.Sqrt(x * x + y * y);
            if (length < 1e-6)
                continue;
            Vec3 along = u * (x / length) + v * (y / length), across = v * (x / length) - u * (y / length);
            double u0 = double.PositiveInfinity, u1 = double.NegativeInfinity, v0 = u0, v1 = u1;
            foreach (var h in hull)
            {
                double s = (h.X * x + h.Y * y) / length, t = (h.Y * x - h.X * y) / length;
                (u0, u1, v0, v1) = (Math.Min(u0, s), Math.Max(u1, s), Math.Min(v0, t), Math.Max(v1, t));
            }
            if (new Rectangle(u0, u1, v0, v1) is var box && box.Area < best.Item1.Area * (1 - 1e-6))
                best = u1 - u0 >= v1 - v0 ? (box, along, across) : (new(v0, v1, -u1, -u0), across, along * -1);
        }
        return best;

        static double Cross((double X, double Y) a, (double X, double Y) b, (double X, double Y) c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
    }

    // ---------------------------------------------------------------- between two

    private enum Kind { Point, Line, Plane }

    /// <summary>What a pick is for measuring to another: a point, a line (an edge or an axis) or a plane.</summary>
    private readonly record struct Element(Kind Kind, Vec3 At, Vec3 Way, double Radius, Vec3 Picked)
    {
        public static Element Of(StockPick pick) => pick.Edge switch
        {
            { IsCorner: true } e => new(Kind.Point, e.A, default, 0, e.A),
            { IsRound: true } e => new(Kind.Line, e.Centre, e.Axis, e.Radius, pick.Point) { IsCircle = true },
            { } e => new(Kind.Line, e.A, e.Axis, 0, pick.Point),
            _ => pick.Face.Shape switch
            {
                FaceShape.Plane => new(Kind.Plane, pick.Face.Model.Foot(pick.Point), pick.Face.Normal, 0, pick.Point),
                FaceShape.Free => new(Kind.Point, pick.Point, default, 0, pick.Point),
                FaceShape.Sphere => new(Kind.Point, pick.Face.Model.Centre, default, pick.Face.Model.Radius, pick.Point),
                FaceShape.Cylinder => new(Kind.Line, pick.Face.Model.OnAxis(pick.Point), pick.Face.Model.Axis, pick.Face.Model.Radius, pick.Point),
                _ => new(Kind.Line, pick.Face.Model.OnAxis(pick.Point), pick.Face.Model.Axis, 0, pick.Point),
            },
        };

        /// <summary>A circle has a centre, not only an axis.</summary>
        public bool IsCircle { get; init; }

        public Vec3 Foot(Vec3 p) => Kind switch
        {
            Kind.Point => At,
            Kind.Line => At + Way * Vec3.Dot(p - At, Way),
            _ => p - Way * Vec3.Dot(p - At, Way),
        };
    }

    public static PathMeasureResult Between(StockPick first, StockPick second)
    {
        var (a, b) = (Element.Of(first), Element.Of(second));
        if (a.Kind > b.Kind)
            (a, b) = (b, a);
        // A circle that lies flat to a plane is as far from it as its centre.
        if (a.IsCircle && b.Kind == Kind.Plane && Angle(a.Way, b.Way) < Parallel)
            a = a with { Kind = Kind.Point };
        var values = new List<MeasureValue>();
        var dimensions = new List<Dimension>();
        double angle = a.Kind == Kind.Point ? 0 : Angle(a.Way, b.Way); // 0 to 90
        switch (a.Kind, b.Kind)
        {
            case (Kind.Point, Kind.Point):
                Distance("Distance", a.At, b.At);
                values.Add(new("Distance XY", Vec3.Distance(a.At with { Z = 0 }, b.At with { Z = 0 })));
                Along(a.At, b.At);
                return new("Between points", values, dimensions);
            case (Kind.Point, Kind.Line):
                if (b.Radius > 0)
                    Surface(Distance("To the centre", a.At, b.Foot(a.At)), b.Radius);
                else
                    Distance("Distance", a.At, b.Foot(a.At));
                Along(a.At, b.Foot(a.At));
                return new(b.Radius > 0 ? "Point to axis" : "Point to edge", values, dimensions);
            case (Kind.Point, Kind.Plane):
                Distance("Distance", a.At, b.Foot(a.At));
                Along(a.At, b.Foot(a.At));
                return new("Point to plane", values, dimensions);
            case (Kind.Line, Kind.Line) when angle < Parallel:
            {
                var from = a.IsCircle ? a.At : a.Foot(a.Picked);
                var to = b.Foot(from);
                if (Vec3.Distance(from, to) < 0.002 && a.Radius > 0 && b.Radius > 0)
                {
                    values.AddRange([new("R1", a.Radius), new("R2", b.Radius), new("ΔR", Math.Abs(a.Radius - b.Radius)), new("Between axes", Vec3.Distance(from, to))]);
                    return new("On the same axis", values, dimensions);
                }
                double apart = Distance(a.Radius > 0 && b.Radius > 0 ? "Between axes" : a.Radius > 0 || b.Radius > 0 ? "To the axis" : "Distance", from, to);
                if (a.Radius > 0 && b.Radius > 0)
                {
                    values.AddRange([new("R1", a.Radius), new("R2", b.Radius)]);
                    if (apart > a.Radius + b.Radius)
                        values.Add(new("Gap between the circles", apart - a.Radius - b.Radius));
                }
                else if (a.Radius + b.Radius > 0)
                {
                    Surface(apart, a.Radius + b.Radius);
                }
                Along(from, to);
                return new(a.Radius > 0 && b.Radius > 0 ? "Between two axes" : a.Radius + b.Radius > 0 ? "Edge to axis" : "Between two edges", values, dimensions);
            }
            case (Kind.Line, Kind.Line):
            {
                var (p, q) = Nearest(a, b);
                if (Vec3.Distance(p, q) > 0.002)
                    Distance("Shortest distance", p, q);
                Corner((p + q) * 0.5, Towards(a, p), Towards(b, q));
                return new(a.Radius > 0 && b.Radius > 0 ? "Between two axes" : a.Radius + b.Radius > 0 ? "Edge to axis" : "Between two edges", values, dimensions);

                static Vec3 Towards(Element line, Vec3 from) => line.Foot(line.Picked) - from is var way && way.Length > 1e-3 ? way : line.Way * 10;
            }
            case (Kind.Line, Kind.Plane):
                if (Math.Abs(angle - 90) < Parallel)
                {
                    var from = a.Foot(a.Picked);
                    double apart = Distance(a.Radius > 0 ? "Axis to plane" : "Distance", from, b.Foot(from));
                    if (a.Radius > 0)
                        Surface(apart, a.Radius);
                    Along(from, b.Foot(from));
                }
                else
                {
                    var at = a.At + a.Way * (Vec3.Dot(b.At - a.At, b.Way) / Vec3.Dot(a.Way, b.Way));
                    var way = a.Foot(a.Picked) - at is var picked && picked.Length > 1e-3 ? picked : a.Way * 10;
                    var flat = way - b.Way * Vec3.Dot(way, b.Way);
                    Corner(at, way, flat.Length > 1e-6 * way.Length ? flat : FlatIn(b.Way) * way.Length);
                }
                return new(a.Radius > 0 ? "Axis and plane" : "Edge and plane", values, dimensions);
            default:
                if (angle < Parallel)
                {
                    Distance("Distance", a.Picked, b.Foot(a.Picked));
                    Along(a.Picked, b.Foot(a.Picked));
                    return new("Between parallel planes", values, dimensions);
                }
                // At the line where the two meet, beside the places picked.
                var edge = Vec3.Cross(a.Way, b.Way).Unit();
                var middle = (a.At + b.At) * 0.5;
                double cos = Vec3.Dot(a.Way, b.Way), da = Vec3.Dot(a.At - middle, a.Way), db = Vec3.Dot(b.At - middle, b.Way), det = 1 - cos * cos;
                var corner = middle + a.Way * ((da - cos * db) / det) + b.Way * ((db - cos * da) / det);
                Corner(corner, Leg(a.At, a.Way), Leg(b.At, b.Way));
                return new("Angle between planes", values, dimensions);

                Vec3 Leg(Vec3 at, Vec3 normal)
                {
                    var way = at - corner;
                    way -= edge * Vec3.Dot(way, edge);
                    return way.Length > 1e-3 ? way : Vec3.Cross(edge, normal) * 10;
                }
        }

        double Distance(LocalText label, Vec3 from, Vec3 to)
        {
            double size = Vec3.Distance(from, to);
            values.Add(new(label, size));
            if (size > 1e-6)
                dimensions.Add(Line(from, to));
            return size;
        }

        void Surface(double apart, double radius) =>
            values.AddRange([new("R", radius), new("To the near side", Math.Abs(apart - radius)), new("To the far side", apart + radius)]);

        void Along(Vec3 from, Vec3 to)
        {
            // Along one of the axes it is all said by the distance.
            var d = to - from;
            if (new[] { d.X, d.Y, d.Z }.Count(x => Math.Abs(x) > 1e-6) > 1)
                values.AddRange([new("ΔX", d.X), new("ΔY", d.Y), new("ΔZ", d.Z)]);
        }

        void Corner(Vec3 at, Vec3 one, Vec3 other)
        {
            double size = Math.Acos(Math.Clamp(Vec3.Dot(one.Unit(), other.Unit()), -1, 1)) * 180 / Math.PI;
            values.Add(new("Angle", size, true));
            if (Math.Abs(size - 90) > 5e-4)
                values.Add(new("The other side of it", 180 - size, true));
            dimensions.Add(new(DimensionKind.Angle, at, at + one, at + other, size));
        }
    }

    private static Vec3 FlatIn(Vec3 normal) => (Math.Abs(normal.X) < 0.9 ? Vec3.Cross(normal, new(1, 0, 0)) : Vec3.Cross(normal, new(0, 1, 0))).Unit();

    private static double Angle(Vec3 a, Vec3 b) => Math.Atan2(Vec3.Cross(a, b).Length, Math.Abs(Vec3.Dot(a, b))) * 180 / Math.PI;

    private static (Vec3 A, Vec3 B) Nearest(Element a, Element b)
    {
        double cos = Vec3.Dot(a.Way, b.Way);
        var between = b.At - a.At;
        double t = (Vec3.Dot(between, a.Way) - Vec3.Dot(between, b.Way) * cos) / (1 - cos * cos);
        var p = a.At + a.Way * t;
        return (p, b.Foot(p));
    }
}
