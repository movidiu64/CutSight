using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Languages;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>The raw material a part was made of, as it stands in a clamping: a block, a round bar along one of the axes, or a model.</summary>
/// <param name="Axis">Along which axis a round bar lies: 0, 1 or 2 for X, Y or Z; -1 when it is not round.</param>
/// <param name="Bore">The hole along its axis, mm.</param>
internal sealed record RawPart(Vec3 Min, Vec3 Max, int Axis = -1, double Bore = 0, StlMesh? Mesh = null)
{
    public static RawPart Of(StockBox stock) => stock.Shape switch
    {
        StockShape.Cylinder => new(stock.Min, stock.Max, 2),
        StockShape.Bar => new(stock.Min, stock.Max, 0, stock.Bore),
        StockShape.Mesh => new(stock.Min, stock.Max, Mesh: stock.Mesh),
        _ => new(stock.Min, stock.Max),
    };

    public RawPart Turned(Affine3 to)
    {
        var box = Bounds3.Empty.Include(to.Apply(Min)).Include(to.Apply(Max));
        var along = to.ApplyLinear(new Vec3(Axis == 0 ? 1 : 0, Axis == 1 ? 1 : 0, Axis == 2 ? 1 : 0));
        return new(box.Min, box.Max, Axis < 0 ? -1 : Math.Abs(along.X) > 0.5 ? 0 : Math.Abs(along.Y) > 0.5 ? 1 : 2, Bore,
            Mesh?.Moved(to));
    }

    /// <summary>Whether a point is in it, and more than a hair inside its faces. Not for a model: only a grid tells that.</summary>
    public bool Has(Vec3 p, double hair)
    {
        if (p.X < Min.X + hair || p.X > Max.X - hair || p.Y < Min.Y + hair || p.Y > Max.Y - hair || p.Z < Min.Z || p.Z > Max.Z)
            return false;
        if (Axis < 0)
            return true;
        var d = p - (Min + Max) * 0.5;
        double away2 = Axis switch { 0 => d.Y * d.Y + d.Z * d.Z, 1 => d.X * d.X + d.Z * d.Z, _ => d.X * d.X + d.Y * d.Y };
        double outside = Radius - hair, inside = Bore > 0 ? Bore / 2 + hair : 0;
        return away2 < outside * outside && away2 >= inside * inside;
    }

    public double Radius => (Axis == 0 ? Max.Y - Min.Y : Max.X - Min.X) / 2;
}

/// <summary>
/// A part that earlier programs have cut, as it stands in this clamping: the raw material and the moves that cut it, both turned with the
/// part. They are cut again in the grid of this clamping instead of turning the finished grid, so its walls are as exact as if they were cut here.
/// </summary>
public sealed class CutPart : IEquatable<CutPart>
{
    /// <summary>Cells along the longer side when only the size of what is left is looked for: a face is found as high as it is, whatever the cells.</summary>
    private const int LeastCells = 400, MostCells = 800;

    /// <summary>What is thinner is not taken for a part of it, mm.</summary>
    private const double Thinnest = 0.005;

    private readonly List<(Vec3 Min, Vec3 Max, int Cells, StockState State)> _kept = [];

    private CutPart(RawPart raw, Toolpath cuts) => (Raw, Cuts) = (raw, cuts);

    internal RawPart Raw { get; }

    /// <summary>What the earlier programs cut, one after the other, in the coordinates of this one. The tools have numbers of their own.</summary>
    internal Toolpath Cuts { get; }

    /// <summary>How it was put here, for the comment.</summary>
    public PartPlace? Place { get; private init; }

    /// <summary>What a program leaves of its stock, still in its own coordinates.</summary>
    internal static CutPart After(Toolpath path, StockBox stock)
    {
        var before = stock.Part;
        var moves = new List<Move>(before?.Cuts.Moves ?? []);
        var tools = new Dictionary<int, ToolDefinition>(before?.Cuts.Tools ?? new Dictionary<int, ToolDefinition>());
        var numbers = new Dictionary<ToolDefinition, int>();
        foreach (var move in path.Moves)
        {
            if (move.NotCutting)
                continue;
            var tool = path.ToolFor(move);
            if (!numbers.TryGetValue(tool, out int number))
                tools[number = numbers[tool] = tools.Count + 1] = tool;
            // It only takes material away: at rapid or not makes no difference any more.
            moves.Add(new Move(moves.Count, move.Line, move.IsRapid ? MoveKind.Linear : move.Kind, move.Start, move.End, move.Center, move.Plane, move.Feed, number, 0,
                CutterCompensation.Off, Frame: move.Frame));
        }
        return new(before?.Raw ?? RawPart.Of(stock), new Toolpath(moves, [], path.LineCount, 0, tools: tools));
    }

