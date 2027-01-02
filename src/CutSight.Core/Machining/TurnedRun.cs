using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>A feed move that goes down into the part steeper than the back edge of the insert allows.</summary>
/// <param name="Way">Degrees that the path goes down at, from the direction the tool cuts in.</param>
/// <param name="Allowed">Degrees that the insert can go down at.</param>
public readonly record struct TurningRub(int MoveIndex, int Line, int Tool, double Way, double Allowed);

/// <summary>The cutting of a turned part along a program: to any point of its run, or the whole of it with what went wrong.</summary>
public sealed class TurnedSimulation
{
    private const int Checkpoints = 64;

    private readonly Toolpath _toolpath;
    private readonly double[] _turns; // of the spindle before each threading move, since its mark at the start of the thread
    private readonly SortedList<int, TurnedStock> _saved = [];
    private readonly int _every;
    private readonly double _chord;
    private int _done;
    private double _partial;

    /// <param name="chord">How far the chords that an arc is cut in may be from it, mm.</param>
    public TurnedSimulation(Toolpath toolpath, StockBox bar, double chord = 0.005)
    {
        (_toolpath, _chord) = (toolpath, chord);
        Current = new TurnedStock(bar);
        _saved[0] = Current.Clone();
        _every = Math.Max(1, toolpath.Moves.Count / Checkpoints);
        _turns = new double[toolpath.Moves.Count];
        for (int i = 1; i < _turns.Length; i++)
        {
            var (before, move) = (toolpath.Moves[i - 1], toolpath.Moves[i]);
            if (move.Turning is not { IsThread: true } thread)
                continue;
            // Threading blocks one after the other are one thread, also when the lead is another one.
            _turns[i] = before.Turning is { IsThread: true } && Vec3.Distance(before.End, move.Start) < 1e-6 ? _turns[i - 1] + Turns(before) : thread.StartAngle / 360;
        }
    }

    public TurnedStock Current { get; }

    private (int Move, TurnedStock Bar)? _rest;

    /// <summary>What stays in the main spindle once the part is cut off; null before that.</summary>
    public TurnedStock? Rest => _rest is var (move, bar) && (_done > move || (_done == move && _partial > 0)) ? bar : null;

    private static double Turns(Move move) => move.Turning!.TurnsOver(Lathe.LongerWay(move.Start, move.End));

    /// <summary>Cuts everything up to a move and a fraction of it.</summary>
    public void AdvanceTo(int moveIndex, double fraction)
    {
        int count = _toolpath.Moves.Count;
        if (count == 0)
            return;
        if (moveIndex >= count)
            (moveIndex, fraction) = (count, 0);
        else if (fraction >= 1)
            (moveIndex, fraction) = (moveIndex + 1, 0);
        var (at, saved) = _saved.Last(s => s.Key <= moveIndex);
        if (moveIndex < _done || (moveIndex == _done && fraction < _partial) || at > _done)
        {
            Current.CopyFrom(saved);
            (_done, _partial) = (at, 0);
        }
        while (_done < moveIndex)
        {
            Separate(_done, _partial);
            CutMove(_done, _partial, 1);
            _done++;
            _partial = 0;
            if (_done % _every == 0 && !_saved.ContainsKey(_done))
                _saved[_done] = Current.Clone();
        }
        if (fraction > _partial)
        {
            Separate(_done, _partial);
            CutMove(_done, _partial, fraction);
            _partial = fraction;
        }
    }

    /// <summary>Where a part that was cut off is gone before the next tool comes: the first move of that tool, and the Z where it was cut.</summary>
    public IReadOnlyDictionary<int, double> Gone => _gone;

    private readonly Dictionary<int, double> _gone = [];

    /// <summary>
    /// The second spindle goes away with the part that was cut off: what is left of the cut is a piece of its own. Without one the part falls
    /// down, and is gone for the next tool.
    /// </summary>
    private void Separate(int move, double fraction)
    {
        if (fraction == 0 && _toolpath.Stages.Count == 0 && move > 0 && _toolpath.Moves[move].Tool != _toolpath.Moves[move - 1].Tool && Current.FreePart() is double free)
        {
            Current.DropRightOf(free);
            _gone[move] = free;
        }
        if (fraction != 0 || _toolpath.Stages.Count == 0 || _toolpath.Stages.LastOrDefault(s => s.FromMove == move) is not { CutAt: double at })
            return;
        if (_rest is null)
        {
            _rest = (move, Current.Clone());
            _rest.Value.Bar.DropRightOf(at);
        }
        Current.DropLeftOf(at);
    }

