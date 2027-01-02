using System.Collections.Concurrent;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Core.Solids;

/// <summary>
/// Makes a closed solid of the faces found on the stock. Which face meets which is taken from the triangles, for they are closed; where they meet
/// is worked out from the surfaces, so that both faces of an edge have the same one. A face for which that fails is written as small flat ones.
/// </summary>
internal sealed class SolidBuilder
{
    /// <summary>A line between two faces, from one corner where a third one meets them to the next.</summary>
    private sealed class Chain
    {
        public required List<int> Sides { get; init; }  // of the triangles on its left, one after the other
        public required int Left { get; init; }         // the two faces
        public required int Right { get; init; }
        public required List<int> Corners { get; set; } // of the mesh, from the first to the last; the same ones when it is closed
        public bool IsClosed { get; init; }
        public bool IsSmooth { get; set; }
        public SolidEdge? Edge { get; set; }
    }

    private readonly SolidFaces _faces;
    private readonly SolidMesh _mesh;
    private readonly StockFaces _stock;
    private readonly double _cell;
    private readonly CancellationToken _cancel;

    private int[] _faceOf = [];           // for each triangle
    private List<List<int>> _parts = [];  // the triangles of each face
    private double[] _areas = [];
    private readonly HashSet<int> _wrong = []; // faces that do not work out as what they were taken for
    private readonly List<(int Face, List<Vec3> Places)> _narrow = []; // where lines round a face cross each other
    private List<Chain> _chains = [];
    private Dictionary<int, (Chain Chain, bool Forward)> _chainOf = []; // by its first side, on either side of it
    private Dictionary<int, List<(Chain Chain, bool Starts)>> _ends = []; // the corners where three faces or more meet
    private List<Vec3> _at = [];
    private double _within;

    // Found again in each round, as most of what is freely curved stays as it was.
    private readonly ConcurrentDictionary<(Vec3 Near, Vec3 Normal), Vec3?> _exact = new();
    private readonly Func<(Vec3 Near, Vec3 Normal), Vec3?> _exactAt;

    private SolidBuilder(SolidFaces faces, StockFaces stock, CancellationToken cancel)
    {
        (_faces, _mesh, _stock, _cell, _cancel) = (faces, faces.Mesh, stock, stock.Probe.Map.Cell, cancel);
        _exactAt = at => stock.ExactAt(at.Near, at.Normal);
    }

    public static SolidShape Build(SolidFaces faces, StockFaces stock, CancellationToken cancel)
    {
        var builder = new SolidBuilder(faces, stock, cancel);
        int opened = 0, mended = 0;
        faces.FreeScraps();
        for (int round = 0; ; round++)
        {
            cancel.ThrowIfCancellationRequested();
            if (builder.TryBuild() is { } shape)
                return shape;
            // A face that only runs out to a point, there and back along one line, has triangles that are not its own.
            if (builder._wrong.Count == 0 && mended < 6 && builder.GivePointsAway())
            {
                mended++;
                round--;
                continue;
            }
            // Beside a place that is too narrow for a line on each side, more is drawn as it is.
            if (builder._narrow.Count > 0)
                opened++;
            foreach (var (face, places) in builder._narrow)
            {
                if (opened > 2)
                    builder._wrong.Add(face);
                double near = 2.5 * opened * builder._cell;
                foreach (int t in builder._parts[face])
                {
                    var (a, b, c, middle) = (builder._mesh.A(t), builder._mesh.B(t), builder._mesh.C(t), builder._mesh.Middle(t));
                    if (places.Exists(p => Vec3.Distance(p, middle) < near || Vec3.Distance(p, a) < near || Vec3.Distance(p, b) < near || Vec3.Distance(p, c) < near))
                        faces.Of[t] = SolidFaces.Free;
                }
            }
            // The faces that did not fit are drawn as they are; after some rounds, all those round them too.
            foreach (int face in builder._wrong)
            {
                foreach (int t in builder._parts[face])
                    faces.Of[t] = SolidFaces.Free;
            }
            faces.FreeScraps();
            if (round > 12)
                Array.Fill(faces.Of, SolidFaces.Free);
        }
    }

    /// <summary>The triangles of a face at each place where its rim turns back on itself go to the faces beside them. Whether there were any.</summary>
    private bool GivePointsAway()
    {
        bool any = false;
        foreach (var (face, places) in _narrow)
        {
            int own = _faces.Of[_parts[face][0]];
            var there = _parts[face].Where(t => Enumerable.Range(3 * t, 3).Any(k => _ends.ContainsKey(_mesh.Corners[k]) && places.Exists(p => Vec3.Distance(p, _at[_mesh.Corners[k]]) < 1e-6))).ToList();
            for (bool more = true; more;)
            {
                more = false;
                foreach (int t in there)
                {
                    if (_faces.Of[t] != own)
                        continue;
                    var beside = Enumerable.Range(3 * t, 3).Select(k => (Number: _faces.Of[_mesh.Over[k] / 3], Length: Vec3.Distance(_mesh.Points[_mesh.Corners[k]], _mesh.Points[_mesh.Corners[SolidMesh.Next(k)]])))
                        .Where(b => b.Number >= 0 && b.Number != own && LiesOn(t, _faces.Models[b.Number].Model)).ToList();
                    if (beside.Count == 0)
                        continue;
                    _faces.Of[t] = beside.MaxBy(b => b.Length).Number;
                    any = more = true;
                }
            }
        }
        return any;

        bool LiesOn(int t, FaceModel model) => new[] { _mesh.A(t), _mesh.B(t), _mesh.C(t) }.All(p => Math.Abs(model.Distance(p)) < 0.6 * _cell);
    }

    /// <summary>
    /// The surface as triangles, for formats that have nothing else: those of the drawing, with each corner put where it exactly is, on its face,
    /// on both at an edge; then as few as follow the surface.
    /// </summary>
    /// <param name="within">How far they may be from it, mm.</param>
    public static SolidTriangles Triangles(SolidFaces faces, StockFaces stock, double within, CancellationToken cancel)
    {
        var builder = new SolidBuilder(faces, stock, cancel);
        builder.Prepare();
        return builder.Placed(within);
    }

