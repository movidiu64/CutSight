using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>
/// The programs before, cut again on a part that has been turned by quarters since. Their tools come from below or from the side now, and swept
/// one by one over the columns of this grid they would take minutes: most of what they pass through is gone already. So the moves of each side
/// are cut first in a grid of their own that looks along them, where it is quick. That tells which moves have made a face of the part, and how
/// far up; only those are swept here, and only there. What is over them is taken out as a whole. The result is the same.
/// </summary>
public sealed partial class Heightmap
{
    /// <summary>What is taken out as a whole ends this much over the faces, mm.</summary>
    private const double OverFaces = 0.01;

    /// <summary>A straight piece of a move, with its tool.</summary>
    private readonly record struct Straight(Vec3 A, Vec3 B, int Tool);

    /// <summary>A piece of a move that has made a face, and the height along the tool up to which it has to be cut.</summary>
    private readonly record struct Shaping(int Piece, double Tip, double Up);

    /// <summary>A side that tools come from: the axis of this grid they stand along, and which way.</summary>
    private readonly record struct Side(int Axis, bool Down)
    {
        /// <summary>A place in the grid that looks along the tools: they come from its top. It may be a mirror, for a tool that is the same there.</summary>
        public Vec3 Of(Vec3 p) => Axis switch
        {
            0 => new(p.Y, p.Z, Down ? -p.X : p.X),
            1 => new(p.X, p.Z, Down ? -p.Y : p.Y),
            _ => new(p.X, p.Y, Down ? -p.Z : p.Z),
        };
    }

    /// <summary>The side that a move is cut from, or null when it leans or its tool also cuts under material.</summary>
    private static Side? SideOf(Move move, ToolDefinition tool)
    {
        if (tool.Shape is ToolShape.Wire or ToolShape.Turning || tool.Form is not null)
            return null;
        var z = move.Frame?.Z ?? new Vec3(0, 0, 1);
        const double most = 1 - 1e-12;
        return Math.Abs(z.X) > most ? new(0, z.X < 0) : Math.Abs(z.Y) > most ? new(1, z.Y < 0) : Math.Abs(z.Z) > most ? new(2, z.Z < 0) : null;
    }

    private void CutEarlier(CutPart part)
    {
        LayRaw(part.Raw);
        OnlyCuts = true;
        var sides = new Dictionary<Side, List<Straight>>();
        var tools = new List<ToolDefinition>();
        var numbers = new Dictionary<int, int>();
        var others = new List<Move>();
        foreach (var move in part.Cuts.Moves)
        {
            var tool = part.Cuts.ToolFor(move);
            if (SideOf(move, tool) is not { } side)
            {
                others.Add(move);
                continue;
            }
            if (!part.Cuts.Tools.ContainsKey(move.Tool) || !numbers.TryGetValue(move.Tool, out int number))
            {
                number = numbers[move.Tool] = tools.Count;
                tools.Add(tool.AtLeast(0.71 * Cell));
            }
            if (!sides.TryGetValue(side, out var pieces))
                sides[side] = pieces = [];
            var a = side.Of(move.Start);
            int chords = move.IsArc ? Math.Max(1, ArcMath.SegmentCount(move, 0.002)) : 1;
            for (int k = 1; k <= chords; k++)
            {
                var b = side.Of(k == chords ? move.End : ArcMath.PointAt(move, (double)k / chords));
                pieces.Add(new(a, b, number));
                a = b;
            }
        }
        // First from the top: nothing hangs over yet.
        foreach (var (side, pieces) in sides.OrderBy(s => (s.Key.Axis != 2, s.Key.Down)))
        {
            if (side is (2, false))
                CutStraights(pieces, tools);
            else if (side.Axis == 2)
                CutFromBelow(side, pieces, tools);
            else
                CutFromBeside(side, pieces, tools);
        }
        foreach (var move in others)
            Cut(move, part.Cuts.ToolFor(move), 0);
        OnlyCuts = false;
        Array.Clear(_cutBy);
        _openedBy = null;
    }

    private void CutStraights(List<Straight> pieces, List<ToolDefinition> tools)
    {
        var profiles = tools.ConvertAll(t => new ToolProfile(t));
        foreach (var piece in pieces)
            CutStraight(piece.A, piece.B, null, tools[piece.Tool], profiles[piece.Tool], 0, 0, 1);
    }

    /// <summary>An empty block with cells of a given size, for the moves of one side.</summary>
    private Heightmap(StockBox stock, double cell)
    {
        (Stock, Cell, OnlyCuts) = (stock, cell, true);
        (Nx, Ny) = Columns(stock, cell);
        _height = new float[Nx * Ny];
        _cutBy = new byte[Nx * Ny];
        Array.Fill(_height, (float)stock.Max.Z);
        MarkAllDirty();
    }