    /// <summary>A drill that feeds beside the axis although nothing drives it: what it cuts is not round, and is not shown.</summary>
    internal static bool IsBesideAxis(Move move, ToolDefinition tool) =>
        move.Driven is null && tool.Turning is null && !move.IsRapid && (Math.Abs(move.Start.X) > 1e-3 || Math.Abs(move.End.X) > 1e-3);

    private TurnedCut CutMove(int index, double from, double to)
    {
        var move = _toolpath.Moves[index];
        var tool = _toolpath.ToolFor(move);
        if (move.NotCutting || IsBesideAxis(move, tool))
            return default;
        if (move.Driven is not null)
        {
            if (tool.Turning is null)
                Current.Mill(move, tool, from, to, index);
            return default;
        }
        double radial = 0, axial = 0;
        foreach (var part in TurnedStock.CuttersOf(tool).SelectMany(shape => move.Turning is { IsThread: true } ? Stamps(index, shape, from, to) : Chords(move, shape, from, to)))
        {
            var cut = Current.Cut(part, index, tool.Turning is null);
            (radial, axial) = (Math.Max(radial, cut.Radial), axial + cut.Axial);
        }
        return new TurnedCut(radial, axial);
    }

    /// <summary>Where a thread's insert stands when the part has turned round to the drawn plane again.</summary>
    private IEnumerable<IReadOnlyList<TurnPoint>> Stamps(int index, IReadOnlyList<TurnPoint> shape, double from, double to)
    {
        var move = _toolpath.Moves[index];
        double way = Lathe.LongerWay(move.Start, move.End), before = _turns[index];
        if (Turns(move) <= 0)
            yield break;
        double first = move.Turning!.TurnsOver(from * way), last = move.Turning.TurnsOver(to * way);
        for (int k = (int)Math.Ceiling(before + first - 1e-9); k <= before + last + 1e-9; k++)
        {
            var at = move.Start + (move.End - move.Start) * Math.Clamp(move.Turning.WayAfter(k - before) / way, 0, 1);
            yield return TurnedStock.Sweep(shape, at, at);
        }
    }

    /// <summary>
    /// The sweeps to cut a part of a move with. An arc is cut in the chords of the whole move, and one that the tool gets through is cut whole:
    /// the part comes out the same in however many parts the move was cut.
    /// </summary>
    private IEnumerable<IReadOnlyList<TurnPoint>> Chords(Move move, IReadOnlyList<TurnPoint> shape, double from, double to)
    {
        int chords = move.IsArc ? Math.Max(1, ArcMath.SegmentCount(move, _chord)) : 1;
        var a = move.Start;
        for (int k = 1; k <= chords; k++)
        {
            double start = (double)(k - 1) / chords, end = (double)k / chords;
            if (start >= to)
                yield break;
            var b = ToolpathTimeline.PointAt(move, end);
            if (end > from)
                yield return end <= to ? TurnedStock.Sweep(shape, a, b) : TurnedStock.Sweep(shape, Vec3.Lerp(a, b, Math.Max(0, (from - start) * chords)), Vec3.Lerp(a, b, (to - start) * chords));
            a = b;
        }
    }

    internal static IEnumerable<IReadOnlyList<TurnPoint>> Sweeps(Move move, IReadOnlyList<TurnPoint> shape, double from, double to)
    {
        int parts = move.IsArc ? Math.Max(1, (int)Math.Ceiling((ArcMath.Tessellate(move).Count - 1) * (to - from))) : 1;
        var last = ToolpathTimeline.PointAt(move, from);
        for (int k = 1; k <= parts; k++)
        {
            var next = ToolpathTimeline.PointAt(move, from + (to - from) * k / parts);
            yield return TurnedStock.Sweep(shape, last, next);
            last = next;
        }
    }