    private SolidTriangles Placed(double within)
    {
        var beside = new Dictionary<int, HashSet<int>>();
        for (int k = 0; k < _mesh.Corners.Length; k++)
        {
            if (!IsRim(k))
                continue;
            foreach (int corner in new[] { _mesh.Corners[k], _mesh.Corners[SolidMesh.Next(k)] })
            {
                if (!beside.TryGetValue(corner, out var list))
                    beside[corner] = list = [];
                list.Add(_faceOf[k / 3]);
            }
        }
        var faceAt = new int[_mesh.Points.Count];
        for (int k = 0; k < _mesh.Corners.Length; k++)
            faceAt[_mesh.Corners[k]] = _faceOf[k / 3];
        var at = _mesh.Points.ToArray();
        Parallel.For(0, at.Length, new ParallelOptions { CancellationToken = _cancel }, c =>
        {
            var models = (beside.TryGetValue(c, out var faces) ? faces.AsEnumerable() : [faceAt[c]]).Select(ModelOf).OfType<StockRegion>().Distinct().ToList();
            var there = _ends.ContainsKey(c) ? _at[c] : models.Count == 0 ? (Vec3?)null
                : models.Count == 1 ? models[0].Model.Foot(at[c]) : SolidMeet.Cross(models[0].Model, models[1].Model, at[c], _cell) ?? models[0].Model.Foot(at[c]);
            if (there is { } p && Vec3.Distance(p, at[c]) < _cell)
                at[c] = p;
        });
        _at = [.. at];
        var triangles = new List<(int A, int B, int C)>();
        for (int f = 0; f < _parts.Count; f++)
        {
            if (IsFree(f))
                triangles.AddRange(new FreeSurface(this, f, []).Triangles);
            else
                triangles.AddRange(_parts[f].Select(t => (_mesh.Corners[3 * t], _mesh.Corners[3 * t + 1], _mesh.Corners[3 * t + 2])));
        }
        var thinner = new SolidThinner(triangles, c => _at[c], []);
        thinner.Thin(within, _cancel);
        return SolidTriangles.Of(thinner.Left, c => _at[c]);
    }

    private StockRegion? ModelOf(int face) => _faces.Of[_parts[face][0]] is >= 0 and var number ? _faces.Models[number] : null;

    private bool IsFree(int face) => _faces.Of[_parts[face][0]] < 0;

    private void Prepare()
    {
        _wrong.Clear();
        _narrow.Clear();
        _parts = [.. _faces.SameFaces()];
        _areas = [.. _parts.Select(p => p.Sum(_mesh.AreaOf))];
        _faceOf = new int[_mesh.Count];
        for (int f = 0; f < _parts.Count; f++)
        {
            foreach (int t in _parts[f])
                _faceOf[t] = f;
        }
        _at = [.. _mesh.Points];
        _within = 0.001;
        FindChains();
        foreach (var chain in _chains)
            chain.IsSmooth = !IsFree(chain.Left) && !IsFree(chain.Right) && RunsOver(chain);
        foreach (int corner in _ends.Keys)
            SolveCorner(corner);
    }

    private SolidShape? TryBuild()
    {
        Prepare();
        if (_wrong.Count > 0)
            return null;
        var same = Join();
        foreach (var chain in _chains)
        {
            _cancel.ThrowIfCancellationRequested();
            if (IsFree(chain.Left) || IsFree(chain.Right) || (!chain.IsClosed && same(chain.Corners[0]) == same(chain.Corners[^1]) && LengthOf(chain) < Short(chain)))
                continue;
            var (a, b) = (same(chain.Corners[0]), same(chain.Corners[^1]));
            if (CurveOf(chain, a, b) is { } edge)
                chain.Edge = edge;
            else
                Blame([chain.Left, chain.Right]);
        }
        if (_wrong.Count > 0)
            return null;
        var free = MakeFree(same);
        return Assemble(same, free);
    }

    /// <summary>The smallest of the faces that do not fit together is the one that is most likely wrong.</summary>
    private void Blame(IEnumerable<int> faces)
    {
        int worst = faces.Where(f => !IsFree(f)).DefaultIfEmpty(-1).MinBy(f => f < 0 ? 0 : _areas[f]);
        if (worst >= 0)
            _wrong.Add(worst);
    }

    // ---------------------------------------------------------------- which face meets which

    private bool IsRim(int side) => _faceOf[side / 3] != _faceOf[_mesh.Over[side] / 3];

    /// <summary>The next side round the same face.</summary>
    private int NextRim(int side)
    {
        int next = SolidMesh.Next(side);
        while (!IsRim(next))
            next = SolidMesh.Next(_mesh.Over[next]);
        return next;
    }

    private void FindChains()
    {
        (_chains, _chainOf, _ends) = ([], [], []);
        var starts = new int[_mesh.Points.Count];
        for (int k = 0; k < _mesh.Corners.Length; k++)
        {
            if (IsRim(k))
                starts[_mesh.Corners[k]]++;
        }
        var done = new bool[_mesh.Corners.Length];
        for (int pass = 0; pass < 2; pass++) // from the corners first; what is left then goes round
        {
            for (int k = 0; k < done.Length; k++)
            {
                if (done[k] || !IsRim(k) || (pass == 0 && starts[_mesh.Corners[k]] == 2))
                    continue;
                var sides = new List<int>();
                var corners = new List<int> { _mesh.Corners[k] };
                int at = k;
                do
                {
                    sides.Add(at);
                    done[at] = done[_mesh.Over[at]] = true;
                    corners.Add(_mesh.Corners[SolidMesh.Next(at)]);
                    at = NextRim(at);
                }
                while (at != k && starts[corners[^1]] == 2);
                var chain = new Chain { Sides = sides, Left = _faceOf[k / 3], Right = _faceOf[_mesh.Over[k] / 3], Corners = corners, IsClosed = pass == 1 };
                _chains.Add(chain);
                _chainOf[sides[0]] = (chain, true);
                _chainOf[_mesh.Over[sides[^1]]] = (chain, false);
                if (chain.IsClosed)
                    continue;
                End(corners[0], chain, true);
                End(corners[^1], chain, false);
            }
        }

        void End(int corner, Chain chain, bool first)
        {
            if (!_ends.TryGetValue(corner, out var list))
                _ends[corner] = list = [];
            list.Add((chain, first));
        }
    }

    private double LengthOf(Chain chain)
    {
        double sum = 0;
        for (int k = 1; k < chain.Corners.Count; k++)
            sum += Vec3.Distance(_mesh.Points[chain.Corners[k - 1]], _mesh.Points[chain.Corners[k]]);
        return sum;
    }

    /// <summary>A line that is longer than this is real, also when its ends come to be in the same place.</summary>
    private double Short(Chain chain) => ModelOf(chain.Left) is { } a && ModelOf(chain.Right) is { } b ? 2 * SolidMeet.Reach(a.Model, b.Model, _cell) : 8 * _cell;

