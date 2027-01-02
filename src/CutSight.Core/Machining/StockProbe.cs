using CutSight.Core.Geometry;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>A measured extent along a horizontal direction: from <see cref="A"/> to <see cref="B"/>.</summary>
/// <param name="Material">True when the extent is material (a wall), false when it is free space (a pocket, a slot).</param>
public readonly record struct Span(Vec3 A, Vec3 B, bool Material)
{
    public double Length => Vec3.Distance(A, B);
}

/// <summary>
/// Exact measuring on the machined stock. The heightmap finds where things are, to a cell; the
/// probe then works out the material surface from the tool sweeps themselves, so walls and
/// floors are found to about a micron, as the toolpath (not the grid) puts them. Pieces taken out of the
/// heightmap are gone here too, and the wall of a leaning wire is where the wire is at each height.
/// </summary>
public sealed class StockProbe
{
    /// <summary>Precision of found boundaries, mm.</summary>
    public const double Tolerance = 1e-4;

    /// <summary>How far from the true arc the chords of one that is not level may be, mm.</summary>
    private const double Chord = 0.0001;

    private readonly Heightmap _map;
    private readonly StockBox _stock;
    private readonly StockCuts _cuts;
    private readonly RawPart _raw;
    private readonly MeshColumns? _model; // the raw material, when it has the shape of a model
    private readonly double _smallestRadius;
    private readonly List<Vec3> _axes = [new(0, 0, 1), new(1, 0, 0), new(0, 1, 0)];

    /// <param name="map">The heightmap of the same cut, used to search.</param>
    /// <param name="moveCount">Moves cut completely (from the start of <see cref="Toolpath.Moves"/>).</param>
    /// <param name="partial">Fraction of the next move that is cut too.</param>
    /// <param name="swing">When all of it is: how much of the wire's swing after it (<see cref="TimelinePosition.Swing"/>).</param>
    public StockProbe(Toolpath toolpath, Heightmap map, int moveCount, double partial = 0, double swing = 1)
    {
        _map = map;
        _stock = map.Stock;
        var cuts = new List<StockCut>();
        double smallest = double.MaxValue;
        // What the programs before have cut is not in this one.
        if (_stock is { Shape: StockShape.Part, Part: { } part })
        {
            _raw = part.Raw;
            foreach (var move in part.Cuts.Moves)
                Add(part.Cuts, move, 1);
        }
        else
        {
            _raw = RawPart.Of(_stock);
        }
        _model = _raw.Mesh is { } mesh ? new MeshColumns(mesh, topOnly: _stock.Shape == StockShape.Mesh) : null;

        var moves = toolpath.Moves;
        int count = Math.Min(moveCount, moves.Count);
        for (int i = 0; i <= count && i < moves.Count; i++)
        {
            double fraction = i < count ? 1 : partial;
            if (fraction <= 0 || moves[i].NotCutting)
                continue;
            if (WireRuledCut.Applies(toolpath, i) && toolpath.Wire is { TableToProgram: double tp, TableToNext: double tn } && Math.Abs(tn - tp) > 1e-9)
            {
                double radius = new ToolProfile(toolpath.ToolFor(moves[i])).Radius;
                smallest = Math.Min(smallest, Math.Max(radius, 1e-3));
                foreach (var piece in WireRuledCut.Pieces(toolpath, i, fraction, map.Cell, tolerance: 0.001, swing: i < count ? 1 : swing))
                    cuts.Add(new LeaningCut(piece, tp, tn, radius, _stock));
                continue;
            }
            Add(toolpath, moves[i], fraction);
        }
        _cuts = new StockCuts(cuts, Math.Max(1.5, 6 * map.Cell));
        _smallestRadius = smallest;
        CutsUnder = _cuts.HasUnder || _stock.Shape is StockShape.Bar or StockShape.Mesh or StockShape.Part;

        void Add(Toolpath path, Move move, double fraction)
        {
            var tool = new ToolProfile(path.ToolFor(move));
            smallest = Math.Min(smallest, Math.Max(tool.Radius, 1e-3));
            if (move.Frame is { } leaning && !_axes.Exists(a => Math.Abs(Vec3.Dot(a, leaning.Z)) > 1 - 1e-9) && _axes.Count < 40)
                _axes.Add(leaning.Z);
            if (tool.Form is { } form && (move.Frame is not null || form.CutsUnder))
            {
                var last = move.Start;
                foreach (var point in Heightmap.Polyline(move, fraction, chord: Chord))
                {
                    if (move.Frame is not null || Math.Min(last.Z, point.Z) < _stock.Max.Z)
                        cuts.Add(new FormCut(last, point, move.Frame, form, _stock));
                    last = point;
                }
                return;
            }

            // In the plane the tool goes over, with the tool along Z.
            var frame = move.Frame;
            Vec3 Into(Vec3 p) => frame?.ToPlane(p) ?? p;
            double far = frame is null ? 0 : _stock.Size.Length + ((_stock.Min + _stock.Max) * 0.5 - move.Start).Length + move.Length + tool.Radius;
            if (move.IsArc && fraction >= 1 && move.Plane == Plane.XY && Into(move.Start) is var start && Into(move.End) is var end && Math.Abs(end.Z - start.Z) < 1e-9
                && ArcMath.Radii(move) is var (r0, r1) && Math.Abs(r0 - r1) < 0.002 && r0 > 1e-9)
            {
                Take(new ArcCut(start, end, Into(move.Center), (r0 + r1) / 2, ArcMath.Sweep(move), tool), start.Z);
                return;
            }
            var previous = Into(move.Start);
            foreach (var point in Heightmap.Polyline(move, fraction, chord: Chord))
            {
                var next = Into(point);
                Take(new StraightCut(previous, next, tool), Math.Min(previous.Z, next.Z));
                previous = next;
            }

            void Take(UprightCut cut, double low)
            {
                if (frame is not null)
                {
                    var framed = new FramedCut(cut, frame, far);
                    if (framed.Min.X <= _stock.Max.X && framed.Max.X >= _stock.Min.X && framed.Min.Y <= _stock.Max.Y && framed.Max.Y >= _stock.Min.Y
                        && framed.Min.Z <= _stock.Max.Z && framed.Max.Z >= _stock.Min.Z)
                        cuts.Add(framed);
                }
                else if (low < _stock.Max.Z || tool.IsWire)
                {
                    cuts.Add(cut);
                }
            }
        }
    }

