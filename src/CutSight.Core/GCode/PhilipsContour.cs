using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>An element of a contour written with G64: what its block gives, and what it comes to.</summary>
internal sealed class PhilipsElement(int line, bool isArc)
{
    public int Line { get; } = line;
    public bool IsArc { get; } = isArc;

    /// <summary>+1 counter-clockwise (G3), −1 clockwise.</summary>
    public int Turn { get; init; }

    /// <summary>A rounding or matching circle, inserted between the elements beside it.</summary>
    public bool IsBetween { get; init; }

    public double? Radius { get; init; }
    public double? CentreU { get; init; }
    public double? CentreV { get; init; }

    /// <summary>The programmed end point, or one coordinate of it.</summary>
    public double? EndU { get; set; }
    public double? EndV { get; set; }

    /// <summary>B1=: the angle of a line, or the direction of the matching circle's centre between concentric circles (degrees).</summary>
    public double? Angle { get; set; }

    /// <summary>The angle is worked out from two points, not written.</summary>
    public bool AngleFromPoints { get; init; }

    /// <summary>A point on the line that is not its end.</summary>
    public Point2? Support { get; init; }

    /// <summary>R1=: 0 tangent to the next element, 1 / 2 the left / right tangent; −1 without the word.</summary>
    public int Tangent { get; init; } = -1;

    /// <summary>J1=: the left (1) or right (2) intersection with the next element.</summary>
    public int Crossing { get; init; }

    /// <summary>K1=: the side (first digit) and the type (last digit) of a matching circle.</summary>
    public int Match { get; init; }

    public Point2? End => EndU is double u && EndV is double v ? new Point2(u, v) : null;
}

/// <summary>One element worked out.</summary>
internal readonly record struct PhilipsMove(PhilipsElement Element, Point2 End, Point2 Centre);

/// <summary>
/// Works out the contour between two known points of a G64 program. First the lines and circles themselves: from an angle
/// and a point, a centre and a radius, a tangent to a neighbour. Then the points where they touch or cross, and the
/// roundings and matching circles between them. Of two that fit, the one with the shorter arc is taken (10.4.4).
/// </summary>
internal sealed class PhilipsContour
{
    /// <summary>Lines and circles this far apart still touch: drawings round to a few thousandths (mm).</summary>
    private const double Touches = 0.01;

    /// <summary>A line may run back by this much, mm.</summary>
    private const double Slack = 2e-3;

    private const int MostTurned = 3, MostTries = 2000, MostContours = 64;

    /// <summary>A whole line (a point on it and its direction) or circle.</summary>
    private readonly record struct Shape(bool IsArc, Point2 At, Point2 Way, double Radius, int Turn)
    {
        public static Shape Line(Point2 at, Point2 way) => new(false, at, way, 0, 0);
        public static Shape Circle(Point2 centre, double radius, int turn) => new(true, centre, default, radius, turn);
    }

    private readonly record struct Contour(List<Point2> Ends, List<Point2> Centres, double Cost);

    private readonly List<PhilipsElement> _elements;
    private readonly Point2 _start;
    private readonly bool _open;
    private int _failedAt = -1;
    private LocalText _why = "";

    private PhilipsContour(List<PhilipsElement> elements, Point2 start, bool open) => (_elements, _start, _open) = (elements, start, open);

    /// <summary>The element that cannot be worked out, or null.</summary>
    public PhilipsElement? Failed { get; private set; }

    /// <summary>What is wrong with it.</summary>
    public LocalText Why => _why;

    /// <summary>Lines that run against the angle written.</summary>
    public List<PhilipsElement> Turned { get; } = [];

    /// <summary>The first rounding or matching circle for which another one fits too.</summary>
    public PhilipsElement? Ambiguous { get; private set; }

    public List<PhilipsMove> Moves { get; private set; } = [];

