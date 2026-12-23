using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>
/// The heights at which a leaning wire passes through a column of the stock, as t: 0 on the program plane,
/// 1 on the other face. Below and above it the column is to the left (+1) or right (−1) of the wire's travel
/// (0 when the kerf reaches the end of the column); the weights say how sure that is (how far beside the wire).
/// </summary>
internal readonly record struct KerfSpan(double From, double To, int SideBelow, int SideAbove, double WeightBelow, double WeightAbove);

/// <summary>
/// A short piece of cutting with a leaning wire: the wire goes from A to B on the program plane while its other end goes
/// from C to D on the other face. At every height it runs along a straight piece between the two.
/// </summary>
internal readonly record struct RuledPiece(double Ax, double Ay, double Bx, double By, double Cx, double Cy, double Dx, double Dy)
{
    public (double X, double Y) StartAt(double t) => (Ax + (Cx - Ax) * t, Ay + (Cy - Ay) * t);

    public (double X, double Y) EndAt(double t) => (Bx + (Dx - Bx) * t, By + (Dy - By) * t);

    /// <summary>Distance from a point to the wire's path at a height.</summary>
    public double Distance(double x, double y, double t)
    {
        var (ax, ay) = StartAt(t);
        var (bx, by) = EndAt(t);
        double dx = bx - ax, dy = by - ay, square = dx * dx + dy * dy;
        double s = square < 1e-24 ? 0 : Math.Clamp(((x - ax) * dx + (y - ay) * dy) / square, 0, 1);
        double px = ax + s * dx - x, py = ay + s * dy - y;
        return Math.Sqrt(px * px + py * py);
    }

    /// <summary>The bounds in X and Y between two heights.</summary>
    public (double X0, double Y0, double X1, double Y1) Bounds(double low, double high)
    {
        var (a, b, c, d) = (StartAt(low), EndAt(low), StartAt(high), EndAt(high));
        return (Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X)), Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)),
            Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X)), Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y)));
    }

    /// <summary>On which side of the wire's travel a point is at a height (+1 left, −1 right, 0 on it), and how far beside it.</summary>
    public (int Side, double Beside) Side(double x, double y, double t)
    {
        var (ax, ay) = StartAt(t);
        var (bx, by) = EndAt(t);
        double dx = bx - ax, dy = by - ay, length = Math.Sqrt(dx * dx + dy * dy);
        double u = dx * (y - ay) - dy * (x - ax);
        return length < 1e-12 ? (0, 0) : (Math.Sign(u), Math.Abs(u) / length);
    }

    /// <summary>
    /// The heights between <paramref name="low"/> and <paramref name="high"/> where the wire passes within
    /// <paramref name="radius"/> of a point; returns how many spans there are (three at most).
    /// </summary>
    public int Reach(double x, double y, double radius, double low, double high, Span<KerfSpan> spans)
    {
        // Along the wire's path at t: d(t) = d0 + e·t, from its start to the point: p(t) = p0 − v·t. Across the
        // path u = d × p, along it n = d · p, both quadratic in t. The distance is smallest where u is 0 or
        // turns, or at the ends of the path; it changes rule where n is 0 or d².
        double d0x = Bx - Ax, d0y = By - Ay, ex = Dx - Cx - d0x, ey = Dy - Cy - d0y;
        double p0x = x - Ax, p0y = y - Ay, vx = Cx - Ax, vy = Cy - Ay;
        double u0 = d0x * p0y - d0y * p0x, u1 = ex * p0y - ey * p0x - (d0x * vy - d0y * vx), u2 = -(ex * vy - ey * vx);
        double n0 = d0x * p0x + d0y * p0y, n1 = ex * p0x + ey * p0y - (d0x * vx + d0y * vy), n2 = -(ex * vx + ey * vy);
        double q0 = d0x * d0x + d0y * d0y, q1 = 2 * (d0x * ex + d0y * ey), q2 = ex * ex + ey * ey;

        Span<double> at = stackalloc double[12];
        int count = 0;
        at[count++] = low;
        at[count++] = high;
        Roots(u2, u1, u0, low, high, at, ref count);
        if (Math.Abs(u2) > 1e-15)
            Inside(-u1 / (2 * u2), low, high, at, ref count);
        Roots(n2, n1, n0, low, high, at, ref count);
        Roots(n2 - q2, n1 - q1, n0 - q0, low, high, at, ref count);
        Nearest(p0x, p0y, vx, vy, low, high, at, ref count);
        Nearest(x - Bx, y - By, Dx - Bx, Dy - By, low, high, at, ref count);
        at = at[..count];
        at.Sort();

        var piece = this; // for the local function
        int found = 0;
        double? from = null;
        double before = at[0], distance = Distance(x, y, before) - radius;
        if (distance <= 0)
            from = before;
        for (int k = 1; k < at.Length; k++)
        {
            double t = at[k], next = Distance(x, y, t) - radius;
            if (distance > 0 && next <= 0)
                from = Border(x, y, radius, before, t);
            else if (distance <= 0 && next > 0 && from is double start)
            {
                Add(start, Border(x, y, radius, t, before), spans);
                from = null;
            }
            (before, distance) = (t, next);
        }
        if (from is double open)
            Add(open, high, spans);
        return found;

        void Add(double a, double b, Span<KerfSpan> into)
        {
            if (b - a < 1e-12 || found == into.Length)
                return;
            var (sideA, weightA) = a <= low ? (0, 0) : piece.Side(x, y, a);
            var (sideB, weightB) = b >= high ? (0, 0) : piece.Side(x, y, b);
            into[found++] = new KerfSpan(a, b, sideA, sideB, weightA, weightB);
        }
    }

    /// <summary>The height where the kerf ends, between one outside it and one inside.</summary>
    private double Border(double x, double y, double radius, double outside, double inside)
    {
        for (int k = 0; k < 16; k++)
        {
            double middle = (outside + inside) / 2;
            if (Distance(x, y, middle) <= radius) inside = middle;
            else outside = middle;
        }
        return inside;
    }

    private static void Roots(double a, double b, double c, double low, double high, Span<double> at, ref int count)
    {
        if (Math.Abs(a) < 1e-15)
        {
            if (Math.Abs(b) > 1e-15)
                Inside(-c / b, low, high, at, ref count);
            return;
        }
        double square = b * b - 4 * a * c;
        if (square < 0)
            return;
        double root = Math.Sqrt(square), q = -(b + (b >= 0 ? root : -root)) / 2;
        Inside(q / a, low, high, at, ref count);
        if (Math.Abs(q) > 1e-300)
            Inside(c / q, low, high, at, ref count);
    }

    private static void Nearest(double px, double py, double vx, double vy, double low, double high, Span<double> at, ref int count)
    {
        double square = vx * vx + vy * vy;
        if (square > 1e-15)
            Inside((px * vx + py * vy) / square, low, high, at, ref count);
    }

    private static void Inside(double t, double low, double high, Span<double> at, ref int count)
    {
        if (t > low && t < high)
            at[count++] = t;
    }
}
