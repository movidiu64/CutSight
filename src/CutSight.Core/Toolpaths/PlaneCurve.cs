namespace CutSight.Core.Toolpaths;

/// <summary>A point in the XY plane.</summary>
internal readonly record struct Point2(double X, double Y)
{
    public static Point2 operator +(Point2 a, Point2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Point2 operator -(Point2 a, Point2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Point2 operator *(Point2 a, double s) => new(a.X * s, a.Y * s);

    public double Length => Math.Sqrt(X * X + Y * Y);

    /// <summary>Turned a quarter counter-clockwise.</summary>
    public Point2 Left() => new(-Y, X);

    public static double Cross(Point2 a, Point2 b) => a.X * b.Y - a.Y * b.X;
    public static double Dot(Point2 a, Point2 b) => a.X * b.X + a.Y * b.Y;
    public static double Distance(Point2 a, Point2 b) => (a - b).Length;
}

/// <summary>A straight line or an arc in the XY plane, with a direction. Positions along it run from 0 to 1.</summary>
internal sealed class PlaneCurve
{
    private PlaneCurve(Point2 start, Point2 end, Point2 centre, double radius, double from, double sweep)
    {
        (Start, End, Centre, Radius, _from, Sweep) = (start, end, centre, radius, from, sweep);
        (MinX, MaxX) = (Math.Min(start.X, end.X), Math.Max(start.X, end.X));
        (MinY, MaxY) = (Math.Min(start.Y, end.Y), Math.Max(start.Y, end.Y));
        if (!IsArc)
            return;
        // The quarter points of the circle that the arc passes.
        foreach (var (x, y, angle) in new[] { (1, 0, 0.0), (0, 1, Math.PI / 2), (-1, 0, Math.PI), (0, -1, -Math.PI / 2) })
        {
            if (!Contains(angle))
                continue;
            if (x > 0) MaxX = Math.Max(MaxX, centre.X + radius);
            if (x < 0) MinX = Math.Min(MinX, centre.X - radius);
            if (y > 0) MaxY = Math.Max(MaxY, centre.Y + radius);
            if (y < 0) MinY = Math.Min(MinY, centre.Y - radius);
        }
    }

    private readonly double _from;

    public Point2 Start { get; }
    public Point2 End { get; }
    public Point2 Centre { get; }
    public double Radius { get; }

    /// <summary>The angle of an arc in radians, counter-clockwise positive; 0 for a line.</summary>
    public double Sweep { get; }

    public bool IsArc => Radius > 0;
    public double MinX { get; }
    public double MaxX { get; }
    public double MinY { get; }
    public double MaxY { get; }

    public double Length => IsArc ? Radius * Math.Abs(Sweep) : Point2.Distance(Start, End);

    public static PlaneCurve Line(Point2 start, Point2 end) => new(start, end, default, 0, 0, 0);

    /// <summary>
    /// An arc between two points about a centre (a full circle when they are the same). The centre is moved onto the
    /// line between the points where the rounding of the program's digits left it beside.
    /// </summary>
    public static PlaneCurve Arc(Point2 start, Point2 end, Point2 centre, bool counterClockwise)
    {
        var chord = end - start;
        if (chord.Length > 1e-9)
        {
            var middle = (start + end) * 0.5;
            var across = chord.Left() * (1 / chord.Length);
            centre = middle + across * Point2.Dot(centre - middle, across);
        }
        double radius = Point2.Distance(start, centre);
        if (radius < 1e-9)
            return Line(start, end);
        double from = Angle(start - centre), sweep = Angle(end - centre) - from;
        if (chord.Length <= 1e-9)
            sweep = counterClockwise ? 2 * Math.PI : -2 * Math.PI;
        else if (counterClockwise && sweep <= 0)
            sweep += 2 * Math.PI;
        else if (!counterClockwise && sweep >= 0)
            sweep -= 2 * Math.PI;
        return new(start, end, centre, radius, from, sweep);
    }

    private static PlaneCurve Arc(Point2 centre, double radius, double from, double sweep) =>
        new(On(centre, radius, from), On(centre, radius, from + sweep), centre, radius, from, sweep);

    /// <summary>The rounding of an outside corner: clockwise about the corner, from one direction to the other.</summary>
    public static PlaneCurve Fan(Point2 corner, double radius, Point2 fromDirection, Point2 toDirection)
    {
        double from = Angle(fromDirection), sweep = Angle(toDirection) - from;
        while (sweep > 0) sweep -= 2 * Math.PI;
        while (sweep <= -2 * Math.PI) sweep += 2 * Math.PI;
        return Arc(corner, radius, from, sweep);
    }

    private static double Angle(Point2 v) => Math.Atan2(v.Y, v.X);

    private static Point2 On(Point2 centre, double radius, double angle) =>
        new(centre.X + radius * Math.Cos(angle), centre.Y + radius * Math.Sin(angle));

    public Point2 At(double t) => t <= 0 ? Start : t >= 1 ? End
        : IsArc ? On(Centre, Radius, _from + Sweep * t) : Start + (End - Start) * t;

    /// <summary>The direction of travel, length 1.</summary>
    public Point2 Direction(double t)
    {
        if (!IsArc)
        {
            var d = End - Start;
            return d * (1 / Math.Max(d.Length, 1e-300));
        }
        double a = _from + Sweep * t;
        return Sweep > 0 ? new(-Math.Sin(a), Math.Cos(a)) : new(Math.Sin(a), -Math.Cos(a));
    }

    public PlaneCurve Reversed() => new(End, Start, Centre, Radius, _from + Sweep, -Sweep);

    public PlaneCurve Part(double t0, double t1) => t0 <= 0 && t1 >= 1 ? this
        : new(At(t0), At(t1), Centre, Radius, _from + Sweep * t0, Sweep * (t1 - t0));

    /// <summary>The curve moved to its left; null when an arc has no radius left.</summary>
    public PlaneCurve? Offset(double distance)
    {
        if (!IsArc)
        {
            var side = Direction(0).Left() * distance;
            return Line(Start + side, End + side);
        }
        double radius = Sweep > 0 ? Radius - distance : Radius + distance;
        return radius > 1e-7 ? Arc(Centre, radius, _from, Sweep) : null;
    }

    private bool Contains(double angle) => Position(angle) <= 1;

    /// <summary>Where along the arc an angle lies: 0 to 1 on it, above 1 past its end.</summary>
    private double Position(double angle)
    {
        double turn = Sweep > 0 ? angle - _from : _from - angle, sweep = Math.Abs(Sweep);
        turn -= Math.Floor(turn / (2 * Math.PI)) * 2 * Math.PI;
        // A hair before the start is the start, not nearly a full turn.
        if (turn > sweep && 2 * Math.PI - turn < 1e-9)
            turn = 0;
        return turn / sweep;
    }

    /// <summary>The position of the nearest point.</summary>
    public double Nearest(Point2 p)
    {
        if (!IsArc)
        {
            var d = End - Start;
            double squared = Point2.Dot(d, d);
            return squared < 1e-24 ? 0 : Math.Clamp(Point2.Dot(p - Start, d) / squared, 0, 1);
        }
        var v = p - Centre;
        if (v.Length < 1e-12)
            return 0;
        double t = Position(Angle(v));
        return t <= 1 ? t : Point2.Distance(p, Start) <= Point2.Distance(p, End) ? 0 : 1;
    }

    public double Distance(Point2 p) => Point2.Distance(p, At(Nearest(p)));

    /// <summary>A distance that is never more than the real one, quick to work out.</summary>
    public double AtLeast(Point2 p)
    {
        double dx = Math.Max(0, Math.Max(MinX - p.X, p.X - MaxX)), dy = Math.Max(0, Math.Max(MinY - p.Y, p.Y - MaxY));
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>How far the direction to the curve turns, seen from a point beside it, along the curve (radians).</summary>
    public double TurnSeenFrom(Point2 p)
    {
        if (!IsArc)
            return Seen(Start, End, 1).Angle;
        int parts = Math.Max(1, (int)Math.Ceiling(Math.Abs(Sweep) / 2));
        double sum = 0;
        bool inCircle = Point2.Distance(p, Centre) < Radius;
        var a = Start;
        for (int i = 1; i <= parts; i++)
        {
            var b = At((double)i / parts);
            int way = Math.Sign(Sweep);
            var (angle, side) = Seen(a, b, way);
            // Between the chord and the arc the direction turns the other way round.
            sum += inCircle && side != way ? angle + way * 2 * Math.PI : angle;
            a = b;
        }
        return sum;

        // The angle between the directions to two points, and which side of the line through them the point is on.
        (double Angle, int Side) Seen(Point2 from, Point2 to, int onLine)
        {
            Point2 u = from - p, v = to - p;
            double cross = Point2.Cross(u, v);
            int side = cross > 0 ? 1 : cross < 0 ? -1 : onLine;
            return (side * Math.Atan2(Math.Abs(cross), Point2.Dot(u, v)), side);
        }
    }

    /// <summary>Adds the positions where two curves meet or touch, also where one ends on the other or they overlap.</summary>
    public static void Meet(PlaneCurve a, PlaneCurve b, List<double> onA, List<double> onB)
    {
        const double Near = 1e-7;
        if (a.MaxX < b.MinX - Near || b.MaxX < a.MinX - Near || a.MaxY < b.MinY - Near || b.MaxY < a.MinY - Near)
            return;
        void Try(Point2 p)
        {
            double t = a.Nearest(p), u = b.Nearest(p);
            if (Point2.Distance(a.At(t), p) < Near && Point2.Distance(b.At(u), p) < Near)
            {
                onA.Add(t);
                onB.Add(u);
            }
        }
        foreach (var p in new[] { b.Start, b.End })
        {
            if (a.Distance(p) < Near)
                onA.Add(a.Nearest(p));
        }
        foreach (var p in new[] { a.Start, a.End })
        {
            if (b.Distance(p) < Near)
                onB.Add(b.Nearest(p));
        }
        if (!a.IsArc && !b.IsArc)
        {
            Point2 d = a.End - a.Start, e = b.End - b.Start;
            double cross = Point2.Cross(d, e);
            if (Math.Abs(cross) > 1e-12 * d.Length * e.Length)
                Try(a.Start + d * (Point2.Cross(b.Start - a.Start, e) / cross));
        }
        else if (a.IsArc && b.IsArc)
        {
            var between = b.Centre - a.Centre;
            double distance = between.Length;
            if (distance < 1e-9)
                return; // the same centre: they overlap or never meet
            double along = (distance * distance + a.Radius * a.Radius - b.Radius * b.Radius) / (2 * distance);
            double squared = a.Radius * a.Radius - along * along;
            if (squared < -1e-6 * Math.Max(1, a.Radius))
                return;
            double half = Math.Sqrt(Math.Max(0, squared));
            var u = between * (1 / distance);
            Try(a.Centre + u * along + u.Left() * half);
            Try(a.Centre + u * along - u.Left() * half);
        }
        else
        {
            var (line, arc) = a.IsArc ? (b, a) : (a, b);
            var u = line.Direction(0);
            var foot = line.Start + u * Point2.Dot(arc.Centre - line.Start, u);
            double squared = arc.Radius * arc.Radius - Math.Pow(Point2.Distance(foot, arc.Centre), 2);
            if (squared < -1e-6 * Math.Max(1, arc.Radius))
                return;
            double half = Math.Sqrt(Math.Max(0, squared));
            Try(foot + u * half);
            Try(foot - u * half);
        }
    }
}
