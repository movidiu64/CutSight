using System.Diagnostics;
using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>What ran into material.</summary>
public enum CollisionKind
{
    /// <summary>A rapid move cut material.</summary>
    Rapid,

    /// <summary>Material stood above the flutes: the shank would rub or break.</summary>
    Shank,

    /// <summary>The holder reached the material.</summary>
    Holder,

    /// <summary>The nose of the spindle did (<see cref="ToolDefinition.Nose"/>): its size is that of a common one.</summary>
    Spindle,
}

/// <summary>A move that ran into material.</summary>
/// <param name="MoveIndex">First such move of the tool on the line (index in <see cref="Toolpath.Moves"/>).</param>
/// <param name="Line">Program line.</param>
/// <param name="Depth">How deep into the material, mm (the most of that tool on that line).</param>
/// <param name="Tool">Tool number.</param>
/// <param name="IfEachAxis">Not on the straight line, only if the axes of the machine run each at its own rapid speed (<see cref="RapidShape.NotKnown"/>).</param>
/// <param name="Assumed">With a size that is not given, only a common one: a shank on a lathe (<see cref="TurnedStock.AssumedPartsOf"/>) or what of a threading insert is above its tooth, the nose of the spindle on a mill.</param>
public readonly record struct Collision(int MoveIndex, int Line, CollisionKind Kind, double Depth, int Tool, bool IfEachAxis = false, bool Assumed = false)
{
    /// <summary>
    /// An error when it is sure. With a length that is only assumed (no FL or SO for the tool) or a rapid that may go another way it is a warning:
    /// the real tool may well be longer. The viewer and <c>tools/inspect.cs</c> both go by this.
    /// </summary>
    public DiagnosticSeverity SeverityIn(Toolpath toolpath)
    {
        var tool = toolpath.Tools.GetValueOrDefault(Tool);
        bool guessed = Kind switch
        {
            CollisionKind.Holder => ToolDefinition.IsAssumed(tool, ToolPart.Holder),
            CollisionKind.Shank => !toolpath.IsTurning && ToolDefinition.IsAssumed(tool, ToolPart.Shank), // on a lathe it says so itself
            CollisionKind.Spindle => true,
            _ => false,
        };
        return IfEachAxis || Assumed || guessed ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error;
    }
}

/// <summary>One move that ran into material, before the ones of a line are put together to a <see cref="Collision"/>.</summary>
internal readonly record struct MoveHit(int Move, CollisionKind Kind, double Depth, bool IfEachAxis, bool Assumed);

/// <summary>
/// Material removal along a toolpath, to any point of its run. Going forward cuts on from where
/// it is; going back restores the nearest saved state before the target and cuts on from there.
/// </summary>
public sealed class MaterialSimulation
{
    /// <summary>A rapid that removes less than this (mm) is not reported: rounding of the grid.</summary>
    public const double CollisionTolerance = 0.02;

    private const int Checkpoints = 32;

    /// <summary>After so many hits, how deep a rapid goes is only taken from the grid: a program that runs through the material all along would take long.</summary>
    private const int MostMeasured = 300;

    private readonly Toolpath _toolpath;
    private readonly byte[] _operation;
    private int _checkpointEvery;
    private SortedDictionary<int, StockState> _saved = new();
    private (StockState Of, Heightmap Map)? _restored; // the last one gone back to: moved back slowly, it is the same for a while
    private bool _saves = true;
    private int _done;              // moves cut completely
    private double _partial;        // fraction of move _done already cut; over 1, also of the swing after it

    public MaterialSimulation(Toolpath toolpath, StockBox stock, int maxCellsPerSide = Heightmap.DefaultMaxCellsPerSide,
        MaterialSimulation? previous = null)
    {
        _toolpath = toolpath;
        Current = new Heightmap(stock, maxCellsPerSide) { OnlyCuts = true };
        _operation = OperationOfMoves(toolpath);
        _checkpointEvery = Math.Max(1, toolpath.Moves.Count / Checkpoints);
        _saved[0] = Current.Save(null);
        _stock = stock;
        _cells = maxCellsPerSide;

        // After an edit: the states saved before the first changed move are still right (they are only
        // ever copied from), so playing to a point before the change needs no cutting again.
        if (previous is not null && previous._stock == stock && previous._cells == maxCellsPerSide)
        {
            int same = FirstDifference(previous._toolpath, previous._operation, toolpath, _operation);
            foreach (var (at, state) in previous._saved)
            {
                if (at > 0 && at <= same && _saved.Count <= Checkpoints)
                    _saved[at] = state;
            }
            SavedStates.Thin(_saved, s => s, ref _checkpointEvery);
            ReusedStates = _saved.Count - 1;
        }
    }

