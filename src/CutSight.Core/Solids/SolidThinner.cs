using CutSight.Core.Geometry;

namespace CutSight.Core.Solids;

/// <summary>
/// Fewer and larger triangles for a freely curved surface: corners are taken out as long as what is left stays near to all the triangles that
/// were there. The corners on its rim, where other faces are, only go along that line; its ends stay.
/// </summary>
internal sealed class SolidThinner
{
    /// <summary>Flatter than this, a triangle is only a line, mm.</summary>
    private const double Line = 1e-5;

    /// <summary>How far the rim may be moved, mm.</summary>
    private const double Rim = 0.005;

    /// <summary>The sum of the squares of the distances from some planes, of any point.</summary>
    private readonly record struct Quadric(double XX, double XY, double XZ, double XW, double YY, double YZ, double YW, double ZZ, double ZW, double WW)
    {
        public static Quadric Of(Vec3 n, Vec3 at)
        {
            double w = -Vec3.Dot(n, at);
            return new(n.X * n.X, n.X * n.Y, n.X * n.Z, n.X * w, n.Y * n.Y, n.Y * n.Z, n.Y * w, n.Z * n.Z, n.Z * w, w * w);
        }

        public static Quadric operator +(in Quadric a, in Quadric b) => new(a.XX + b.XX, a.XY + b.XY, a.XZ + b.XZ, a.XW + b.XW, a.YY + b.YY, a.YZ + b.YZ,
            a.YW + b.YW, a.ZZ + b.ZZ, a.ZW + b.ZW, a.WW + b.WW);

        public double At(Vec3 p) => XX * p.X * p.X + YY * p.Y * p.Y + ZZ * p.Z * p.Z + WW
            + 2 * (XY * p.X * p.Y + XZ * p.X * p.Z + YZ * p.Y * p.Z + XW * p.X + YW * p.Y + ZW * p.Z);
    }

    private readonly Vec3 _middle; // numbers are smaller, and squares surer, from here
    private readonly List<Vec3> _at = [];
    private readonly List<int> _names = [];           // of the corners, as they came
    private readonly List<List<int>> _around = [];    // the triangles at each corner
    private readonly List<(int A, int B, int C)> _triangles = [];
    private readonly List<int> _last = [], _next = []; // along the rim; −1 for a corner that stays, −2 for one that is not on it
    private readonly HashSet<(int, int)> _rim = [];
    private readonly List<Quadric> _off = [];         // from the triangles that were there, each by its area
    private readonly List<double> _weight = [];       // the area of these
    private readonly List<Quadric> _side = [];        // from the rim that was there
    private readonly IReadOnlyList<List<int>> _rims = [];
    private double _within;
    private int _most;

    private const int Stays = -1, Inside = -2;

    private SolidThinner(Func<int, Vec3> at, IReadOnlyList<(int A, int B, int C)> triangles, IReadOnlyList<List<int>> rims)
    {
        _middle = triangles.Count > 0 ? at(triangles[0].A) : Vec3.Zero;
        var own = new Dictionary<int, int>();
        int Own(int name)
        {
            if (!own.TryGetValue(name, out int n))
            {
                own[name] = n = _at.Count;
                _at.Add(at(name) - _middle);
                _names.Add(name);
                _around.Add([]);
                _last.Add(Inside);
                _next.Add(Inside);
            }
            return n;
        }
        foreach (var (a, b, c) in triangles)
        {
            var t = (Own(a), Own(b), Own(c));
            foreach (int n in Corners(t))
                _around[n].Add(_triangles.Count);
            _triangles.Add(t);
        }
        foreach (var rim in rims)
        {
            bool closed = rim[0] == rim[^1];
            for (int k = 0; k < rim.Count; k++)
            {
                int n = Own(rim[k]);
                if (k > 0)
                    _rim.Add(Key(Own(rim[k - 1]), n));
                if (closed && k == rim.Count - 1)
                    break;
                bool isEnd = k == 0 || k == rim.Count - 1; // of a closed one, three stay
                if (isEnd || (closed && (k == rim.Count / 3 || k == 2 * rim.Count / 3)))
                    (_last[n], _next[n]) = (Stays, Stays);
                else if (_last[n] != Stays)
                    (_last[n], _next[n]) = (Own(rim[k - 1]), Own(rim[k + 1]));
            }
        }
    }