    /// <summary>The directions that tools stood in, and those of the stock: what is round is most often round one of them.</summary>
    internal IReadOnlyList<Vec3> Axes => _axes;

    internal Heightmap Map => _map;

    /// <summary>The highest place that is left of the stock: the top of the part, once the raw top is milled off.</summary>
    public double Highest => _highest ??= FindHighest();

    private double? _highest;

    /// <summary>That of the grid, or of a rib that stands between the middles of its cells: above all cells, lines along them are followed from cut to cut.</summary>
    private double FindHighest()
    {
        double highest = _map.Highest();
        const double over = 0.002;
        if (highest > _stock.Max.Z - over || _stock.Shape is not (StockShape.Box or StockShape.Cylinder) || _map.PiecesOut)
            return highest;
        var gate = new Lock();
        Parallel.For(0, _map.Nx + _map.Ny, k =>
        {
            var (at, way) = k < _map.Nx ? (new Vec3(_map.CellX(k), _stock.Min.Y, 0), new Vec3(0, 1, 0)) : (new Vec3(_stock.Min.X, _map.CellY(k - _map.Nx), 0), new Vec3(1, 0, 0));
            while (true)
            {
                at = at with { Z = Volatile.Read(ref highest) + over };
                if (at.Z >= _stock.Max.Z)
                    return;
                if ((IsMaterial(at + way * over) ? at : NextMaterial(at + way * over, way)) is not { } rib || SurfaceAt(rib.X + way.X * over, rib.Y + way.Y * over) is not { } top)
                    return;
                lock (gate)
                {
                    if (top > highest)
                        Volatile.Write(ref highest, top);
                }
                at = rib + way * Math.Max(over, 0.25 * _map.Cell);
            }
        });
        return highest;
    }

    /// <summary>The probe for the whole program.</summary>
    public static StockProbe ForAll(Toolpath toolpath, Heightmap map) => new(toolpath, map, toolpath.Moves.Count);