    /// <param name="open">The end of the last element is not known; it is worked out no further than its beginning.</param>
    public static PhilipsContour Solve(List<PhilipsElement> elements, Point2 start, bool open)
    {
        var contour = new PhilipsContour(elements, start, open);
        if (contour.Try())
            return contour;
        var (failedAt, why) = (contour._failedAt, contour._why);
        // The manual's own examples have angles written from the other end of the line: turn as few as possible.
        var lines = Enumerable.Range(0, elements.Count).Where(i => !elements[i].IsArc && elements[i].Angle is not null && !elements[i].AngleFromPoints).ToList();
        int tries = 0;
        for (int count = 1; count <= Math.Min(MostTurned, lines.Count); count++)
        {
            if (Turn(count, 0))
                return contour;
        }
        (contour._failedAt, contour._why) = (failedAt, why);
        contour.Failed = elements[failedAt];
        contour.Moves = [];
        return contour;

        bool Turn(int count, int from)
        {
            if (count == 0)
                return tries++ < MostTries && contour.Try();
            for (int k = from; k <= lines.Count - count; k++)
            {
                var e = elements[lines[k]];
                double angle = e.Angle!.Value;
                e.Angle = angle + 180;
                contour.Turned.Add(e);
                if (Turn(count - 1, k + 1))
                    return true;
                contour.Turned.RemoveAt(contour.Turned.Count - 1);
                e.Angle = angle;
            }
            return false;
        }
    }

    private bool Fail(int element, LocalText why)
    {
        // The furthest any attempt came.
        if (element > _failedAt)
            (_failedAt, _why) = (element, why);
        return false;
    }

    private bool Try()
    {
        (_failedAt, _why, Ambiguous) = (-1, "", null);
        return Shapes(new Shape?[_elements.Count]) is { } best && Accept(best);
    }

    private bool Accept(Contour best)
    {
        Moves = best.Ends.Select((end, i) => new PhilipsMove(_elements[i], end, best.Centres[i])).ToList();
        return true;
    }

    private static Point2 Direction(double degrees) => new(Math.Cos(degrees * Math.PI / 180), Math.Sin(degrees * Math.PI / 180));

    /// <summary>The start of an element where it is a programmed point.</summary>
    private Point2? KnownStart(int i) => i == 0 ? _start : _elements[i - 1].End;

    /// <summary>Finds the lines and circles that are open yet, then the points between them; the best contour or null.</summary>
    private Contour? Shapes(Shape?[] shapes)
    {
        for (bool found = true; found;)
        {
            found = false;
            for (int i = 0; i < _elements.Count; i++)
            {
                if (shapes[i] is not null || _elements[i].IsBetween)
                    continue;
                var options = _elements[i].IsArc ? Circles(i, shapes) : Lines(i, shapes);
                if (options.Count == 0)
                    continue;
                if (options.Count == 1)
                {
                    (shapes[i], found) = (options[0], true);
                    continue;
                }
                Contour? best = null;
                foreach (var option in options)
                {
                    var tried = (Shape?[])shapes.Clone();
                    tried[i] = option;
                    if (Shapes(tried) is { } contour && (best is null || contour.Cost < best.Value.Cost))
                        best = contour;
                }
                return best;
            }
        }
        int open = Array.FindIndex(shapes, (s) => s is null);
        while (open >= 0 && _elements[open].IsBetween)
            open = Array.FindIndex(shapes, open + 1, s => s is null);
        if (open >= 0)
        {
            Fail(open, "the data are not enough");
            return null;
        }
        return Points(shapes);
    }

    private List<Shape> Lines(int i, Shape?[] shapes)
    {
        var e = _elements[i];
        Shape? before = i > 0 && _elements[i - 1].Tangent >= 0 ? shapes[i - 1] : null;
        Shape? after = i + 1 < _elements.Count && e.Tangent >= 0 ? shapes[i + 1] : null;
        var start = KnownStart(i);
        var point = e.Support ?? e.End;
        if (e.Angle is double angle)
        {
            var way = Direction(angle);
            if ((point ?? start) is Point2 at)
                return [Shape.Line(at, way)];
            // On the side of the circle where it goes this way round.
            if ((before is { IsArc: true } ? before : after) is { IsArc: true } circle)
                return [Shape.Line(circle.At - way.Left() * (circle.Turn * circle.Radius), way)];
            return [];
        }
        if (start is Point2 from && point is Point2 to)
            return Point2.Distance(from, to) > 1e-9 ? [Through(from, to)] : [];
        if (before is { IsArc: true } a && after is { IsArc: true } b)
        {
            // A common tangent: cross(way, b − a) is what the centres' distances from the line differ by.
            return Towards(b.At - a.At, b.Turn * b.Radius - a.Turn * a.Radius) is { } way ? [Shape.Line(a.At - way.Left() * (a.Turn * a.Radius), way)] : [];
        }
        if (before is { IsArc: true } left && point is Point2 end)
            return Tangents(end, left, _elements[i - 1].Tangent, leaving: true);
        if (after is { IsArc: true } reached && (start ?? point) is Point2 origin)
            return Tangents(origin, reached, e.Tangent, leaving: false);
        return [];
    }