    /// <summary>The whole program: the finished part, and what ran into the material.</summary>
    public static TurnedRun Run(Toolpath toolpath, StockBox bar, CancellationToken cancel = default)
    {
        var simulation = new TurnedSimulation(toolpath, bar);
        var stock = simulation.Current;
        var cuts = new bool[toolpath.Moves.Count];
        var collisions = new List<Collision>();
        var contacts = new List<Contact>();
        var rubs = new List<TurningRub>();
        var beside = new SortedSet<int>();
        bool nextPart = false; // the main spindle cuts it, which is not shown in the bar

        void Report(int index, Move move, CollisionKind kind, double depth, bool ifEachAxis = false, bool assumed = false)
        {
            int same = collisions.FindIndex(c => c.Line == move.Line && c.Tool == move.Tool && c.Kind == kind && c.IfEachAxis == ifEachAxis && c.Assumed == assumed);
            if (same < 0)
                collisions.Add(new Collision(index, move.Line, kind, depth, move.Tool, ifEachAxis, assumed));
            else if (depth > collisions[same].Depth)
                collisions[same] = collisions[same] with { Depth = depth };
        }

        for (int i = 0; i < cuts.Length; i++)
        {
            if ((i & 63) == 0)
                cancel.ThrowIfCancellationRequested();
            var move = toolpath.Moves[i];
            var tool = toolpath.ToolFor(move);
            if (toolpath.Stages.Count > 0)
                Apart(i, move, tool);
            else
                simulation.Separate(i, 0);
            simulation._version = stock.Version;
            if (move.Probes)
            {
                Probe(i, move, tool);
                continue;
            }
            if (move.Driven is not null)
            {
                Driven(i, move, tool);
                continue;
            }
            if (!move.NotCutting && IsBesideAxis(move, tool))
                beside.Add(move.Line);
            bool checks = !move.NotCutting && !IsBesideAxis(move, tool), turns = tool.Turning is null;
            var parts = TurnedStock.PartsOf(tool);
            var other = checks ? toolpath.OtherRapid(i) : null;
            var cutters = parts.Where(p => p.Part == ToolPart.Cutter).Select(p => p.Shape).ToList();
            if (checks && move.IsRapid)
            {
                var material = BesideThread(i) ?? stock;
                double depth = cutters.Max(shape => Contacts(material, i, move, shape, ToolPart.Cutter, turns));
                if (depth > 0)
                {
                    // How wide a threading insert is above its tooth is only assumed.
                    bool assumed = tool.Turning is { Kind: TurningToolKind.Thread } thread && !Sweeps(move, TurningOutline.Tooth(thread, toFlankEnds: false), 0, 1)
                        .Any(s => material.Probe(s, MaterialSimulation.CollisionTolerance, turns).Depth >= MaterialSimulation.CollisionTolerance);
                    Report(i, move, CollisionKind.Rapid, depth, assumed: assumed);
                    other = null; // the move is wrong anyway
                }
                else if (other is not null)
                    OtherWay(material, i, move, other, cutters, ToolPart.Cutter, turns);
            }
            if (checks && turns)
                Behind();
            simulation.AdvanceTo(i, 1);
            cuts[i] = stock.Version != simulation._version;
            simulation._version = stock.Version;
            // The insert goes ahead of its shank: against what it leaves.
            if (checks && !turns)
                Behind();
            if (checks && tool.Turning is { Insert: not null } known && TurningOutline.IsBar(known))
                InBore(known);
            if (cuts[i] && !move.IsRapid && Rub(move, tool) is { } rub)
                rubs.Add(new TurningRub(i, move.Line, move.Tool, rub.Way, rub.Allowed));

            // What of an insert is beyond the axis cuts nothing, but it has to go into the hole as well.
            void InBore(TurningTool insert)
            {
                double depth = cutters.Max(shape => Contacts(stock, i, move, shape, ToolPart.Cutter, both: true, slack: TurnedStock.AssumedTolerance));
                if (depth > 0)
                    Report(i, move, CollisionKind.Shank, depth, assumed: insert.Holder is null);
            }

            void Behind()
            {
                foreach (var (shape, part) in parts.Where(p => p.Part != ToolPart.Cutter))
                {
                    double depth = Contacts(stock, i, move, shape, part, both: true);
                    if (depth > 0)
                        Report(i, move, KindOf(part), depth);
                    else if (other is not null)
                        OtherWay(stock, i, move, other, [shape], part, both: true);
                }
                // A shank that nobody described, as it is drawn. Bars are chosen for their hole: a common one tells nothing there.
                foreach (var (shape, part) in tool.Turning is { } insert && !TurningOutline.IsBar(insert) ? TurnedStock.AssumedPartsOf(tool) : [])
                {
                    double depth = Contacts(stock, i, move, shape, part, both: true, slack: TurnedStock.AssumedTolerance);
                    if (depth > 0)
                        Report(i, move, KindOf(part), depth, assumed: true);
                }
            }
        }
        // One pass of a thread may touch only with a width that is assumed, and the next one surely: then the line is surely wrong.
        collisions.RemoveAll(c => c is { Kind: CollisionKind.Rapid, Assumed: true } && collisions.Exists(s => s.Kind == c.Kind && !s.Assumed && s.Line == c.Line && s.Tool == c.Tool));
        return new TurnedRun(toolpath, bar, stock, simulation, cuts, collisions, contacts, rubs, [.. beside]);

        // Where a thread ends the tool stands in its own groove, at any angle of the part: the stock has the groove only where the part is turned as it is drawn.
        TurnedStock? BesideThread(int index)
        {
            if (index == 0 || toolpath.Moves[index - 1] is not { Turning.IsThread: true } cut || cut.Tool != toolpath.Moves[index].Tool)
                return null;
            var tool = toolpath.ToolFor(cut);
            var beside = stock.Clone();
            foreach (var shape in tool.Turning is { Kind: TurningToolKind.Thread } thread ? [TurningOutline.Tooth(thread, toFlankEnds: true)] : TurnedStock.CuttersOf(tool))
                beside.Cut(TurnedStock.Sweep(shape, cut.End, cut.End), index - 1, tool.Turning is null);
            return beside;
        }

        // What is above the tip of a probe against the part, until the tip touches it.
        void Probe(int index, Move move, ToolDefinition tool)
        {
            simulation.AdvanceTo(index, 1);
            const double slack = MaterialSimulation.CollisionTolerance;
            var parts = TurnedStock.PartsOf(tool);
            int count = ProbeCheck.PiecesOf(move);
            var deepest = new SortedDictionary<ToolPart, double>();
            var places = new List<(double At, ToolPart? Part)>();
            for (int k = 0; k < count; k++)
            {
                double from = (double)k / count, to = (k + 1.0) / count;
                if (Meets(ToolPart.Cutter) > 0)
                    break;
                double shank = Meets(ToolPart.Shank), holder = Meets(ToolPart.Holder);
                deepest[ToolPart.Shank] = Math.Max(deepest.GetValueOrDefault(ToolPart.Shank), shank);
                deepest[ToolPart.Holder] = Math.Max(deepest.GetValueOrDefault(ToolPart.Holder), holder);
                places.Add(((from + to) / 2, holder > 0 ? ToolPart.Holder : shank > 0 ? ToolPart.Shank : null));

                double Meets(ToolPart part)
                {
                    double depth = 0;
                    if (move.Driven is not null)
                        depth = part == ToolPart.Shank || tool.Turning is not null ? 0 : stock.ProbeMill(move, part == ToolPart.Cutter ? MilledVoid.CutterOf(tool) : MilledVoid.HolderOf(tool), from, to, slack);
                    else
                    {
                        foreach (var swept in parts.Where(p => p.Part == part).SelectMany(p => Sweeps(move, p.Shape, from, to)))
                            depth = Math.Max(depth, stock.Probe(swept, slack, part != ToolPart.Cutter || tool.Turning is null).Depth);
                    }
                    return depth < slack ? 0 : depth;
                }
            }
            foreach (var (part, depth) in deepest)
            {
                if (depth > 0)
                    Report(index, move, KindOf(part), depth);
            }
            contacts.AddRange(Contact.Along(index, places));
        }

        static CollisionKind KindOf(ToolPart part) => part switch { ToolPart.Cutter => CollisionKind.Rapid, ToolPart.Shank => CollisionKind.Shank, _ => CollisionKind.Holder };

        // The part is in the second spindle, the bar in the main one: the tool against both, where they stand by then.
        void Apart(int index, Move move, ToolDefinition tool)
        {
            simulation.Separate(index, 0);
            simulation._version = stock.Version;
            if (move.Carried || toolpath.StageAt(index) is not { Taken: true } stage)
                return;
            var (before, after) = (toolpath.PlacesAt(index, 0), toolpath.PlacesAt(index, 1));
            nextPart |= move.Second is null && !move.IsRapid;
            if (move.Second is null && stage.Second)
                Against(stock, before.Second, after.Second);
            if (simulation._rest is var (_, bar) && !nextPart)
                Against(bar, before.Main, after.Main);

            void Against(TurnedStock piece, double from, double to)
            {
                var seen = SecondSidePath.SeenFrom(move, from, to);
                if (move.Driven is not null)
                {
                    if (tool.Turning is null && move.IsRapid)
                        Stands(piece, index, seen, MilledVoid.CutterOf(tool), ToolPart.Cutter, CollisionKind.Rapid);
                    if (tool.Turning is null)
                        Stands(piece, index, seen, MilledVoid.HolderOf(tool), ToolPart.Holder, CollisionKind.Holder);
                    return;
                }
                var parts = TurnedStock.PartsOf(tool);
                var other = move.Slides <= 0 ? toolpath.OtherRapid(index) : null;
                var hit = new HashSet<ToolPart>();
                foreach (var (shape, part) in parts)
                {
                    bool cutter = part == ToolPart.Cutter;
                    if (cutter && !move.IsRapid)
                        continue;
                    double depth = Contacts(piece, index, seen, shape, part, both: !cutter || tool.Turning is null);
                    if (depth > 0)
                    {
                        Report(index, move, KindOf(part), depth);
                        hit.Add(part);
                    }
                }
                foreach (var kind in other is null || hit.Contains(ToolPart.Cutter) ? [] : parts.Where(p => !hit.Contains(p.Part)).GroupBy(p => p.Part))
                    OtherWay(piece, index, move, other!, [.. kind.Select(p => p.Shape)], kind.Key, kind.Key != ToolPart.Cutter || tool.Turning is null, from);
            }
        }

        // A driven tool: its rapids, and its holder on every move, against the material before the move; then it cuts.
        void Driven(int index, Move move, ToolDefinition tool)
        {
            bool checks = !move.NotCutting && tool.Turning is null;
            var other = checks ? toolpath.OtherRapid(index) : null;
            if (checks && move.IsRapid && !Stands(stock, index, move, MilledVoid.CutterOf(tool), ToolPart.Cutter, CollisionKind.Rapid))
                OtherStands(MilledVoid.CutterOf(tool), ToolPart.Cutter, CollisionKind.Rapid);
            if (checks && !Stands(stock, index, move, MilledVoid.HolderOf(tool), ToolPart.Holder, CollisionKind.Holder))
                OtherStands(MilledVoid.HolderOf(tool), ToolPart.Holder, CollisionKind.Holder);
            simulation.AdvanceTo(index, 1);
            cuts[index] = stock.Version != simulation._version;
            simulation._version = stock.Version;

            void OtherStands(IReadOnlyList<MilledVoid.Slab> shape, ToolPart part, CollisionKind kind)
            {
                foreach (var piece in other ?? [])
                {
                    double depth = stock.ProbeMill(piece, shape, 0, 1, MaterialSimulation.CollisionTolerance);
                    if (depth < MaterialSimulation.CollisionTolerance)
                        continue;
                    Report(index, move, kind, depth, ifEachAxis: true);
                    contacts.Add(new Contact(index, 0, 1, part, [piece.Start, piece.End]));
                }
            }
        }

        bool Stands(TurnedStock piece, int index, Move move, IReadOnlyList<MilledVoid.Slab> shape, ToolPart part, CollisionKind kind)
        {
            const double slack = MaterialSimulation.CollisionTolerance;
            double depth = piece.ProbeMill(move, shape, 0, 1, slack);
            if (depth < slack)
                return false;
            Report(index, move, kind, depth);
            int pieces = (int)Math.Clamp(Math.Ceiling(move.Length), 1, 32);
            contacts.AddRange(Contact.Along(index, Enumerable.Range(0, pieces).Select(k =>
                ((k + 0.5) / pieces, piece.ProbeMill(move, shape, (double)k / pieces, (k + 1.0) / pieces, slack) > 0 ? part : (ToolPart?)null)).ToList()));
            return true;
        }

        // Where along a move a shape stands in the material as it is before the move; how deep.
        double Contacts(TurnedStock piece, int index, Move move, IReadOnlyList<TurnPoint> shape, ToolPart part, bool both, double slack = MaterialSimulation.CollisionTolerance)
        {
            double deepest = 0;
            foreach (var swept in Sweeps(move, shape, 0, 1))
                deepest = Math.Max(deepest, piece.Probe(swept, slack, both).Depth);
            if (deepest < slack)
                return 0;
            int pieces = (int)Math.Clamp(Math.Ceiling(move.Length / 0.5), 1, 64);
            var places = new List<(double At, ToolPart? Part)>(pieces);
            for (int k = 0; k < pieces; k++)
            {
                bool hits = Sweeps(move, shape, (double)k / pieces, (k + 1.0) / pieces).Any(s => piece.Probe(s, slack, both) is { Radial: > 0 });
                places.Add(((k + 0.5) / pieces, hits ? part : null));
            }
            contacts.AddRange(Contact.Along(index, places));
            return deepest;
        }

        // The way a rapid may take instead of the straight line.
        void OtherWay(TurnedStock material, int index, Move move, IReadOnlyList<Move> pieces, IReadOnlyList<IReadOnlyList<TurnPoint>> shapes, ToolPart part, bool both, double place = 0)
        {
            foreach (var piece in pieces)
            {
                var seen = SecondSidePath.SeenFrom(piece, place, place);
                double depth = shapes.Max(shape => material.Probe(TurnedStock.Sweep(shape, seen.Start, seen.End), MaterialSimulation.CollisionTolerance, both).Depth);
                if (depth < MaterialSimulation.CollisionTolerance)
                    continue;
                Report(index, move, KindOf(part), depth, ifEachAxis: true);
                contacts.Add(new Contact(index, 0, 1, part, [piece.Start, piece.End]));
            }
        }
    }

