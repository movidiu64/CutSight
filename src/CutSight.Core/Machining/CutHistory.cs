using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>
/// What stands at a point of the stock before a move, from the moves themselves and not from a grid. The grid knows a column by its middle: a
/// wall that a rapid or a holder goes into by less than half a cell, or a drill thinner than a cell, can pass between two middles. Here such
/// a move is looked at again, at points all round the tool.
/// </summary>
/// <remarks>
/// Where it is not sure it says that nothing stands: under a tool of a custom shape that leaves material over it, or one that leans. The grid
/// has looked there already.
/// </remarks>
internal sealed partial class CutHistory(Toolpath toolpath, StockBox stock, int maxCellsPerSide)
{
    /// <summary>Two cuts side by side leave nothing between them that is thinner than twice this, mm: programs are rounded, and arcs are cut in chords.</summary>
    private const double Hair = 0.005;

    private const double Tolerance = MaterialSimulation.CollisionTolerance;

    /// <summary>Moves in the smallest box of the tree.</summary>
    private const int Leaf = 16;

    /// <summary>More points than this along one line of a rapid tell nothing new.</summary>
    private const int MostSteps = 4000;

    private readonly record struct Area(float X0, float Y0, float X1, float Y1, float Low)
    {
        public static readonly Area None = new(float.MaxValue, float.MaxValue, float.MinValue, float.MinValue, float.MaxValue);

        public Area With(Area o) => new(Math.Min(X0, o.X0), Math.Min(Y0, o.Y0), Math.Max(X1, o.X1), Math.Max(Y1, o.Y1), Math.Min(Low, o.Low));

        public bool Has(double x, double y) => x >= X0 && x <= X1 && y >= Y0 && y <= Y1;
    }

    private Area[]? _areas; // a tree over the moves in their order: node 1 has them all, node n is made of 2n and 2n + 1
    private int _leaves;
    private int _own = -1; // a move that counts too, although it is not before
    private int _last = -1; // the move that took the last point away: most often it took the next one too
    private Heightmap? _blank; // of a stock with a shape of its own
    private IReadOnlyList<(Affine3 To, CutHistory Cuts)>? _earlier; // of the programs before, one for each side that they have cut from
    private readonly Dictionary<(int Tool, double Radius, double Hair), ToolProfile> _wide = [];
    private readonly Dictionary<(int Tool, double Radius), (IReadOnlyList<BodyPart> Shank, IReadOnlyList<BodyPart> Holder)> _bodies = [];
    private readonly Dictionary<int, IReadOnlyList<Vec3>> _chords = [];
    private (double R0, double R1, double Sweep, double Start)[]? _arcs;

    /// <summary>
    /// What the grid has found on a move, and what it could not see: a rapid that goes a little into a wall, a shank or a holder that does.
    /// </summary>
    /// <param name="map">The stock near the move: only where some of that stands does a point count.</param>
    /// <param name="index">The move, or the one it is a part of or stands for: those from it on do not count.</param>
    /// <param name="deeper">Look at a rapid also where the grid has found something: it may be deeper.</param>
    public CutResult Complete(CutResult found, Heightmap map, Move move, int index, bool deeper)
    {
        var tool = toolpath.ToolFor(move);
        if (toolpath.IsWireEdm || tool.Shape is ToolShape.Wire or ToolShape.Turning)
            return found;
        if (move.IsRapid && (deeper || found.Deepest < Tolerance) && !GoesBackUp(move, index))
        {
            var thin = new ToolProfile(tool.Diameter > 4 * Heightmap.RapidSideTolerance ? tool.Thinner(Heightmap.RapidSideTolerance) : tool);
            found = found with { Deepest = Math.Max(found.Deepest, Meets(map, move, thin, 0, index, everywhere: found.Grazes, unseen: found.Deepest < Tolerance)) };
        }
        double lowest = move.Frame is null ? ArcMath.Bounds(move).Min.Z : double.NegativeInfinity;
        if (lowest + Math.Min(tool.EffectiveFluteLength, tool.EffectiveStickOut) >= stock.Max.Z)
            return found;
        var body = Body(move);
        if (found.Shank < Tolerance)
            found = found with { Shank = Math.Max(found.Shank, Deepest(body.Shank)) };
        if (found.Holder < Tolerance)
            found = found with { Holder = Math.Max(found.Holder, Deepest(body.Holder)) };
        return found;

        double Deepest(IReadOnlyList<BodyPart> parts)
        {
            double deepest = 0;
            foreach (var (shape, bottom, length) in parts)
            {
                if (lowest + bottom < stock.Max.Z)
                    deepest = Math.Max(deepest, Meets(map, move, shape, bottom, index, everywhere: false, unseen: true, length));
            }
            return deepest;
        }
    }

