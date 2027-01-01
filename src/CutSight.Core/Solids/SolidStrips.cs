using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Core.Solids;

/// <summary>
/// Puts in what is narrower than the cells of the drawing: the top of a thin wall between two holes, which are drawn with one line between them;
/// the floor between a wall and a low step that runs up to it. Such a strip gets triangles of its own, with its rims where they exactly are.
/// </summary>
internal sealed class SolidStrips
{
    /// <summary>Nearer to each other than this, two lines touch, mm.</summary>
    private const double Touching = 0.002;

    private readonly StockFaces _stock;
    private readonly List<StockRegion> _models;
    private readonly double _cell;
    private readonly List<int> _corners;
    private readonly List<int> _of;
    private SolidMesh _mesh;

    private SolidStrips(SolidMesh mesh, int[] of, List<StockRegion> models, StockFaces stock) =>
        (_mesh, _of, _models, _stock, _cell, _corners) = (mesh, [.. of], models, stock, stock.Probe.Map.Cell, [.. mesh.Corners]);

    /// <summary>The same surface with its narrow strips, and the face of each triangle.</summary>
    public static (SolidMesh Mesh, int[] Of) Add(SolidMesh mesh, int[] of, List<StockRegion> models, StockFaces stock, CancellationToken cancel)
    {
        var strips = new SolidStrips(mesh, of, models, stock);
        for (int round = 0; round < 4; round++)
        {
            cancel.ThrowIfCancellationRequested();
            if (!strips.Pass())
                break;
            strips._mesh = new SolidMesh(strips._mesh.Points, [.. strips._corners]);
            strips._corners.Clear();
            strips._corners.AddRange(strips._mesh.Corners);
        }
        return (strips._mesh, [.. strips._of]);
    }

    private bool IsRim(int side) => _of[side / 3] != _of[_mesh.Over[side] / 3];

    private int NextRim(int side)
    {
        int next = SolidMesh.Next(side);
        while (!IsRim(next))
            next = SolidMesh.Next(_mesh.Over[next]);
        return next;
    }

    private bool Pass()
    {
        int count = _mesh.Corners.Length;
        var starts = new int[_mesh.Points.Count];
        var facesAt = new Dictionary<int, HashSet<int>>();
        for (int k = 0; k < count; k++)
        {
            if (!IsRim(k))
                continue;
            starts[_mesh.Corners[k]]++;
            if (!facesAt.TryGetValue(_mesh.Corners[k], out var list))
                facesAt[_mesh.Corners[k]] = list = [];
            list.Add(_of[k / 3]);
        }
        var touched = new HashSet<int>(); // corners that are changed already
        var done = new bool[count];
        bool any = false;
        for (int k = 0; k < count; k++)
        {
            if (done[k] || !IsRim(k) || starts[_mesh.Corners[k]] == 2)
                continue;
            var sides = new List<int>();
            int at = k;
            do
            {
                sides.Add(at);
                done[at] = done[_mesh.Over[at]] = true;
                at = NextRim(at);
            }
            while (starts[_mesh.Corners[at]] == 2);
            var (x, y) = (_of[k / 3], _of[_mesh.Over[k] / 3]);
            if (x < 0 || y < 0 || Meets(sides, x, y))
                continue;
            var back = Enumerable.Reverse(sides).Select(s => _mesh.Over[s]).ToList();
            var beside = facesAt[_mesh.Corners[k]].Concat(facesAt[_mesh.Corners[back[0]]]).Where(f => f >= 0 && f != x && f != y).Distinct().ToList();
            any |= Insert(sides, x, y, beside, touched) || Insert(back, y, x, beside, touched);
        }
        return any;
    }

    /// <summary>Whether two faces really meet along a drawn line.</summary>
    private bool Meets(List<int> sides, int x, int y)
    {
        int step = Math.Max(sides.Count / 9, 1), yes = 0, all = 0;
        double loose = _models[x].Tolerance + _models[y].Tolerance;
        for (int n = step / 2; n < sides.Count; n += step)
        {
            var p = (_mesh.Points[_mesh.Corners[sides[n]]] + _mesh.Points[_mesh.Corners[SolidMesh.Next(sides[n])]]) * 0.5;
            all++;
            if (Vec3.Dot(_models[x].Out(p), _models[y].Out(p)) > 0.95
                || (SolidMeet.Cross(_models[x].Model, _models[y].Model, p, 2 * _cell) is { } q && _stock.IsOnSurface(q, 3 * loose + 0.001)))
                yes++;
        }
        return yes == all;
    }