    private static Shape Through(Point2 from, Point2 to) => Shape.Line(from, (to - from) * (1 / Point2.Distance(from, to)));

    /// <summary>The direction that has <paramref name="across"/> of a vector on its left and goes along with it.</summary>
    private static Point2? Towards(Point2 vector, double across)
    {
        double length = vector.Length;
        if (length < 1e-9 || Math.Abs(across) > length + 1e-9)
            return null;
        double turn = Math.Asin(Math.Clamp(across / length, -1, 1)), a = Math.Atan2(vector.Y, vector.X) - turn;
        return new Point2(Math.Cos(a), Math.Sin(a));
    }

    /// <summary>The tangent between a point and a circle: the one that goes the circle's way round, or the left or right one.</summary>
    private static List<Shape> Tangents(Point2 point, Shape circle, int side, bool leaving)
    {
        // As seen from the first to the second: the tangent on the left has the circle on its right.
        double across = side switch { 1 => -circle.Radius, 2 => circle.Radius, _ => circle.Turn * circle.Radius };
        if (!leaving)
            return Towards(circle.At - point, across) is { } way ? [Shape.Line(point, way)] : [];
        return Towards(point - circle.At, -across) is { } off ? [Shape.Line(point, off)] : [];
    }

    private List<Shape> Circles(int i, Shape?[] shapes)
    {
        var e = _elements[i];
        Point2? start = KnownStart(i), end = e.End;
        if (e.CentreU is double u && e.CentreV is double v)
        {
            var centre = new Point2(u, v);
            if (e.Radius is double given)
                return [Shape.Circle(centre, given, e.Turn)];
            return (start ?? end) is Point2 on && Point2.Distance(on, centre) > 1e-9 ? [Shape.Circle(centre, Point2.Distance(on, centre), e.Turn)] : [];
        }
        if (e.Radius is not double radius)
            return [];
        if (start is Point2 from && end is Point2 to)
        {
            // An ordinary arc with R: the shorter one.
            return Crossings(Shape.Circle(from, radius, 1), Shape.Circle(to, radius, 1))
                .Where(c => e.Turn * Point2.Cross(to - from, c - from) >= -1e-9).Take(1).Select(c => Shape.Circle(c, radius, e.Turn)).ToList();
        }
        Shape? before = i > 0 && _elements[i - 1].Tangent >= 0 ? shapes[i - 1] : null;
        Shape? after = i + 1 < _elements.Count && e.Tangent >= 0 ? shapes[i + 1] : null;
        if (start is Point2 begin && before is { } known)
        {
            // Goes on in the direction the element before ends in.
            var way = known.IsArc ? (begin - known.At).Left() * (known.Turn / known.Radius) : known.Way;
            return [Shape.Circle(begin + way.Left() * (e.Turn * radius), radius, e.Turn)];
        }
        if ((start ?? end) is not Point2 point || (before ?? after) is not { } beside)
            return [];
        return Crossings(Beside(beside, radius, e.Turn), Shape.Circle(point, radius, 1)).Select(c => Shape.Circle(c, radius, e.Turn)).ToList();
    }

    /// <summary>Where the centre of a circle lies that touches a line or a circle and goes the same way there.</summary>
    private static Shape Beside(Shape shape, double radius, int turn) => shape.IsArc
        ? Shape.Circle(shape.At, Math.Abs(shape.Turn * shape.Radius - turn * radius), 1)
        : Shape.Line(shape.At + shape.Way.Left() * (turn * radius), shape.Way);