    /// <param name="at">Where a corner is.</param>
    /// <param name="rims">The lines round the surface, in order; closed when the first corner comes again at the end. They are made shorter too.</param>
    public SolidThinner(IReadOnlyList<(int A, int B, int C)> triangles, Func<int, Vec3> at, IReadOnlyList<List<int>> rims)
        : this(at, triangles, rims)
    {
        _rims = rims;
        DropFolds();
        TurnLines(rims);
        FindPlanes();
    }

    public int Count => _triangles.Count(t => t.A >= 0);

    /// <summary>The triangles that are left, by the names of their corners.</summary>
    public IEnumerable<(int A, int B, int C)> Left => _triangles.Where(t => t.A >= 0).Select(t => (_names[t.A], _names[t.B], _names[t.C]));

    /// <param name="within">How far the surface may be moved by it from where it was at first, mm.</param>
    public void Thin(double within, CancellationToken cancel)
    {
        _within = within * within;
        // Corners with hundreds of triangles round them make all that follows slow: first without such ones, then the few that are left.
        foreach (int most in new[] { 24, int.MaxValue })
        {
            _most = most;
            Run(cancel);
        }
        TurnLines(_rims);
        foreach (var rim in _rims)
        {
            var kept = rim.Where((name, k) => k == 0 || k == rim.Count - 1 || !_gone.Contains(name)).ToList();
            rim.Clear();
            rim.AddRange(kept);
        }
    }

    private readonly HashSet<int> _gone = []; // corners taken out, by their names

    private static (int, int) Key(int a, int b) => a < b ? (a, b) : (b, a);

    private static IEnumerable<int> Corners((int A, int B, int C) t) => [t.A, t.B, t.C];

    private static bool Has((int A, int B, int C) t, int n) => t.A == n || t.B == n || t.C == n;

    private Vec3 Square((int A, int B, int C) t) => Vec3.Cross(_at[t.B] - _at[t.A], _at[t.C] - _at[t.A]);

    private double Height((int A, int B, int C) t)
    {
        double longest = Math.Max(Vec3.Distance(_at[t.A], _at[t.B]), Math.Max(Vec3.Distance(_at[t.B], _at[t.C]), Vec3.Distance(_at[t.C], _at[t.A])));
        return longest > 0 ? Square(t).Length / longest : 0;
    }

    /// <summary>Two triangles back to back, with the same corners, are nothing.</summary>
    private void DropFolds()
    {
        for (int k = 0; k < _triangles.Count; k++)
        {
            var (a, b, c) = _triangles[k];
            if (a < 0 || _rim.Contains(Key(a, b)) || _rim.Contains(Key(b, c)) || _rim.Contains(Key(c, a)))
                continue;
            if (_around[a].Exists(n => n != k && Has(_triangles[n], b) && Has(_triangles[n], c)))
            {
                Drop(_around[a].Find(n => n != k && Has(_triangles[n], b) && Has(_triangles[n], c)));
                Drop(k);
            }
        }
    }