    /// <summary>A cylinder or a cone over the cutter: its lower side, how high over the tip it starts, and how long it is.</summary>
    private readonly record struct BodyPart(ToolProfile Shape, double Bottom, double Length);

    /// <summary>Straight up from where the same tool has just come to: it takes nothing on its way out, as after each peck of a drill.</summary>
    private bool GoesBackUp(Move move, int index) =>
        index > 0 && !move.IsArc && move.Frame is null && move.End.Z >= move.Start.Z && move.End.X == move.Start.X && move.End.Y == move.Start.Y
        && toolpath.Moves[index - 1] is { NotCutting: false, Frame: null } last && last.End == move.Start && last.Tool == move.Tool && last.CompensationRadius == move.CompensationRadius;

    /// <summary>What of a tool is wider than its cutter: the rest goes where the cutter has been.</summary>
    private (IReadOnlyList<BodyPart> Shank, IReadOnlyList<BodyPart> Holder) Body(Move move)
    {
        if (_bodies.TryGetValue(KeyOf(move), out var known))
            return known;
        var tool = new ToolProfile(toolpath.ToolFor(move));
        var shank = tool.Form is null ? [OutlinePiece.From(tool.ShankRadius, tool.FluteLength)] : tool.Shank;
        return _bodies[KeyOf(move)] = (Wider(shank), Wider(tool.Holder));

        List<BodyPart> Wider(IReadOnlyList<OutlinePiece> pieces) => [.. pieces.Where(p => p.Radius > tool.Radius + 2 * Tolerance).Select(p => new BodyPart(new ToolProfile(ShapeOf(p)), p.Bottom,
            // Of one that gets thinner only the lower side is looked at.
            p.RadiusTop < p.RadiusBottom ? 0 : p.End - p.Bottom))];

        static ToolDefinition ShapeOf(in OutlinePiece piece)
        {
            const double less = Heightmap.RapidSideTolerance;
            return piece.RadiusTop > piece.RadiusBottom + less && ToolForm.Of([new FormStep(2 * Math.Max(0, piece.RadiusBottom - less), 2 * (piece.RadiusTop - less), piece.Top - piece.Bottom)]) is { } cone
                ? new ToolDefinition(0, ToolShape.Form, 0).WithForm(cone, cone.Length, cone.Length)
                : new ToolDefinition(0, ToolShape.Flat, 2 * (piece.Radius - less));
        }
    }