    private int _version;

    /// <summary>
    /// The insert stands over the way it has just come when that way lies between its two edges: the back edge then cuts what the nose left.
    /// Null when it is clear, or the insert is not known.
    /// </summary>
    internal static (double Way, double Allowed)? Rub(Move move, ToolDefinition tool)
    {
        if (tool.Turning is not { Kind: TurningToolKind.Insert } insert || TurningOutline.BackClearance(insert) is not double allowed || move.Turning is { IsThread: true })
            return null;
        // Seen as a tool for direction 3: outside, towards the chuck.
        int tip = insert.Tip ?? TurningOutline.DefaultTip(insert);
        if (tip is not (1 or 2 or 3 or 4))
            return null;
        double z = (tip is 1 or 4) != insert.Backward ? -1 : 1, r = tip is 1 or 2 ? -1 : 1;
        double steepest = double.NegativeInfinity;
        var points = ArcMath.Tessellate(move);
        for (int i = 1; i < points.Count; i++)
        {
            double dz = -z * (points[i].Z - points[i - 1].Z), dr = -r * (points[i].X - points[i - 1].X); // towards the chuck, towards the axis
            if (dz > 1e-9 && dr > -1e-9)
                steepest = Math.Max(steepest, Math.Atan2(dr, dz) * 180 / Math.PI);
        }
        // Nearly square to the axis it is the main edge that is concerned, which leans back from there.
        double square = 90 - (90 - (insert.Angle ?? 0) - allowed);
        return steepest > allowed + 0.5 && steepest < square - 0.5 ? (steepest, allowed) : null;
    }
}

/// <summary>The result of <see cref="TurnedSimulation.Run"/>.</summary>
/// <param name="Cuts">Which moves took material away.</param>
/// <param name="Collisions">One for each line and kind.</param>
/// <param name="Contacts">Where along the moves they are.</param>
/// <param name="Rubs">The moves where the back edge of the insert cuts too.</param>
/// <param name="BesideAxis">Lines where a tool that turns itself works beside the axis, which is not shown in the stock.</param>
public sealed record TurnedRun(Toolpath Toolpath, StockBox Bar, TurnedStock Result, TurnedSimulation Simulation, bool[] Cuts, IReadOnlyList<Collision> Collisions,
    IReadOnlyList<Contact> Contacts, IReadOnlyList<TurningRub> Rubs, IReadOnlyList<int> BesideAxis);