    /// <summary>A triangle that is only a line gives its corner in the middle to the one over its long side.</summary>
    private void TurnLines(IReadOnlyList<List<int>> rims)
    {
        for (int round = 0; round < 4; round++)
        {
            bool any = false;
            for (int k = 0; k < _triangles.Count; k++)
            {
                var t = _triangles[k];
                if (t.A < 0 || Height(t) > Line)
                    continue;
                // Turned until the long side is the first.
                for (int n = 0; n < 2 && Vec3.Distance(_at[t.A], _at[t.B]) < Math.Max(Vec3.Distance(_at[t.B], _at[t.C]), Vec3.Distance(_at[t.C], _at[t.A])); n++)
                    t = (t.B, t.C, t.A);
                var (a, b, c) = t;
                if (Vec3.Distance(_at[a], _at[c]) < 1e-9 || Vec3.Distance(_at[b], _at[c]) < 1e-9)
                    continue; // two corners in one place: they become one
                if (_rim.Contains(Key(a, b)))
                {
                    // Then the rim goes through that corner.
                    if (_last[c] != Inside || rims.FirstOrDefault(r => At(r, a, b) > 0) is not { } rim)
                        continue;
                    int at = At(rim, a, b);
                    rim.Insert(at, _names[c]);
                    _rim.Remove(Key(a, b));
                    _rim.Add(Key(a, c));
                    _rim.Add(Key(c, b));
                    var (first, second) = rim[at - 1] == _names[a] ? (a, b) : (b, a);
                    (_last[c], _next[c]) = (first, second);
                    if (_next[first] >= 0) _next[first] = c;
                    if (_last[second] >= 0) _last[second] = c;
                    Drop(k);
                    any = true;
                    continue;
                }
                int other = _around[a].Find(n => n != k && Has(_triangles[n], b));
                if (other == 0 && !Has(_triangles[0], b) || !Has(_triangles[other], a) || other == k)
                    continue;
                int d = Corners(_triangles[other]).First(n => n != a && n != b);
                if (d == c)
                {
                    // Folded together: what is beside the one then meets what is beside the other.
                    Drop(k);
                    Drop(other);
                    any = true;
                    continue;
                }
                if (_around[c].Exists(n => Has(_triangles[n], d)))
                    continue;
                Drop(k);
                Drop(other);
                Put(k, (a, d, c));
                Put(other, (d, b, c));
                any = true;
            }
            if (!any)
                return;
        }

        int At(List<int> rim, int a, int b)
        {
            for (int k = 1; k < rim.Count; k++)
            {
                if ((rim[k - 1] == _names[a] && rim[k] == _names[b]) || (rim[k - 1] == _names[b] && rim[k] == _names[a]))
                    return k;
            }
            return -1;
        }
    }

    private void Drop(int triangle)
    {
        foreach (int n in Corners(_triangles[triangle]))
            _around[n].Remove(triangle);
        _triangles[triangle] = (-1, -1, -1);
    }

    private void Put(int triangle, (int A, int B, int C) corners)
    {
        _triangles[triangle] = corners;
        foreach (int n in Corners(corners))
            _around[n].Add(triangle);
    }

