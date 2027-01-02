using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Core.Solids;

/// <summary>
/// Divides all of the drawn surface of the stock into its faces: each triangle gets the number of the plane, cylinder and so on that it lies on,
/// or <see cref="Free"/>. The triangles along an edge are drawn roughly and belong to the face they are nearest to.
/// </summary>
internal sealed partial class SolidFaces
{
    public const int Free = -1;
    private const int None = -2;

    /// <summary>Two triangles that turn by less go over into each other smoothly.</summary>
    private const double Smooth = 0.85;

    /// <summary>So many places in one piece of the surface are tried in vain before the rest of it is taken as freely curved.</summary>
    private const int Tries = 12;

    /// <summary>So often a face is looked for in vain, on all of the part. Counted and not timed: the same stock gives the same file each time.</summary>
    private const int Patience = 14;

    private readonly StockFaces _faces;
    private readonly IReadOnlyList<SurfaceTiles.Triangle> _triangles;
    private readonly Dictionary<SurfaceTiles.Triangle, int> _numbers;
    private readonly double _cell;
    private readonly CancellationToken _cancel;
    private readonly Action<double>? _progress;
    private readonly double[] _areas;
    private readonly Vec3[] _normals;
    private readonly int[] _mark; // the piece of the surface that a triangle was last put in
    private readonly int[] _depth;
    private readonly bool[] _isStep; // the wall of a low step, and its face
    private readonly int[] _stepOf;
    private int _piece;
    private int _wasted;
    private readonly double _all;
    private double _done;
    private double _toTell;

    public SolidFaces(StockFaces faces, Action<double>? progress, CancellationToken cancel)
    {
        (_faces, _cancel, _progress, _cell) = (faces, cancel, progress, faces.Probe.Map.Cell);
        var (points, corners, triangles) = faces.Tiles.Whole(cancel);
        Mesh = new SolidMesh(points, [.. corners]);
        _triangles = triangles;
        _numbers = new(triangles.Count);
        for (int t = 0; t < triangles.Count; t++)
            _numbers[triangles[t]] = t;
        (_areas, _normals) = (new double[Mesh.Count], new Vec3[Mesh.Count]);
        for (int t = 0; t < Mesh.Count; t++)
            (_areas[t], _normals[t]) = (Mesh.AreaOf(t), Mesh.NormalOf(t));
        _all = _areas.Sum();
        Of = new int[Mesh.Count];
        Array.Fill(Of, None);
        (_mark, _depth, _isStep, _stepOf) = (new int[Mesh.Count], new int[Mesh.Count], new bool[Mesh.Count], new int[Mesh.Count]);
        Find();
        FindSteps();
        Absorb();
        GiveBackSlivers();
        ShareAxes();
        (Mesh, Of) = SolidStrips.Add(Mesh, Of, Models, faces, cancel);
    }

    public SolidMesh Mesh { get; }

    /// <summary>The surface of each triangle, by its number in <see cref="Models"/>.</summary>
    public int[] Of { get; }

    public List<StockRegion> Models { get; } = [];

    /// <summary>
    /// The wall, the chamfer and the floor of one hole are each found from their own points, so their axes differ by some millionths of a
    /// millimetre. They get the same one: CAD that is exact to less than that finds the lines between them beside each other otherwise.
    /// </summary>
    private void ShareAxes()
    {
        const double near = 1e-6;
        var shared = new List<FaceModel>();
        foreach (int k in Enumerable.Range(0, Models.Count).Where(k => Models[k].Model.Shape is not (FaceShape.Plane or FaceShape.Free))
            .OrderBy(k => Models[k].Model.Shape == FaceShape.Sphere).ThenByDescending(k => Models[k].Triangles.Count))
        {
            var m = Models[k].Model;
            bool isSphere = m.Shape == FaceShape.Sphere;
            var one = shared.Find(s => (isSphere || Vec3.Cross(s.Axis, m.Axis).Length < 1e-7) && Vec3.Cross(m.Centre - s.Centre, s.Axis).Length < near);
            if (one is null)
            {
                if (!isSphere)
                    shared.Add(m);
                continue;
            }
            var axis = isSphere ? m.Axis : Vec3.Dot(one.Axis, m.Axis) < 0 ? one.Axis * -1 : one.Axis;
            Models[k] = Models[k] with { Model = m with { Axis = axis, Centre = one.Centre + one.Axis * Vec3.Dot(m.Centre - one.Centre, one.Axis) } };
        }
    }