    /// <summary>Material surface height at a point; null outside the stock's outline.</summary>
    public double? SurfaceAt(double x, double y)
    {
        if (!_stock.ContainsXY(x, y))
            return null;
        double h = CutTo(x, y), bottom = _stock.Min.Z;
        if (h <= bottom || (!CutsUnder && !_map.PiecesOut))
            return h;
        // Down to the first material: a leaning kerf, a tilted cut, or a leaning wall whose piece is out, may be above it.
        const double under = 1e-4;
        bool Solid(double z) => IsMaterial(new Vec3(x, y, z));
        if (Solid(h - under))
            return h;
        if (!CutsUnder)
            return bottom;
        int steps = Math.Clamp((int)Math.Ceiling((h - bottom) / 0.1), 200, 2000);
        double free = h - under, step = (free - bottom) / steps;
        for (int k = 1; k <= steps; k++)
        {
            double z = h - under - k * step;
            if (Solid(Math.Max(z, bottom)))
            {
                double solid = Math.Max(z, bottom);
                while (free - solid > Tolerance)
                {
                    double middle = (free + solid) / 2;
                    if (Solid(middle)) solid = middle;
                    else free = middle;
                }
                return (free + solid) / 2;
            }
            free = z;
        }
        return bottom;
    }

    /// <summary>Whether there can be free space under material: from a leaning wire, a tilted tool, a custom shape or the programs before.</summary>
    private bool CutsUnder { get; }

    /// <summary>How low the upright tools cut at a point.</summary>
    private double CutTo(double x, double y) => Math.Max(_cuts.LowestAt(x, y, _stock.Max.Z), _stock.Min.Z);

    public bool IsMaterial(Vec3 p) => p.Z >= _stock.Min.Z && p.Z < _stock.Max.Z && _stock.ContainsXY(p.X, p.Y) && IsRaw(p) && !_cuts.Take(p)
        && (!_map.PiecesOut || !IsOut(p));

    /// <summary>Whether a point in the box of the stock is in the raw material.</summary>
    private bool IsRaw(Vec3 p) => _stock.Shape switch
    {
        StockShape.Box or StockShape.Cylinder => true,
        _ => _model?.Has(p) ?? _raw.Has(p, 0),
    };

    /// <summary>
    /// Whether a point no tool cut belongs to a piece taken out. The heightmap knows the pieces by cells; the
    /// cell the point can reach without crossing a cut says which piece it is in (its own may lie across a thin kerf).
    /// </summary>
    private bool IsOut(Vec3 p)
    {
        const int around = 3;
        double reach = (around + 1) * _map.Cell;
        var near = _cuts.Near(p.X, p.Y, reach);
        bool Cut(double x, double y)
        {
            var q = new Vec3(x, y, p.Z);
            foreach (var cut in near)
            {
                if (cut.Has(q) && cut.Takes(q))
                    return true;
            }
            return false;
        }

        int ci = (int)Math.Floor((p.X - _stock.Min.X) / _map.Cell), cj = (int)Math.Floor((p.Y - _stock.Min.Y) / _map.Cell);
        var cells = new List<(double Distance, int I, int J)>();
        for (int j = Math.Max(0, cj - around); j <= Math.Min(_map.Ny - 1, cj + around); j++)
        {
            for (int i = Math.Max(0, ci - around); i <= Math.Min(_map.Nx - 1, ci + around); i++)
            {
                double dx = _map.CellX(i) - p.X, dy = _map.CellY(j) - p.Y;
                cells.Add((Math.Sqrt(dx * dx + dy * dy), i, j));
            }
        }
        foreach (var (distance, i, j) in cells.OrderBy(c => c.Distance))
        {
            double x = _map.CellX(i), y = _map.CellY(j);
            if (!_stock.ContainsXY(x, y))
                continue;
            int steps = Math.Clamp((int)Math.Ceiling(distance / (0.5 * _smallestRadius)), 1, 100);
            bool clear = true;
            for (int k = 1; k <= steps && clear; k++)
                clear = !Cut(p.X + (x - p.X) * k / steps, p.Y + (y - p.Y) * k / steps);
            if (clear)
                return !OnGrid(i, j, p.Z);
        }
        return ci < 0 || cj < 0 || ci >= _map.Nx || cj >= _map.Ny || !OnGrid(ci, cj, p.Z);
    }