    private readonly StockBox _stock;
    private readonly int _cells;

    /// <summary>What is only there to be quicker at the same place again.</summary>
    public void ForgetSpares() => _restored = null;

    /// <summary>How many saved states came from the simulation before the edit.</summary>
    public int ReusedStates { get; }

    public Heightmap Current { get; }

    /// <summary>
    /// The run that checked the program has kept states all along: they serve here too, and no others are kept. Going on gives the same stock
    /// from either.
    /// </summary>
    public void UseStatesOf(StockRun run)
    {
        if (!_saves || !run.IsOf(_toolpath) || run.Stock != _stock || run.Cells != _cells || run.Saved.Count == 0)
            return;
        _saves = false;
        var blank = _saved[0];
        _saved = new() { [0] = blank };
        foreach (var (at, state) in run.Saved)
            _saved[at] = state;
        _restored = null;
    }

    /// <summary>Cuts everything up to a move and a fraction of it (the simulation's position).</summary>
    /// <param name="swing">Once the move is done: how much of the wire's swing after it is cut (<see cref="TimelinePosition.Swing"/>).</param>
    /// <param name="atMost">Once this long has gone by, it stops after the move it is at, or in the middle of a long steep one: the next call goes on from there.</param>
    /// <returns>Whether it got there.</returns>
    public bool AdvanceTo(int moveIndex, double fraction, double swing = 1, TimeSpan? atMost = null)
    {
        var moves = _toolpath.Moves;
        if (moves.Count == 0)
            return true;
        long start = Stopwatch.GetTimestamp();
        if (moveIndex >= moves.Count)
        {
            moveIndex = moves.Count - 1;
            (fraction, swing) = (1, 1);
        }
        if (fraction >= 1 && swing < 1)
        {
            fraction = 1 + Math.Max(swing, 0);
        }
        else if (fraction >= 1)
        {
            moveIndex++;
            fraction = 0;
        }

        // Behind what is already cut, or far enough before a saved state: go to the nearest one before the target.
        var (at, saved) = _saved.Last(kv => kv.Key <= moveIndex);
        if (moveIndex < _done || (moveIndex == _done && fraction < _partial) || SavesTime(at))
        {
            if (_restored is not { } last || !ReferenceEquals(last.Of, saved))
                _restored = last = (saved, new Heightmap(_stock, _cells, saved));
            Current.CopyFrom(last.Map);
            _done = at;
            _partial = 0;
        }

        while (_done < moveIndex)
        {
            if (!CutUpTo(2, start, atMost))
                return false;
            _done++;
            _partial = 0;
            if (_saves && _done % _checkpointEvery == 0 && !_saved.ContainsKey(_done) && _saved.Count <= 2 * Checkpoints)
            {
                _saved[_done] = Current.Save(_saved.LastOrDefault(s => s.Key < _done).Value);
                SavedStates.Thin(_saved, s => s, ref _checkpointEvery);
            }
            if (atMost is { } time && Stopwatch.GetElapsedTime(start) >= time && (_done < moveIndex || fraction > 0))
                return false;
        }
        if (fraction > _partial && _done < moves.Count)
        {
            if (!CutUpTo(fraction, start, atMost))
                return false;
            _partial = fraction;
        }
        return true;
    }

    private const int StepsAtOnce = 25;

    /// <summary>The move at hand from <see cref="_partial"/> on. A slope is cut in steps, and thousands of them in a fine grid take seconds.</summary>
    private bool CutUpTo(double fraction, long start, TimeSpan? atMost)
    {
        if (atMost is { } time)
        {
            double piece = StepsAtOnce / Math.Max(Current.StepsOf(_toolpath.Moves[_done]), 1);
            for (double end = _partial + piece; end < Math.Min(fraction, 1); end += piece)
            {
                CutMove(_done, end, _partial);
                _partial = end;
                if (Stopwatch.GetElapsedTime(start) >= time)
                    return false;
            }
        }
        CutMove(_done, fraction, _partial);
        return true;
    }