    /// <summary>The same part in other coordinates: turned by quarters of a turn, and shifted.</summary>
    internal CutPart Turned(Affine3 to, PartPlace? place = null)
    {
        Vec3 x = to.ApplyLinear(new Vec3(1, 0, 0)), y = to.ApplyLinear(new Vec3(0, 1, 0)), z = to.ApplyLinear(new Vec3(0, 0, 1));
        var moves = new Move[Cuts.Moves.Count];
        PlaneFrame? last = null, lastTurned = null;
        for (int i = 0; i < moves.Length; i++)
        {
            var move = Cuts.Moves[i];
            if (i == 0 || !ReferenceEquals(move.Frame, last))
            {
                last = move.Frame;
                lastTurned = last is null ? new PlaneFrame(x, y, z) : new PlaneFrame(to.ApplyLinear(last.X), to.ApplyLinear(last.Y), to.ApplyLinear(last.Z));
                if (lastTurned is { X: { X: > 1 - 1e-12 }, Y: { Y: > 1 - 1e-12 } })
                    lastTurned = null; // it stands as any upright tool
            }
            moves[i] = move with { Start = to.Apply(move.Start), End = to.Apply(move.End), Center = move.IsArc ? to.Apply(move.Center) : move.Center, Frame = lastTurned };
        }
        return new(Raw.Turned(to), new Toolpath(moves, [], Cuts.LineCount, 0, tools: Cuts.Tools)) { Place = place };
    }

    /// <summary>
    /// The moves of each side that the part was cut from, with the part turned so that this side is up: there it is told at once whether a tool
    /// has been at a point, and from its side that would be a search. Those that lean stay as they are.
    /// </summary>
    internal IReadOnlyList<(Affine3 To, CutHistory Cuts)> BySide(int cells)
    {
        var sides = new List<(Affine3, CutHistory)>();
        foreach (var group in Cuts.Moves.GroupBy(move => UpFrom(move.Frame?.Z ?? new Vec3(0, 0, 1))))
        {
            var to = group.Key is { } up ? new PartPlace("", up).Rotation : Affine3.Identity;
            var box = Bounds3.Empty.Include(to.Apply(Raw.Min)).Include(to.Apply(Raw.Max));
            var part = new CutPart(Raw, new Toolpath([.. group], [], Cuts.LineCount, 0, tools: Cuts.Tools)).Turned(to);
            sides.Add((to, new CutHistory(part.Cuts, new StockBox(box.Min, box.Max), cells)));
        }
        return sides;

        static PartFace? UpFrom(Vec3 axis)
        {
            const double most = 1 - 1e-12;
            return axis.X > most ? PartFace.Right : axis.X < -most ? PartFace.Left : axis.Y > most ? PartFace.Back : axis.Y < -most ? PartFace.Front
                : axis.Z > most ? PartFace.Top : axis.Z < -most ? PartFace.Bottom : null;
        }
    }

    /// <summary>
    /// The box round what is left, and in how many pieces it is; null when nothing is. In a grid the height of a face is exact, but where a wall
    /// stands is only known to a cell: so it is cut up to three times, with each of its axes up once.
    /// </summary>
    /// <param name="within">What is known already to have all of it.</param>
    internal (Bounds3 Box, int Pieces)? Left(Bounds3 within)
    {
        (double Low, double High)?[] ends = [null, null, null];
        PartPlace[] ways = [new("", PartFace.Right), new("", PartFace.Back), new("")];
        // From above first. Mostly some of the raw sides still stands, below what was cut: then they need no look of their own.
        var above = Seen(2);
        int pieces = above.CountPieces();
        if (Raw.Mesh is null && Raw.Axis < 0)
        {
            var sides = BySide(LeastCells);
            for (int axis = 0; axis < 2; axis++)
            {
                if (StandsAtBothEnds(above, axis, sides))
                    ends[axis] = axis == 0 ? (Raw.Min.X, Raw.Max.X) : (Raw.Min.Y, Raw.Max.Y);
            }
        }
        Parallel.For(0, 2, axis =>
        {
            if (ends[axis] is null)
                Seen(axis);
        });
        if (ends is not [{ } x, { } y, { } z])
            return null;
        return (new(new(Near(x.Low, within.Min.X), Near(y.Low, within.Min.Y), Near(z.Low, within.Min.Z)),
            new(Near(x.High, within.Max.X), Near(y.High, within.Max.Y), Near(z.High, within.Max.Z))), pieces);

        Heightmap Seen(int axis)
        {
            var turn = ways[axis].Rotation;
            var box = Bounds3.Empty.Include(turn.Apply(within.Min)).Include(turn.Apply(within.Max));
            var part = Turned(turn);
            var stock = new StockBox(box.Min, box.Max, StockShape.Part) { Part = part };
            var map = new Heightmap(stock, Math.Clamp(StockGrid.Automatic(part.Cuts, stock) / 2, LeastCells, MostCells));
            ends[axis] = map.Reach(Thinnest);
            return map;
        }

        // The grid counts in single precision.
        static double Near(double found, double face) => Math.Abs(found - face) < 2e-3 ? face : Math.Round(found, 4);
    }