    /// <summary>The points two shapes have in common; one where they touch.</summary>
    private static List<Point2> Crossings(Shape a, Shape b)
    {
        if (!a.IsArc && !b.IsArc)
        {
            double cross = Point2.Cross(a.Way, b.Way);
            return Math.Abs(cross) < 1e-9 ? [] : [a.At + a.Way * (Point2.Cross(b.At - a.At, b.Way) / cross)];
        }
        if (!a.IsArc)
            return Crossings(b, a);
        Point2 foot, along;
        double off, radius = a.Radius;
        if (b.IsArc)
        {
            var between = b.At - a.At;
            double d = between.Length;
            if (d < 1e-9)
                return [];
            off = (d * d + a.Radius * a.Radius - b.Radius * b.Radius) / (2 * d);
            foot = a.At + between * (off / d);
            along = between.Left() * (1 / d);
            // How far apart, or how deep in each other, they are where they come nearest.
            double gap = Math.Max(d - a.Radius - b.Radius, Math.Abs(a.Radius - b.Radius) - d);
            if (gap > Touches)
                return [];
            if (gap > -1e-7)
                return [a.At + between * ((d > Math.Abs(a.Radius - b.Radius) + 1e-6 || a.Radius >= b.Radius ? 1 : -1) * a.Radius / d)];
        }
        else
        {
            foot = b.At + b.Way * Point2.Dot(a.At - b.At, b.Way);
            along = b.Way;
            off = Point2.Distance(foot, a.At);
            if (off - radius > Touches)
                return [];
        }
        double half = Math.Sqrt(Math.Max(0, radius * radius - off * off));
        return half < 1e-7 ? [foot] : [foot - along * half, foot + along * half];
    }

    /// <summary>The points where the elements meet, one after the other; of several contours the best.</summary>
    private Contour? Points(Shape?[] shapes)
    {
        var contours = new List<Contour> { new([], [], 0) };
        for (int i = 0; i < _elements.Count; i++)
        {
            if (_elements[i].IsBetween)
                continue; // goes with the element after it
            var here = shapes[i]!.Value;
            var next = new List<Contour>();
            int after = i + 1 < _elements.Count && _elements[i + 1].IsBetween ? i + 2 : i + 1;
            if (after < _elements.Count && _elements[after].IsBetween)
            {
                Fail(after, "two roundings or matching circles follow each other");
                return null;
            }
            if (after >= _elements.Count)
            {
                if (i + 1 < _elements.Count)
                {
                    // A rounding with nothing after it, or one that ends at a point.
                    next = _elements[i + 1].End is Point2 off ? OffTo(contours, i, here, off) : _open ? contours : [];
                }
                else if (_open)
                {
                    next = contours;
                }
                else if (LastPoint(i, here) is Point2 end)
                {
                    next.AddRange(contours.Select(c => Add(c, i, here, end)).OfType<Contour>());
                }
                if (next.Count == 0)
                {
                    Fail(Math.Min(i + 1, _elements.Count - 1), "the data do not fit together");
                    return null;
                }
                return next.MinBy(c => c.Cost);
            }

            var there = shapes[after]!.Value;
            if (after == i + 1)
            {
                if (Joint(i, here, there) is not Point2 joint)
                    return null;
                next.AddRange(contours.Select(c => Add(c, i, here, joint)).OfType<Contour>());
            }
            else
            {
                var arc = _elements[i + 1];
                var circles = Between(i, arc, here, there);
                if (circles.Count == 0)
                {
                    Fail(i + 1, $"a circle with this radius does not fit between the elements beside it{(arc.Match != 0 ? (LocalText)" as K1= asks for" : "")}");
                    return null;
                }
                int fits = 0;
                foreach (var centre in circles)
                {
                    Point2 on = Touch(here, centre, arc), off = Touch(there, centre, arc);
                    var circle = Shape.Circle(centre, arc.Radius!.Value, arc.Turn);
                    var both = contours.Select(c => Add(c, i, here, on)).OfType<Contour>().Select(c => Add(c, i + 1, circle, off)).OfType<Contour>()
                        .Where(c => _elements[after].IsArc || after + 1 < _elements.Count || _elements[after].End is not Point2 end
                            || Point2.Dot(end - off, there.Way) >= -Slack).ToList();
                    fits += both.Count > 0 ? 1 : 0;
                    next.AddRange(both);
                }
                if (fits > 1 && arc.Match == 0)
                    Ambiguous ??= arc;
            }
            if (next.Count == 0)
            {
                Fail(i, "the elements do not meet in the direction of movement");
                return null;
            }
            contours = next.OrderBy(c => c.Cost).Take(MostContours).ToList();
        }
        return contours[0];
    }