    /// <summary>
    /// Whether to go on from a state ahead. A state is a copy of the whole stock: while a program plays, the few moves up to the next one are cut
    /// sooner than that is made. The stock is the same either way.
    /// </summary>
    private bool SavesTime(int at)
    {
        if (at <= _done + 4)
            return false;
        int before = _saved.Last(kv => kv.Key < at).Key;
        return at - _done > (at - before) / 2;
    }

    private CutResult CutMove(int index, double fraction, double from)
    {
        var move = _toolpath.Moves[index];
        if (move.NotCutting)
            return default;
        return WireTaperCut.Cut(Current, _toolpath, index, _operation[index], Math.Min(fraction, 1), Math.Max(fraction - 1, 0), from);
    }

    /// <summary>The whole program at once: the finished part, and the rapids, shanks and holders that met material.</summary>
    public static (Heightmap Result, IReadOnlyList<Collision> Collisions) RunAll(
        Toolpath toolpath, StockBox stock, int maxCellsPerSide = Heightmap.DefaultMaxCellsPerSide,
        CancellationToken cancel = default)
    {
        var run = Run(toolpath, stock, maxCellsPerSide, cancel);
        return (run.Result, run.Collisions);
    }

    /// <summary>
    /// The whole program at once, as <see cref="RunAll"/>. With the run of the program before an edit, the
    /// moves up to the first one that changed are not cut again: the run goes on from the last state saved
    /// before it (an edit near the end of a long program costs only the end).
    /// </summary>
    public static StockRun Run(Toolpath toolpath, StockBox stock, int maxCellsPerSide = Heightmap.DefaultMaxCellsPerSide,
        CancellationToken cancel = default, EarlierRun? previous = null)
    {
        var operation = OperationOfMoves(toolpath);
        var saved = new SortedList<int, StockState>();
        var cuts = new bool[toolpath.Moves.Count];
        var hits = new List<MoveHit>();
        Heightmap? map = null;
        int start = 0;

        if (previous is not null && previous.Stock == stock && previous.Cells == maxCellsPerSide)
        {
            int same = previous.SameMoves(toolpath, operation);
            // The last saved state at or before the first change (the saved maps are never changed: copied on use).
            foreach (var (at, state) in previous.Saved)
            {
                if (at > same)
                    break;
                saved[at] = state;
                start = at;
            }
            if (start > 0)
            {
                map = new Heightmap(stock, maxCellsPerSide, saved[start]);
                Array.Copy(previous.Cuts, cuts, start);
                // What the moves before it ran into stays, each on its own: the lines they come from may be others now.
                hits.AddRange(previous.Hits.TakeWhile(h => h.Move < start));
            }
            else
            {
                saved.Clear();
            }
        }
        map ??= new Heightmap(stock, maxCellsPerSide);

        // Spread over the program; fewer if they do not fit their memory.
        const int count = 24;
        var history = new CutHistory(toolpath, stock, maxCellsPerSide);
        int every = Math.Max(1, toolpath.Moves.Count / count);

        void Report(int index, CollisionKind kind, double depth, bool ifEachAxis = false, bool assumed = false)
        {
            if (depth < CollisionTolerance)
                return;
            hits.Add(new MoveHit(index, kind, depth, ifEachAxis, assumed));
        }

        Heightmap? tried = null; // the stock that a wire without power goes through: nothing is taken from the real one
        for (int i = start; i < toolpath.Moves.Count; i++)
        {
            cancel.ThrowIfCancellationRequested(); // at each one: with a wrong number in the program a move alone can take long
            if (i > start && i % every == 0 && saved.Count < count + 2)
            {
                saved[i] = map.Save(saved.Count > 0 ? saved.Values[^1] : null);
                SavedStates.Thin(saved, s => s, ref every);
            }
            var move = toolpath.Moves[i];
            if (move.WithoutPower)
                Report(i, CollisionKind.Rapid, WireTaperCut.InTheWay(tried ??= map.Clone(), toolpath, i));
            if (move.Probes)
            {
                var (shank, holder) = ProbeCheck.InStock(map, history, toolpath, i, null);
                Report(i, CollisionKind.Shank, shank);
                Report(i, CollisionKind.Holder, holder);
            }
            if (move.NotCutting)
                continue;
            tried = null;
            // The other way the rapid may take, against the material as it is before the move.
            var other = toolpath.OtherRapid(i) is { } pieces ? map.Probe(pieces, toolpath.ToolFor(move)) : default;
            foreach (var way in toolpath.OtherRapid(i) ?? [])
                other = history.Complete(other, map, way, i, deeper: false);
            double nose = toolpath.ToolFor(move).Nose is var (radius, bottom) ? map.Stands(move, radius, bottom) : 0;
            var result = WireTaperCut.Cut(map, toolpath, i, operation[i]);
            // Between the middles of the cells there may be more than the grid has seen, or something deeper.
            result = history.Complete(result, map, move, i, deeper: hits.Count < MostMeasured);
            cuts[i] = result.Deepest >= CollisionTolerance;
            if (move.IsRapid)
                Report(i, CollisionKind.Rapid, result.Deepest);
            Report(i, CollisionKind.Shank, result.Shank);
            Report(i, CollisionKind.Holder, result.Holder);
            if (result.Holder < CollisionTolerance)
                Report(i, CollisionKind.Spindle, nose, assumed: true);
            // Said only where the straight line is clear: otherwise the move is wrong anyway.
            if (result.Deepest < CollisionTolerance)
                Report(i, CollisionKind.Rapid, other.Deepest, ifEachAxis: true);
            if (result.Shank < CollisionTolerance)
                Report(i, CollisionKind.Shank, other.Shank, ifEachAxis: true);
            if (result.Holder < CollisionTolerance)
                Report(i, CollisionKind.Holder, other.Holder, ifEachAxis: true);
        }
        // Its end too: the same program again needs no cutting at all.
        if (start < toolpath.Moves.Count)
            saved[toolpath.Moves.Count] = map.Save(saved.Count > 0 ? saved.Values[^1] : null);
        var run = new StockRun(map, CollisionsOf(hits, toolpath), cuts, toolpath, operation, stock, maxCellsPerSide, saved, start, hits);
        run.TightShanks = ShankClearance.Find(run, cancel);
        return run;
    }