    /// <summary>Whether something of the raw block stands at its left and its right side (axis 0), or at the front and the back (1).</summary>
    private bool StandsAtBothEnds(Heightmap above, int axis, IReadOnlyList<(Affine3 To, CutHistory Cuts)> sides)
    {
        const double hair = 0.001;
        int across = axis == 0 ? above.Ny : above.Nx, last = (axis == 0 ? above.Nx : above.Ny) - 1, step = Math.Max(1, across / 100);
        return Stands(0, axis == 0 ? Raw.Min.X + 1.5 * hair : Raw.Min.Y + 1.5 * hair) && Stands(last, axis == 0 ? Raw.Max.X - 1.5 * hair : Raw.Max.Y - 1.5 * hair);

        bool Stands(int end, double at)
        {
            for (int k = step / 2; k < across; k += step)
            {
                var (i, j) = axis == 0 ? (end, k) : (k, end);
                int n = above.LayersOf(i, j, out var layer, out var all);
                for (int l = 0; l < n; l++)
                {
                    if (!all.IsEmpty) layer = all[l];
                    double z = (layer.Low + layer.High) / 2;
                    var p = axis == 0 ? new Vec3(at, above.CellY(j), z) : new Vec3(above.CellX(i), at, z);
                    if (Raw.Has(p, hair) && sides.All(s => !s.Cuts.IsGone(s.To.Apply(p))))
                        return true;
                }
            }
            return false;
        }
    }

    /// <summary>The state of a grid of this part, cut once and kept.</summary>
    internal StockState StateFor(StockBox stock, int cells, Func<StockState> cut)
    {
        lock (_kept)
        {
            int at = _kept.FindIndex(k => k.Min == stock.Min && k.Max == stock.Max && k.Cells == cells);
            var kept = at >= 0 ? _kept[at] : (stock.Min, stock.Max, cells, cut());
            if (at >= 0)
                _kept.RemoveAt(at);
            else if (_kept.Count > 1)
                _kept.RemoveAt(0); // the quality in use, and the one that was tried before it
            _kept.Add(kept);
            return kept.Item4;
        }
    }

    public bool Equals(CutPart? other) => ReferenceEquals(this, other)
        || (other is not null && Place == other.Place && Raw == other.Raw && Cuts.Moves.Count == other.Cuts.Moves.Count && Cuts.Moves.SequenceEqual(other.Cuts.Moves)
            && Cuts.Tools.Count == other.Cuts.Tools.Count && Cuts.Tools.All(t => other.Cuts.Tools.TryGetValue(t.Key, out var tool) && tool == t.Value));

    public override bool Equals(object? obj) => Equals(obj as CutPart);

    public override int GetHashCode() => HashCode.Combine(Raw.Min, Raw.Max, Cuts.Moves.Count);
}

/// <summary>A program that has cut the part before, as it was read: what it leaves is where the next one starts.</summary>
public sealed class EarlierProgram
{
    private readonly Dictionary<PartPlace, StockBox> _placed = [];
    private (Bounds3 Box, int Pieces)? _left;
    private bool _looked;

    /// <param name="name">The name of its file.</param>
    /// <param name="path">What it does.</param>
    /// <param name="stock">What it starts from.</param>
    /// <param name="estimated">That stock is only estimated round its cuts.</param>
    /// <param name="held">What holds the part there; null for what the program says itself.</param>
    public EarlierProgram(string name, Toolpath path, StockBox? stock, bool estimated, PartHold? held = null) =>
        (Name, Path, Stock, IsEstimated, Held) = (name, path, stock, estimated || path.Settings?.Before?.IsEstimated == true, held ?? PartHold.Own(path));

    /// <summary>It was found, but not read.</summary>
    public EarlierProgram(string name, LocalText problem) : this(name, Toolpath.Empty, null, false) => _problem = problem;

    private readonly LocalText? _problem;

    public string Name { get; }

    public Toolpath Path { get; }

    public StockBox? Stock { get; }

    /// <summary>What holds the part there.</summary>
    internal PartHold Held { get; }