    /// <summary>How far a point is from a surface, to compare it with others; the direction counts too.</summary>
    private double Off(int model, Vec3 at, Vec3 normal)
    {
        var m = Models[model];
        return Math.Abs(m.Model.Distance(at)) / _cell + (1 - Vec3.Dot(m.Out(at), normal));
    }

    private void Find()
    {
        foreach (var piece in Pieces(Enumerable.Range(0, Mesh.Count), Smooth).ToList().OrderByDescending(p => p.Sum(t => _areas[t])))
        {
            if (piece.Count < 200 && piece.Sum(t => _areas[t]) < Least)
                continue;
            Find(piece);
        }
    }

    /// <summary>Less than this is too little of a surface to tell what it is, mm².</summary>
    private double Least => 6 * _cell * _cell;

    /// <summary>The faces in a piece of the surface that has no sharp edge in it, from the places far from its rim on.</summary>
    private void Find(List<int> piece)
    {
        double all = piece.Sum(t => _areas[t]);
        double open = all;
        int found = 0, failed = 0, looks = 0;
        bool isFree = false;
        var seeds = new Stack<int>(Enumerable.Reverse(FromTheMiddle(piece)));
        var divided = new HashSet<int>();
        var givenUp = new HashSet<int>(); // round places that did not show their face: one that is found from another place may have them after all
        int sorted = 0;
        while (seeds.TryPop(out int seed))
        {
            if (Of[seed] != None || _areas[seed] < 1e-4 * _cell * _cell || _faces.SampleOf(_triangles[seed]) is not { } sample)
                continue;
            _cancel.ThrowIfCancellationRequested();
            if (Known(seed, sample.At, sample.Normal) is >= 0 and var known)
            {
                Of[seed] = known;
                continue;
            }
            if (!IsEnough(seed))
                continue;
            // Of a freely curved surface each look finds only a little more, however many follow.
            if (looks == Tries)
            {
                double left = piece.Sum(t => Of[t] == None ? _areas[t] : 0);
                isFree = left > 0.8 * open;
                (looks, open) = (0, left);
                if (isFree)
                    break;
            }
            if ((failed > 0 && failed >= Tries + found) || (_wasted > Patience && (failed > 0 || all < 0.02 * _all)))
            {
                Take(seed, Free);
                continue;
            }
            var region = Sharpest(seed);
            looks++;
            // A place on the rounded rim of a shallow flat is near to its floor and to the top: each level is looked at by itself first.
            if (region is not null && region.Tolerance > StockFaces.Finest && divided.Count < 2 * Tries && divided.Add(seed) && Levels(region) is { Count: > 0 } levels)
            {
                levels.ForEach(seeds.Push);
                continue;
            }
            int number = region is null ? None : NumberOf(region);
            // Taken for a face that is known better, though the place itself does not lie on that: it is beside it, and there what is far from it says more.
            bool isBeside = region is not null && number < Models.Count && region.Tolerance > Models[number].Tolerance;
            if (isBeside && sorted < Models.Count)
            {
                (sorted, looks) = (Models.Count, 0);
                List<int> still = [.. piece.Where(t => Of[t] == None)];
                open = still.Sum(t => _areas[t]);
                _piece++;
                still.ForEach(t => _mark[t] = _piece);
                seeds = new(Enumerable.Reverse(FromTheMiddle(still)));
                continue;
            }
            double area = 0, own = 0;
            if (region is not null)
            {
                foreach (var t in region.Triangles)
                {
                    int n = _numbers[t];
                    area += _areas[n];
                    if (Of[n] == None || Of[n] == number || (Of[n] == Free && givenUp.Contains(n)))
                        own += _areas[n];
                }
            }
            // Rows of a ball mill beside each other, or a place on a freely curved surface that a round one is near to.
            bool isNarrow = region is not null && Width(region, area) < (region.Tolerance < 0.005 ? 10 : 25) * _cell;
            if (isBeside)
            {
                foreach (var t in region!.Triangles)
                {
                    if (_numbers[t] is var n && Of[n] == None)
                        Take(n, Free);
                }
            }
            if (region is null || isBeside || own < 0.4 * area || (isNarrow && region.Tolerance > StockFaces.Finest))
            {
                _wasted += isBeside ? 0 : 1;
                foreach (int t in Around(seed, 3 << Math.Min(failed++, 5))) // farther each time: where one place is freely curved, those round it are too
                {
                    Take(t, Free);
                    givenUp.Add(t);
                }
                continue;
            }
            if (number == Models.Count)
                Models.Add(region);
            foreach (var t in region.Triangles)
            {
                int n = _numbers[t];
                if (Of[n] == None) Take(n, number);
                else if (Of[n] == Free && givenUp.Contains(n)) Of[n] = number; // its area is counted already
            }
            // One row after the other is exact, but hundreds of them would take minutes, and nobody wants them as faces.
            if (isNarrow && own < 0.03 * all)
                (failed, _wasted) = (failed + 1, _wasted + 1);
            else
                found++;
        }
        if (isFree)
        {
            int[] left = [.. piece.Where(t => Of[t] == None)];
            var numbers = new int[left.Length];
            Parallel.For(0, left.Length, new ParallelOptions { CancellationToken = _cancel }, k =>
                numbers[k] = _areas[left[k]] >= 1e-4 * _cell * _cell && Models.Exists(m => Math.Abs(m.Model.Distance(Mesh.Middle(left[k]))) < 0.3 * _cell) && _faces.SampleOf(_triangles[left[k]]) is { } s ? Known(left[k], s.At, s.Normal) : None);
            for (int k = 0; k < left.Length; k++)
                Take(left[k], numbers[k] >= 0 ? numbers[k] : Free);
        }

        double Width(StockRegion region, double area)
        {
            var own = region.Triangles.Select(t => _numbers[t]).ToHashSet();
            double rim = 0;
            foreach (int t in own)
            {
                for (int k = 3 * t; k < 3 * t + 3; k++)
                {
                    if (!own.Contains(Mesh.Over[k] / 3))
                        rim += Vec3.Distance(Mesh.Points[Mesh.Corners[k]], Mesh.Points[Mesh.Corners[SolidMesh.Next(k)]]);
                }
            }
            return rim > 0 ? 2 * area / rim : double.PositiveInfinity;
        }

        void Take(int t, int number)
        {
            Of[t] = number;
            _done += _areas[t];
            if (_done < _toTell)
                return;
            _toTell = _done + _all / 200; // not for each triangle: half a million reports keep the window from answering
            _progress?.Invoke(_done / _all);
        }
    }