    /// <summary>
    /// The hits of the moves as they are told: one for each line, tool and kind, with the most depth. Always made from all of them and the lines of
    /// the program as it is now, so that a run which goes on from an earlier one tells the same as a run from the start.
    /// </summary>
    private static List<Collision> CollisionsOf(List<MoveHit> hits, Toolpath toolpath)
    {
        var collisions = new List<Collision>();
        foreach (var hit in hits)
        {
            var move = toolpath.Moves[hit.Move];
            // The same line, tool and kind among the last six is one collision (only those: a full scan is slow
            // on a program that runs through the material at rapid all along). Another tool can come to the same line in a subprogram.
            int same = collisions.Count - 1, last = Math.Max(0, collisions.Count - 6);
            while (same >= last && !(collisions[same].Line == move.Line && collisions[same].Tool == move.Tool && collisions[same].Kind == hit.Kind
                && collisions[same].IfEachAxis == hit.IfEachAxis && collisions[same].Assumed == hit.Assumed))
                same--;
            if (same >= last)
                collisions[same] = collisions[same] with { Depth = Math.Max(collisions[same].Depth, hit.Depth) };
            else
                collisions.Add(new Collision(hit.Move, move.Line, hit.Kind, hit.Depth, move.Tool, hit.IfEachAxis, hit.Assumed));
        }
        return collisions;
    }