    /// <summary>How deep a tool, or a part of it that starts at a height over its tip, goes into what the moves before have left; 0 when it is clear.</summary>
    /// <param name="unseen">The grid has found nothing in its way.</param>
    /// <param name="end">How long the part is.</param>
    private double Meets(Heightmap map, Move move, in ToolProfile tool, double bottom, int before, bool everywhere, bool unseen, double end = double.PositiveInfinity)
    {
        double deepest = 0;
        bool leans = move.Frame is { } own && !FixtureCheck.IsUpright(own);
        double lowest = ArcMath.Bounds(move).Min.Z + bottom;
        // The cutter of this very move clears the way for what is over it.
        _own = bottom > 0 ? before : -1;
        var up = (move.Frame?.Z ?? Upwards) * bottom;
        var from = move.Start;
        foreach (var to in Heightmap.Polyline(move, 1))
        {
            deepest = Math.Max(deepest, leans ? Leaning(map, from + up, to + up, move.Frame!, tool, before, everywhere, end) : Upright(map, from + up, to + up, tool, before, everywhere));
            // Something thin may stand under it, with no middle of a cell on it: then the grid has told nothing.
            if (unseen)
                deepest = Math.Max(deepest, Under(map, from + up, to + up, leans ? move.Frame : null, tool, before, lowest, end));
            from = to;
        }
        return deepest;
    }

    private static readonly Vec3 Upwards = new(0, 0, 1);

    /// <summary>Whether the way of an upright tool comes into the box of the stock.</summary>
    private bool IsOver(Vec3 a, Vec3 b, double r) => Math.Min(a.Z, b.Z) < stock.Max.Z - Tolerance && Math.Max(a.X, b.X) + r > stock.Min.X && Math.Min(a.X, b.X) - r < stock.Max.X
        && Math.Max(a.Y, b.Y) + r > stock.Min.Y && Math.Min(a.Y, b.Y) - r < stock.Max.Y;

    private double Upright(Heightmap map, Vec3 a, Vec3 b, in ToolProfile tool, int before, bool everywhere)
    {
        double r = tool.Radius;
        if (!IsOver(a, b, r))
            return 0;
        double deepest = 0, side = tool.HeightAt(r);
        double x = b.X - a.X, y = b.Y - a.Y, length = Math.Sqrt(x * x + y * y);
        var (ux, uy) = length > 1e-9 ? (x / length, y / length) : (1.0, 0.0);
        if (length <= 1e-9)
        {
            a = b = a.Z < b.Z ? a : b; // straight down or up: its lower end counts
            length = 0;
        }

        // All round the tool at both ends, and along both of its sides between them.
        int round = Round(r);
        for (int k = 0; k < round; k++)
        {
            var (sin, cos) = Math.SinCos(2 * Math.PI * k / round);
            double along = cos * ux + sin * uy;
            if (length == 0 || along <= 1e-9)
                At(a.X + r * cos, a.Y + r * sin, a.Z, ref deepest);
            if (length > 0 && along >= -1e-9)
                At(b.X + r * cos, b.Y + r * sin, b.Z, ref deepest);
        }
        int steps = length == 0 ? 0 : (int)Math.Clamp(Math.Ceiling(2 * length / map.Cell), 1, MostSteps);
        for (int k = 1; k < steps; k++)
        {
            var p = Vec3.Lerp(a, b, (double)k / steps);
            At(p.X - r * uy, p.Y + r * ux, p.Z, ref deepest);
            At(p.X + r * uy, p.Y - r * ux, p.Z, ref deepest);
        }
        if (tool.IsFlat)
            return deepest;

        // The lower side of a rounded or pointed end: towards each column that stands beside it, where the end is as high as that column.
        var (i0, j0, i1, j1) = map.CellsIn((Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)), r + map.Cell);
        for (int j = j0; j <= j1; j++)
        {
            for (int i = i0; i <= i1; i++)
            {
                double top = map[i, j];
                if (top <= Math.Min(a.Z, b.Z) + Tolerance || map.IsOutside(i, j))
                    continue;
                double px = map.CellX(i) - a.X, py = map.CellY(j) - a.Y, t = length == 0 ? 0 : Math.Clamp((px * ux + py * uy) / length, 0, 1);
                var tip = Vec3.Lerp(a, b, t);
                double ex = px + a.X - tip.X, ey = py + a.Y - tip.Y, away = Math.Sqrt(ex * ex + ey * ey), room = top - tip.Z - Tolerance;
                if (away < 1e-9 || away - map.Cell > r || tool.HeightAt(Math.Clamp(away - map.Cell, 0, r)) >= room)
                    continue;
                double low = 0, high = r;
                for (int k = 0; k < 24 && side > room; k++)
                {
                    double middle = (low + high) / 2;
                    if (tool.HeightAt(middle) < room) low = middle;
                    else high = middle;
                }
                double reach = side > room ? low : r;
                if (reach < away)
                    Look(tip.X + ex / away * reach, tip.Y + ey / away * reach, tip.Z + tool.HeightAt(reach), ref deepest);
            }
        }
        return deepest;