    /// <summary>Places along a line, as far from each other, with its direction there.</summary>
    private List<(Vec3 At, Vec3 Way)> Places(Chain chain, int count)
    {
        var points = chain.Corners.Select(c => _mesh.Points[c]).ToList();
        double all = LengthOf(chain), gone = 0;
        var found = new List<(Vec3, Vec3)>(count);
        int k = 1;
        for (int n = 0; n < count; n++)
        {
            double want = (n + 0.5) / count * all;
            while (k < points.Count - 1 && gone + Vec3.Distance(points[k - 1], points[k]) < want)
                gone += Vec3.Distance(points[k - 1], points[k++]);
            double part = Vec3.Distance(points[k - 1], points[k]);
            var at = part > 0 ? Vec3.Lerp(points[k - 1], points[k], Math.Clamp((want - gone) / part, 0, 1)) : points[k];
            found.Add((at, Direction(points, k, chain.IsClosed)));
        }
        return found;
    }

    /// <summary>The direction of a drawn line, over some of its points: they are not quite in a row.</summary>
    private Vec3 Direction(List<Vec3> points, int k, bool closed)
    {
        int count = points.Count, from = k - 1, to = k;
        for (int n = 0; n < 6 && Vec3.Distance(points[from], points[to]) < 6 * _cell; n++)
        {
            if (from > 0) from--;
            else if (closed && count > 16) from = count - 2;
            if (to < count - 1) to++;
            else if (closed && count > 16) to = 1;
        }
        return (points[to] - points[from]).Unit();
    }

    /// <summary>Whether two faces go over into each other smoothly along a line.</summary>
    private bool RunsOver(Chain chain)
    {
        var (a, b) = (ModelOf(chain.Left)!, ModelOf(chain.Right)!);
        int yes = 0, all = 0;
        foreach (var (at, way) in Places(chain, 7))
        {
            all++;
            if (TouchAt(a, b, at, way) is not null)
                yes++;
        }
        return yes > all / 2;
    }

    /// <summary>How far an edge may be from its two faces: as much as these are from what was cut.</summary>
    private static double Loose(StockRegion a, StockRegion b) => Math.Min(1.5 * (a.Tolerance + b.Tolerance), 0.03);

    private (Vec3 At, double By, Vec3 Across)? TouchAt(StockRegion a, StockRegion b, Vec3 at, Vec3 way)
    {
        // In a fine grid the line drawn between two that part slowly goes to and fro, and its direction says nothing.
        var across = ((SolidMeet.Seam(a.Model, b.Model) ?? SolidMeet.Seam(b.Model, a.Model)) is { } seam ? seam.Normal : Vec3.Cross(a.Out(at), way)).Unit();
        if (SolidMeet.Touch(a.Model, b.Model, at, across, _cell) is not { } touch || Math.Abs(touch.By) > SolidMeet.Reach(a.Model, b.Model, _cell)
            || Math.Abs(touch.Gap) > Loose(a, b) || Vec3.Dot(a.Out(touch.At), b.Out(touch.At)) < 0.9995)
            return null;
        return (touch.At - b.Model.Normal(touch.At) * (touch.Gap / 2), touch.By, across);
    }

    // ---------------------------------------------------------------- where they meet

    /// <summary>The corner where faces meet: on all of them, and at the end of the lines along which they touch.</summary>
    private void SolveCorner(int corner)
    {
        var ends = _ends[corner];
        var faces = ends.SelectMany(e => new[] { e.Chain.Left, e.Chain.Right }).Distinct().ToList();
        var models = faces.Select(ModelOf).OfType<StockRegion>().Distinct().ToList();
        if (models.Count == 0)
            return;
        var smooth = ends.Where(e => e.Chain.IsSmooth).Select(e =>
        {
            var points = e.Chain.Corners.Select(c => _mesh.Points[c]).ToList();
            return (A: ModelOf(e.Chain.Left)!, B: ModelOf(e.Chain.Right)!, Way: Direction(points, e.Starts ? 1 : points.Count - 1, false));
        }).ToList();
        var start = _mesh.Points[corner];
        var p = start;
        double far = models.SelectMany(a => models.Select(b => SolidMeet.Reach(a.Model, b.Model, _cell))).Max(), left = 0;
        for (int round = 0; round < 60; round++)
        {
            double[,] m = { { 1e-9, 0, 0, 0 }, { 0, 1e-9, 0, 0 }, { 0, 0, 1e-9, 0 } };
            left = 0;
            foreach (var model in models)
                Row(model.Model.Normal(p), -model.Model.Distance(p), 1);
            foreach (var (a, b, way) in smooth)
            {
                // The end of a drawn line between two that part so slowly may lead anywhere: a seam that is known says it better.
                if ((SolidMeet.Seam(a.Model, b.Model) ?? SolidMeet.Seam(b.Model, a.Model)) is { } seam)
                {
                    Row(seam.Normal, Math.Clamp(Vec3.Dot(seam.At - p, seam.Normal), -far, far), 0.1);
                    continue;
                }
                var across = Vec3.Cross(a.Out(p), way).Unit();
                if (SolidMeet.Touch(a.Model, b.Model, p, across, _cell) is { } touch)
                    Row(across, Math.Clamp(touch.By, -far, far), 0.1);
            }
            var by = Solve(m);
            p += by;
            if (by.Length < 1e-9 || !((p - start).Length < 4 * far))
                break;

            void Row(Vec3 n, double d, double weight)
            {
                left = Math.Max(left, Math.Abs(d) * (weight < 1 ? 0.1 : 1));
                double w = weight * weight;
                double[] r = [n.X, n.Y, n.Z, d];
                for (int i = 0; i < 3; i++)
                {
                    for (int j = 0; j < 4; j++)
                        m[i, j] += w * r[i] * r[j];
                }
            }
        }
        double loose = Math.Min(3 * models.Max(m => m.Tolerance), 0.03);
        if (!((p - start).Length < 1.5 * far) || left > loose || !IsInside(p))
        {
            Blame(faces);
            return;
        }
        _within = Math.Max(_within, models.Max(m => Math.Abs(m.Model.Distance(p))));
        _at[corner] = p;
    }

    /// <summary>Whether a place is in the box round the part, or only by a rounding outside of it.</summary>
    private bool IsInside(Vec3 p)
    {
        if (_box is not { } box)
        {
            var (least, most) = (_mesh.Points[0], _mesh.Points[0]);
            foreach (var q in _mesh.Points)
                (least, most) = (Vec3.Min(least, q), Vec3.Max(most, q));
            _box = box = (least, most);
        }
        const double by = 0.05;
        return p.X > box.Least.X - by && p.Y > box.Least.Y - by && p.Z > box.Least.Z - by && p.X < box.Most.X + by && p.Y < box.Most.Y + by && p.Z < box.Most.Z + by;
    }

