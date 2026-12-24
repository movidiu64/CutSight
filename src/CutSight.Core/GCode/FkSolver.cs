namespace CutSight.Core.GCode;

/// <summary>A straight line or an arc of an FK contour: what its block gives, and what it comes to.</summary>
internal sealed class FkElement(int line, bool isArc, bool tangent)
{
    public int Line { get; } = line;
    public bool IsArc { get; } = isArc;

    /// <summary>FLT / FCT: goes on in the direction the element before it ends in.</summary>
    public bool Tangent { get; } = tangent;

    /// <summary>The block's words with a number, by their names (X, IX, LEN, AN, CCX, P1X …).</summary>
    public Dictionary<string, double> Values { get; } = new();

    /// <summary>RX 13, RAN 18, PAR 17 …: the element a relative value counts from.</summary>
    public Dictionary<string, FkElement> References { get; } = new();

    public char Turn { get; set; } = '+';
    public char Closed { get; set; } = ' ';
    public (double X, double Y)? Pole { get; set; }
    public string Rest { get; set; } = "";
    public LocalText? Problem { get; set; }
    public bool Selected { get; set; }

    public bool Done { get; set; }
    public double StartX { get; set; }
    public double StartY { get; set; }
    public double EndX { get; set; }
    public double EndY { get; set; }
    public double CentreX { get; set; }
    public double CentreY { get; set; }
    public (double X, double Y)? StartDirection { get; set; }
    public (double X, double Y)? EndDirection { get; set; }
}

/// <summary>
/// Works out an FK contour. Every element has its end point (and an arc its centre) as unknowns, and every word of its
/// block is an equation. From the first element on, blocks are taken together until their equations leave nothing open;
/// they are solved from many start values, so that all the contours that fit are found. Where there are several, each
/// is followed through the rest of the contour; of those that get to its end the one is taken that crosses itself least,
/// whose lines do not run through the circles beside them, and that is the shortest.
/// </summary>
internal static class FkSolver
{
    private const int MaxTogether = 8;
    private const int MaxContours = 32;
    private const double Fits = 5e-3; // mm: drawings round to a few thousandths

    // Angles are measured by how far they lead aside, so an element of nearly no size would fit any of them: it has to have a size, and its angles.
    private const double Least = 4e-4; // of the size of the contour, but no more than
    private const double LeastMost = 0.02; // mm
    private const double Farthest = 50; // times the size of the contour: lines that nearly run beside each other meet somewhere, but nobody draws that
    private const double AngleFits = 0.1; // rad, what the rounding may do to the smallest elements

    /// <summary>One element worked out.</summary>
    private readonly record struct Solved(double EndX, double EndY, double CentreX, double CentreY);

    /// <param name="Cost">What makes it unlikely: crossing itself, then its length.</param>
    private sealed record Contour(Solved[] Elements, double Cost);

    /// <param name="failed">The first element that cannot be worked out, or -1.</param>
    /// <param name="ambiguous">The line from which the data allow more than one contour, or -1.</param>
    public static List<FkElement> Solve(List<FkElement> run, double startX, double startY, (double X, double Y)? direction,
        out int failed, out int ambiguous)
    {
        ambiguous = -1;
        failed = -1;
        var contours = new List<Contour> { new([], 0) };
        var random = new Random(1); // the same contour every time
        int budget = 6_000; // attempts: a second or two when the blocks contradict each other
        // The whole run, or as much of it as can be worked out.
        var best = contours[0];
        var complete = new List<Contour>();
        while (contours.Count > 0)
        {
            var next = new List<Contour>();
            foreach (var contour in contours)
            {
                if (contour.Elements.Length == run.Count)
                {
                    complete.Add(contour);
                    continue;
                }
                next.AddRange(Extend(run, contour, startX, startY, direction, random, ref budget));
            }
            if (next.Count > 1)
                next = next.Select(c => c with { Cost = Cost(run, c.Elements, startX, startY) }).ToList();
            foreach (var c in next)
            {
                if (c.Elements.Length > best.Elements.Length || (c.Elements.Length == best.Elements.Length && c.Cost < best.Cost))
                    best = c;
            }
            contours = next.OrderBy(c => c.Cost).Take(MaxContours).ToList();
        }
        if (complete.Count > 0)
        {
            best = complete.MinBy(c => c.Cost)!;
            for (int i = 0; i < run.Count && complete.Count > 1; i++)
            {
                if (complete.Any(c => !Same(c.Elements[i], best.Elements[i])))
                {
                    ambiguous = run[i].Line;
                    break;
                }
            }
        }
        else
        {
            failed = best.Elements.Length;
        }

        double x = startX, y = startY;
        for (int i = 0; i < best.Elements.Length; i++)
        {
            var (e, s) = (run[i], best.Elements[i]);
            (e.StartX, e.StartY, e.EndX, e.EndY, e.CentreX, e.CentreY) = (x, y, s.EndX, s.EndY, s.CentreX, s.CentreY);
            var state = new State(run, best.Elements, startX, startY, direction, [], 0);
            (e.StartDirection, e.EndDirection, e.Done) = (state.Direction(i, end: false), state.Direction(i, end: true), true);
            (x, y) = (s.EndX, s.EndY);
        }
        return run[..best.Elements.Length];
    }