    /// <summary>Material of a cell at a height on the heightmap.</summary>
    private bool OnGrid(int i, int j, double z) => _map.HasLayers
        ? _map.SolidAt(i, j, Math.Max(z, _stock.Min.Z + 1e-6))
        : !_map.IsOutside(i, j) && z < _map[i, j] && z >= _map.Floor(i, j) - 1e-6
        && (_map.Gap(i, j) is not { } gap || z <= gap.Low || z >= gap.High);

    /// <summary>
    /// The extent through a point along a horizontal direction (both ways), at the point's height:
    /// of the free space if the point is in free space, of the material otherwise. A side that
    /// runs out of the stock's box is null (the free space is open there).
    /// </summary>
    public (Vec3? A, Vec3? B, bool Material) Extent(Vec3 p, double dirX, double dirY)
    {
        double length = Math.Sqrt(dirX * dirX + dirY * dirY);
        if (length < 1e-12)
            throw new ArgumentException("No horizontal direction.");
        dirX /= length;
        dirY /= length;
        bool material = IsMaterial(p);
        return material ? (EndOfMaterial(p, -dirX, -dirY), EndOfMaterial(p, dirX, dirY), true)
            : (NextMaterial(p, new(-dirX, -dirY, 0)), NextMaterial(p, new(dirX, dirY, 0)), false);
    }

    /// <summary>The next place along any direction where material starts or ends; null when it runs out of the stock in free space.</summary>
    public Vec3? Next(Vec3 p, Vec3 direction)
    {
        direction = direction.Unit();
        if (!IsMaterial(p))
            return NextMaterial(p, direction);
        double step = 0.25 * _map.Cell, far = 2 * _stock.Size.Length;
        for (double s = step; s <= far; s += step)
        {
            if (!IsMaterial(p + direction * s))
                return Change(p, direction, s, s - step);
        }
        return null;
    }

    /// <summary>What stands between two cuts and is thinner than this comes from rounded numbers in the program, mm.</summary>
    private const double Hair = 0.01;

    /// <summary>
    /// The next place along a direction where material starts, from a place in free space. It is followed from the end of one cut to the next, so
    /// that a wall thinner than a cell is found too.
    /// </summary>
    private Vec3? NextMaterial(Vec3 p, Vec3 direction)
    {
        double step = 0.25 * _map.Cell, far = 2 * _stock.Size.Length;
        for (double s = 0; s <= far;)
        {
            double free = _cuts.Along(p, direction, s, step, far), next = free > s ? free + Hair : s + step;
            if (IsMaterial(p + direction * next))
                return Change(p, direction, next, free);
            s = next;
            var at = p + direction * s;
            if ((at.X < _stock.Min.X || at.X > _stock.Max.X || at.Y < _stock.Min.Y || at.Y > _stock.Max.Y || at.Z < _stock.Min.Z || at.Z > _stock.Max.Z)
                && !Comes(at))
                return null;
        }
        return null;

        // Whether it goes into the box of the stock yet.
        bool Comes(Vec3 at) => !(direction.X >= 0 && at.X > _stock.Max.X || direction.X <= 0 && at.X < _stock.Min.X || direction.Y >= 0 && at.Y > _stock.Max.Y
            || direction.Y <= 0 && at.Y < _stock.Min.Y || direction.Z >= 0 && at.Z > _stock.Max.Z || direction.Z <= 0 && at.Z < _stock.Min.Z);
    }

    /// <summary>Where on a line material starts or ends, between a place in it and one in free space.</summary>
    private Vec3 Change(Vec3 p, Vec3 direction, double one, double other)
    {
        bool material = IsMaterial(p + direction * one);
        while (Math.Abs(other - one) > 1e-6)
        {
            double middle = (one + other) / 2;
            if (IsMaterial(p + direction * middle) == material) one = middle;
            else other = middle;
        }
        return p + direction * ((one + other) / 2);
    }