    /// <summary>Its stock is a guess, or that of a program before it: so what it leaves is one too.</summary>
    public bool IsEstimated { get; }

    /// <summary>Why nothing can start from it; null when all is well.</summary>
    public LocalText? Problem
    {
        get
        {
            if (_problem is not null)
                return _problem;
            if (Path.IsTurning || Path.IsWireEdm)
                return Path.IsTurning ? (LocalText)$"{Name} is a lathe program, and only the part of a milling program can be taken over so far" : $"{Name} is a wire EDM program, and only the part of a milling program can be taken over so far";
            if (Path.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } error)
                return $"{Name} has an error in line {error.Line + 1}: {error.Text}";
            if (Stock is null)
                return $"{Name} has no stock and cuts nothing that one could be estimated from";
            return Left is null ? (LocalText)$"{Name} leaves nothing of its stock" : null;
        }
    }

    /// <summary>The box round what it leaves, in its own coordinates.</summary>
    public Bounds3? Box => Left?.Box;

    /// <summary>In how many pieces that is.</summary>
    public int Pieces => Left?.Pieces ?? 0;

    /// <summary>What may be wrong with the part that it leaves.</summary>
    public IEnumerable<LocalText> Doubts
    {
        get
        {
            if (IsEstimated)
                yield return $"the stock of {Name} is only estimated round its cuts, so the part that comes from it may have another size. Give that program its own stock.";
            if (UnknownTool is { } tool)
                yield return $"{Name} cuts with T{tool} and its size is not known, so what it leaves may be wrong.";
            if (Pieces > 1)
                yield return $"{Name} leaves {Pieces} pieces that do not hold together. All of them are taken over, and the zero is counted from the box round all of them.";
        }
    }

    /// <summary>The first tool that cuts without its size being known; null when all are.</summary>
    private int? UnknownTool => Path.Moves.FirstOrDefault(m => !m.IsRapid && !m.NotCutting && m.CompensationRadius <= 0 && !Path.Tools.ContainsKey(m.Tool))?.Tool;

    private readonly Lock _checking = new();
    private EarlierContacts? _contacts;

    /// <summary>What it runs into by itself: cut once more for that, in its own grid, and kept. Only for one without a <see cref="Problem"/>.</summary>
    internal EarlierContacts Contacts(CancellationToken cancel)
    {
        lock (_checking)
            return _contacts ??= EarlierCheck.Of(this, cancel);
    }

    /// <summary>Read again, it does the same and is held in the same way: what was worked out for this one holds for the other too.</summary>
    internal bool LeavesTheSame(EarlierProgram other) =>
        Name == other.Name && _problem is null && other._problem is null && IsEstimated == other.IsEstimated && Stock == other.Stock && Path.Dialect == other.Path.Dialect
        && Path.Moves.Count == other.Path.Moves.Count && Path.Moves.SequenceEqual(other.Path.Moves) && Path.Diagnostics.Where(IsError).SequenceEqual(other.Path.Diagnostics.Where(IsError))
        && Path.Tools.Count == other.Path.Tools.Count && Path.Tools.All(t => other.Path.Tools.TryGetValue(t.Key, out var tool) && tool == t.Value)
        && Path.Rapids == other.Path.Rapids && Path.RapidSpeeds == other.Path.RapidSpeeds && Path.TableDisc == other.Path.TableDisc && Held.IsSame(other.Held)
        && ReferenceEquals(Path.Settings?.Before, other.Path.Settings?.Before);

    private static bool IsError(Diagnostic d) => d.Severity == DiagnosticSeverity.Error;

    private (Bounds3 Box, int Pieces)? Left
    {
        get
        {
            lock (_placed)
            {
                if (!_looked && Stock is not null)
                    _left = CutPart.After(Path, Stock).Left(new(Stock.Min, Stock.Max));
                _looked = true;
                return _left;
            }
        }
    }

    /// <summary>What it leaves as the stock of the next program; null when there is a <see cref="Problem"/>. The same place gives the same stock.</summary>
    public StockBox? Placed(PartPlace place)
    {
        if (Problem is not null || Box is not { } left)
            return null;
        lock (_placed)
        {
            if (_placed.TryGetValue(place, out var known))
                return known;
            var to = place.From(left);
            var box = Bounds3.Empty.Include(to.Apply(left.Min)).Include(to.Apply(left.Max));
            if (_placed.Count > 40)
                _placed.Clear(); // tried out on the page of the setup
            return _placed[place] = new StockBox(box.Min, box.Max, StockShape.Part) { Part = CutPart.After(Path, Stock!).Turned(to, place) };
        }
    }
}