    private static bool Same(Solved a, Solved b) =>
        Math.Abs(a.EndX - b.EndX) + Math.Abs(a.EndY - b.EndY) + Math.Abs(a.CentreX - b.CentreX) + Math.Abs(a.CentreY - b.CentreY) < 0.01;

    /// <summary>The contours one or more elements longer; none when the data are not enough or contradict each other.</summary>
    private static List<Contour> Extend(List<FkElement> run, Contour contour, double startX, double startY, (double X, double Y)? direction,
        Random random, ref int budget)
    {
        int first = contour.Elements.Length;
        for (int count = 1; count <= MaxTogether && first + count <= run.Count; count++)
        {
            var state = new State(run, contour.Elements, startX, startY, direction, [], count);
            int unknowns = state.Unknowns;
            double scale = state.Scale(out double midX, out double midY);
            // Can these equations fix anything at all? The last element's end may stay open.
            if (state.Residuals(state.Guess(random, midX, midY, scale)).Count < unknowns - 2)
                continue;
            var found = new List<(Contour Contour, double Error)>();
            int open = 0; // solutions with something left open even in the first element
            int closed = 0; // and those without
            int quiet = 0; // attempts since the last new solution
            for (int attempt = 0; attempt < 100 + 50 * count && budget > 0 && open < closed + 6 && quiet < 60; attempt++)
            {
                budget--;
                if (found.Count > 0)
                    quiet++;
                var x = Minimise(state, state.Guess(random, midX, midY, scale * (1 + attempt % 4)));
                if (x is null || !state.IsRight(x) || x.Where((v, i) => Math.Abs(v - (i % 2 == 0 ? midX : midY)) > Farthest * scale).Any())
                    continue;
                int fixedElements = Determined(state, x, count);
                if (fixedElements == 0)
                {
                    open++;
                    continue;
                }
                closed++;
                var elements = contour.Elements.Concat(state.Read(x).Take(fixedElements)).ToArray();
                if (found.Any(f => f.Contour.Elements.Length == elements.Length && !f.Contour.Elements.Where((s, i) => !Same(s, elements[i])).Any()))
                    continue;
                found.Add((new Contour(elements, 0), Square(state.Residuals(x))));
                quiet = 0;
            }
            // Far off, where lines nearly run beside each other, an open one can look as if it were not.
            if (closed > open || open == 0)
            {
                // Nothing fits at all: more blocks cannot mend that. Beside a contour that fits exactly, one that only nearly does is none.
                double best = found.Count == 0 ? 0 : found.Min(f => f.Error);
                return [.. found.Where(f => f.Error <= 100 * best + 1e-8).Select(f => f.Contour)];
            }
        }
        return [];
    }