    /// <summary>How high a wall is that stands at a place in a direction, close to it, also when it is a thin one.</summary>
    public double? TopOfWall(Vec3 foot, double dirX, double dirY)
    {
        foreach (double by in new[] { 0.05, 0.02, 0.004 })
        {
            if (IsMaterial(foot + new Vec3(dirX, dirY, 0) * by))
                return SurfaceAt(foot.X + dirX * by, foot.Y + dirY * by);
        }
        return SurfaceAt(foot.X + dirX * 0.05, foot.Y + dirY * 0.05);
    }

    /// <summary>First point from one in the material along a horizontal direction where it ends.</summary>
    private Vec3? EndOfMaterial(Vec3 p, double dx, double dy)
    {
        // Coarse: half-cell steps on the heightmap; then bisection on the exact surface.
        double step = _map.Cell * 0.5;
        double reach = Math.Sqrt(Math.Pow(_stock.Size.X, 2) + Math.Pow(_stock.Size.Y, 2)) + 2 * _map.Cell;
        Vec3 At(double s) => new(p.X + dx * s, p.Y + dy * s, p.Z);
        double inside = 0;
        for (double s = step; s <= reach; s += step)
        {
            if (!CoarseMaterial(At(s)))
            {
                // The change is within a cell of here; find it exactly, starting a cell back.
                double a = Math.Max(inside - _map.Cell, 0), b = s + _map.Cell;
                if (!IsMaterial(At(a)))
                    a = 0;
                if (IsMaterial(At(b)))
                {
                    inside = s;
                    continue; // the grid saw a change the exact surface does not have here
                }
                while (b - a > Tolerance)
                {
                    double m = (a + b) / 2;
                    if (IsMaterial(At(m))) a = m;
                    else b = m;
                }
                return At((a + b) / 2);
            }
            inside = s;
        }
        return null;
    }

    private bool CoarseMaterial(Vec3 q)
    {
        if (!_stock.ContainsXY(q.X, q.Y) || q.Z < _stock.Min.Z)
            return false;
        return _map.CellAt(q.X, q.Y) is (int i, int j) && OnGrid(i, j, q.Z);
    }

    /// <summary>
    /// The exact wall near a point found on the grid (which can be up to a cell off, inside the
    /// material or in front of it), along a horizontal normal pointing to the free side. Null if
    /// there is no wall there.
    /// </summary>
    public Vec3? ExactWall(Vec3 near, double nx, double ny)
    {
        Vec3 At(double s) => new(near.X + nx * s, near.Y + ny * s, near.Z);
        for (double reach = 3 * _map.Cell; reach <= 24 * _map.Cell; reach *= 2)
        {
            double a = -reach, b = reach;
            if (!IsMaterial(At(a)) || IsMaterial(At(b)))
                continue;
            while (b - a > Tolerance)
            {
                double m = (a + b) / 2;
                if (IsMaterial(At(m))) a = m;
                else b = m;
            }
            return At((a + b) / 2);
        }
        return null;
    }

    /// <summary>
    /// Horizontal direction out of a wall at a point (towards the free side), from the material
    /// around it in the heightmap; snapped to X or Y when within 10°.
    /// </summary>
    public (double X, double Y) WallNormal(Vec3 p)
    {
        int ci = (int)Math.Floor((p.X - _stock.Min.X) / _map.Cell);
        int cj = (int)Math.Floor((p.Y - _stock.Min.Y) / _map.Cell);
        const int radius = 7;
        double sx = 0, sy = 0;
        for (int j = cj - radius; j <= cj + radius; j++)
        {
            for (int i = ci - radius; i <= ci + radius; i++)
            {
                if (i < 0 || j < 0 || i >= _map.Nx || j >= _map.Ny || (i - ci) * (i - ci) + (j - cj) * (j - cj) > radius * radius)
                    continue;
                if (OnGrid(i, j, p.Z))
                {
                    // Offsets from the centre cell, not from p: p's place inside its cell would tilt the result.
                    sx += i - ci;
                    sy += j - cj;
                }
            }
        }
        double length = Math.Sqrt(sx * sx + sy * sy);
        if (length < 1e-9)
            return (1, 0);
        double nx = -sx / length, ny = -sy / length;
        double snap = Math.Cos(10 * Math.PI / 180);
        if (Math.Abs(nx) >= snap) return (Math.Sign(nx), 0);
        if (Math.Abs(ny) >= snap) return (0, Math.Sign(ny));
        return (nx, ny);
    }
}