    private (Vec3 Least, Vec3 Most)? _box;

    private static Vec3 Solve(double[,] m)
    {
        for (int k = 0; k < 3; k++)
        {
            int best = k;
            for (int i = k + 1; i < 3; i++)
            {
                if (Math.Abs(m[i, k]) > Math.Abs(m[best, k]))
                    best = i;
            }
            for (int j = 0; best != k && j < 4; j++)
                (m[k, j], m[best, j]) = (m[best, j], m[k, j]);
            for (int i = 0; i < 3; i++)
            {
                if (i == k)
                    continue;
                double f = m[i, k] / m[k, k];
                for (int j = k; j < 4; j++)
                    m[i, j] -= f * m[k, j];
            }
        }
        return new(m[0, 3] / m[0, 0], m[1, 3] / m[1, 1], m[2, 3] / m[2, 2]);
    }

    /// <summary>Where four faces or more meet in one point, the triangles have several corners with short lines between them: they become one.</summary>
    private Func<int, SolidCorner> Join()
    {
        var with = new Dictionary<int, int>();
        int Root(int c)
        {
            while (with.TryGetValue(c, out int next))
                c = next;
            return c;
        }
        foreach (var chain in _chains)
        {
            if (chain.IsClosed)
                continue;
            var (a, b) = (chain.Corners[0], chain.Corners[^1]);
            double near = ModelOf(chain.Left) is { } l && ModelOf(chain.Right) is { } r ? Math.Max(Loose(l, r), 0.002) : 1e-5;
            if (Vec3.Distance(_at[a], _at[b]) < near && LengthOf(chain) < Short(chain) && Root(a) != Root(b))
                with[Root(a)] = Root(b);
        }
        var corners = new Dictionary<int, SolidCorner>();
        foreach (var group in _ends.Keys.GroupBy(Root))
        {
            var mean = Vec3.Zero;
            foreach (int c in group)
                mean += _at[c];
            var corner = new SolidCorner(mean / group.Count());
            foreach (int c in group)
            {
                corners[c] = corner;
                _at[c] = corner.At;
            }
        }
        return c =>
        {
            if (!corners.TryGetValue(c, out var corner))
                corners[c] = corner = new SolidCorner(_at[c]);
            return corner;
        };
    }

    /// <summary>The exact line between two faces.</summary>
    private SolidEdge? CurveOf(Chain chain, SolidCorner a, SolidCorner b)
    {
        var (left, right) = (ModelOf(chain.Left)!, ModelOf(chain.Right)!);
        double loose = Loose(left, right), near = Math.Max(0.2 * loose, 2e-4);
        int count = Math.Clamp((int)(LengthOf(chain) / _cell / 2), 5, 48);
        var on = new List<(Vec3 At, Vec3 Way)>();
        int missed = 0;
        foreach (var (at, way) in Places(chain, count))
        {
            var found = chain.IsSmooth ? TouchAt(left, right, at, way)?.At : SolidMeet.Cross(left.Model, right.Model, at, SolidMeet.Reach(left.Model, right.Model, _cell));
            if (found is { } p) on.Add((p, way));
            else missed++;
        }
        if (missed > count / 3 || on.Count < 2)
            return null;
        if (on.Count(p => _stock.IsOnSurface(p.At, 3 * loose + 0.002)) < 0.6 * on.Count)
            return null;
        if (!chain.IsClosed)
        {
            // What is drawn beyond the ends does not count. Only from the ends on: a line that goes more than half round comes back beside its start.
            int from = on.FindIndex(p => Vec3.Dot(p.At - a.At, p.Way) > near), to = on.FindLastIndex(p => Vec3.Dot(b.At - p.At, p.Way) > near);
            on = from < 0 || to < from ? [] : on[from..(to + 1)];
            if (Vec3.Distance(a.At, b.At) > 1e-6 && on.All(p => OffLine(p.At) < near) && Straight())
                return new(a, b, SolidLine.Straight);
        }
        if (CircleOf(chain, left, right, [.. on.Select(p => p.At)], a, b, near, loose) is { } circle)
        {
            var first = chain.IsClosed ? new SolidCorner(circle.Start) : a;
            return new(first, chain.IsClosed ? first : b, circle.Circle);
        }
        return Bent();

        double OffLine(Vec3 p)
        {
            var way = (b.At - a.At).Unit();
            var d = p - a.At;
            return (d - way * Vec3.Dot(d, way)).Length;
        }

        // With few places between the ends, they say little about the line: it has to lie on both faces.
        bool Straight() => new[] { 0.25, 0.5, 0.75 }.All(t => Vec3.Lerp(a.At, b.At, t) is var p && Math.Abs(left.Model.Distance(p)) < loose && Math.Abs(right.Model.Distance(p)) < loose);

        SolidEdge? Bent()
        {
            var points = new List<Vec3>();
            var ways = new List<Vec3>();
            if (chain.IsClosed)
            {
                (points, ways) = ([.. on.Select(p => p.At)], [.. on.Select(p => p.Way)]);
                points.Add(points[0]);
                ways.Add(ways[0]);
            }
            else
            {
                points.Add(a.At);
                ways.Add(on.Count > 0 ? on[0].Way : (b.At - a.At).Unit());
                foreach (var (at, way) in on)
                {
                    if (Vec3.Distance(at, points[^1]) > 0.2 * _cell && Vec3.Dot(at - points[^1], way) > 0 && Vec3.Distance(at, b.At) > 0.2 * _cell)
                    {
                        points.Add(at);
                        ways.Add(way);
                    }
                }
                points.Add(b.At);
                ways.Add(on.Count > 0 ? on[^1].Way : ways[0]);
            }
            for (int round = 0; round < 6; round++)
            {
                var curve = Curve(points, ways);
                var more = new List<Vec3>();
                var moreWays = new List<Vec3>();
                double worst = 0;
                for (int k = 0; k < points.Count; k++)
                {
                    more.Add(points[k]);
                    moreWays.Add(ways[k]);
                    if (k == points.Count - 1)
                        break;
                    var middle = curve.Middle(k);
                    double off = Math.Max(Math.Abs(left.Model.Distance(middle)), Math.Abs(right.Model.Distance(middle)));
                    worst = Math.Max(worst, off);
                    if (off > near && Vec3.Distance(points[k], points[k + 1]) > 0.02 * _cell)
                    {
                        var way = (points[k + 1] - points[k]).Unit();
                        var exact = chain.IsSmooth ? TouchAt(left, right, middle, way)?.At : SolidMeet.Cross(left.Model, right.Model, middle, _cell);
                        if (exact is { } p)
                        {
                            more.Add(p);
                            moreWays.Add(way);
                        }
                    }
                }
                bool isLast = round == 5 || more.Count == points.Count;
                if (worst <= near || (isLast && worst <= loose))
                {
                    var first = chain.IsClosed ? new SolidCorner(points[0]) : a;
                    return new(first, chain.IsClosed ? first : b, curve);
                }
                if (isLast)
                    return null;
                (points, ways) = (more, moreWays);
            }
            return null;
        }

        SolidSpline Curve(List<Vec3> points, List<Vec3> ways)
        {
            var along = new double[points.Count];
            for (int k = 1; k < along.Length; k++)
                along[k] = along[k - 1] + Vec3.Distance(points[k - 1], points[k]);
            var directions = new Vec3[points.Count];
            for (int k = 0; k < directions.Length; k++)
            {
                // The line of two faces that cut each other is square to both of their directions; where they only touch, by the points.
                var way = chain.IsSmooth ? Vec3.Zero : Vec3.Cross(left.Model.Normal(points[k]), right.Model.Normal(points[k]));
                var on = Between(k);
                directions[k] = way.Length < 0.02 ? on : Vec3.Dot(way, on) < 0 ? way.Unit() * -1 : way.Unit();
            }
            return new(points, directions, along);

            // Of the circle through a point and the two beside it.
            Vec3 Between(int k)
            {
                int n = points.Count;
                var (last, next) = (k > 0 ? points[k - 1] : chain.IsClosed ? points[n - 2] : (Vec3?)null, k < n - 1 ? points[k + 1] : chain.IsClosed ? points[1] : (Vec3?)null);
                if (last is { } l && next is { } f)
                {
                    var (d, e) = (points[k] - l, f - points[k]);
                    return (d / Math.Max(Vec3.Dot(d, d), 1e-20) + e / Math.Max(Vec3.Dot(e, e), 1e-20)).Unit();
                }
                if (n < 3)
                    return (points[^1] - points[0]).Unit();
                // At an end: as much more turned as on the other side of the stretch.
                var chord = k == 0 ? (points[1] - points[0]).Unit() : (points[^1] - points[^2]).Unit();
                var inner = Between(k == 0 ? 1 : n - 2);
                return (chord * (2 * Vec3.Dot(inner, chord)) - inner).Unit();
            }
        }
    }