    /// <summary>Whether enough of the surface round a triangle is still open to be a face of its own.</summary>
    private bool IsEnough(int start)
    {
        var seen = new HashSet<int> { start };
        var queue = new Queue<int>([start]);
        double area = 0;
        while (queue.TryDequeue(out int t))
        {
            area += _areas[t];
            if (area > Least)
                return true;
            for (int k = 3 * t; k < 3 * t + 3; k++)
            {
                int next = Mesh.Over[k] / 3;
                if (Of[next] == None && Vec3.Dot(_normals[next], _normals[t]) > Smooth && seen.Add(next))
                    queue.Enqueue(next);
            }
        }
        return false;
    }

    /// <summary>
    /// The face at a triangle. Beside another one that it goes over into, a place may show it only roughly: then others on it are looked at too.
    /// </summary>
    private StockRegion? Sharpest(int seed)
    {
        var best = _faces.RegionOf(_triangles[seed], _cancel);
        if (best is null || best.Tolerance <= StockFaces.Finest)
            return best;
        var first = best;
        foreach (int part in new[] { 2, 4, 1 })
        {
            if (_faces.RegionOf(first.Triangles[first.Triangles.Count * part / 5], _cancel) is { } other && other.Tolerance < best.Tolerance
                && other.Triangles.Count > first.Triangles.Count / 2 && other.Triangles.Contains(_triangles[seed]))
                best = other;
            if (best.Tolerance <= StockFaces.Finest)
                break;
        }
        return best;
    }

    /// <summary>The number of a surface that was found before in another place, or a new one.</summary>
    private int NumberOf(StockRegion region)
    {
        int step = Math.Max(region.Triangles.Count / 40, 1);
        for (int k = 0; k < Models.Count; k++)
        {
            var other = Models[k];
            if (other.Model.Shape != region.Model.Shape || other.Hollow != region.Hollow)
                continue;
            bool same = true;
            double near = 0.5 * Math.Max(other.Tolerance, region.Tolerance);
            for (int n = 0; same && n < region.Triangles.Count; n += step)
            {
                var foot = region.Model.Foot(Mesh.Middle(_numbers[region.Triangles[n]]));
                same = Math.Abs(other.Model.Distance(foot)) < near && Vec3.Dot(other.Out(foot), region.Out(foot)) > 0.999;
            }
            if (same)
                return k;
        }
        return Models.Count;
    }