    /// <summary>Adds an element up to its end; null when a line would have to run back.</summary>
    private Contour? Add(Contour c, int i, Shape shape, Point2 end)
    {
        var from = c.Ends.Count > 0 ? c.Ends[^1] : _start;
        double cost = c.Cost;
        if (!shape.IsArc)
        {
            // Discontinuous movements (R1= 1 / 2, K1=) may take the tool backwards (10.4).
            bool free = _elements[i].Tangent > 0 || (i > 0 && (_elements[i - 1].Tangent > 0 || _elements[i - 1].Match != 0))
                || (i + 1 < _elements.Count && _elements[i + 1].Match != 0);
            if (!free && Point2.Dot(end - from, shape.Way) < -Slack)
                return null;
        }
        else if (_elements[i].IsBetween)
        {
            cost += Sweep(shape, from, end);
        }
        return new Contour([.. c.Ends, end], [.. c.Centres, shape.IsArc ? shape.At : default], cost);
    }

    private static double Sweep(Shape circle, Point2 from, Point2 to)
    {
        Point2 a = from - circle.At, b = to - circle.At;
        double sweep = circle.Turn * Math.Atan2(Point2.Cross(a, b), Point2.Dot(a, b));
        return sweep < -1e-6 ? sweep + 2 * Math.PI : Math.Max(0, sweep);
    }

    /// <summary>Where the contour ends: at its programmed point, or where the line has the one coordinate given.</summary>
    private Point2? LastPoint(int i, Shape shape)
    {
        var e = _elements[i];
        if (e.End is Point2 end)
            return end;
        if (!e.IsArc && e.EndU is double u && Math.Abs(shape.Way.X) > 1e-9)
            return shape.At + shape.Way * ((u - shape.At.X) / shape.Way.X);
        if (!e.IsArc && e.EndV is double v && Math.Abs(shape.Way.Y) > 1e-9)
            return shape.At + shape.Way * ((v - shape.At.Y) / shape.Way.Y);
        return null;
    }

    /// <summary>The point where two elements that follow each other touch or cross.</summary>
    private Point2? Joint(int i, Shape a, Shape b)
    {
        var e = _elements[i];
        if (e.End is Point2 programmed)
            return programmed;
        var points = Crossings(a, b);
        if (!a.IsArc && !b.IsArc)
        {
            if (points.Count == 0)
                Fail(i, "this line and the next one are parallel");
            return points.Count == 0 ? null : points[0];
        }
        if (e.Tangent >= 0 || points.Count == 1)
        {
            Point2? touch = !a.IsArc ? Foot(a, b.At) : !b.IsArc ? Foot(b, a.At) : Point2.Distance(a.At, b.At) > 1e-9 ? Nearest(a, b) : null;
            if (touch is Point2 at && Math.Abs(Off(a, at)) < Touches && Math.Abs(Off(b, at)) < Touches)
                return at;
            Fail(i, "it is not tangent to the next element with these dimensions");
            return null;
        }
        if (points.Count == 0)
        {
            Fail(i, "it does not meet the next element");
            return null;
        }
        if (e.Crossing == 0)
        {
            Fail(i, "it meets the next element in two points: J1= (1 left, 2 right) is missing");
            return null;
        }
        return points.OrderByDescending(p => Left(i, a, b, p) * (e.Crossing == 1 ? 1 : -1)).First();
    }

    private static Point2 Foot(Shape line, Point2 p) => line.At + line.Way * Point2.Dot(p - line.At, line.Way);

    private static double Off(Shape shape, Point2 p) => shape.IsArc ? Point2.Distance(shape.At, p) - shape.Radius : Point2.Cross(shape.Way, p - shape.At);

    /// <summary>The point of a circle nearest to another circle's outline, on the line through the centres.</summary>
    private static Point2 Nearest(Shape a, Shape b)
    {
        var way = (b.At - a.At) * (a.Radius / Point2.Distance(a.At, b.At));
        return Math.Abs(Off(b, a.At + way)) <= Math.Abs(Off(b, a.At - way)) ? a.At + way : a.At - way;
    }