    /// <summary>The grid that looks along the tools of a side, with their moves cut.</summary>
    private Heightmap Along(Side side, List<Straight> pieces, List<ToolDefinition> tools)
    {
        var box = Bounds3.Empty.Include(side.Of(Stock.Min)).Include(side.Of(Stock.Max));
        var map = new Heightmap(new StockBox(box.Min, box.Max), Cell);
        map.CutStraights(pieces, tools);
        return map;
    }

    /// <summary>The columns of that grid are those of this one: each loses what is under the height left there.</summary>
    private void CutFromBelow(Side side, List<Straight> pieces, List<ToolDefinition> tools)
    {
        var map = Along(side, pieces, tools);
        _layers ??= new LayerGrid(Nx, Ny);
        Parallel.For(0, Ny, j =>
        {
            for (int c = j * Nx; c < (j + 1) * Nx; c++)
            {
                if (map._height[c] < map.Top)
                    RemoveLayers(c, float.NegativeInfinity, -map._height[c], 0, out _, out _);
            }
        });
    }

    private void CutFromBeside(Side side, List<Straight> pieces, List<ToolDefinition> tools)
    {
        var map = Along(side, pieces, tools);
        var over = map.HighestBeside();
        _layers ??= new LayerGrid(Nx, Ny);
        TakeOutOver(side, map, over);

        // In both grids the cells lie one behind the other along the axis that stands square to the tools and to the columns.
        var shaping = map.ShapingPieces(pieces, tools, over);
        var profiles = tools.ConvertAll(t => new ToolProfile(t));
        var axis = side.Axis == 0 ? new Vec3(side.Down ? -1 : 1, 0, 0) : new Vec3(0, side.Down ? -1 : 1, 0);
        // The other two only have to be square to it: the tools are round. A mirror is no frame, but a piece may be given either way.
        var frame = new PlaneFrame(new Vec3(axis.Y, -axis.X, 0) * -1, new Vec3(0, 0, 1), axis);
        const int band = 16;
        Parallel.For(0, (Ny + band - 1) / band, b =>
        {
            int first = b * band, last = Math.Min(Ny, first + band) - 1;
            foreach (var shape in shaping)
            {
                var piece = pieces[shape.Piece];
                double r = profiles[piece.Tool].Radius;
                // Along the tool, and beside it.
                double tip = side.Down ? -shape.Up : shape.Tip, up = side.Down ? -shape.Tip : shape.Up;
                double left = Math.Min(piece.A.X, piece.B.X) - r, right = Math.Max(piece.A.X, piece.B.X) + r;
                var (x0, x1, y0, y1) = side.Axis == 0 ? (tip, up, left, right) : (left, right, tip, up);
                int j0 = Math.Max(first, (int)Math.Floor((y0 - Stock.Min.Y) / Cell)), j1 = Math.Min(last, (int)Math.Floor((y1 - Stock.Min.Y) / Cell));
                int i0 = Math.Max(0, (int)Math.Floor((x0 - Stock.Min.X) / Cell)), i1 = Math.Min(Nx - 1, (int)Math.Floor((x1 - Stock.Min.X) / Cell));
                if (j0 > j1 || i0 > i1)
                    continue;
                var sweep = TiltedSweep.Cutter(Here(piece.A), Here(piece.B), frame, profiles[piece.Tool]);
                for (int j = j0; j <= j1; j++)
                {
                    double y = CellY(j);
                    for (int i = i0; i <= i1; i++)
                    {
                        int c = j * Nx + i;
                        if (_height[c] > (float)Bottom && sweep.Reach(CellX(i), y, Bottom, _height[c], out double low, out double high, Top))
                            RemoveLayers(c, (float)low, (float)high, 0, out _, out _);
                    }
                }
            }
        });

        Vec3 Here(Vec3 p) => side.Axis == 0 ? new(side.Down ? -p.Z : p.Z, p.X, p.Y) : new(p.X, side.Down ? -p.Z : p.Z, p.Y);
    }

    /// <summary>
    /// The highest of each cell and of the two beside it along a column of the turned grid: between the middles of the cells no face that was cut
    /// is higher. (A fin that stands there, thinner than a cell, is in no grid that looks this way.) At the ends anything may stand.
    /// </summary>
    private float[] HighestBeside()
    {
        var all = new float[_height.Length];
        Array.Fill(all, (float)Top);
        Parallel.For(1, Math.Max(1, Ny - 1), j =>
        {
            for (int c = j * Nx; c < (j + 1) * Nx; c++)
                all[c] = Math.Max(_height[c], Math.Max(_height[c - Nx], _height[c + Nx]));
        });
        return all;
    }