    /// <summary>The circle that a line is a part of, turned the way it goes.</summary>
    private (SolidCircle Circle, Vec3 Start)? CircleOf(Chain chain, StockRegion left, StockRegion right, List<Vec3> on, SolidCorner a, SolidCorner b, double near, double loose)
    {
        if (on.Count < 2)
            return null;
        var middle = on[on.Count / 2];
        var circles = Circles(left.Model, right.Model, middle).Concat(Circles(right.Model, left.Model, middle)).Select(c => (c.Centre, c.Axis, Radius: Vec3.Distance(c.Centre, middle), Near: near));
        if (chain.IsSmooth && (SolidMeet.Touching(left.Model, right.Model, near) ?? SolidMeet.Touching(right.Model, left.Model, near)) is { } touching)
            circles = circles.Prepend(touching);
        foreach (var (centre, axis, radius, within) in circles)
        {
            if (radius < 1e-3 || !on.All(p => Off(p) < within) || (!chain.IsClosed && (Off(a.At) > loose || Off(b.At) > loose)))
                continue;
            double Off(Vec3 p)
            {
                var d = p - centre;
                double along = Vec3.Dot(d, axis), away = (d - axis * along).Length - radius;
                return Math.Sqrt(along * along + away * away);
            }
            var (u, v) = FaceFit.Across(axis);
            double Angle(Vec3 p) => Math.Atan2(Vec3.Dot(p - centre, v), Vec3.Dot(p - centre, u));
            double turn = 0, last = Angle(_mesh.Points[chain.Corners[0]]);
            foreach (int c in chain.Corners.Skip(1))
            {
                double angle = Angle(_mesh.Points[c]);
                turn += Math.IEEERemainder(angle - last, 2 * Math.PI);
                last = angle;
            }
            var turned = turn < 0 ? axis * -1 : axis;
            if (chain.IsClosed)
                return Math.Abs(Math.Abs(turn) - 2 * Math.PI) < 0.1 ? (new(centre, turned, radius), on[0]) : null;
            // Its ends say how far it goes; the drawn line, whether that is the long way round or the short one.
            double real = Math.IEEERemainder((Angle(b.At) - Angle(a.At)) * Math.Sign(turn) - Math.Abs(turn), 2 * Math.PI);
            if (Math.Abs(real) > Math.Max(1.2, 4 * SolidMeet.Reach(left.Model, right.Model, _cell) / radius) || Math.Abs(turn) + real <= 0 || Math.Abs(turn) + real > 2 * Math.PI)
                return null;
            return (new(centre, turned, radius), a.At);
        }
        return null;

        static IEnumerable<(Vec3 Centre, Vec3 Axis)> Circles(FaceModel m, FaceModel other, Vec3 at)
        {
            if (m.Shape is FaceShape.Cylinder or FaceShape.Cone or FaceShape.Torus)
                yield return (m.OnAxis(at), m.Axis);
            Vec3? middle = m.Shape switch
            {
                FaceShape.Sphere => m.Centre,
                FaceShape.Torus when at - m.OnAxis(at) is { Length: > 1e-9 } d => m.Centre + d.Unit() * m.Radius,
                _ => null,
            };
            if (middle is not { } c)
                yield break;
            var axis = other.Axis;
            yield return (c + axis * Vec3.Dot(at - c, axis), axis);
            if (m.Shape == FaceShape.Torus)
                yield return (c, Vec3.Cross(m.Axis, c - m.Centre).Unit());
            else if (other.Shape == FaceShape.Sphere)
                yield return ((other.Centre - c).Unit() is var way ? c + way * Vec3.Dot(at - c, way) : c, (other.Centre - c).Unit());
        }
    }

    // ---------------------------------------------------------------- the solid

    /// <summary>The freely curved faces as flat ones, with the edges that they have in common with others.</summary>
    private sealed class FreePart(Func<int, SolidCorner> same)
    {
        private readonly Dictionary<(SolidCorner, SolidCorner), SolidEdge> _edges = [];