    /// <summary>
    /// More than 0 for a point on the left: seen from the circle's centre to the line, or from the first centre to the
    /// second. With a line through the centre left is where it comes from, or where it goes to (10.2.4.2).
    /// </summary>
    private double Left(int i, Shape a, Shape b, Point2 p)
    {
        if (a.IsArc && b.IsArc)
            return Point2.Cross(b.At - a.At, p - a.At);
        var (line, centre) = a.IsArc ? (b, a.At) : (a, b.At);
        var to = Foot(line, centre) - centre;
        if (to.Length > 1e-6)
            return Point2.Cross(to, p - centre);
        return Point2.Dot(p - centre, line.Way) * (a.IsArc ? 1 : -1);
    }

    /// <summary>Where a circle inserted beside an element touches it.</summary>
    private static Point2 Touch(Shape shape, Point2 centre, PhilipsElement arc) =>
        shape.IsArc ? Nearest(Shape.Circle(centre, arc.Radius!.Value, arc.Turn), shape) : Foot(shape, centre);

    /// <summary>The centres a rounding or matching circle between two elements may have.</summary>
    private List<Point2> Between(int i, PhilipsElement arc, Shape a, Shape b)
    {
        double r = arc.Radius!.Value;
        if (a.IsArc && b.IsArc && Point2.Distance(a.At, b.At) < 1e-6)
        {
            // Concentric circles: B1= is the direction of its centre from theirs.
            double inner = Math.Min(a.Radius, b.Radius), outer = Math.Max(a.Radius, b.Radius);
            double? away = Math.Abs(outer - inner - 2 * r) < Touches ? outer - r : Math.Abs(outer + inner - 2 * r) < Touches ? outer - r : null;
            return arc.Angle is double angle && away is double distance ? [a.At + Direction(angle) * distance] : [];
        }
        if (arc.Match == 0)
        {
            var centres = Crossings(Beside(a, r, arc.Turn), Beside(b, r, arc.Turn));
            int crossing = _elements[i].Crossing;
            return crossing == 0 || centres.Count < 2 ? centres
                : [centres.OrderByDescending(p => Left(i, a, b, p) * (crossing == 1 ? 1 : -1)).First()];
        }

        // K1=: how it touches each of them, whichever way they go round (10.4.3, 10.4.4).
        int type = arc.Match % 10, side = arc.Match / 10;
        Shape Locus(Shape shape, Shape other, bool outside)
        {
            if (shape.IsArc)
                return Shape.Circle(shape.At, outside ? shape.Radius + r : Math.Abs(shape.Radius - r), 1);
            // Beside the line, on the circle's side of it.
            double towards = Point2.Cross(shape.Way, other.At - shape.At) >= 0 ? 1 : -1;
            return Shape.Line(shape.At + shape.Way.Left() * (towards * r), shape.Way);
        }
        bool firstOutside, secondOutside;
        if (a.IsArc != b.IsArc)
            firstOutside = secondOutside = type != 1;
        else if (!a.IsArc)
            return Crossings(Beside(a, r, arc.Turn), Beside(b, r, arc.Turn));
        else if (type is 6 or 7)
            (firstOutside, secondOutside) = (a.Radius < b.Radius && type == 6, b.Radius <= a.Radius && type == 6);
        else
            (firstOutside, secondOutside) = (type is 2 or 4, type is 2 or 5);
        return Crossings(Locus(a, b, firstOutside), Locus(b, a, secondOutside))
            .OrderByDescending(p => Left(i, a, b, p) * (side == 1 ? 1 : -1)).Take(1).ToList();
    }

    /// <summary>A rounding that ends at a programmed point itself: the way off a contour (10.3.7).</summary>
    private List<Contour> OffTo(List<Contour> contours, int i, Shape here, Point2 end)
    {
        var arc = _elements[i + 1];
        var found = new List<Contour>();
        foreach (var centre in Crossings(Beside(here, arc.Radius!.Value, arc.Turn), Shape.Circle(end, arc.Radius.Value, 1)))
        {
            var circle = Shape.Circle(centre, arc.Radius.Value, arc.Turn);
            found.AddRange(contours.Select(c => Add(c, i, here, Touch(here, centre, arc))).OfType<Contour>()
                .Select(c => Add(c, i + 1, circle, end)).OfType<Contour>());
        }
        return found;
    }
}