    /// <summary>
    /// The index of the first tool-centre move that cuts differently in the new program: another path, tool or
    /// operation. Line numbers do not count (a line added above a move does not change its cut).
    /// </summary>
    internal static int FirstDifference(Toolpath before, byte[] beforeOperations, Toolpath after, byte[] afterOperations)
    {
        int n = Math.Min(before.Moves.Count, after.Moves.Count);
        for (int i = 0; i < n; i++)
        {
            var a = before.Moves[i];
            var b = after.Moves[i];
            if (a.Kind != b.Kind || a.Start != b.Start || a.End != b.End || a.NotCutting != b.NotCutting || a.Probes != b.Probes || a.WithoutPower != b.WithoutPower || a.Frame != b.Frame
                || (a.IsArc && (a.Center != b.Center || a.Plane != b.Plane)) || a.Taper != b.Taper
                || ((before.TaperPath ?? after.TaperPath) is not null && !SameOther(i))
                || beforeOperations[i] != afterOperations[i] || before.ToolFor(a) != after.ToolFor(b))
                return i;
        }
        return n;

        // The wire's other end runs the same way.
        bool SameOther(int index) => before.Wire?.TableToProgram == after.Wire?.TableToProgram && before.Wire?.TableToNext == after.Wire?.TableToNext
            && before.OtherMoves(index).Select(MoveFace.Of).SequenceEqual(after.OtherMoves(index).Select(MoveFace.Of));
    }

    /// <summary>Operation number of each tool-centre move (capped at 255 for the per-cell mark).</summary>
    public static byte[] OperationOfMoves(Toolpath toolpath)
    {
        var result = new byte[toolpath.Moves.Count];
        foreach (var op in toolpath.Operations)
        {
            byte number = (byte)Math.Min(op.Number, 255);
            for (int i = Math.Max(op.FirstMove, 0); i <= op.LastMove && i < result.Length; i++)
                result[i] = number;
        }
        return result;
    }
}

/// <summary>
/// The result of <see cref="MaterialSimulation.Run"/>: the finished stock and its collisions, and what the
/// next run after an edit needs to start part of the way in.
/// </summary>
public sealed class StockRun : EarlierRun
{
    internal StockRun(Heightmap result, IReadOnlyList<Collision> collisions, bool[] cuts, Toolpath toolpath, byte[] operations,
        StockBox stock, int cells, SortedList<int, StockState> saved, int reusedMoves,
        IReadOnlyList<MoveHit> hits) : base(stock, cells, hits, cuts, saved)
    {
        Result = result;
        AllCollisions = collisions;
        Collisions = [.. collisions.Where(c => !c.IfEachAxis)];
        RapidCollisions = [.. collisions.Where(c => c.IfEachAxis)];
        Toolpath = toolpath;
        Operations = operations;
        ReusedMoves = reusedMoves;
    }

    internal override long Bytes => base.Bytes + Result.Bytes;

    internal override int SameMoves(Toolpath toolpath, byte[] operations) => Toolpath.Rapids == toolpath.Rapids && Toolpath.RapidSpeeds == toolpath.RapidSpeeds
        ? MaterialSimulation.FirstDifference(Toolpath, Operations, toolpath, operations) : 0;

    /// <summary>The finished stock.</summary>
    public Heightmap Result { get; }

    /// <summary>The stock in one of the states it kept.</summary>
    internal Heightmap At(StockState state) => new(Stock, Cells, state);

    public IReadOnlyList<Collision> Collisions { get; }

    /// <summary>On the straight line and the other way, in the order of the program.</summary>
    internal IReadOnlyList<Collision> AllCollisions { get; }

    /// <summary>Every move that ran into material, in order; <see cref="AllCollisions"/> has one for each line, tool and kind.</summary>
    internal IEnumerable<(int Move, bool IfEachAxis)> HitMoves => Hits.Select(h => (h.Move, h.IfEachAxis)).Distinct();

    /// <summary>What the rapids would run into if the axes ran each at its own speed, where that is not known (<see cref="Collision.IfEachAxis"/>).</summary>
    public IReadOnlyList<Collision> RapidCollisions { get; }

    /// <summary>Operations whose shank has next to no room beside the stock.</summary>
    public IReadOnlyList<TightShank> TightShanks { get; internal set; } = [];

    /// <summary>The first rapid in the material, on the straight line or the other way.</summary>
    public Collision? AnyRapid => AllCollisions.Where(c => c.Kind == CollisionKind.Rapid).Select(c => (Collision?)c).FirstOrDefault();