    /// <summary>
    /// The middles of the levels in a rough flat region, that of the largest last: parts of it that lie exactly as it does, one higher than the
    /// other. Rows of a ball mill lean against it and give none.
    /// </summary>
    private List<int> Levels(StockRegion region)
    {
        if (region.Model.Shape != FaceShape.Plane)
            return [];
        var way = region.Out(region.Model.Centre);
        var flat = region.Triangles.Select(t => _numbers[t]).Where(t => Of[t] == None && Vec3.Dot(_normals[t], way) > 1 - 1e-6)
            .Select(t => (Triangle: t, At: Vec3.Dot(Mesh.Middle(t), way))).OrderBy(t => t.At).ThenBy(t => t.Triangle).ToList();
        var found = new List<(List<int> Triangles, double Area)>();
        for (int k = 0; k < flat.Count;)
        {
            int first = k;
            while (++k < flat.Count && flat[k].At - flat[first].At < LeastStep) { }
            List<int> level = [.. flat[first..k].Select(t => t.Triangle)];
            if (level.Sum(t => _areas[t]) is var area && area > Least)
                found.Add((level, area));
        }
        // Where rows of a ball mill have a flat triangle beside the next one, it is a line and no level.
        return [.. found.OrderBy(l => l.Area).Select(l => MiddleOf(l.Triangles)).Where(t => _depth[t] > 2)];

        int MiddleOf(List<int> level) => FromTheMiddle(Pieces(level, Smooth).ToList().MaxBy(p => p.Sum(t => _areas[t]))!)[0];
    }

    /// <summary>The triangles of a piece, those farthest from its rim first; of those as far, the large ones.</summary>
    private int[] FromTheMiddle(List<int> piece)
    {
        int mark = _mark[piece[0]];
        var queue = new Queue<int>();
        foreach (int t in piece)
        {
            _depth[t] = -1;
            for (int k = 3 * t; k < 3 * t + 3 && _depth[t] < 0; k++)
            {
                if (_mark[Mesh.Over[k] / 3] != mark || Vec3.Dot(_normals[Mesh.Over[k] / 3], _normals[t]) < Smooth)
                {
                    _depth[t] = 0;
                    queue.Enqueue(t);
                }
            }
        }
        while (queue.TryDequeue(out int t))
        {
            for (int k = 3 * t; k < 3 * t + 3; k++)
            {
                int next = Mesh.Over[k] / 3;
                if (_mark[next] == mark && _depth[next] < 0)
                {
                    _depth[next] = _depth[t] + 1;
                    queue.Enqueue(next);
                }
            }
        }
        var order = piece.ToArray();
        Array.Sort([.. order.Select(t => (-_depth[t], -_areas[t], t))], order);
        return order;
    }

    /// <summary>The surface found before that a point of a triangle lies on too: that of one beside it, or another one.</summary>
    private int Known(int t, Vec3 at, Vec3 normal)
    {
        for (int k = 3 * t; k < 3 * t + 3; k++)
        {
            if (Of[Mesh.Over[k] / 3] is >= 0 and var number && IsOn(number, at, normal))
                return number;
        }
        for (int number = Models.Count - 1; number >= 0; number--)
        {
            if (IsOn(number, at, normal))
                return number;
        }
        return None;
    }

    private bool IsOn(int number, Vec3 at, Vec3 normal) => Math.Abs(Models[number].Model.Distance(at)) < 1.5 * Models[number].Tolerance && Vec3.Dot(Models[number].Out(at), normal) > 0.99;

    private IEnumerable<int> Around(int start, int rings)
    {
        var found = new HashSet<int> { start };
        List<int> rim = [start];
        for (int ring = 0; ring < rings; ring++)
        {
            var next = new List<int>();
            foreach (int t in rim)
            {
                for (int k = 3 * t; k < 3 * t + 3; k++)
                {
                    int over = Mesh.Over[k] / 3;
                    if (Of[over] == None && Vec3.Dot(_normals[over], _normals[t]) > Smooth && found.Add(over))
                        next.Add(over);
                }
            }
            rim = next;
        }
        return found;
    }