        void At(double x, double y, double tip, ref double deepest) => Look(x, y, tip + side, ref deepest);

        void Look(double x, double y, double surface, ref double deepest)
        {
            surface = Math.Max(surface, stock.Min.Z);
            if (surface + Tolerance + deepest < stock.Max.Z && Stands(map, new Vec3(x, y, surface + Tolerance), before, everywhere))
            {
                var p = new Vec3(x, y, surface + Tolerance);
                deepest = Math.Max(deepest, IsNear(map, p) ? Top(map, x, y, p.Z, before) - surface : Tolerance + Reach(p, Upwards, deepest - Tolerance, before));
            }
        }
    }

    /// <summary>The same for a tool that leans: it meets a wall along its side, not only at its end.</summary>
    private double Leaning(Heightmap map, Vec3 a, Vec3 b, PlaneFrame frame, in ToolProfile tool, int before, bool everywhere, double end)
    {
        double r = tool.Radius, deepest = 0;
        if (map.CellsUnder(TiltedSweep.Cylinder(a, b, frame, r, 0)) is null)
            return 0;
        var way = frame.ToPlane(b) - frame.ToPlane(a);
        double length = Math.Sqrt(way.X * way.X + way.Y * way.Y);
        var (ux, uy) = length > 1e-9 ? (way.X / length, way.Y / length) : (1.0, 0.0);
        if (length <= 1e-9)
        {
            a = b = way.Z > 0 ? a : b;
            length = 0;
            end += Math.Abs(way.Z);
        }
        int round = Round(r);
        for (int ring = tool.IsFlat ? 4 : 1; ring <= 4; ring++)
        {
            double d = r * ring / 4;
            for (int k = 0; k < round; k++)
            {
                var (sin, cos) = Math.SinCos(2 * Math.PI * k / round);
                double along = cos * ux + sin * uy;
                if (length == 0 || along <= 1e-9)
                    Up(a, d * cos, d * sin, tool.HeightAt(d), ring == 4);
                if (length > 0 && along >= -1e-9)
                    Up(b, d * cos, d * sin, tool.HeightAt(d), ring == 4);
            }
        }
        int steps = length == 0 ? 0 : (int)Math.Clamp(Math.Ceiling(length / map.Cell), 1, MostSteps);
        for (int k = 1; k < steps; k++)
        {
            var p = Vec3.Lerp(a, b, (double)k / steps);
            Up(p, -r * uy, r * ux, tool.HeightAt(r), true);
            Up(p, r * uy, -r * ux, tool.HeightAt(r), true);
        }
        return deepest;

        // From its lower side along the axis, for as long as that is in the stock.
        void Up(Vec3 tip, double x, double y, double height, bool side)
        {
            var from = tip + frame.X * x + frame.Y * y + frame.Z * (height + Tolerance);
            double enter = 0, leave = side ? Math.Clamp(end - height - Tolerance, 0, double.MaxValue) : 0;
            if (!Clip(from.X, frame.Z.X, stock.Min.X, stock.Max.X, ref enter, ref leave) || !Clip(from.Y, frame.Z.Y, stock.Min.Y, stock.Max.Y, ref enter, ref leave)
                || !Clip(from.Z, frame.Z.Z, stock.Min.Z, stock.Max.Z, ref enter, ref leave))
                return;
            int pieces = (int)Math.Clamp(Math.Ceiling((leave - enter) / map.Cell), 1, MostSteps);
            for (int k = pieces; k >= 0; k--)
            {
                double up = enter + (leave - enter) * k / pieces;
                if (up + Tolerance <= deepest)
                    return;
                if (Stands(map, from + frame.Z * up, before, everywhere))
                {
                    deepest = up + Tolerance;
                    return;
                }
            }
        }
    }

    private static bool Clip(double from, double way, double min, double max, ref double enter, ref double leave)
    {
        if (Math.Abs(way) < 1e-12)
            return from >= min && from <= max;
        double a = (min - from) / way, b = (max - from) / way;
        enter = Math.Max(enter, Math.Min(a, b));
        leave = Math.Min(leave, Math.Max(a, b));
        return leave >= enter;
    }

    /// <summary>So many points round a tool that the circle is nowhere more than 0.002 mm from the straight line between two.</summary>
    private static int Round(double radius) => (int)Math.Clamp(Math.Ceiling(Math.PI / Math.Acos(Math.Clamp(1 - 0.002 / radius, -1, 0.9999999))), 12, 720);

    /// <summary>
    /// Whether there is material at a point: it was in the blank, and no move before has been there. Where none of the grid stands near it, it has to be
    /// a little thicker, for the grid does not confirm it.
    /// </summary>
    private bool Stands(Heightmap map, Vec3 p, int before, bool everywhere) => InBlank(p) && !IsGone(p, before) && (everywhere || IsNear(map, p) || TakerOf(p, before) is null);

    private static double NearTop(Heightmap map, double x, double y)
    {
        int i = (int)Math.Floor((x - map.Stock.Min.X) / map.Cell), j = (int)Math.Floor((y - map.Stock.Min.Y) / map.Cell);
        double top = map.Bottom;
        for (int row = Math.Max(0, j - 1); row <= Math.Min(map.Ny - 1, j + 1); row++)
        {
            for (int column = Math.Max(0, i - 1); column <= Math.Min(map.Nx - 1, i + 1); column++)
                top = Math.Max(top, map.IsOutside(column, row) ? map.Bottom : map[column, row]);
        }
        return top;
    }

    private static bool IsNear(Heightmap map, Vec3 p)
    {
        int i = (int)Math.Floor((p.X - map.Stock.Min.X) / map.Cell), j = (int)Math.Floor((p.Y - map.Stock.Min.Y) / map.Cell);
        for (int row = Math.Max(0, j - 1); row <= Math.Min(map.Ny - 1, j + 1); row++)
        {
            for (int column = Math.Max(0, i - 1); column <= Math.Min(map.Nx - 1, i + 1); column++)
            {
                if (map.SolidAt(column, row, p.Z))
                    return true;
            }
        }
        return false;
    }

    /// <summary>In the raw material, and more than a hair inside its faces.</summary>
    private bool InBlank(Vec3 p)
    {
        if (!InRaw(p))
            return false;
        foreach (var (to, cuts) in Earlier)
        {
            if (cuts.IsGone(to.Apply(p)))
                return false;
        }
        return true;
    }

    /// <summary>The programs before, where the part itself is known and not only a grid of it.</summary>
    private IReadOnlyList<(Affine3 To, CutHistory Cuts)> Earlier =>
        _earlier ??= stock is { Shape: StockShape.Part, Part: { Raw.Mesh: null } part } ? part.BySide(maxCellsPerSide) : [];

    /// <summary>The same without what the programs before have cut, if that is known.</summary>
    private bool InRaw(Vec3 p)
    {
        if (p.X < stock.Min.X + Hair || p.X > stock.Max.X - Hair || p.Y < stock.Min.Y + Hair || p.Y > stock.Max.Y - Hair || p.Z < stock.Min.Z || p.Z > stock.Max.Z)
            return false;
        double outside = stock.Diameter / 2 - Hair, dy = p.Y - stock.CentreY;
        switch (stock.Shape)
        {
            case StockShape.Cylinder:
                double dx = p.X - stock.CentreX;
                return dx * dx + dy * dy < outside * outside;
            case StockShape.Bar:
                double dz = p.Z - stock.CentreZ, away2 = dy * dy + dz * dz, inside = stock.Bore > 0 ? stock.Bore / 2 + Hair : 0;
                return away2 < outside * outside && away2 >= inside * inside;
            case StockShape.Part when stock.Part is { Raw.Mesh: null } part:
                return part.Raw.Has(p, Hair);
            case StockShape.Mesh or StockShape.Part:
                // Only its grid tells its shape: all the cells round the point have to be that high.
                _blank ??= new Heightmap(stock, maxCellsPerSide);
                int i = (int)Math.Floor((p.X - stock.Min.X) / _blank.Cell), j = (int)Math.Floor((p.Y - stock.Min.Y) / _blank.Cell);
                for (int row = j - 1; row <= j + 1; row++)
                {
                    for (int column = i - 1; column <= i + 1; column++)
                    {
                        if (row < 0 || column < 0 || row >= _blank.Ny || column >= _blank.Nx || !_blank.SolidAt(column, row, p.Z))
                            return false;
                    }
                }
                return true;
            default:
                return true;
        }
    }

    /// <summary>How high the material reaches over a point where some stands.</summary>
    private double Top(Heightmap map, double x, double y, double z, int before)
    {
        double top = stock.Max.Z;
        // What a leaning tool took off the top only the grid tells.
        if (NearTop(map, x, y) is var near && near > z)
            top = near;
        if (stock.Shape == StockShape.Bar)
            top = Math.Min(top, stock.CentreZ + Math.Sqrt(Math.Max(0, stock.Diameter * stock.Diameter / 4 - (y - stock.CentreY) * (y - stock.CentreY))));
        else if ((stock.Shape == StockShape.Part ? _blank ??= new Heightmap(stock, maxCellsPerSide) : _blank)?.HeightAt(x, y) is { } height)
            top = Math.Min(top, height);
        Lower(1, 0, _leaves);
        return Math.Max(top, z);

        void Lower(int node, int first, int count)
        {
            if (first * Leaf >= before || !_areas![node].Has(x, y) || _areas[node].Low >= top)
                return;
            if (count > 1)
            {
                Lower(2 * node + 1, first + count / 2, count / 2);
                Lower(2 * node, first, count / 2);
                return;
            }
            for (int i = first * Leaf; i < Math.Min(Math.Min(before, toolpath.Moves.Count), (first + 1) * Leaf); i++)
            {
                if (toolpath.Moves[i] is { NotCutting: false } move && (move.Frame is not { } frame || FixtureCheck.IsUpright(frame)))
                    top = Math.Min(top, SurfaceOver(move, x, y));
            }
        }
    }

    /// <summary>Whether any of the moves has been at a point, or within a hair of it.</summary>
    internal bool IsGone(Vec3 p) => IsGone(p, int.MaxValue);

    private bool IsGone(Vec3 p, int before, double hair = Hair) => GoneBy(p, before, hair) >= 0;

    /// <summary>The move that has been at a point; -1 when none has.</summary>
    private int GoneBy(Vec3 p, int before, double hair)
    {
        if (_areas is null)
            Build();
        if (_last >= 0 && _last < before && Takes(_last, p, hair))
            return _last;
        if (_own >= 0 && Takes(_own, p, hair))
            return _own;
        return Find(1, 0, _leaves) ? _last : -1;

        // The last ones first: what a tool goes back through, it has most often just cut.
        bool Find(int node, int first, int count)
        {
            if (first * Leaf >= before || !_areas![node].Has(p.X, p.Y) || _areas[node].Low > p.Z)
                return false;
            if (count > 1)
                return Find(2 * node + 1, first + count / 2, count / 2) || Find(2 * node, first, count / 2);
            for (int i = Math.Min(Math.Min(before, toolpath.Moves.Count), (first + 1) * Leaf) - 1; i >= first * Leaf; i--)
            {
                if (!Takes(i, p, hair))
                    continue;
                _last = i;
                return true;
            }
            return false;
        }
    }

    private void Build()
    {
        int blocks = (toolpath.Moves.Count + Leaf - 1) / Leaf;
        _leaves = 1;
        while (_leaves < blocks)
            _leaves *= 2;
        _areas = new Area[2 * _leaves];
        Array.Fill(_areas, Area.None);
        for (int i = 0; i < toolpath.Moves.Count; i++)
        {
            if (!toolpath.Moves[i].NotCutting)
                _areas[_leaves + i / Leaf] = _areas[_leaves + i / Leaf].With(AreaOf(toolpath.Moves[i]));
        }
        for (int node = _leaves - 1; node > 0; node--)
            _areas[node] = _areas[2 * node].With(_areas[2 * node + 1]);
    }

    private Area AreaOf(Move move)
    {
        double r = Wide(move, ThinHair).Radius + 0.01;
        var bounds = ArcMath.Bounds(move);
        var (min, max) = (bounds.Min, bounds.Max);
        if (move.Frame is { } frame && !FixtureCheck.IsUpright(frame))
        {
            // Along its axis up to where it has left the stock for sure.
            double far = (stock.Max - stock.Min).Length + (bounds.Center - (stock.Min + stock.Max) * 0.5).Length + (max - min).Length;
            bounds = bounds.Include(min + frame.Z * far).Include(max + frame.Z * far);
            (min, max) = (bounds.Min, bounds.Max);
            return new Area((float)(min.X - r), (float)(min.Y - r), (float)(max.X + r), (float)(max.Y + r), (float)(min.Z - r));
        }
        return new Area((float)(min.X - r), (float)(min.Y - r), (float)(max.X + r), (float)(max.Y + r), (float)(min.Z - 0.001));
    }

    /// <summary>A tool that is not described is as wide as its compensation.</summary>
    private (int, double) KeyOf(Move move) => (move.Tool, toolpath.Tools.ContainsKey(move.Tool) ? 0 : move.CompensationRadius);

    /// <summary>The tool of a move, a hair wider.</summary>
    private ToolProfile Wide(Move move, double hair)
    {
        var (number, radius) = KeyOf(move);
        if (!_wide.TryGetValue((number, radius, hair), out var profile))
            _wide[(number, radius, hair)] = profile = new ToolProfile(toolpath.ToolFor(move).Thinner(-hair));
        return profile;
    }

    /// <summary>Whether the tool of a move goes over a point.</summary>
    private bool Takes(int index, Vec3 p, double hair)
    {
        var move = toolpath.Moves[index];
        if (move.NotCutting)
            return false;
        if (move.Frame is not { } frame || FixtureCheck.IsUpright(frame))
            return LowestOf(move) <= p.Z + 0.001 && SurfaceOver(move, p.X, p.Y, hair, p.Z) <= p.Z;
        var tool = Wide(move, hair);
        var points = PointsOf(move);
        for (int k = 1; k < points.Count; k++)
        {
            var sweep = tool.Form is null ? TiltedSweep.Cutter(points[k - 1], points[k], frame, tool) : TiltedSweep.Cylinder(points[k - 1], points[k], frame, tool.Radius, 0);
            if (sweep.Reach(p.X, p.Y, stock.Min.Z, stock.Max.Z, out double low, out double high) && p.Z >= low && p.Z <= high)
                return true;
        }
        return false;
    }

    /// <summary>An arc that stands upright can go lower than both of its ends.</summary>
    private static double LowestOf(Move move) => move.IsArc && !move.IsLevel ? ArcMath.Bounds(move).Min.Z : Math.Min(move.Start.Z, move.End.Z);

    private (double R0, double R1, double Sweep, double Start) ArcOf(Move move)
    {
        _arcs ??= new (double, double, double, double)[toolpath.Moves.Max(m => m.Index) + 1]; // not their count: those of one side of a part keep their numbers
        ref var arc = ref _arcs[move.Index];
        if (arc.R0 == 0 && ArcMath.Radii(move) is var (r0, r1))
            arc = (r0, r1, ArcMath.Sweep(move), Math.Atan2(move.Start.Y - move.Center.Y, move.Start.X - move.Center.X));
        return arc;
    }

    private IReadOnlyList<Vec3> PointsOf(Move move)
    {
        if (!move.IsArc)
            return [move.Start, move.End];
        if (!_chords.TryGetValue(move.Index, out var points))
            _chords[move.Index] = points = ArcMath.Tessellate(move, 0.002);
        return points;
    }

    /// <summary>The lowest that an upright tool comes over a point on a move; infinite where it does not reach.</summary>
    /// <param name="enough">As low as this will do: it need not be the lowest then.</param>
    private double SurfaceOver(Move move, double x, double y, double hair = Hair, double enough = double.NegativeInfinity)
    {
        var tool = Wide(move, hair);
        if (!move.IsArc)
            return Over(move.Start, move.End, tool, x, y);
        if (move.IsLevel)
        {
            var (r0, r1, sweep, start) = ArcOf(move);
            double px = x - move.Center.X, py = y - move.Center.Y, out_ = Math.Sqrt(px * px + py * py);
            // Farther from the circle than the tool is wide.
            if (out_ > Math.Max(r0, r1) + tool.Radius || out_ < Math.Min(r0, r1) - tool.Radius - 0.005)
                return double.PositiveInfinity;
            if (Math.Abs(move.End.Z - move.Start.Z) < 1e-9 && Math.Abs(r0 - r1) < 0.002)
            {
                if (Math.Abs(out_ - r0) > tool.Radius)
                    return double.PositiveInfinity;
                double turned = Math.Atan2(py, px) - start;
                turned = (sweep < 0 ? -turned : turned) % (2 * Math.PI);
                if (turned < 0)
                    turned += 2 * Math.PI;
                double away = turned <= Math.Abs(sweep) ? Math.Abs(out_ - r0) : Math.Min(Distance(move.Start), Distance(move.End));
                return away <= tool.Radius ? move.Start.Z + tool.HeightAt(away) : double.PositiveInfinity;
            }
        }
        double lowest = double.PositiveInfinity;
        var points = PointsOf(move);
        // From its lower end on.
        bool down = move.End.Z < move.Start.Z;
        for (int k = 1; k < points.Count && lowest > enough; k++)
        {
            int at = down ? points.Count - k : k;
            lowest = Math.Min(lowest, Over(points[at - 1], points[at], tool, x, y));
        }
        return lowest;

        double Distance(Vec3 p) => Math.Sqrt((x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y));
    }

    private static double Over(Vec3 a, Vec3 b, in ToolProfile tool, double x, double y)
    {
        double ux = b.X - a.X, uy = b.Y - a.Y, px = x - a.X, py = y - a.Y, length2 = ux * ux + uy * uy;
        double t = length2 > 0 ? Math.Clamp((px * ux + py * uy) / length2, 0, 1) : 0, ex = px - t * ux, ey = py - t * uy, away2 = ex * ex + ey * ey;
        if (away2 > tool.Radius * tool.Radius)
            return double.PositiveInfinity;
        double length = Math.Sqrt(length2);
        if (length < 1e-9 || Math.Abs(b.Z - a.Z) < 1e-9)
            return Math.Min(a.Z, b.Z) + tool.HeightAt(Math.Sqrt(away2));
        double beside = (px * uy - py * ux) / length;
        return a.Z + tool.LowestAt((px * ux + py * uy) / length, beside * beside, length, (b.Z - a.Z) / length);
    }
}