    /// <summary>The run is of this very toolpath (not of the program before an edit).</summary>
    public bool IsOf(Toolpath toolpath) => ReferenceEquals(toolpath, Toolpath);

    /// <summary>How many moves were taken over from the run before the edit instead of being cut again.</summary>
    public int ReusedMoves { get; }

    /// <summary>How many had to be cut.</summary>
    public int CutMoves => Toolpath.Moves.Count - ReusedMoves;

    internal Toolpath Toolpath { get; }
    internal byte[] Operations { get; }

    private const int Pieces = 64;       // of a move, to find where it begins to hit
    private const int MostDivided = 500; // moves; past them the whole move counts

    /// <summary>
    /// Where along the moves the tool ran into material. The moves that did are cut again in short pieces, each from the
    /// last state saved before it, so this costs nothing for a program without collisions.
    /// </summary>
    public IReadOnlyList<Contact> FindContacts(CancellationToken cancel = default)
    {
        var contacts = new List<Contact>();
        Heightmap? map = null;
        var history = new CutHistory(Toolpath, Stock, Cells);
        int at = 0, divided = 0;
        foreach (var (index, ifEachAxis) in HitMoves)
        {
            var move = Toolpath.Moves[index];
            if (ifEachAxis)
            {
                // Clear on the straight line; the other way is shown whole.
                if (Toolpath.OtherRapid(index) is { } other)
                    contacts.Add(new Contact(index, 0, 1, ToolPart.Cutter, [move.Start, .. other.Select(p => p.End)]));
                continue;
            }
            if (Toolpath.IsWireEdm || ++divided > MostDivided)
            {
                contacts.Add(new Contact(index, 0, 1, ToolPart.Cutter));
                continue;
            }
            var (saved, state) = Saved.LastOrDefault(s => s.Key <= index);
            if (map is null || saved > at)
                (map, at) = state is null ? (new Heightmap(Stock, Cells), 0) : (At(state), saved);
            for (; at < index; at++)
            {
                if ((at & 63) == 0)
                    cancel.ThrowIfCancellationRequested();
                if (!Toolpath.Moves[at].NotCutting)
                    WireTaperCut.Cut(map, Toolpath, at, Operations[at]);
            }

            if (move.Probes)
            {
                var along = new List<(double At, ToolPart? Part)>();
                ProbeCheck.InStock(map, history, Toolpath, index, along);
                contacts.AddRange(Contact.Along(index, along));
                continue;
            }

            var tool = Toolpath.ToolFor(move);
            int count = (int)Math.Clamp(Math.Ceiling(move.Length / Math.Max(map.Cell, 0.2)), 1, Pieces);
            var places = new List<(double At, ToolPart? Part)>(count);
            var from = move.Start;
            for (int k = 1; k <= count; k++)
            {
                var to = ToolpathTimeline.PointAt(move, (double)k / count);
                var piece = count == 1 ? move : move with { Start = from, End = to };
                bool nose = tool.Nose is var (radius, bottom) && map.Stands(piece, radius, bottom) >= MaterialSimulation.CollisionTolerance;
                var cut = map.Cut(piece, tool, Operations[index]);
                places.Add(((k - 0.5) / count, PartOf(cut) ?? (nose ? ToolPart.Spindle : null)));
                from = to;
            }
            // Only seen between the middles of the cells.
            if (places.TrueForAll(p => p.Part is null))
                places = [.. places.Select((p, k) => (p.At, PartOf(history.Complete(new CutResult { Grazes = true }, map, Piece(k), index, deeper: false))))];
            at = index + 1;
            contacts.AddRange(Contact.Along(index, places));

            Move Piece(int k) => move with { Start = ToolpathTimeline.PointAt(move, (double)k / count), End = ToolpathTimeline.PointAt(move, (k + 1.0) / count) };

            ToolPart? PartOf(CutResult cut) => cut.Holder >= MaterialSimulation.CollisionTolerance ? ToolPart.Holder
                : cut.Shank >= MaterialSimulation.CollisionTolerance ? ToolPart.Shank
                : move.IsRapid && cut.Deepest >= MaterialSimulation.CollisionTolerance ? ToolPart.Cutter : null;
        }
        return contacts;
    }
}