        public List<(int A, int B, int C, int Face)> Triangles { get; } = [];

        public double Within { get; set; }

        private readonly Dictionary<int, int> _with = [];

        public SolidCorner At(int corner)
        {
            while (_with.TryGetValue(corner, out int other))
                corner = other;
            return same(corner);
        }

        /// <summary>Two corners in one place become one, unless both are those of other faces too.</summary>
        public void Join(int a, int b, Func<int, bool> isEnd)
        {
            while (_with.TryGetValue(a, out int other))
                a = other;
            while (_with.TryGetValue(b, out int other))
                b = other;
            if (a == b || (isEnd(a) && isEnd(b)))
                return;
            if (isEnd(a)) _with[b] = a;
            else _with[a] = b;
        }

        /// <summary>The edge between two corners; null when these have become one.</summary>
        public (SolidEdge Edge, bool Forward)? Side(int a, int b)
        {
            var (from, to) = (At(a), At(b));
            if (from == to)
                return null;
            if (_edges.TryGetValue((from, to), out var edge))
                return (edge, true);
            if (_edges.TryGetValue((to, from), out edge))
                return (edge, false);
            return (_edges[(from, to)] = new(from, to, SolidLine.Straight), true);
        }
    }

    private FreePart MakeFree(Func<int, SolidCorner> same)
    {
        var free = new FreePart(same);
        var parts = new List<(int Face, FreeSurface Surface, SolidThinner Thinner)>();
        for (int f = 0; f < _parts.Count; f++)
        {
            if (!IsFree(f))
                continue;
            _cancel.ThrowIfCancellationRequested();
            var rims = _chains.Where(c => c.Left == f || c.Right == f).ToList();
            var surface = new FreeSurface(this, f, rims);
            parts.Add((f, surface, new(surface.Triangles, c => _at[c], [.. rims.Select(r => r.Corners)])));
        }
        foreach (double within in FreeWithin)
        {
            Parallel.ForEach(parts, new ParallelOptions { CancellationToken = _cancel }, p => p.Thinner.Thin(within, _cancel));
            free.Within = parts.Count > 0 ? within : 0;
            if (parts.Sum(p => p.Thinner.Count) < MostFacets)
                break;
        }
        foreach (var (f, surface, thinner) in parts)
        {
            surface.Take(thinner.Left, free.Within);
            free.Triangles.AddRange(surface.Triangles.Select(t => (t.A, t.B, t.C, f)));
        }
        foreach (var (a, b, c, _) in free.Triangles)
        {
            if (!IsOne(a, b) || !IsOne(b, c) || !IsOne(c, a))
                continue;
            free.Join(a, b, _ends.ContainsKey);
            free.Join(b, c, _ends.ContainsKey);
        }
        free.Within = Math.Max(free.Within, Measured(free));
        return free;

        // At their middles, all but the few where the surface is not found beside them, as in a narrow corner.
        double Measured(FreePart free)
        {
            var offs = new double[free.Triangles.Count];
            Parallel.For(0, offs.Length, new ParallelOptions { CancellationToken = _cancel }, k =>
            {
                var (a, b, c) = (_at[free.Triangles[k].A], _at[free.Triangles[k].B], _at[free.Triangles[k].C]);
                var middle = (a + b + c) / 3;
                offs[k] = Vec3.Cross(b - a, c - a).Unit() is { Length: > 0.5 } way && _stock.ExactAt(middle, way) is { } exact
                    && Vec3.Distance(exact, middle) is var off && off < 0.25 * Vec3.Distance(a, b) ? off : 0;
            });
            Array.Sort(offs);
            return offs.Length > 0 ? offs[(int)(0.99 * offs.Length)] : 0;
        }

        bool IsOne(int a, int b) => Vec3.Distance(_at[a], _at[b]) < 0.001;
    }

    /// <summary>
    /// The triangles of a freely curved face with their corners where the material really ends, those on the rim on the face beside it. Where
    /// they are too large to follow the surface, as on what stands nearly upright, they are divided.
    /// </summary>
    private sealed class FreeSurface
    {
        private readonly SolidBuilder _of;
        private readonly int _face;
        private readonly List<Chain> _rims;
        private readonly Dictionary<int, Vec3> _normals = [];
        private readonly HashSet<(int, int)> _border = []; // the sides that no other of the triangles has
        private int _checked;

        public FreeSurface(SolidBuilder of, int face, List<Chain> rims)
        {
            (_of, _face, _rims) = (of, face, rims);
            foreach (int t in of._parts[face])
                Triangles.Add((of._mesh.Corners[3 * t], of._mesh.Corners[3 * t + 1], of._mesh.Corners[3 * t + 2]));
            FindNormals();
            foreach (var (a, b, c) in Triangles)
            {
                foreach (var side in new[] { Key(a, b), Key(b, c), Key(c, a) })
                {
                    if (!_border.Remove(side))
                        _border.Add(side);
                }
            }
            var fixedCorners = new HashSet<int>();
            foreach (var rim in rims)
            {
                var beside = of.ModelOf(rim.Left == face ? rim.Right : rim.Left)!.Model;
                foreach (int c in rim.Corners)
                {
                    if (fixedCorners.Add(c) && !of._ends.ContainsKey(c))
                        of._at[c] = beside.Foot(of._at[c]);
                }
                Straighten(rim, beside);
            }
            Place([.. _normals.Keys.Where(c => !fixedCorners.Contains(c))]);
            for (int round = 0; round < 5 && Divide(0.5 * FreeWithin[0], true); round++)
                FindNormals();
        }

        public List<(int A, int B, int C)> Triangles { get; private set; } = [];

        /// <summary>
        /// The line between two faces goes along whole triangles, now on one side of the true one and now on the other. Taken as it is, it
        /// would cross itself in narrow places.
        /// </summary>
        private void Straighten(Chain rim, FaceModel beside)
        {
            var (at, corners) = (_of._at, rim.Corners);
            int count = corners.Count - 1;
            for (int round = 0; round < 8; round++)
            {
                bool any = false;
                for (int k = rim.IsClosed ? 0 : 1; k < count; k++)
                {
                    int c = corners[k];
                    var (last, next) = (at[corners[k > 0 ? k - 1 : count - 1]], at[corners[k + 1]]);
                    if (_of._ends.ContainsKey(c) || Vec3.Dot((at[c] - last).Unit(), (next - at[c]).Unit()) > 0.8)
                        continue;
                    var to = beside.Foot(at[c] * 0.4 + (last + next) * 0.3);
                    if (Vec3.Distance(to, _of._mesh.Points[c]) > 0.6 * _of._cell)
                        continue;
                    at[c] = to;
                    any = true;
                }
                if (!any)
                    return;
            }
        }