    /// <summary>A strip of another face along the whole of a line, on the side of <paramref name="y"/>, if there is one.</summary>
    private bool Insert(List<int> sides, int x, int y, List<int> beside, HashSet<int> touched)
    {
        var line = sides.Select(s => _mesh.Corners[s]).Append(_mesh.Corners[SolidMesh.Next(sides[^1])]).ToList();
        if (line.Count < 3 || line.Exists(touched.Contains) || line.Distinct().Count() < line.Count)
            return false;
        // The face comes up to both ends of the line, beside y. One that runs out along it is left to the flat facets.
        var (first, last) = (RimAt(_mesh.Over[sides[0]], true), RimAt(_mesh.Over[sides[^1]], false));
        int t = _of[_mesh.Over[first] / 3];
        if (!beside.Contains(t) || _of[_mesh.Over[last] / 3] != t)
            return false;
        foreach (int other in beside.Where(b => b != t).Prepend(x))
        {
            var rims = line.Select(c => Rims(_mesh.Points[c], other, t, y)).ToList();
            if (rims.Contains(null))
                continue;
            var twins = new int[line.Count];
            for (int n = 0; n < line.Count; n++)
            {
                touched.Add(line[n]);
                twins[n] = _mesh.Points.Count;
                _mesh.Points.Add(rims[n]!.Value.Y);
                // The triangles of y round the corner go with their own rim.
                foreach (int corner in FanAt(_mesh.Over[sides[Math.Min(n, sides.Count - 1)]], n < sides.Count))
                    _corners[corner] = twins[n];
            }
            for (int n = 0; n < line.Count; n++)
                _mesh.Points[line[n]] = rims[n]!.Value.X;
            for (int n = 0; n < sides.Count; n++)
            {
                Put(line[n + 1], line[n], twins[n]);
                Put(line[n + 1], twins[n], twins[n + 1]);
            }
            Put(twins[0], line[0], _mesh.Corners[SolidMesh.Next(first)]);
            Put(line[^1], twins[^1], _mesh.Corners[last]);
            return true;
        }
        return false;

        void Put(int a, int b, int c)
        {
            _corners.AddRange([a, b, c]);
            _of.Add(t);
        }
    }

    /// <summary>The other rim of a face at the end of one of its sides: the one that starts where the side ends, or ends where it starts.</summary>
    private int RimAt(int side, bool atEnd)
    {
        if (atEnd)
            return NextRim(side);
        int last = SolidMesh.Last(side);
        while (!IsRim(last))
            last = SolidMesh.Last(_mesh.Over[last]);
        return last;
    }

    /// <summary>The corners of a face round the end of one of its sides, or round its start.</summary>
    private List<int> FanAt(int side, bool atEnd)
    {
        var found = new List<int>();
        if (atEnd)
        {
            for (int next = SolidMesh.Next(side); ; next = SolidMesh.Next(_mesh.Over[next]))
            {
                found.Add(next);
                if (IsRim(next))
                    return found;
            }
        }
        for (int at = side; ; at = _mesh.Over[SolidMesh.Last(at)])
        {
            found.Add(at);
            if (IsRim(SolidMesh.Last(at)))
                return found;
        }
    }

    /// <summary>Where a strip between two faces begins and ends beside a place; null when there is none.</summary>
    private (Vec3 X, Vec3 Y)? Rims(Vec3 at, int x, int strip, int y)
    {
        var face = _models[strip];
        if (SolidMeet.Cross(_models[x].Model, face.Model, at, 2 * _cell) is not { } p || SolidMeet.Cross(_models[y].Model, face.Model, at, 2 * _cell) is not { } q)
            return null;
        double wide = Vec3.Distance(p, q);
        return wide > Touching && wide < 2 * _cell && new[] { 0.25, 0.5, 0.75 }.All(n => _stock.EndsAt(face.Model.Foot(Vec3.Lerp(p, q, n)), face.Out(p), Math.Min(0.0008, 0.2 * wide))) ? (p, q) : null;
    }
}