    /// <summary>Divides triangles into those that hang together, over sides that turn no more than so much.</summary>
    private IEnumerable<List<int>> Pieces(IEnumerable<int> triangles, double like)
    {
        var all = triangles.ToList();
        int wanted = ++_piece;
        foreach (int t in all)
            _mark[t] = wanted;
        foreach (int start in all)
        {
            if (_mark[start] != wanted)
                continue;
            int own = ++_piece;
            var piece = new List<int> { start };
            _mark[start] = own;
            for (int n = 0; n < piece.Count; n++)
            {
                int t = piece[n];
                for (int k = 3 * t; k < 3 * t + 3; k++)
                {
                    int next = Mesh.Over[k] / 3;
                    if (_mark[next] == wanted && Vec3.Dot(_normals[next], _normals[t]) > like)
                    {
                        _mark[next] = own;
                        piece.Add(next);
                    }
                }
            }
            yield return piece;
        }
    }

    /// <summary>What is left are the triangles along edges, and small pieces that are no face: each goes to the face beside it that it is nearest to.</summary>
    private void Absorb()
    {
        for (int round = 0; round < 4; round++)
        {
            var queue = new PriorityQueue<(int Triangle, int Number), double>();
            for (int t = 0; t < Of.Length; t++)
            {
                if (Of[t] == None)
                    Offer(t);
            }
            while (queue.TryDequeue(out var next, out _))
            {
                if (Of[next.Triangle] != None)
                    continue;
                Of[next.Triangle] = next.Number;
                for (int k = 3 * next.Triangle; k < 3 * next.Triangle + 3; k++)
                {
                    if (Of[Mesh.Over[k] / 3] == None)
                        Offer(Mesh.Over[k] / 3);
                }
            }
            for (int t = 0; t < Of.Length; t++)
            {
                if (Of[t] == None)
                    Of[t] = Free;
            }
            // Islands of a few triangles, drawn in the middle of another face or at its rim.
            int small = 0;
            var pieces = SameFaces().ToList();
            var largest = new Dictionary<int, double>();
            foreach (var piece in pieces)
                largest[Of[piece[0]]] = Math.Max(largest.GetValueOrDefault(Of[piece[0]]), piece.Sum(t => _areas[t]));
            foreach (var piece in pieces)
            {
                if (piece.Exists(t => _isStep[t] && Of[t] == _stepOf[t]))
                    continue; // known exactly, though it is drawn as a slope
                // Where a face runs out in a point, it is drawn in some triangles that no longer hang together.
                // And what is nowhere large enough to be told is no face, but a few triangles of the round or the slope beside it.
                bool isRest = Of[piece[0]] >= 0 && piece.Sum(t => _areas[t]) is var area && area < 4 * Least && (10 * area < largest[Of[piece[0]]] || largest[Of[piece[0]]] < Least / 2);
                if (isRest || IsIsland(piece))
                {
                    small++;
                    foreach (int t in piece)
                        Of[t] = None;
                }
            }
            if (small == 0)
                return;

            void Offer(int t)
            {
                var at = Mesh.Middle(t);
                for (int k = 3 * t; k < 3 * t + 3; k++)
                {
                    int number = Of[Mesh.Over[k] / 3];
                    if (number >= 0)
                        queue.Enqueue((t, number), Off(number, at, _areas[t] > 1e-6 * _cell * _cell ? _normals[t] : Models[number].Out(at)));
                    else if (number == Free)
                        queue.Enqueue((t, number), 3);
                }
            }
        }
    }

