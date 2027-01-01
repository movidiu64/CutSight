using CutSight.Core.Geometry;

namespace CutSight.Core.Machining;

/// <summary>
/// One straight piece of a tilted tool's sweep, against vertical lines through the part. The tool is taken as going
/// on along its axis without end, as an upright one does in the heightmap. It is convex and moves straight, so what
/// it takes out of a vertical line is a single stretch.
/// </summary>
internal readonly struct TiltedSweep
{
    /// <summary>How closely the ends of a stretch are found for rounded and pointed tools, mm.</summary>
    private const double Tolerance = 1e-5;

    private readonly PlaneFrame _frame;
    private readonly ToolProfile _tool;
    private readonly bool _flat, _ball;
    private readonly double _radius, _end; // the height up to which it goes, in the plane
    private readonly double _ax, _ay, _bx, _by;     // the axis at both ends, in the plane
    private readonly double _ux, _uy, _length;      // the way from one to the other
    private readonly double _start, _slope;         // the height of the tip at the start, and how it goes up along the way
    private readonly double _dx, _dy, _dz, _flatness; // a vertical line's direction in the plane; the square of its part in X / Y
    private readonly Vec3 _a, _b;                   // the tip at both ends, on the part
    private readonly UnderPlanes _under;

    /// <summary>How many planes under the sweep are used to leave out cells, from its end round to its lower side.</summary>
    public const int Planes = 4;

    [System.Runtime.CompilerServices.InlineArray(Planes)]
    private struct UnderPlanes
    {
        private (double Base, double SlopeX, double SlopeY) _first;
    }

    /// <param name="a">The tip at the start, on the part.</param>
    /// <param name="b">The tip at the end.</param>
    /// <param name="slopes">The piece goes from the height of the one to that of the other; else the lower of the two counts for all of it.</param>
    private TiltedSweep(Vec3 a, Vec3 b, PlaneFrame frame, in ToolProfile tool, bool flat, double radius, double lift, bool slopes, double end = double.PositiveInfinity)
    {
        (_frame, _tool, _flat, _ball, _radius) = (frame, tool, flat, !flat && tool.IsBall, radius);
        var (pa, pb) = (frame.ToPlane(a), frame.ToPlane(b));
        Level = Math.Min(pa.Z, pb.Z) + lift;
        _end = Math.Max(pa.Z, pb.Z) + end;
        (_ax, _ay, _bx, _by) = (pa.X, pa.Y, pb.X, pb.Y);
        double x = _bx - _ax, y = _by - _ay;
        _length = Math.Sqrt(x * x + y * y);
        (_ux, _uy) = _length > 1e-12 ? (x / _length, y / _length) : (1, 0);
        _slope = slopes && _length > 1e-9 && Math.Abs(pb.Z - pa.Z) > 1e-7 ? (pb.Z - pa.Z) / _length : 0;
        _start = _slope == 0 ? Level : pa.Z + lift;
        (_a, _b) = (a + frame.Z * (_start - pa.Z), b + frame.Z * (_start + _slope * _length - pb.Z));
        (_dx, _dy, _dz) = (frame.X.Z, frame.Y.Z, frame.Z.Z);
        _flatness = _dx * _dx + _dy * _dy;
        for (int k = 0; k < Planes; k++)
            _under[k] = PlaneUnder(k * Math.PI / 2 / (Planes - 1));
    }

    /// <summary>The cutting part, with the shape of its end.</summary>
    public static TiltedSweep Cutter(Vec3 a, Vec3 b, PlaneFrame frame, in ToolProfile tool) =>
        new(a, b, frame, tool, tool.IsFlat, tool.Radius, 0, slopes: true);

    /// <summary>A cylinder about the tool's axis (a shank, a holder) that starts at a height above the tip, level at the lower end of the piece.</summary>
    /// <param name="end">The height above the tip where it ends.</param>
    public static TiltedSweep Cylinder(Vec3 a, Vec3 b, PlaneFrame frame, double radius, double height, double end = double.PositiveInfinity) =>
        new(a, b, frame, default, true, radius, height, slopes: false, end);

    /// <summary>Height of the tip along the tool's axis (in the frame's coordinates), at the lower end of the piece.</summary>
    public double Level { get; }

    /// <summary>Height along the tool's axis of a point of the part.</summary>
    public double Along(double x, double y, double z) => _frame.Z.X * x + _frame.Z.Y * y + _frame.Z.Z * z;

    /// <summary>How far a point lies above the tool's end, along its axis.</summary>
    public double Above(double x, double y, double z)
    {
        if (_flat && _slope == 0)
            return Along(x, y, z) - Level;
        var p = _frame.ToPlane(new Vec3(x, y, z));
        return p.Z - Lowest(p.X, p.Y);
    }

    /// <summary>
    /// The pieces to cut a straight move in: one when it keeps its height along the axis or only plunges, otherwise
    /// steps no higher than <paramref name="step"/>.
    /// </summary>
    /// <param name="plunges">Those too: a tool that leaves material over it takes more than it does at the lower end.</param>
    public static int Steps(Vec3 a, Vec3 b, PlaneFrame frame, double step, bool plunges = false)
    {
        var way = frame.ToPlane(b - a);
        double across = Math.Sqrt(way.X * way.X + way.Y * way.Y);
        return (across < 1e-9 && !plunges) || Math.Abs(way.Z) < 1e-9 ? 1 : (int)Math.Clamp(Math.Ceiling(Math.Abs(way.Z) / step), 1, 20_000);
    }

    /// <summary>
    /// A plane the whole sweep lies above, touching it: at angle 0 square to the axis at the tool's end, at a right
    /// angle along the lower side of the tool.
    /// </summary>
    /// <param name="around">Turned about the axis by this angle, to one side of the lower one.</param>
    private (double Base, double SlopeX, double SlopeY) PlaneUnder(double angle, double around = 0)
    {
        var (sin, cos) = Math.SinCos(angle);
        double lean = Math.Sqrt(_flatness);
        if (lean < 1e-9)
            return (double.NegativeInfinity, 0, 0); // from right below there is nothing under it
        var axis = _frame.Z;
        var up = new Vec3(-axis.X * _dz / lean, -axis.Y * _dz / lean, lean); // out of the lower side, square to the axis
        if (around != 0)
        {
            var (aside, along) = Math.SinCos(around);
            up = up * along + new Vec3(axis.Y / lean, -axis.X / lean, 0) * aside;
        }
        var normal = axis * cos + up * sin;
        if (normal.Z < 1e-6)
            return (double.NegativeInfinity, 0, 0); // it does not close the space below
        double At(Vec3 tip) => normal.X * tip.X + normal.Y * tip.Y + normal.Z * tip.Z;
        double low = Math.Min(At(_a), At(_b)) + (_flat ? -sin * _radius : _tool.Support(cos, sin));
        return (low / normal.Z, -normal.X / normal.Z, -normal.Y / normal.Z);
    }

    /// <summary>More such planes, to both sides of the lower one: together they lie close under a tool, so that the cells it does not reach are left out sooner.</summary>
    public (double Base, double SlopeX, double SlopeY)[] PlanesAround()
    {
        var planes = new (double, double, double)[Around.Length];
        for (int k = 0; k < planes.Length; k++)
            planes[k] = PlaneUnder(Around[k].Angle, Around[k].Around);
        return planes;
    }

    private static readonly (double Angle, double Around)[] Around = [.. from around in new[] { 25, -25, 50, -50, 75, -75, 105, -105, 135, -135, 0, 180 }
        from angle in around is 0 ? new[] { 15, 45, 75 } : new[] { 45, 20, 70, 90 } select (angle * Math.PI / 180, around * Math.PI / 180)];

    /// <summary>
    /// Heights the sweep stays above on the vertical line through x, y: base + slope · x on a line of constant Y.
    /// Quick to test, they leave only the cells near the cut to <see cref="Reach"/>.
    /// </summary>
    public void Under(double y, Span<(double Base, double Slope)> planes)
    {
        for (int k = 0; k < Planes; k++)
            planes[k] = (_under[k].Base + _under[k].SlopeY * y, _under[k].SlopeX);
    }

    /// <summary>
    /// The stretch of the vertical line through a point that the sweep takes out, or false when it misses the line.
    /// Only what lies between <paramref name="bottom"/> and <paramref name="top"/> is of interest.
    /// </summary>
    /// <param name="highest">The most that <paramref name="top"/> is for any line.</param>
    public bool Reach(double x, double y, double bottom, double top, out double low, out double high, double? highest = null)
    {
        var p = _frame.ToPlane(new Vec3(x, y, 0));
        low = double.PositiveInfinity;
        high = double.NegativeInfinity;
        // Within the radius of the way the axis goes: round both ends, and the strip between them.
        double px = p.X - _ax, py = p.Y - _ay;
        Round(px, py, ref low, ref high);
        if (_length > 1e-9)
        {
            Round(p.X - _bx, p.Y - _by, ref low, ref high);
            double from = double.NegativeInfinity, to = double.PositiveInfinity;
            if (Clip(px * _ux + py * _uy, _dx * _ux + _dy * _uy, 0, _length, ref from, ref to)
                && Clip(py * _ux - px * _uy, _dy * _ux - _dx * _uy, -_radius, _radius, ref from, ref to))
            {
                low = Math.Min(low, from);
                high = Math.Max(high, to);
            }
        }
        if (high <= low)
            return false;
        // Above its end along the axis, and under the other one.
        if (!Clip(p.Z, _dz, Level, _end, ref low, ref high) || Math.Max(low, bottom) >= Math.Min(high, top))
            return false;
        // The ends are searched for between places that do not depend on what is left of the stock: the same tool always finds the same ones.
        if (!_flat || _slope != 0)
        {
            if (!Within(bottom, highest ?? top, ref low, ref high) || !(_ball ? Ball(p, ref low, ref high) : _flat ? Slope(p, ref low, ref high) : Shape(p, ref low, ref high)))
                return false;
        }
        return Within(bottom, top, ref low, ref high);
    }

    private static bool Within(double bottom, double top, ref double low, ref double high)
    {
        low = Math.Max(low, bottom);
        high = Math.Min(high, top);
        return high > low;
    }

    /// <summary>A ball end. An end of the stretch that is not on the side of the tool is on the ball swept along the way.</summary>
    private bool Ball(Vec3 p, ref double low, ref double high)
    {
        bool lowIsSide = Depth(p, low) >= 0, highIsSide = Depth(p, high) >= 0;
        if (lowIsSide && highIsSide)
            return true;
        double px = p.X - _ax, py = p.Y - _ay, pz = p.Z - _start - _radius, from = double.PositiveInfinity, to = double.NegativeInfinity;
        Sphere(px, py, pz, ref from, ref to);
        if (_length > 1e-9)
        {
            double rise = _slope * _length;
            Sphere(p.X - _bx, p.Y - _by, pz - rise, ref from, ref to);
            // The round bar between them: farther from its middle line than the radius is outside.
            double part = 1 / Math.Sqrt(1 + _slope * _slope);
            double u = px * _ux + py * _uy, du = _dx * _ux + _dy * _uy, v = py * _ux - px * _uy, dv = _dy * _ux - _dx * _uy;
            double over = (pz - _slope * u) * part, dOver = (_dz - _slope * du) * part;
            double a = dv * dv + dOver * dOver, b = v * dv + over * dOver, d = b * b - a * (v * v + over * over - _radius * _radius);
            if (a > 1e-12 && d > 0)
            {
                double root = Math.Sqrt(d), enter = (-b - root) / a, leave = (-b + root) / a;
                if (Clip((u + _slope * pz) * part, (du + _slope * _dz) * part, 0, _length / part, ref enter, ref leave))
                    (from, to) = (Math.Min(from, enter), Math.Max(to, leave));
            }
        }
        return Ends(lowIsSide, highIsSide, from, to, ref low, ref high);
    }

    /// <summary>A flat end on a slope. An end of the stretch that is not on the side of the tool is on its flat end, somewhere on the way.</summary>
    private bool Slope(Vec3 p, ref double low, ref double high)
    {
        bool lowIsSide = Depth(p, low) >= 0, highIsSide = Depth(p, high) >= 0;
        if (lowIsSide && highIsSide)
            return true;
        double px = p.X - _ax, py = p.Y - _ay, pz = p.Z - _start, rise = _slope * _length, from = double.PositiveInfinity, to = double.NegativeInfinity;
        Standing(px, py, pz, ref from, ref to);
        Standing(p.X - _bx, p.Y - _by, pz - rise, ref from, ref to);
        // Between them the round end goes along the slope: at the height of the point it is this far from it.
        double u = _slope * (px * _ux + py * _uy) - pz, du = _slope * (_dx * _ux + _dy * _uy) - _dz;
        double v = _slope * (py * _ux - px * _uy), dv = _slope * (_dy * _ux - _dx * _uy);
        double a = du * du + dv * dv, b = u * du + v * dv, d = b * b - a * (u * u + v * v - _slope * _slope * _radius * _radius);
        if (a > 1e-24 && d > 0)
        {
            double root = Math.Sqrt(d), enter = (-b - root) / a, leave = (-b + root) / a;
            if (Clip(pz, _dz, Math.Min(0, rise), Math.Max(0, rise), ref enter, ref leave))
                (from, to) = (Math.Min(from, enter), Math.Max(to, leave));
        }
        return Ends(lowIsSide, highIsSide, from, to, ref low, ref high);
    }

    private static bool Ends(bool lowStays, bool highStays, double from, double to, ref double low, ref double high)
    {
        low = lowStays ? low : from;
        high = highStays ? high : to;
        return high > low;
    }

    /// <summary>The tool standing at one place, above its flat end.</summary>
    private void Standing(double px, double py, double pz, ref double low, ref double high)
    {
        double from = double.PositiveInfinity, to = double.NegativeInfinity;
        Round(px, py, ref from, ref to);
        if (to > from && Clip(pz, _dz, 0, double.PositiveInfinity, ref from, ref to))
            (low, high) = (Math.Min(low, from), Math.Max(high, to));
    }

    private void Sphere(double px, double py, double pz, ref double low, ref double high)
    {
        double b = px * _dx + py * _dy + pz * _dz, d = b * b - (px * px + py * py + pz * pz - _radius * _radius);
        if (d <= 0)
            return;
        double root = Math.Sqrt(d);
        low = Math.Min(low, -b - root);
        high = Math.Max(high, -b + root);
    }

    private void Round(double px, double py, ref double low, ref double high)
    {
        double b = px * _dx + py * _dy, c = px * px + py * py - _radius * _radius;
        if (_flatness < 1e-18)
        {
            // It stands along the line, from right below: all of it is inside, or nothing.
            if (c <= 0)
                (low, high) = (double.NegativeInfinity, double.PositiveInfinity);
            return;
        }
        double d = b * b - _flatness * c;
        if (d <= 0)
            return;
        double root = Math.Sqrt(d);
        low = Math.Min(low, (-b - root) / _flatness);
        high = Math.Max(high, (-b + root) / _flatness);
    }

    /// <summary>Keeps the part of a stretch where value + slope · z lies between two limits.</summary>
    private static bool Clip(double value, double slope, double min, double max, ref double low, ref double high)
    {
        if (Math.Abs(slope) < 1e-12)
            return value >= min && value <= max;
        double a = (min - value) / slope, b = (max - value) / slope;
        if (a > b)
            (a, b) = (b, a);
        low = Math.Max(low, a);
        high = Math.Min(high, b);
        return high > low;
    }

    /// <summary>The lowest that the tool's surface comes over a place in the plane, along its axis.</summary>
    private double Lowest(double x, double y)
    {
        double px = x - _ax, py = y - _ay, past = px * _ux + py * _uy;
        if (_slope != 0)
        {
            double beside = py * _ux - px * _uy;
            return _start + _tool.LowestAt(past, beside * beside, _length, _slope);
        }
        double t = Math.Clamp(past, 0, _length), ex = px - t * _ux, ey = py - t * _uy;
        return Level + _tool.HeightAt(Math.Min(Math.Sqrt(ex * ex + ey * ey), _radius));
    }

    /// <summary>How deep a point of the line is in the tool; negative outside. It has one hump along the line.</summary>
    private double Depth(Vec3 p, double z) => p.Z + z * _dz - Lowest(p.X + z * _dx, p.Y + z * _dy);

    private bool Shape(Vec3 p, ref double low, ref double high)
    {
        // An end that only touches the tool is no place to search from: the line may well go deep into it after that.
        const double deep = Tolerance / 5;
        double atLow = Depth(p, low), atHigh = Depth(p, high);
        if (atLow >= 0 && atHigh >= 0)
            return true;
        double inside = atLow > deep ? low : high;
        if (atLow <= deep && atHigh <= deep)
        {
            // Look for a place inside, towards the hump. When it is past an end, there is none.
            const double little = 1e-6;
            if (Depth(p, low + little) <= atLow || Depth(p, high - little) <= atHigh)
                return false;
            double a = low, b = high;
            bool found = false;
            while (b - a > Tolerance)
            {
                double m1 = a + (b - a) / 3, m2 = b - (b - a) / 3;
                double d1 = Depth(p, m1), d2 = Depth(p, m2);
                if (d1 > deep || d2 > deep)
                {
                    inside = d1 > deep ? m1 : m2;
                    found = true;
                    break;
                }
                if (d1 < d2) a = m1;
                else b = m2;
            }
            if (!found)
                return false;
        }
        if (atLow < 0)
            low = Edge(p, low, inside);
        if (atHigh < 0)
            high = Edge(p, high, inside);
        return high > low;
    }

    private double Edge(Vec3 p, double outside, double inside)
    {
        // False position; a side that stays twice running counts half, so that both close in.
        double depthIn = Depth(p, inside), depthOut = Depth(p, outside);
        int stayed = 0;
        for (int k = 0; k < 60 && Math.Abs(inside - outside) > Tolerance; k++)
        {
            double t = depthIn / (depthIn - depthOut);
            double at = inside + (outside - inside) * (k % 8 == 7 ? 0.5 : t);
            double depth = Depth(p, at);
            if (depth >= 0)
            {
                (inside, depthIn) = (at, depth);
                if (stayed > 0) depthOut /= 2;
                stayed = 1;
            }
            else
            {
                (outside, depthOut) = (at, depth);
                if (stayed < 0) depthIn /= 2;
                stayed = -1;
            }
            if (Math.Abs(depth) < Tolerance / 10)
                return at;
        }
        return inside;
    }

    /// <summary>The area seen from above where the sweep can meet a stock, or null when it never does.</summary>
    public Shadow? Over(StockBox stock)
    {
        // The slab between the bottom and the top of the stock, along the axis from the tip.
        double lean = _radius * Math.Sqrt(Math.Max(0, 1 - _dz * _dz));
        double lowest = Math.Min(_a.Z, _b.Z) - lean, highest = Math.Max(_a.Z, _b.Z) + lean;
        double farthest = (stock.Max - stock.Min).Length + ((stock.Max + stock.Min) * 0.5 - _a).Length + _length + _radius;
        double from = 0, to = farthest;
        if (Math.Abs(_dz) * farthest < 1e-9)
        {
            if (lowest >= stock.Max.Z || highest <= stock.Min.Z)
                return null;
        }
        else
        {
            double enter = _dz > 0 ? (stock.Min.Z - highest) / _dz : (stock.Max.Z - lowest) / _dz;
            double leave = _dz > 0 ? (stock.Max.Z - lowest) / _dz : (stock.Min.Z - highest) / _dz;
            from = Math.Max(from, enter);
            to = Math.Min(to, leave);
        }
        if (to <= from)
            return null;
        (double, double) At(Vec3 tip, double s, Vec3 axis) => (tip.X + axis.X * s, tip.Y + axis.Y * s);
        return new Shadow([At(_a, from, _frame.Z), At(_a, to, _frame.Z), At(_b, from, _frame.Z), At(_b, to, _frame.Z)], _radius);
    }

    /// <summary>The corners of an area (the smallest convex one around them counts) and a distance round it.</summary>
    internal readonly struct Shadow((double X, double Y)[] corners, double around)
    {
        public double MinX { get; } = corners.Min(c => c.X) - around;

        public double MaxX { get; } = corners.Max(c => c.X) + around;

        public double MinY { get; } = corners.Min(c => c.Y) - around;

        public double MaxY { get; } = corners.Max(c => c.Y) + around;

        /// <summary>The X range of the area on a line of constant Y (a little more at its ends), or false when it does not reach it.</summary>
        public bool Row(double y, out double min, out double max)
        {
            min = double.PositiveInfinity;
            max = double.NegativeInfinity;
            for (int i = 0; i < corners.Length; i++)
            {
                for (int j = i + 1; j < corners.Length; j++)
                {
                    var (p, q) = corners[i].Y <= corners[j].Y ? (corners[i], corners[j]) : (corners[j], corners[i]);
                    if (q.Y < y - around || p.Y > y + around)
                        continue;
                    double dy = q.Y - p.Y;
                    double t0 = dy > 1e-12 ? Math.Clamp((y - around - p.Y) / dy, 0, 1) : 0;
                    double t1 = dy > 1e-12 ? Math.Clamp((y + around - p.Y) / dy, 0, 1) : 1;
                    double x0 = p.X + (q.X - p.X) * t0, x1 = p.X + (q.X - p.X) * t1;
                    min = Math.Min(min, Math.Min(x0, x1) - around);
                    max = Math.Max(max, Math.Max(x0, x1) + around);
                }
            }
            return max > min;
        }
    }
}