    /// <summary>Takes out all that is over the faces seen from a side, but for the last hair and what is within a cell of a wall.</summary>
    private void TakeOutOver(Side side, Heightmap map, float[] over)
    {
        int width = map.Nx, height = map.Ny;
        // Turned, so that the cells along a column of this grid lie together.
        var levels = new float[over.Length];
        var least = new float[width];
        Parallel.For(0, width, u =>
        {
            float low = float.MaxValue;
            for (int v = 0; v < height; v++)
                low = Math.Min(low, levels[u * height + v] = over[v * width + u] + (float)OverFaces);
            least[u] = low;
        });
        Parallel.For(0, Ny, j =>
        {
            for (int i = 0; i < Nx; i++)
            {
                var (u, along) = side.Axis == 0 ? (j, CellX(i)) : (i, CellY(j));
                float w = (float)(side.Down ? -along : along);
                if (w <= least[u])
                    continue;
                var line = levels.AsSpan(u * height, height);
                for (int v = 0; v < height; v++)
                {
                    if (w <= line[v])
                        continue;
                    int from = v;
                    while (v < height && w > line[v])
                        v++;
                    RemoveLayers(j * Nx + i, from == 0 ? float.NegativeInfinity : (float)(Bottom + from * Cell), v == height ? float.PositiveInfinity : (float)(Bottom + v * Cell), 0, out _, out _);
                }
            }
        });
    }

    /// <summary>
    /// The pieces that have made a face of what is left, or may have between the middles of the cells: a piece that nowhere comes down to the
    /// highest of the faces round a cell has only passed through what others took deeper.
    /// </summary>
    private List<Shaping> ShapingPieces(List<Straight> pieces, List<ToolDefinition> tools, float[] over)
    {
        var profiles = tools.ConvertAll(t => new ToolProfile(t));
        var found = new double[pieces.Count];
        double beside = 0.5 * Cell; // the columns of the turned grid go through the middles of the cells: only along them there is more to see
        Parallel.For(0, pieces.Count, n =>
        {
            var (a, b, number) = pieces[n];
            var tool = profiles[number];
            double tip = Math.Min(a.Z, b.Z), most = double.NegativeInfinity;
            if (tip < Top)
            {
                double r = tool.Radius, reach = r + beside, x = b.X - a.X, y = b.Y - a.Y, length = Math.Sqrt(x * x + y * y);
                double ux = length > 1e-9 ? x / length : 1, uy = length > 1e-9 ? y / length : 0, slope = length > 1e-9 ? (b.Z - a.Z) / length : 0;
                var (i0, j0, i1, j1) = CellsIn((Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)), reach);
                for (int j = j0; j <= j1; j++)
                {
                    double py = CellY(j) - a.Y;
                    for (int i = i0; i <= i1; i++)
                    {
                        float faces = over[j * Nx + i];
                        if (faces <= tip || faces <= most)
                            continue;
                        double px = CellX(i) - a.X, past = px * ux + py * uy, aside = py * ux - px * uy, t = length > 1e-9 ? Math.Clamp(past, 0, length) : 0;
                        double away = Math.Sqrt((past - t) * (past - t) + aside * aside);
                        if (away > reach)
                            continue;
                        // The lowest that it can come within half a cell of here.
                        double low = tool.HeightAt(Math.Clamp(away - beside, 0, r)) + (length > 1e-9 ? Math.Min(a.Z, b.Z) : tip);
                        if (slope != 0)
                        {
                            double near = Math.Max(0, Math.Abs(aside) - beside);
                            low = a.Z + tool.LowestAt(Math.Clamp(past, -Math.Sqrt(r * r - near * near), length + Math.Sqrt(r * r - near * near)), near * near, length, slope) - Math.Abs(slope) * beside;
                            low = Math.Min(low, Math.Min(End(past, a.Z), End(past - length, b.Z)));
                        }
                        if (low <= faces)
                            most = faces;

                        double End(double along, double z)
                        {
                            double d = Math.Sqrt(along * along + aside * aside);
                            return d > reach ? double.PositiveInfinity : z + tool.HeightAt(Math.Clamp(d - beside, 0, r));
                        }
                    }
                }
            }
            found[n] = most;
        });
        var shaping = new List<Shaping>();
        for (int n = 0; n < found.Length; n++)
        {
            if (found[n] > double.NegativeInfinity)
                shaping.Add(new(n, Math.Min(pieces[n].A.Z, pieces[n].B.Z), found[n] + 2 * OverFaces));
        }
        return shaping;
    }
}