    /// <summary>
    /// The side of the block is drawn in columns from the top to the underside. Where a wall runs out through it, two of them stand some
    /// thousandths of a millimetre beside each other, and what is between them lies on the wall as well as on the side, all the way down: it belongs to
    /// the face that it has the longer border with.
    /// </summary>
    private void GiveBackSlivers()
    {
        for (int round = 0; round < 3; round++)
        {
            bool any = false;
            var seen = new HashSet<(int Triangle, int Other)>();
            for (int start = 0; start < Of.Length; start++)
            {
                if (Of[start] < 0)
                    continue;
                for (int k = 3 * start; k < 3 * start + 3; k++)
                {
                    int own = Of[start], other = Of[Mesh.Over[k] / 3];
                    if (other < 0 || other == own || seen.Contains((start, other)) || !IsOnBoth(start, own, other))
                        continue;
                    var sliver = new List<int> { start };
                    seen.Add((start, other));
                    double toOther = 0, toOwn = 0;
                    for (int n = 0; n < sliver.Count; n++)
                    {
                        for (int side = 3 * sliver[n]; side < 3 * sliver[n] + 3; side++)
                        {
                            int next = Mesh.Over[side] / 3;
                            double length = Vec3.Distance(Mesh.Points[Mesh.Corners[side]], Mesh.Points[Mesh.Corners[SolidMesh.Next(side)]]);
                            if (Of[next] == other)
                                toOther += length;
                            else if (Of[next] == own && IsOnBoth(next, own, other))
                            {
                                if (seen.Add((next, other)))
                                    sliver.Add(next);
                            }
                            else if (Of[next] == own)
                                toOwn += length;
                        }
                    }
                    if (toOther <= toOwn * 1.001)
                        continue;
                    foreach (int t in sliver)
                        Of[t] = other;
                    any = true;
                }
            }
            if (!any)
                return;
        }

        bool IsOnBoth(int t, int a, int b)
        {
            var (one, two) = (Models[a], Models[b]);
            double near = Math.Max(1.5 * two.Tolerance, 0.005 * _cell);
            foreach (var p in new[] { Mesh.A(t), Mesh.B(t), Mesh.C(t) })
            {
                if (Math.Abs(two.Model.Distance(p)) > near || Math.Abs(one.Model.Distance(p)) > 1.5 * _cell) // the wall is drawn in whole columns
                    return false;
            }
            // Not where they go over into each other; and three corners on the rim of a round end are on the cylinder too, but the triangle is not.
            var (middle, normal) = (Mesh.Middle(t), Mesh.NormalOf(t));
            return Math.Abs(Vec3.Dot(one.Out(middle), two.Out(middle))) < 0.98 && Math.Abs(Vec3.Dot(normal, two.Out(middle))) >= Math.Abs(Vec3.Dot(normal, one.Out(middle))); // some are drawn folded back
        }
    }

    /// <summary>
    /// What is left of a face beside triangles that are written as they are, when it is too little to be one: of a round surface, CAD programs would
    /// take a scrap between straight sides for all of it.
    /// </summary>
    public void FreeScraps()
    {
        foreach (var part in SameFaces().ToList())
        {
            if (Of[part[0]] >= 0 && part.Sum(Mesh.AreaOf) < 4 * Least && part.Exists(t => Of[Mesh.Over[3 * t] / 3] < 0 || Of[Mesh.Over[3 * t + 1] / 3] < 0 || Of[Mesh.Over[3 * t + 2] / 3] < 0))
                part.ForEach(t => Of[t] = Free);
        }
    }

    /// <summary>The triangles of each face: those of one surface that hang together.</summary>
    public IEnumerable<List<int>> SameFaces()
    {
        var seen = new bool[Of.Length];
        for (int start = 0; start < Of.Length; start++)
        {
            if (seen[start])
                continue;
            var piece = new List<int> { start };
            seen[start] = true;
            for (int n = 0; n < piece.Count; n++)
            {
                for (int k = 3 * piece[n]; k < 3 * piece[n] + 3; k++)
                {
                    int next = Mesh.Over[k] / 3;
                    if (!seen[next] && Of[next] == Of[start])
                    {
                        seen[next] = true;
                        piece.Add(next);
                    }
                }
            }
            yield return piece;
        }
    }

    /// <summary>No triangle of it really lies on its surface; or, of a free one, away from those beside it.</summary>
    private bool IsIsland(List<int> piece)
    {
        double area = piece.Sum(t => _areas[t]);
        if (area > 400 * _cell * _cell)
            return false;
        int number = Of[piece[0]];
        if (number == Free)
        {
            var beside = piece.SelectMany(t => new[] { 3 * t, 3 * t + 1, 3 * t + 2 }).Select(k => Of[Mesh.Over[k] / 3]).Where(n => n >= 0).Distinct().Select(n => Models[n]).ToList();
            return beside.Count > 0 && (area < 4 * Least || !piece.Exists(t => _areas[t] > 1e-3 * _cell * _cell && _faces.SampleOf(_triangles[t]) is { } s
                && beside.TrueForAll(m => Math.Abs(m.Model.Distance(s.At)) > 1.5 * m.Tolerance)));
        }
        var model = Models[number];
        return !piece.Exists(t => _areas[t] > 1e-3 * _cell * _cell && _faces.SampleOf(_triangles[t]) is { } s
            && Math.Abs(model.Model.Distance(s.At)) < 1.5 * model.Tolerance && Vec3.Dot(model.Out(s.At), s.Normal) > 0.99);
    }
}