        /// <summary>Takes fewer and larger ones, and divides again those of them that are too far from the surface.</summary>
        public void Take(IEnumerable<(int A, int B, int C)> triangles, double within)
        {
            (Triangles, _checked) = ([.. triangles], 0);
            FindNormals();
            for (int round = 0; round < 4 && Divide(within, false); round++)
                FindNormals();
        }

        private void FindNormals()
        {
            _normals.Clear();
            foreach (var (a, b, c) in Triangles)
            {
                var square = Vec3.Cross(_of._at[b] - _of._at[a], _of._at[c] - _of._at[a]);
                foreach (int n in new[] { a, b, c })
                    _normals[n] = _normals.GetValueOrDefault(n, Vec3.Zero) + square;
            }
        }

        private void Place(int[] corners)
        {
            var exact = new Vec3?[corners.Length];
            Parallel.For(0, corners.Length, new ParallelOptions { CancellationToken = _of._cancel }, k => exact[k] = Exact(_of._at[corners[k]], _normals[corners[k]].Unit()));
            for (int k = 0; k < corners.Length; k++)
                _of._at[corners[k]] = exact[k] ?? _of._at[corners[k]];
        }

        private Vec3? Exact(Vec3 near, Vec3 normal) =>
            normal.Length > 0.5 && _of._exact.GetOrAdd((near, normal), _of._exactAt) is { } exact && Vec3.Distance(exact, near) < 0.5 * _of._cell ? exact : null;

        /// <summary>Gives sides that are away from the surface in their middle a corner there.</summary>
        private bool Divide(double within, bool rimsToo)
        {
            var at = _of._at;
            var beside = new Dictionary<(int, int), FaceModel>();
            foreach (var rim in _rims)
            {
                var model = _of.ModelOf(rim.Left == _face ? rim.Right : rim.Left)!.Model;
                for (int k = 1; k < rim.Corners.Count; k++)
                    beside[Key(rim.Corners[k - 1], rim.Corners[k])] = model;
            }
            var wanted = new HashSet<(int, int)>();
            for (int t = _checked; t < Triangles.Count; t++)
            {
                var (a, b, c) = Triangles[t];
                Want(a, b);
                Want(b, c);
                Want(c, a);
            }
            (int, int)[] sides = [.. wanted];
            var middles = new Vec3?[sides.Length];
            Parallel.For(0, sides.Length, new ParallelOptions { CancellationToken = _of._cancel }, k =>
            {
                var (a, b) = sides[k];
                var middle = (at[a] + at[b]) * 0.5;
                var there = beside.TryGetValue((a, b), out var model) ? model.Foot(middle) : Exact(middle, (_normals[a].Unit() + _normals[b].Unit()).Unit());
                if (there is { } p && Vec3.Distance(p, middle) > within && Vec3.Distance(p, middle) < 0.25 * Vec3.Distance(at[a], at[b]))
                    middles[k] = p;
            });
            var corners = new Dictionary<(int, int), int>();
            for (int k = 0; k < sides.Length; k++)
            {
                if (middles[k] is not { } p)
                    continue;
                corners[sides[k]] = at.Count;
                at.Add(p);
            }
            if (corners.Count == 0)
                return false;
            foreach (var rim in _rims)
            {
                rim.Corners = [.. rim.Corners.SelectMany((c, k) => k > 0 && corners.TryGetValue(Key(rim.Corners[k - 1], c), out int m) ? new[] { m, c } : [c])];
            }
            List<(int, int, int)> divided = new(Triangles.Count), more = [];
            foreach (var (a, b, c) in Triangles)
            {
                int ab = Middle(a, b), bc = Middle(b, c), ca = Middle(c, a);
                int count = (ab >= 0 ? 1 : 0) + (bc >= 0 ? 1 : 0) + (ca >= 0 ? 1 : 0);
                if (count == 0) divided.Add((a, b, c));
                else if (count == 3) more.AddRange([(a, ab, ca), (ab, b, bc), (ca, bc, c), (ab, bc, ca)]);
                else if (count == 1) more.AddRange(ab >= 0 ? [(a, ab, c), (ab, b, c)] : bc >= 0 ? [(b, bc, a), (bc, c, a)] : [(c, ca, b), (ca, a, b)]);
                else if (ab < 0) Two(c, a, b, ca, bc);
                else if (bc < 0) Two(a, b, c, ab, ca);
                else Two(b, c, a, bc, ab);
            }
            Triangles = divided;
            _checked = divided.Count; // what is as it was needs no other look
            divided.AddRange(more);
            return true;

            void Want(int a, int b)
            {
                double length = Vec3.Distance(at[a], at[b]);
                if (_border.Contains(Key(a, b)) && !beside.ContainsKey(Key(a, b)))
                    return; // another face has it too
                if (beside.ContainsKey(Key(a, b)) ? rimsToo && length > 0.2 * _of._cell : length > 1.6 * _of._cell)
                    wanted.Add(Key(a, b));
            }

            int Middle(int a, int b) => corners.GetValueOrDefault(Key(a, b), -1);

            // Both sides at the first corner have one.
            void Two(int a, int b, int c, int ab, int ca)
            {
                more.Add((a, ab, ca));
                if (Vec3.Distance(at[ab], at[c]) < Vec3.Distance(at[b], at[ca])) more.AddRange([(ab, b, c), (ab, c, ca)]);
                else more.AddRange([(ab, b, ca), (b, c, ca)]);
            }
        }

        private static (int, int) Key(int a, int b) => a < b ? (a, b) : (b, a);
    }

    /// <summary>How far the flat pieces of a freely curved surface may be from it, mm: the finest that does not give too many of them.</summary>
    private static readonly double[] FreeWithin = [0.005, 0.01, 0.02, 0.05];

    /// <summary>With more faces than this, a CAD program hardly opens the part any more.</summary>
    private const int MostFacets = 20_000;