    /// <summary>The contour's length, and much more for every time it crosses itself: a part's outline does not.</summary>
    private static double Cost(List<FkElement> run, Solved[] elements, double x, double y)
    {
        double total = 0;
        var points = new List<(double X, double Y)> { (x, y) };
        for (int i = 0; i < elements.Length; i++)
        {
            var e = elements[i];
            if (run[i].IsArc)
            {
                double radius = Distance(e.EndX, e.EndY, e.CentreX, e.CentreY), sweep = Sweep(x, y, e.EndX, e.EndY, e.CentreX, e.CentreY, run[i].Turn);
                double from = Math.Atan2(y - e.CentreY, x - e.CentreX), turn = run[i].Turn == '+' ? sweep : -sweep;
                total += radius * sweep;
                int steps = (int)Math.Ceiling(sweep / 0.2);
                for (int k = 1; k < steps; k++)
                    points.Add((e.CentreX + radius * Math.Cos(from + turn * k / steps), e.CentreY + radius * Math.Sin(from + turn * k / steps)));
            }
            else
            {
                total += Distance(x, y, e.EndX, e.EndY);
                // A line that runs through the circle beside it, in and out again, instead of ending where it meets it.
                if (i > 0 && run[i - 1].IsArc && Through(elements[i - 1], (x, y), (e.EndX, e.EndY)))
                    total += 1e5;
                if (i + 1 < elements.Length && run[i + 1].IsArc && Through(elements[i + 1], (e.EndX, e.EndY), (x, y)))
                    total += 1e5;
            }
            (x, y) = (e.EndX, e.EndY);
            points.Add((x, y));
        }
        int crossings = 0;
        for (int i = 0; i + 1 < points.Count; i++)
        {
            for (int k = i + 2; k + 1 < points.Count; k++)
            {
                if (Cross(points[i], points[i + 1], points[k], points[k + 1]))
                    crossings++;
            }
        }
        return total + crossings * 1e7;

        // From the joint, a point of the circle: is the line's other point of it before the line's far end?
        static bool Through(Solved arc, (double X, double Y) joint, (double X, double Y) far)
        {
            double length = Distance(joint.X, joint.Y, far.X, far.Y);
            double second = 2 * ((arc.CentreX - joint.X) * (far.X - joint.X) + (arc.CentreY - joint.Y) * (far.Y - joint.Y)) / Math.Max(length, 1e-9);
            return second > 1e-3 && second < length - 1e-3;
        }

        static bool Cross((double X, double Y) a, (double X, double Y) b, (double X, double Y) c, (double X, double Y) d)
        {
            static double Side((double X, double Y) p, (double X, double Y) q, (double X, double Y) r) =>
                ((q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X)) / Math.Max(Distance(p.X, p.Y, q.X, q.Y), 1e-9);
            const double off = 1e-3; // mm: touching, as where a closed contour ends, is no crossing
            double s1 = Side(a, b, c), s2 = Side(a, b, d), s3 = Side(c, d, a), s4 = Side(c, d, b);
            return ((s1 > off && s2 < -off) || (s1 < -off && s2 > off)) && ((s3 > off && s4 < -off) || (s3 < -off && s4 > off));
        }
    }

