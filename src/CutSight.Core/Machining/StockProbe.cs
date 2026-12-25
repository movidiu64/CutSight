using CutSight.Core.Geometry;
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

    private readonly Heightmap _map;
    private readonly StockBox _stock;
    private readonly List<Sweep> _sweeps = new();
    private readonly List<LeaningSweep> _leaning = new();
    private readonly List<TiltedCut> _tilted = new();
    private readonly List<FormCut> _forms = new();
    private readonly double _smallestRadius = double.MaxValue;

    /// <param name="map">The heightmap of the same cut, used to search.</param>
    /// <param name="moveCount">Moves cut completely (from the start of <see cref="Toolpath.Moves"/>).</param>
    /// <param name="partial">Fraction of the next move that is cut too.</param>
    /// <param name="swing">When all of it is: how much of the wire's swing after it (<see cref="TimelinePosition.Swing"/>).</param>
    public StockProbe(Toolpath toolpath, Heightmap map, int moveCount, double partial = 0, double swing = 1)
    {
        _map = map;
        _stock = map.Stock;
        var moves = toolpath.Moves;
        int count = Math.Min(moveCount, moves.Count);
        for (int i = 0; i <= count && i < moves.Count; i++)
        {
            double fraction = i < count ? 1 : partial;
            if (fraction <= 0)
                continue;
            var move = moves[i];
            if (move.NotCutting)
                continue;
            var profile = new ToolProfile(toolpath.ToolFor(move));
            _smallestRadius = Math.Min(_smallestRadius, Math.Max(profile.Radius, 1e-3));
            if (WireRuledCut.Applies(toolpath, i) && toolpath.Wire is { TableToProgram: double tp, TableToNext: double tn } && Math.Abs(tn - tp) > 1e-9)
            {
                foreach (var piece in WireRuledCut.Pieces(toolpath, i, fraction, map.Cell, tolerance: 0.001, swing: i < count ? 1 : swing))
                    _leaning.Add(new LeaningSweep(piece, tp, tn, profile.Radius, _stock));
                continue;
            }
            var previous = move.Start;
            foreach (var point in Heightmap.Polyline(move, fraction))
            {
                if (profile.Form is { } form && (move.Frame is not null || form.CutsUnder))
                {
                    if (move.Frame is not null || Math.Min(previous.Z, point.Z) < _stock.Max.Z)
                        _forms.Add(new FormCut(previous, point, move.Frame, form, _stock));
                }
                else if (move.Frame is { } frame)
                {
                    if (TiltedSweep.Cutter(previous, point, frame, profile).Over(_stock) is { } area)
                        _tilted.Add(new TiltedCut(previous, point, frame, profile, area));
                }
                else if (Math.Min(previous.Z, point.Z) < _stock.Max.Z || profile.IsWire)
                    _sweeps.Add(new Sweep(previous, point, profile));
                previous = point;
            }
        }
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

    /// <summary>Whether something cut under material: a leaning wire, a tilted tool or a custom shape.</summary>
    private bool CutsUnder => _leaning.Count > 0 || _tilted.Count > 0 || _forms.Count > 0;

    /// <summary>How low the upright tools cut at a point.</summary>
    private double CutTo(double x, double y)
    {
        double h = _stock.Max.Z;
        foreach (var sweep in _sweeps)
            h = Math.Min(h, sweep.LowestAt(x, y, h));
        return Math.Max(h, _stock.Min.Z);
    }

    public bool IsMaterial(Vec3 p)
    {
        if (p.Z < _stock.Min.Z || !_stock.ContainsXY(p.X, p.Y) || p.Z >= CutTo(p.X, p.Y))
            return false;
        foreach (var sweep in _leaning)
        {
            if (sweep.Cuts(p.X, p.Y, p.Z))
                return false;
        }
        foreach (var sweep in _tilted)
        {
            if (sweep.Cuts(p))
                return false;
        }
        foreach (var sweep in _forms)
        {
            if (sweep.Cuts(p))
                return false;
        }
        return !_map.PiecesOut || !IsOut(p);
    }

    /// <summary>
    /// Whether a point no tool cut belongs to a piece taken out. The heightmap knows the pieces by cells; the
    /// cell the point can reach without crossing a cut says which piece it is in (its own may lie across a thin kerf).
    /// </summary>
    private bool IsOut(Vec3 p)
    {
        const int around = 3;
        double reach = (around + 1) * _map.Cell;
        var sweeps = _sweeps.Where(s => s.Near(p.X, p.Y, reach)).ToList();
        var leaning = _leaning.Where(s => s.Near(p.X, p.Y, reach)).ToList();
        var tilted = _tilted.Where(s => s.Near(p.X, p.Y, reach)).ToList();
        var forms = _forms.Where(s => s.Near(p.X, p.Y, reach)).ToList();
        bool Cut(double x, double y)
        {
            double h = _stock.Max.Z;
            foreach (var sweep in sweeps)
                h = Math.Min(h, sweep.LowestAt(x, y, h));
            return p.Z >= h || leaning.Any(s => s.Cuts(x, y, p.Z)) || tilted.Any(s => s.Cuts(new Vec3(x, y, p.Z))) || forms.Any(s => s.Cuts(new Vec3(x, y, p.Z)));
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
        return (Boundary(p, -dirX, -dirY, material), Boundary(p, dirX, dirY, material), material);
    }

    /// <summary>First point from p along a horizontal direction where material starts or ends.</summary>
    private Vec3? Boundary(Vec3 p, double dx, double dy, bool startsInMaterial)
    {
        // Coarse: half-cell steps on the heightmap; then bisection on the exact surface.
        double step = _map.Cell * 0.5;
        double reach = Math.Sqrt(Math.Pow(_stock.Size.X, 2) + Math.Pow(_stock.Size.Y, 2)) + 2 * _map.Cell;
        Vec3 At(double s) => new(p.X + dx * s, p.Y + dy * s, p.Z);
        double inside = 0;
        for (double s = step; s <= reach; s += step)
        {
            if (CoarseMaterial(At(s)) != startsInMaterial)
            {
                // The change is within a cell of here; find it exactly, starting a cell back.
                double a = Math.Max(inside - _map.Cell, 0), b = s + _map.Cell;
                if (IsMaterial(At(a)) != startsInMaterial)
                    a = 0;
                if (IsMaterial(At(b)) == startsInMaterial)
                {
                    inside = s;
                    continue; // the grid saw a change the exact surface does not have here
                }
                while (b - a > Tolerance)
                {
                    double m = (a + b) / 2;
                    if (IsMaterial(At(m)) == startsInMaterial) a = m;
                    else b = m;
                }
                return At((a + b) / 2);
            }
            inside = s;
            if (!startsInMaterial && !_stock.ContainsXY(At(s).X, At(s).Y) && OutsideBox(At(s)))
                return null; // open to the outside
        }
        return null;
    }

    private bool OutsideBox(Vec3 q) =>
        q.X < _stock.Min.X || q.X > _stock.Max.X || q.Y < _stock.Min.Y || q.Y > _stock.Max.Y;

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

    /// <summary>One short piece of a leaning wire's sweep.</summary>
    private readonly struct LeaningSweep
    {
        private readonly RuledPiece _piece;
        private readonly double _plane, _span, _radius;
        private readonly double _minX, _minY, _maxX, _maxY;

        public LeaningSweep(RuledPiece piece, double programPlane, double otherPlane, double radius, StockBox stock)
        {
            (_piece, _plane, _span, _radius) = (piece, programPlane, otherPlane - programPlane, radius);
            // The wire runs straight on above and below the two planes, to the ends of the stock.
            var (x0, y0, x1, y1) = piece.Bounds((stock.Min.Z - _plane) / _span, (stock.Max.Z - _plane) / _span);
            (_minX, _minY, _maxX, _maxY) = (x0 - radius, y0 - radius, x1 + radius, y1 + radius);
        }

        public bool Near(double x, double y, double distance) =>
            x >= _minX - distance && x <= _maxX + distance && y >= _minY - distance && y <= _maxY + distance;

        public bool Cuts(double x, double y, double z) =>
            Near(x, y, 0) && _piece.Distance(x, y, (z - _plane) / _span) <= _radius;
    }

    /// <summary>One straight piece of a tilted tool's sweep: an upright one in the coordinates of its plane.</summary>
    private readonly struct TiltedCut(Vec3 a, Vec3 b, PlaneFrame frame, ToolProfile tool, TiltedSweep.Shadow area)
    {
        private readonly Sweep _inPlane = new(frame.ToPlane(a), frame.ToPlane(b), tool);

        public bool Near(double x, double y, double distance) =>
            x >= area.MinX - distance && x <= area.MaxX + distance && y >= area.MinY - distance && y <= area.MaxY + distance;

        public bool Cuts(Vec3 p)
        {
            if (!Near(p.X, p.Y, 0))
                return false;
            var q = frame.ToPlane(p);
            return q.Z >= _inPlane.LowestAt(q.X, q.Y, double.MaxValue);
        }
    }

    /// <summary>One straight piece of the way of a custom shape, upright or tilted.</summary>
    private readonly struct FormCut
    {
        private readonly PlaneFrame? _frame;
        private readonly FormProfile _form;
        private readonly Vec3 _a, _way;
        private readonly double _minX, _minY, _maxX, _maxY;

        public FormCut(Vec3 a, Vec3 b, PlaneFrame? frame, FormProfile form, StockBox stock)
        {
            (_frame, _form) = (frame, form);
            (_minX, _minY, _maxX, _maxY) = (Math.Min(a.X, b.X) - form.Radius, Math.Min(a.Y, b.Y) - form.Radius, Math.Max(a.X, b.X) + form.Radius, Math.Max(a.Y, b.Y) + form.Radius);
            if (frame is { } tilted)
            {
                var area = TiltedSweep.Cylinder(a, b, tilted, form.Radius, 0).Over(stock);
                (_minX, _minY, _maxX, _maxY) = area is { } s ? (s.MinX, s.MinY, s.MaxX, s.MaxY) : (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
                (a, b) = (tilted.ToPlane(a), tilted.ToPlane(b));
            }
            (_a, _way) = (a, b - a);
        }

        public bool Near(double x, double y, double distance) =>
            x >= _minX - distance && x <= _maxX + distance && y >= _minY - distance && y <= _maxY + distance;

        /// <summary>Whether the tool goes over a point: seen from the tool, the point goes along a straight line.</summary>
        public bool Cuts(Vec3 p)
        {
            if (!Near(p.X, p.Y, 0))
                return false;
            var q = (_frame is { } frame ? frame.ToPlane(p) : p) - _a;
            bool stays = _way.Length < 1e-9;
            foreach (var slab in _form.Slabs)
            {
                double from = 0, to = 1;
                if (stays ? q.Z >= slab.Bottom && q.Z <= slab.Top && FormProfile.RadiusAlong(slab, q.Z, 0).At is var r && q.X * q.X + q.Y * q.Y <= r * r
                    : FormProfile.Meets(slab, q.X, q.Y, q.Z, -_way.X, -_way.Y, -_way.Z, ref from, ref to))
                    return true;
            }
            return false;
        }
    }

    /// <summary>One straight piece of a tool's sweep.</summary>
    private readonly struct Sweep
    {
        private readonly Vec3 _a, _b;
        private readonly ToolProfile _tool;
        private readonly double _minX, _minY, _maxX, _maxY, _lowZ;

        public Sweep(Vec3 a, Vec3 b, ToolProfile tool)
        {
            _a = a;
            _b = b;
            _tool = tool;
            double r = tool.Radius;
            _minX = Math.Min(a.X, b.X) - r;
            _maxX = Math.Max(a.X, b.X) + r;
            _minY = Math.Min(a.Y, b.Y) - r;
            _maxY = Math.Max(a.Y, b.Y) + r;
            _lowZ = Math.Min(a.Z, b.Z);
        }

        public bool Near(double x, double y, double distance) =>
            x >= _minX - distance && x <= _maxX + distance && y >= _minY - distance && y <= _maxY + distance;

        /// <summary>Lowest the tool reaches at (x, y) along this piece; <paramref name="current"/> if it does not go lower.</summary>
        public double LowestAt(double x, double y, double current)
        {
            if (x < _minX || x > _maxX || y < _minY || y > _maxY || (_lowZ >= current && !_tool.IsWire))
                return current;
            double dz = _b.Z - _a.Z;
            if (Math.Abs(dz) < 1e-12)
                return Math.Min(current, Level(x, y, _a.X, _a.Y, _b.X, _b.Y, _a.Z));

            double ux = _b.X - _a.X, uy = _b.Y - _a.Y;
            if (_tool.IsFlat)
            {
                // Flat bottom: the lowest point is at an end of the part of the line within reach.
                double px = x - _a.X, py = y - _a.Y, r = _tool.Radius;
                double qa = ux * ux + uy * uy, qb = -2 * (px * ux + py * uy), qc = px * px + py * py - r * r;
                double t0, t1;
                if (qa < 1e-18)
                {
                    if (qc > 0) return current;
                    t0 = 0;
                    t1 = 1;
                }
                else
                {
                    double disc = qb * qb - 4 * qa * qc;
                    if (disc < 0) return current;
                    double sq = Math.Sqrt(disc);
                    t0 = Math.Max((-qb - sq) / (2 * qa), 0);
                    t1 = Math.Min((-qb + sq) / (2 * qa), 1);
                    if (t0 > t1) return current;
                }
                return Math.Min(current, Math.Min(_a.Z + dz * t0, _a.Z + dz * t1));
            }

            // Shaped tools on a slope: fine level steps (at most 2 µm high each).
            int steps = (int)Math.Clamp(Math.Ceiling(Math.Abs(dz) / 0.002), 1, 4000);
            double best = current;
            for (int k = 0; k < steps; k++)
            {
                double ta = (double)k / steps, tb = (double)(k + 1) / steps;
                double z = Math.Min(_a.Z + dz * ta, _a.Z + dz * tb);
                if (z >= best) continue;
                best = Math.Min(best, Level(x, y, _a.X + ux * ta, _a.Y + uy * ta, _a.X + ux * tb, _a.Y + uy * tb, z));
            }
            return best;
        }

        private double Level(double x, double y, double ax, double ay, double bx, double by, double z)
        {
            double ux = bx - ax, uy = by - ay, px = x - ax, py = y - ay;
            double len2 = ux * ux + uy * uy;
            double t = len2 > 0 ? Math.Clamp((px * ux + py * uy) / len2, 0, 1) : 0;
            double ex = px - t * ux, ey = py - t * uy;
            double d = Math.Sqrt(ex * ex + ey * ey);
            return d > _tool.Radius ? double.MaxValue : z + _tool.HeightAt(d);
        }
    }
}