    private SolidShape? Assemble(Func<int, SolidCorner> same, FreePart free)
    {
        var faces = new List<(SolidFace Face, int Part)>();
        for (int f = 0; f < _parts.Count; f++)
        {
            if (ModelOf(f) is not { } model)
                continue;
            var loops = new List<IReadOnlyList<(SolidEdge, bool)>>();
            var seen = new HashSet<int>();
            double round = 0; // what all lines round the face go about its axis: nothing, unless the axis comes out of it
            foreach (int t in _parts[f])
            {
                for (int k = 3 * t; k < 3 * t + 3; k++)
                {
                    if (!IsRim(k) || !_chainOf.ContainsKey(k) || seen.Contains(k))
                        continue;
                    var loop = new List<(SolidEdge, bool)>();
                    double turn = 0;
                    int at = k;
                    do
                    {
                        seen.Add(at);
                        var (chain, forward) = _chainOf[at];
                        if (IsFree(chain.Left) || IsFree(chain.Right))
                        {
                            var corners = forward ? chain.Corners : [.. Enumerable.Reverse(chain.Corners)];
                            for (int n = 1; n < corners.Count; n++)
                            {
                                if (free.Side(corners[n - 1], corners[n]) is { } side)
                                    loop.Add(side);
                            }
                        }
                        else if (chain.Edge is { } edge)
                        {
                            loop.Add((edge, forward));
                        }
                        turn += Turn(model.Model, chain) * (forward ? 1 : -1);
                        at = NextRim(forward ? chain.Sides[^1] : _mesh.Over[chain.Sides[0]]);
                    }
                    while (!seen.Contains(at));
                    round += turn;
                    DropWaysBack(loop);
                    if (loop.Count > 0)
                        loops.Add(loop);
                }
            }
            if (loops.Count == 0 && (model.Model.Shape is not (FaceShape.Sphere or FaceShape.Torus) || _chains.Exists(c => c.Left == f || c.Right == f)))
            {
                // Nothing is left of it between its corners; or it is drawn folded, and only its triangles say what it is.
                if (_areas[f] > 1e-3 * _cell * _cell)
                    _wrong.Add(f);
                continue;
            }
            var tip = Math.Abs(round) > Math.PI ? TipOf(model.Model, _parts[f].SelectMany(t => new[] { _mesh.A(t), _mesh.B(t), _mesh.C(t) })) : null;
            faces.Add((new(model.Model, model.Hollow, loops) { Tip = tip }, f));
        }
        if (_wrong.Count > 0)
            return null;
        foreach (var (face, part) in faces)
        {
            _cancel.ThrowIfCancellationRequested();
            if (SolidCheck.Crossings(face) is { Count: > 0 } crossings)
                _narrow.Add((part, crossings));
        }
        if (_narrow.Count > 0)
            return null;
        foreach (var (a, b, c, f) in free.Triangles)
        {
            if (free.Side(a, b) is not { } ab || free.Side(b, c) is not { } bc || free.Side(c, a) is not { } ca)
                continue; // only a line: those beside it meet there
            var (p, q, r) = (free.At(a).At, free.At(b).At, free.At(c).At);
            var normal = Vec3.Cross(q - p, r - p).Unit();
            faces.Add((new(new FaceModel(FaceShape.Plane, normal, p), false, [[ab, bc, ca]]), f));
        }

        // The triangles of a body hang together; round a space inside of one they look inwards.
        var body = new int[_mesh.Count];
        Array.Fill(body, -1);
        var volumes = new List<double>();
        for (int start = 0; start < body.Length; start++)
        {
            if (body[start] >= 0)
                continue;
            int number = volumes.Count;
            double volume = 0;
            var stack = new Stack<int>([start]);
            body[start] = number;
            while (stack.TryPop(out int t))
            {
                volume += Vec3.Dot(_mesh.A(t), Vec3.Cross(_mesh.B(t), _mesh.C(t))) / 6;
                for (int k = 3 * t; k < 3 * t + 3; k++)
                {
                    if (body[_mesh.Over[k] / 3] < 0)
                    {
                        body[_mesh.Over[k] / 3] = number;
                        stack.Push(_mesh.Over[k] / 3);
                    }
                }
            }
            volumes.Add(volume);
        }
        var by = faces.GroupBy(f => body[_parts[f.Part][0]]).ToDictionary(g => g.Key, g => (IReadOnlyList<SolidFace>)[.. g.Select(f => f.Face)]);
        var solids = by.Where(b => volumes[b.Key] > 0).OrderByDescending(b => volumes[b.Key]).ToList();
        var hollows = by.Where(b => volumes[b.Key] <= 0).ToList();
        var bodies = solids.Select((s, n) => new SolidBody(s.Value, n == 0 ? [.. hollows.Select(h => h.Value)] : [])).ToList();
        return new(bodies, _within, free.Triangles.Count, free.Within);
    }

    /// <summary>Where a surface that goes round its axis comes to it: the point of a cone, or of a round that is larger than the circle it goes along.</summary>
    private static SolidCorner? TipOf(FaceModel m, IEnumerable<Vec3> points)
    {
        if (m.Shape == FaceShape.Cone)
            return new(m.Centre - m.Axis * (m.Radius / Math.Tan(m.Slope)));
        if (m.Shape != FaceShape.Torus || m.Radius >= m.Round)
            return null;
        var nearest = points.MinBy(p => Vec3.Cross(p - m.Centre, m.Axis).Length);
        return new(m.Centre + m.Axis * (Math.Sign(Vec3.Dot(nearest - m.Centre, m.Axis)) * Math.Sqrt(m.Round * m.Round - m.Radius * m.Radius)));
    }

    /// <summary>An edge that is gone along and straight back again encloses nothing: what was there has become a line.</summary>
    private static void DropWaysBack(List<(SolidEdge Edge, bool Forward)> loop)
    {
        for (int k = 0; loop.Count > 1 && k < loop.Count; k++)
        {
            int next = (k + 1) % loop.Count;
            if (loop[k].Edge != loop[next].Edge || loop[k].Forward == loop[next].Forward)
                continue;
            loop.RemoveAt(Math.Max(k, next));
            loop.RemoveAt(Math.Min(k, next));
            k = Math.Max(k - 2, -1);
        }
    }

    /// <summary>How far a line goes round the axis of a surface, radians.</summary>
    private double Turn(FaceModel model, Chain chain)
    {
        if (model.Shape is FaceShape.Plane or FaceShape.Sphere)
            return 0;
        var (u, v) = FaceFit.Across(model.Axis);
        double turn = 0, last = Angle(chain.Sides[0]);
        foreach (int side in chain.Sides)
        {
            double angle = Angle(SolidMesh.Next(side));
            turn += Math.IEEERemainder(angle - last, 2 * Math.PI);
            last = angle;
        }
        return turn;

        double Angle(int side) => _mesh.Points[_mesh.Corners[side]] - model.Centre is var d ? Math.Atan2(Vec3.Dot(d, v), Vec3.Dot(d, u)) : 0;
    }
}