    private static double Distance(double ax, double ay, double bx, double by) => Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by));

    /// <summary>The angle an arc runs through, more than 0 and up to a full circle.</summary>
    private static double Sweep(double sx, double sy, double ex, double ey, double cx, double cy, char turn)
    {
        double a = Math.Atan2(ey - cy, ex - cx) - Math.Atan2(sy - cy, sx - cx);
        if (turn == '-')
            a = -a;
        while (a <= 1e-7)
            a += 2 * Math.PI;
        while (a > 2 * Math.PI + 1e-7)
            a -= 2 * Math.PI;
        return a;
    }

    /// <summary>Levenberg–Marquardt; null when it does not get to a point that fits.</summary>
    private static double[]? Minimise(State state, double[] x)
    {
        var r = state.Residuals(x);
        double error = Square(r), damping = 1e-3;
        for (int step = 0; step < 80; step++)
        {
            if (!double.IsFinite(error))
                return null;
            if (error < 1e-22)
                break;
            var j = Jacobian(state, x, r.Count);
            int n = x.Length;
            bool better = false;
            for (int attempt = 0; attempt < 8 && !better; attempt++)
            {
                var a = new double[n, n + 1];
                for (int p = 0; p < n; p++)
                {
                    for (int q = 0; q < n; q++)
                    {
                        double sum = 0;
                        for (int k = 0; k < r.Count; k++)
                            sum += j[k, p] * j[k, q];
                        a[p, q] = sum;
                    }
                    a[p, p] += damping * (a[p, p] + 1e-6);
                    for (int k = 0; k < r.Count; k++)
                        a[p, n] -= j[k, p] * r[k];
                }
                var delta = Gauss(a, n);
                if (delta is not null)
                {
                    var tried = new double[n];
                    for (int p = 0; p < n; p++)
                        tried[p] = x[p] + delta[p];
                    var after = state.Residuals(tried);
                    double now = Square(after);
                    if (now < error)
                    {
                        bool still = error - now < 1e-14 * error;
                        (x, r, error, better) = (tried, after, now, !still);
                        damping = Math.Max(damping / 10, 1e-12);
                        if (still)
                            break;
                        continue;
                    }
                }
                damping = Math.Min(damping * 8, 1e12);
            }
            if (!better)
                break;
        }
        return r.All(v => Math.Abs(v) < Fits) ? x : null;
    }

    private static double Square(List<double> r)
    {
        double sum = 0;
        foreach (double v in r)
            sum += v * v;
        return sum;
    }

    private static double[,] Jacobian(State state, double[] x, int rows)
    {
        var j = new double[rows, x.Length];
        for (int p = 0; p < x.Length; p++)
        {
            double at = x[p], h = 1e-6 * Math.Max(1, Math.Abs(at));
            x[p] = at + h;
            var up = state.Residuals(x);
            x[p] = at - h;
            var down = state.Residuals(x);
            x[p] = at;
            for (int k = 0; k < rows; k++)
                j[k, p] = (up[k] - down[k]) / (2 * h);
        }
        return j;
    }

    private static double[]? Gauss(double[,] a, int n)
    {
        for (int col = 0; col < n; col++)
        {
            int pivot = col;
            for (int row = col + 1; row < n; row++)
            {
                if (Math.Abs(a[row, col]) > Math.Abs(a[pivot, col]))
                    pivot = row;
            }
            if (Math.Abs(a[pivot, col]) < 1e-300)
                return null;
            for (int k = 0; k <= n; k++)
                (a[col, k], a[pivot, k]) = (a[pivot, k], a[col, k]);
            for (int row = col + 1; row < n; row++)
            {
                double f = a[row, col] / a[col, col];
                for (int k = col; k <= n; k++)
                    a[row, k] -= f * a[col, k];
            }
        }
        var x = new double[n];
        for (int row = n - 1; row >= 0; row--)
        {
            double sum = a[row, n];
            for (int k = row + 1; k < n; k++)
                sum -= a[row, k] * x[k];
            x[row] = sum / a[row, row];
        }
        return x;
    }

    /// <summary>
    /// How many elements from the first on have nothing left open at a solution: the directions the equations do not
    /// see (the null space of their derivatives) must not move them.
    /// </summary>
    private static int Determined(State state, double[] x, int count)
    {
        int n = x.Length;
        var r = state.Residuals(x);
        var j = Jacobian(state, x, r.Count);
        int rows = r.Count, rank = 0;
        var pivots = new int[n];
        var isPivot = new bool[n];
        // Reduced row echelon form with full pivoting.
        while (rank < Math.Min(rows, n))
        {
            int pr = -1, pc = -1;
            double most = 1e-5;
            for (int a = rank; a < rows; a++)
            {
                for (int b = 0; b < n; b++)
                {
                    if (!isPivot[b] && Math.Abs(j[a, b]) > most)
                        (pr, pc, most) = (a, b, Math.Abs(j[a, b]));
                }
            }
            if (pr < 0)
                break;
            for (int b = 0; b < n; b++)
                (j[rank, b], j[pr, b]) = (j[pr, b], j[rank, b]);
            double d = j[rank, pc];
            for (int b = 0; b < n; b++)
                j[rank, b] /= d;
            for (int a = 0; a < rows; a++)
            {
                double f = j[a, pc];
                if (a == rank || f == 0)
                    continue;
                for (int b = 0; b < n; b++)
                    j[a, b] -= f * j[rank, b];
            }
            (isPivot[pc], pivots[rank]) = (true, pc);
            rank++;
        }
        var open = new bool[n];
        for (int b = 0; b < n; b++)
        {
            if (isPivot[b] || (rank == n - 1 && Isolated(b)))
                continue;
            open[b] = true;
            for (int a = 0; a < rank; a++)
            {
                if (Math.Abs(j[a, b]) > 1e-4)
                    open[pivots[a]] = true;
            }
        }
        int elements = 0;
        while (elements < count && !state.VariablesOf(elements).Any(v => open[v]))
            elements++;
        return elements;

        // Where a circle is only touched (its end X at its outermost point) the derivatives see nothing, and the solution
        // stands alone all the same: from a step aside the way leads back to it.
        bool Isolated(int free)
        {
            var aside = (double[])x.Clone();
            aside[free] += 0.5;
            for (int a = 0; a < rank; a++)
                aside[pivots[a]] -= 0.5 * j[a, free];
            return Minimise(state, aside) is { } back && !back.Where((v, i) => Math.Abs(v - x[i]) > 0.02).Any();
        }
    }

    /// <summary>The equations of the elements being worked out together, after those that are done.</summary>
    private sealed class State(List<FkElement> run, Solved[] done, double startX, double startY, (double X, double Y)? startDirection, double[] x, int count)
    {
        private double[] _x = x;
        private double _least; // the least length and radius; set with the size

        public int Unknowns => Enumerable.Range(0, count).Sum(i => run[done.Length + i].IsArc ? 4 : 2);

        public IEnumerable<int> VariablesOf(int element)
        {
            int at = First(element);
            return Enumerable.Range(at, run[done.Length + element].IsArc ? 4 : 2);
        }

        private int First(int element)
        {
            int at = 0;
            for (int i = 0; i < element; i++)
                at += run[done.Length + i].IsArc ? 4 : 2;
            return at;
        }

        private Solved At(int i)
        {
            if (i < 0)
                return new(startX, startY, 0, 0);
            if (i < done.Length)
                return done[i];
            int v = First(i - done.Length);
            return run[i].IsArc ? new(_x[v], _x[v + 1], _x[v + 2], _x[v + 3]) : new(_x[v], _x[v + 1], 0, 0);
        }

        public IEnumerable<Solved> Read(double[] x)
        {
            _x = x;
            return Enumerable.Range(done.Length, count).Select(At).ToList();
        }

        /// <summary>The direction of travel at the start or end of an element of the run; before the run, the direction it begins with.</summary>
        public (double X, double Y)? Direction(int i, bool end)
        {
            if (i < 0)
                return startDirection;
            var (s, e) = (At(i - 1), At(i));
            if (!run[i].IsArc)
                return Unit(e.EndX - s.EndX, e.EndY - s.EndY);
            var (nx, ny) = end ? Unit(e.EndX - e.CentreX, e.EndY - e.CentreY) : Unit(s.EndX - e.CentreX, s.EndY - e.CentreY);
            return run[i].Turn == '+' ? (-ny, nx) : (ny, -nx);
        }

        private static (double X, double Y) Unit(double x, double y)
        {
            double length = Math.Sqrt(x * x + y * y);
            return length < 1e-12 ? (0, 0) : (x / length, y / length);
        }

        /// <summary>The size of the contour, from the numbers the blocks give.</summary>
        public double Scale(out double midX, out double midY)
        {
            var from = At(done.Length - 1);
            List<double> xs = [from.EndX], ys = [from.EndY];
            double size = 1;
            for (int i = done.Length; i < done.Length + count; i++)
            {
                foreach (var (name, v) in run[i].Values)
                {
                    if (name is "X" or "CCX" or "PDX" or "P1X" or "P2X" or "P3X")
                        xs.Add(v);
                    else if (name is "Y" or "CCY" or "PDY" or "P1Y" or "P2Y" or "P3Y")
                        ys.Add(v);
                    else if (name is not ("AN" or "IAN" or "PA" or "IPA" or "CCPA" or "ICCPA" or "CCA"))
                        size = Math.Max(size, Math.Abs(v));
                }
                if (run[i].Pole is (double px, double py))
                {
                    xs.Add(px);
                    ys.Add(py);
                }
            }
            (midX, midY) = ((xs.Min() + xs.Max()) / 2, (ys.Min() + ys.Max()) / 2);
            size = Math.Max(size, Math.Max(xs.Max() - xs.Min(), ys.Max() - ys.Min()));
            _least = Math.Min(Least * size, LeastMost);
            return size;
        }

        public double[] Guess(Random random, double midX, double midY, double scale)
        {
            var guess = new double[Unknowns];
            for (int i = 0; i < guess.Length; i++)
                guess[i] = (i % 2 == 0 ? midX : midY) + (random.NextDouble() - 0.5) * 2 * scale;
            return guess;
        }

        /// <summary>
        /// What the blocks ask for, each 0 when it is met, in mm. The same blocks always give the same number of them.
        /// </summary>
        public List<double> Residuals(double[] x) => Check(x, null);

        /// <summary>The signs the equations do not see: which way a line runs, on which side the arc turns.</summary>
        public bool IsRight(double[] x)
        {
            var signs = new List<double>();
            Check(x, signs);
            return signs.All(v => v > 0);
        }

        private List<double> Check(double[] x, List<double>? signs)
        {
            _x = x;
            var r = new List<double>();
            for (int i = done.Length; i < done.Length + count; i++)
            {
                var e = run[i];
                var (s, p) = (At(i - 1), At(i));
                double dx = p.EndX - s.EndX, dy = p.EndY - s.EndY, chord = Math.Sqrt(dx * dx + dy * dy);
                var v = e.Values;

                // The end point.
                if (v.TryGetValue("X", out double given)) r.Add(p.EndX - given);
                if (v.TryGetValue("Y", out given)) r.Add(p.EndY - given);
                if (v.TryGetValue("IX", out given)) r.Add(p.EndX - given - (End("RX", i)?.X ?? s.EndX));
                if (v.TryGetValue("IY", out given)) r.Add(p.EndY - given - (End("RY", i)?.Y ?? s.EndY));
                Polar(p.EndX, p.EndY, "PR", "PA", s, i, e, r, signs);
                if (v.TryGetValue("LEN", out given)) r.Add(chord - Math.Abs(given));
                signs?.Add(chord - _least);

                // Its first direction.
                var way = Direction(i, end: false) ?? (0, 0);
                double weight = e.IsArc ? Math.Sqrt(Square(s.EndX - p.CentreX) + Square(s.EndY - p.CentreY)) : chord;
                void Towards((double X, double Y) u)
                {
                    double aside = way.X * u.Y - way.Y * u.X;
                    r.Add(aside * weight);
                    signs?.Add(way.X * u.X + way.Y * u.Y);
                    signs?.Add(AngleFits - Math.Abs(aside));
                }
                if (e.Tangent && Direction(i - 1, end: true) is (double, double) before)
                    Towards(before);
                if (v.TryGetValue("AN", out given))
                    Towards(Turned((1, 0), given));
                if (v.TryGetValue("IAN", out given))
                {
                    // From the direction of the block before, or of the block RAN names.
                    var from = e.References.TryGetValue("RAN", out var other) ? DirectionOf(other) : Direction(i - 1, end: true);
                    if (from is (double, double) known)
                        Towards(Turned(known, given));
                }

                if (e.IsArc)
                {
                    double atStart = weight, atEnd = Math.Sqrt(Square(p.EndX - p.CentreX) + Square(p.EndY - p.CentreY));
                    r.Add(atStart - atEnd);
                    signs?.Add(atEnd - _least);
                    if (v.TryGetValue("R", out given)) r.Add(atEnd - Math.Abs(given));
                    if (v.TryGetValue("CCX", out given)) r.Add(p.CentreX - given);
                    if (v.TryGetValue("CCY", out given)) r.Add(p.CentreY - given);
                    if (v.TryGetValue("ICCX", out given)) r.Add(p.CentreX - given - (End("RCCX", i)?.X ?? s.EndX));
                    if (v.TryGetValue("ICCY", out given)) r.Add(p.CentreY - given - (End("RCCY", i)?.Y ?? s.EndY));
                    Polar(p.CentreX, p.CentreY, "CCPR", "CCPA", s, i, e, r, signs);
                    if (v.TryGetValue("CCA", out given) && Math.Abs(given) > 1e-9)
                    {
                        double sweep = Sweep(s.EndX, s.EndY, p.EndX, p.EndY, p.CentreX, p.CentreY, e.Turn), wanted = Math.Abs(given) * Math.PI / 180;
                        double aside = Math.IEEERemainder(sweep - wanted, 2 * Math.PI);
                        r.Add(aside * atEnd);
                        signs?.Add(AngleFits - Math.Abs(aside));
                    }
                    for (int k = 1; k <= 3; k++)
                    {
                        if (v.TryGetValue($"P{k}X", out double qx) && v.TryGetValue($"P{k}Y", out double qy))
                            r.Add(Math.Sqrt(Square(qx - p.CentreX) + Square(qy - p.CentreY)) - atEnd);
                    }
                    if (v.TryGetValue("PDX", out double nx) && v.TryGetValue("PDY", out double ny) && v.TryGetValue("D", out double off))
                        r.Add(Math.Abs(Math.Sqrt(Square(nx - p.CentreX) + Square(ny - p.CentreY)) - atEnd) - Math.Abs(off));
                    continue;
                }

                double Beside(double qx, double qy) => (qx - s.EndX) * way.Y - (qy - s.EndY) * way.X; // from the line, signed
                for (int k = 1; k <= 3; k++)
                {
                    if (v.TryGetValue($"P{k}X", out double qx) && v.TryGetValue($"P{k}Y", out double qy))
                        r.Add(Beside(qx, qy));
                }
                if (v.TryGetValue("PDX", out double fx) && v.TryGetValue("PDY", out double fy) && v.TryGetValue("D", out double away))
                    r.Add(Math.Abs(Beside(fx, fy)) - Math.Abs(away));
                if (e.References.TryGetValue("PAR", out var parallel) && DirectionOf(parallel) is (double ux, double uy))
                {
                    r.Add((way.X * uy - way.Y * ux) * weight);
                    if (v.TryGetValue("DP", out given) && EndOf(parallel) is (double lx, double ly))
                        r.Add(Math.Abs((s.EndX - lx) * uy - (s.EndY - ly) * ux) - Math.Abs(given));
                }
            }
            // CLSD-: back to where the element with CLSD+ begins.
            int last = done.Length + count - 1;
            if (count > 0 && run[last].Closed == '-')
            {
                int opened = run.FindLastIndex(last, e => e.Closed == '+');
                if (opened >= 0)
                {
                    var (from, to) = (At(opened - 1), At(last));
                    r.Add(to.EndX - from.EndX);
                    r.Add(to.EndY - from.EndY);
                }
            }
            return r;
        }

        /// <summary>A point by its distance from the pole and its angle there (PR / PA, CCPR / CCPA), absolute or incremental.</summary>
        private void Polar(double x, double y, string radius, string angle, Solved from, int i, FkElement e, List<double> r, List<double>? signs)
        {
            var v = e.Values;
            bool hasRadius = v.TryGetValue(radius, out double pr), hasAngle = v.TryGetValue(angle, out double pa);
            bool stepRadius = v.TryGetValue("I" + radius, out double ipr), stepAngle = v.TryGetValue("I" + angle, out double ipa);
            if (e.Pole is not (double px, double py) || !(hasRadius || hasAngle || stepRadius || stepAngle))
                return;
            double dx = x - px, dy = y - py, distance = Math.Sqrt(dx * dx + dy * dy);
            if (stepRadius)
            {
                var (bx, by) = End("R" + radius, i) ?? (from.EndX, from.EndY);
                (hasRadius, pr) = (true, Math.Sqrt(Square(bx - px) + Square(by - py)) + ipr);
            }
            if (stepAngle)
            {
                var (bx, by) = End("R" + angle, i) ?? (from.EndX, from.EndY);
                (hasAngle, pa) = (true, Math.Atan2(by - py, bx - px) * 180 / Math.PI + ipa);
            }
            var u = Turned((1, 0), pa);
            if (hasRadius && hasAngle)
            {
                r.Add(dx - pr * u.X);
                r.Add(dy - pr * u.Y);
            }
            else if (hasRadius)
            {
                r.Add(distance - Math.Abs(pr));
            }
            else
            {
                r.Add(dx * u.Y - dy * u.X);
                signs?.Add(dx * u.X + dy * u.Y);
            }
        }

        /// <summary>The end point of the block a relative coordinate names; null when none is named.</summary>
        private (double X, double Y)? End(string reference, int i) =>
            run[i].References.TryGetValue(reference, out var other) ? EndOf(other) : null;

        private (double X, double Y)? EndOf(FkElement other)
        {
            int at = run.IndexOf(other);
            if (at >= 0)
                return at < done.Length + count ? (At(at).EndX, At(at).EndY) : null;
            return other.Done ? (other.EndX, other.EndY) : null;
        }

        /// <summary>An element's direction: a line's, or the tangent an arc begins with.</summary>
        private (double X, double Y)? DirectionOf(FkElement other)
        {
            int at = run.IndexOf(other);
            if (at >= 0)
                return at < done.Length + count ? Direction(at, end: false) : null;
            return other.StartDirection;
        }

        private static (double X, double Y) Turned((double X, double Y) u, double degrees)
        {
            double a = degrees * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a);
            return (u.X * cos - u.Y * sin, u.X * sin + u.Y * cos);
        }

        private static double Square(double v) => v * v;
    }
}