    private void FindPlanes()
    {
        _off.AddRange(Enumerable.Repeat(default(Quadric), _at.Count));
        _side.AddRange(Enumerable.Repeat(default(Quadric), _at.Count));
        _weight.AddRange(Enumerable.Repeat(1e-12, _at.Count));
        foreach (var t in _triangles)
        {
            if (t.A < 0 || Height(t) <= Line)
                continue;
            var n = Square(t).Unit();
            double area = Square(t).Length;
            var plane = Quadric.Of(n * Math.Sqrt(area), _at[t.A]);
            foreach (int c in Corners(t))
                (_off[c], _weight[c]) = (_off[c] + plane, _weight[c] + area);
            foreach (var (a, b) in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
            {
                if (!_rim.Contains(Key(a, b)))
                    continue;
                var side = Quadric.Of(Vec3.Cross(_at[b] - _at[a], n).Unit(), _at[a]) + Quadric.Of(n, _at[a]);
                (_side[a], _side[b]) = (_side[a] + side, _side[b] + side);
            }
        }
    }

    private void Run(CancellationToken cancel)
    {
        var version = new int[_at.Count];
        var queue = new PriorityQueue<(int Corner, int To, int Version), double>();
        for (int n = 0; n < _at.Count; n++)
            Offer(n);
        int done = 0;
        while (queue.TryDequeue(out var next, out _))
        {
            if (next.Version != version[next.Corner])
                continue;
            if (++done % 1000 == 0)
                cancel.ThrowIfCancellationRequested();
            var (from, to, _) = next;
            if (!Fits(from, to)) // something has changed at the other corner since
            {
                version[from]++;
                Offer(from);
                continue;
            }
            var beside = Beside(from).ToArray();
            foreach (int k in _around[from].ToArray())
            {
                var t = _triangles[k];
                Drop(k);
                if (!Has(t, to))
                    Put(k, (t.A == from ? to : t.A, t.B == from ? to : t.B, t.C == from ? to : t.C));
            }
            (_off[to], _weight[to], _side[to]) = (_off[to] + _off[from], _weight[to] + _weight[from], _side[to] + _side[from]);
            if (_last[from] >= 0)
            {
                var (last, after) = (_last[from], _next[from]);
                _rim.Remove(Key(last, from));
                _rim.Remove(Key(from, after));
                _rim.Add(Key(last, after));
                if (_next[last] >= 0) _next[last] = after;
                if (_last[after] >= 0) _last[after] = last;
            }
            _gone.Add(_names[from]);
            version[from]++;
            foreach (int n in beside)
            {
                version[n]++;
                Offer(n);
            }
        }

        void Offer(int from)
        {
            if (_last[from] == Stays || _around[from].Count == 0)
                return;
            // Of those that move nothing, the short lines first.
            _offers.Clear();
            if (_last[from] >= 0)
            {
                Try(_last[from]);
                Try(_next[from]);
            }
            else
            {
                foreach (int to in Beside(from))
                    Try(to);
            }
            _offers.Sort();
            foreach (var (off, to) in _offers)
            {
                if (!Fits(from, to))
                    continue;
                queue.Enqueue((from, to, version[from]), off);
                return;
            }

            void Try(int to)
            {
                double off = Off(from, _at[to]);
                if (off <= _within)
                    _offers.Add((Math.Max(off, 0) + 1e-9 * Vec3.Distance(_at[from], _at[to]), to));
            }
        }
    }

    // Used again and again: a list for each corner would take most of the time.
    private readonly List<(double Off, int To)> _offers = [];
    private readonly List<int> _beside = [];
    private int[] _seen = [];
    private int _mark;

    /// <summary>The corners that a corner has a line to; the list is good until the next call.</summary>
    private List<int> Beside(int corner)
    {
        _beside.Clear();
        int mark = Mark();
        _seen[corner] = mark;
        foreach (int k in _around[corner])
        {
            var (a, b, c) = _triangles[k];
            Add(a);
            Add(b);
            Add(c);
        }
        return _beside;

        void Add(int n)
        {
            if (_seen[n] == mark)
                return;
            _seen[n] = mark;
            _beside.Add(n);
        }
    }

    private int Mark()
    {
        if (_seen.Length < _at.Count)
            _seen = new int[_at.Count];
        return _mark += 2;
    }

    /// <summary>The square of how far a corner would come away, by what it stands for; the rim is another face's too, and stays finer.</summary>
    private double Off(int from, Vec3 to) => _last[from] >= 0 && _side[from].At(to) > Rim * Rim ? double.PositiveInfinity : 9 * _off[from].At(to) / _weight[from];



    /// <summary>Whether a corner can go into another one without folding the surface or tearing it.</summary>
    private bool Fits(int from, int to)
    {
        int common = 0;
        var own = _around[from];
        if (own.Count + _around[to].Count > _most)
            return false;
        int mark = Mark();
        foreach (int k in _around[to])
        {
            var (a, b, c) = _triangles[k];
            _seen[a] = _seen[b] = _seen[c] = mark;
        }
        _seen[from] = _seen[to] = 0;
        foreach (int k in own)
        {
            var (a, b, c) = _triangles[k];
            Count(a);
            Count(b);
            Count(c);
        }
        bool isRim = _rim.Contains(Key(from, to));
        if (common != (isRim ? 1 : 2))
            return false;
        foreach (int k in own)
        {
            var t = _triangles[k];
            if (Has(t, to))
            {
                int third = t.A != from && t.A != to ? t.A : t.B != from && t.B != to ? t.B : t.C;
                if (_rim.Contains(Key(from, third)) && _rim.Contains(Key(to, third)))
                    return false;
                continue;
            }
            var moved = (t.A == from ? to : t.A, t.B == from ? to : t.B, t.C == from ? to : t.C);
            double height = Height(moved);
            var (before, after) = (Square(t), Square(moved));
            if (Height(t) > Line ? height < Math.Min(Height(t), 20 * Line) || Vec3.Dot(before.Unit(), after.Unit()) < 0.7 : height <= Line && before.Length > 1e-14)
                return false;
        }
        return true;

        void Count(int n)
        {
            if (_seen[n] != mark)
                return;
            _seen[n] = mark + 1;
            common++;
        }
    }
}
