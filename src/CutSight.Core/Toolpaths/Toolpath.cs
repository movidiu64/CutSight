using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Machines;
using CutSight.Core.Wire;

namespace CutSight.Core.Toolpaths;

/// <summary>Lengths and an estimate of the run time, without acceleration.</summary>
public sealed record ToolpathStatistics(double FeedLength, double RapidLength, TimeSpan EstimatedTime);

/// <summary>The result of interpreting a program: moves, diagnostics and an index from source lines to moves.</summary>
public sealed class Toolpath
{
    private readonly Dictionary<int, List<int>> _movesByLine = new();
    private readonly Dictionary<int, List<int>> _programmedByLine = new();
    private readonly int[] _lastMoveForProgrammed;

    internal Toolpath(IReadOnlyList<Move> moves, IReadOnlyList<Diagnostic> diagnostics, int lineCount, double rapidFeedRate,
        IReadOnlyList<Move>? programmedMoves = null, IReadOnlyDictionary<int, ToolDefinition>? tools = null,
        IReadOnlyList<ToolChange>? toolChanges = null, WireSetup? wire = null,
        IReadOnlyDictionary<int, double>? dwells = null, IReadOnlyList<Move>? taperPath = null)
    {
        Moves = moves;
        TaperPath = taperPath;
        Tools = tools ?? new Dictionary<int, ToolDefinition>();
        ProgrammedMoves = programmedMoves ?? moves;
        Diagnostics = diagnostics;
        LineCount = lineCount;

        var bounds = Bounds3.Empty;
        double feedLength = 0, rapidLength = 0, minutes = 0;
        foreach (var move in moves)
        {
            if (!_movesByLine.TryGetValue(move.Line, out var list))
                _movesByLine[move.Line] = list = new List<int>(1);
            list.Add(move.Index);

            bounds = bounds.Union(ArcMath.Bounds(move));
            double length = move.Length, paced = move.Paced + SwingLength(move.Index);
            if (move.IsRapid)
            {
                rapidLength += length;
                double rapid = move.RapidSpeed > 0 ? move.RapidSpeed : rapidFeedRate;
                if (rapid > 0) minutes += paced / rapid;
            }
            else
            {
                feedLength += length;
                if (move.Feed > 0) minutes += paced / move.Feed;
            }
        }

        foreach (var move in ProgrammedMoves)
        {
            if (!_programmedByLine.TryGetValue(move.Line, out var list))
                _programmedByLine[move.Line] = list = new List<int>(1);
            list.Add(move.Index);
        }
        _lastMoveForProgrammed = new int[ProgrammedMoves.Count];
        Array.Fill(_lastMoveForProgrammed, -1);
        foreach (var move in moves)
        {
            if (move.ProgramIndex >= 0 && move.ProgramIndex < _lastMoveForProgrammed.Length)
                _lastMoveForProgrammed[move.ProgramIndex] = move.Index;
        }

        // One programmed move can produce several compensated moves. Pause once, after the last.
        if (dwells is { Count: > 0 })
        {
            foreach (var (count, seconds) in dwells)
            {
                int i = count - 1;
                while (i >= 0 && LastMoveFor(i) < 0) i--;
                int boundary = LastMoveFor(i) + 1;
                _pauses[boundary] = PauseBefore(boundary) + seconds;
            }
            minutes += _pauses.Values.Sum() / 60;
        }
        Operations = Operation.Find(ProgrammedMoves, moves, toolChanges ?? []);
        Wire = wire;
        Bounds = bounds;
        var duration = minutes >= TimeSpan.MaxValue.TotalMinutes ? TimeSpan.MaxValue : TimeSpan.FromMinutes(minutes);
        Statistics = new ToolpathStatistics(feedLength, rapidLength, duration);
    }

    /// <summary>For a wire EDM program: its offset registers and taper heights; null for milling.</summary>
    public WireSetup? Wire { get; }

    public bool IsWireEdm => Wire is not null;

    /// <summary>A lathe program: the part turns, the moves are in the ZX plane with X as a radius (see <see cref="Lathe"/>).</summary>
    public bool IsTurning => Dialect.Turning;

    private Lazy<RotaryTable?>? _turnedTable;

    /// <summary>The rotary table of a mill, when the program turns it away from A0; null when it stands still there all the time, or there is none.</summary>
    public RotaryTable? TurnedTable => (_turnedTable ??= new(() => Moves.FirstOrDefault(m => m.Rotary is { } table && (table.Turns || m.Frame is not null))?.Rotary!.Table)).Value;

    /// <summary>The disc of the table C of a mill with five axes, as it lies under the part; null when its size is not given, or there is none.</summary>
    public StockBox? TableDisc => Moves.FirstOrDefault(m => m.Axes is not null)?.Axes!.Axes.Turn is { Head: false, Diameter: > 0 } c
        ? StockBox.Cylinder(c.Centre.X, c.Centre.Y, c.Diameter, c.Centre.Z - DiscThickness, c.Centre.Z) : null;

    /// <summary>How thick the disc of a table is drawn and checked, mm.</summary>
    private const double DiscThickness = 40;

    /// <summary>The program turns the part, or the tool, away from where it stands at A0, B0 and C0.</summary>
    public bool TurnsAxes => TurnedTable is not null || Moves.Any(m => m.Axes is { } axes && !(axes.Start.IsNear(default) && axes.End.IsNear(default)));

    /// <summary>A wire offset register as the control names it: H001 on Sodick, D1 on Fanuc.</summary>
    public string WireRegister(int number) => Dialect.FanucWire || Dialect.CharmillesWire ? FormattableString.Invariant($"D{number}") : FormattableString.Invariant($"H{number:000}");

    /// <summary>The dialect the program was read in: the one chosen, or the one detected.</summary>
    public Dialect Dialect { get; init; } = Dialect.Generic;

    /// <summary>I, J and K of arcs are places, as the control has them or as the program says in a comment.</summary>
    public bool ArcCentresAbsolute { get; init; }

    /// <summary>The first line (zero-based) with a space inside a number, or null. What changes numbers in the text cannot work on it.</summary>
    public int? SpacedNumberLine { get; init; }

    /// <summary>The program is written in inches (its first G20 / G21 is G20). Everything here is in mm.</summary>
    public bool InchUnits { get; init; }

    /// <summary>
    /// The blank the program gives (Heidenhain BLK FORM = G30 / G31, Philips G99), mm; null without one.
    /// <see cref="Machining.StockBox.Automatic"/> uses it.
    /// </summary>
    public Bounds3? Blank { get; init; }

    /// <summary>What the program's CUTSIGHT comments set (stock, tools, offsets …), or null when it has none.</summary>
    public GCode.ProgramSettings? Settings { get; init; }

    /// <summary>The guides and the travel of the wire machine, as set for this program.</summary>
    public WireMachine WireMachine { get; init; } = new();

    /// <summary>The machine chosen for this program, by its CUTSIGHT comment or in the viewer.</summary>
    public MachineProfile? Machine { get; init; }

    /// <summary>Rapid traverse the time is worked out with, mm/min.</summary>
    public double RapidFeedRate { get; init; } = 10_000;

    /// <summary>How the machine runs a rapid of more than one axis. <see cref="Moves"/> has the corners when they are known.</summary>
    public RapidShape Rapids { get; init; }

    /// <summary>Rapid speed of X, Y and Z, mm/min, for the corners of a rapid.</summary>
    internal Vec3 RapidSpeeds { get; init; } = new(10_000, 10_000, 10_000);

    /// <summary>
    /// The way a rapid of <see cref="Moves"/> would take if the axes ran each at its own speed, where that is not known and
    /// it would not be the straight line; otherwise null. Where the first move comes from is not known, so it has none.
    /// </summary>
    internal IReadOnlyList<Move>? OtherRapid(int index) =>
        Rapids == RapidShape.NotKnown && index > 0 && !IsWireEdm ? RapidPath.Pieces(Moves[index], RapidSpeeds) : null;

    /// <summary>The points of a rapid of the program with the corners the machine makes, its start first; null when it is a straight line or not known.</summary>
    public IReadOnlyList<Vec3>? RapidWay(Move move) =>
        Rapids == RapidShape.EachAxis && RapidPath.Pieces(move, RapidSpeeds) is { } pieces ? [move.Start, .. pieces.Select(p => p.End)] : null;

    /// <summary>How far along its programmed rapid the tool is, by length, when it is on this part of a move of <see cref="Moves"/>: the rapid may have corners.</summary>
    public double PartOfRapid(int index, double fraction)
    {
        double before = 0, whole = 0;
        int from = index;
        while (from > 0 && Moves[from - 1].ProgramIndex == Moves[index].ProgramIndex)
            from--;
        for (int i = from; i < Moves.Count && Moves[i].ProgramIndex == Moves[index].ProgramIndex; i++)
        {
            before += i < index ? Moves[i].Length : i == index ? Moves[i].Length * fraction : 0;
            whole += Moves[i].Length;
        }
        return whole > 0 ? before / whole : fraction;
    }

    /// <summary>The work offsets are known, so the places of G54, G55 … are where they are drawn.</summary>
    internal bool WorkOffsetsKnown { get; init; }

    /// <summary>Where the zero of G54 is in machine coordinates, when it is set.</summary>
    internal Vec3? WorkZero { get; init; }

    /// <summary>Where the zeros of the work offsets are drawn, from that of G54, as they are at the end of the program; those not set stand at G54.</summary>
    public IReadOnlyDictionary<int, Vec3> WorkPlaces { get; init; } = new Dictionary<int, Vec3>();

    /// <summary>Where "home in Z" is drawn.</summary>
    internal double? HomeHeight { get; init; }

    /// <summary>The program split into tool runs, in order (a tool used twice appears twice).</summary>
    public IReadOnlyList<Operation> Operations { get; }

    public static Toolpath Empty { get; } = new([], [], 0, 0);

    /// <summary>The modal state of each programmed move (same index as <see cref="ProgrammedMoves"/>); empty if not known.</summary>
    public IReadOnlyList<ModalState> Modes { get; init; } = [];

    /// <summary>The modal state a programmed move runs in, or null.</summary>
    public ModalState? ModeOf(Move programmed) =>
        programmed.Index >= 0 && programmed.Index < Modes.Count ? Modes[programmed.Index] : null;

    /// <summary>No moves, one error: what is shown when reading the program failed outright.</summary>
    public static Toolpath Failed(LocalText message, int line = 0, int lineCount = 0) =>
        new([], [new Diagnostic(line, DiagnosticSeverity.Error, message)], lineCount, 0);

    /// <summary>
    /// The path of the tool centre (tip), as the machine moves: with cutter radius compensation
    /// applied. Bounds, statistics and <see cref="MovesOnLine"/> refer to these moves.
    /// </summary>
    public IReadOnlyList<Move> Moves { get; }

    /// <summary>Tools by number, as read from the program's comments, completed from the tool table or taken from it.</summary>
    public IReadOnlyDictionary<int, ToolDefinition> Tools { get; }

    /// <summary>What the program itself says of its tools, without CUTSIGHT comments, on a mill: they win over the tool table.</summary>
    public IReadOnlyDictionary<int, ToolDefinition> SaidTools { get; init; } = new Dictionary<int, ToolDefinition>();

    /// <summary>The tool to draw for a move: the known one, or a flat end mill guessed from the compensation radius.</summary>
    public ToolDefinition ToolFor(Move move)
    {
        if (!Tools.TryGetValue(move.Tool, out var tool))
            return ToolDefinition.Default(move.Tool, move.CompensationRadius * 2);
        // The same lathe tool with another offset can be programmed at another corner of it (both sides of a grooving blade).
        if (tool.Turning is { } insert && move.Turning?.Tip is int tip && insert.Tip != tip)
            tool = tool with { Turning = insert with { Tip = tip } };
        if (move.Second is not { } side || move.Driven is { Radial: true })
            return tool;
        // At the second spindle: in a mirror the whole tool is turned over; without one the tip direction is that of the machine, if it is given.
        if (!side.Mirrored && tool.Turning is { Tip: not null })
            return tool;
        lock (_turnedOver)
            return _turnedOver.TryGetValue(tool, out var over) ? over : _turnedOver[tool] = tool.TurnedOver();
    }

    private readonly Dictionary<ToolDefinition, ToolDefinition> _turnedOver = [];

    /// <summary>A lathe with a second spindle: which chuck holds the part when, in order; empty for a program that uses only the main one.</summary>
    public IReadOnlyList<SpindleStage> Stages { get; init; } = [];

    /// <summary>What holds at a move; null without a second spindle.</summary>
    public SpindleStage? StageAt(int move) => Stages.LastOrDefault(s => s.FromMove <= Math.Max(move, 0));

    /// <summary>Where the two chucks stand in the view at a moment, along Z from their first places; the part goes with the second one once that has taken it.</summary>
    public (double Main, double Second) PlacesAt(int move, double fraction)
    {
        if (StageAt(move) is not { } stage)
            return default;
        if (move != stage.FromMove || move >= Moves.Count || Moves[move].Slides <= 0)
            return (stage.MainMoved, stage.SecondMoved);
        double t = Math.Clamp(fraction, 0, 1);
        return (stage.MainBefore + (stage.MainMoved - stage.MainBefore) * t, stage.SecondBefore + (stage.SecondMoved - stage.SecondBefore) * t);
    }

    /// <summary>What holds the finished part: at the last cut, for after it the chuck opens. Null without a second spindle.</summary>
    public SpindleStage? LastStage => Stages.Count == 0 ? null : StageAt(Enumerable.Range(0, Moves.Count).LastOrDefault(i => Moves[i] is { IsRapid: false, NotCutting: false }));

    /// <summary>Where "home in Z" is drawn for the second side.</summary>
    internal double? SecondHome { get; init; }

    /// <summary>The path as written in the program (the part contour where G41/G42 is active).</summary>
    public IReadOnlyList<Move> ProgrammedMoves { get; }

    /// <summary>
    /// Wire taper: the wire's path on the other face of the part (at TN), one entry per move of
    /// <see cref="Moves"/> (<see cref="Move.SourceIndex"/>) plus the joins; null when the wire stands upright.
    /// </summary>
    public IReadOnlyList<Move>? TaperPath { get; }

    private ILookup<int, Move>? _otherMoves;

    /// <summary>The pieces of <see cref="TaperPath"/> that run with a move of <see cref="Moves"/>, in order.</summary>
    public IEnumerable<Move> OtherMoves(int index) =>
        (_otherMoves ??= (TaperPath ?? []).ToLookup(m => m.SourceIndex))[index];

    /// <summary>
    /// The corners that are only on the other face, after a move of <see cref="Moves"/>: there the wire swings round
    /// while this end of it stands at the end of the move (a sharp corner here, a round one there).
    /// </summary>
    public IReadOnlyList<Move> Swings(int index)
    {
        if (TaperPath is null || Moves[index].IsCorner)
            return [];
        var pieces = OtherMoves(index).ToList();
        return pieces.Exists(p => !p.IsCorner) ? pieces.FindAll(p => p.IsCorner) : [];
    }

    /// <summary>
    /// What the <see cref="Swings"/> after a move add to its length for the time, at the feed of the move: half of theirs,
    /// because the wire cuts half as much wall there as on a straight stretch as long.
    /// </summary>
    internal double SwingLength(int index) => TaperPath is null ? 0 : Swings(index).Sum(m => m.Length) / 2;

    private Vec3?[]? _otherEnds;

    /// <summary>For each move, where the wire's other end is when it is done; null where the wire stood upright all along it.</summary>
    private Vec3?[] OtherEnds()
    {
        if (_otherEnds is not null)
            return _otherEnds;
        var ends = new Vec3?[Moves.Count];
        for (int i = 0; TaperPath is not null && i < ends.Length; i++)
        {
            var move = Moves[i];
            var pieces = OtherMoves(i).ToList();
            if (pieces.Count == 0)
            {
                // Nothing runs with it on the other face (a corner on this one only): the other end stands where it was.
                if (i > 0 && ends[i - 1] is { } standing)
                    ends[i] = standing;
                continue;
            }
            bool same = pieces is [var only] && only.Kind == move.Kind && SameXY(only.Start, move.Start) && SameXY(only.End, move.End)
                && (!move.IsArc || SameXY(only.Center, move.Center));
            if (!same)
                ends[i] = pieces[^1].End;
        }
        return _otherEnds = ends;

        static bool SameXY(Vec3 a, Vec3 b) => Math.Abs(a.X - b.X) < 1e-6 && Math.Abs(a.Y - b.Y) < 1e-6;
    }

    /// <summary>Whether the wire leans at some point of a move of <see cref="Moves"/>.</summary>
    public bool WireLeans(int index) => index >= 0 && index < Moves.Count && OtherEnds()[index] is not null;

    /// <summary>
    /// Where the wire is on the other face (TN) when a move of <see cref="Moves"/> has run a fraction of its
    /// way; null when it stands upright. Both ends of the wire set off and arrive together; round a corner that is
    /// only on the other face (<see cref="Swings"/>), that end goes while this one stands at the end of its move.
    /// </summary>
    /// <param name="swing">Once the move is done: how far the wire has swung round those corners, 0 to 1.</param>
    public Vec3? OtherEnd(int index, double fraction, double swing = 1)
    {
        if (!WireLeans(index))
            return null;
        var swings = Swings(index);
        if (fraction >= 1 && (swing >= 1 || swings.Count == 0))
            return OtherEnds()[index];
        var pieces = fraction >= 1 ? swings : OtherMoves(index).Except(swings).ToList();
        if (pieces.Count == 0)
            return OtherEnds()[index];
        double at = Math.Max(fraction >= 1 ? swing : fraction, 0) * pieces.Sum(p => p.Length);
        foreach (var piece in pieces)
        {
            if (at <= piece.Length && piece.Length > 0)
                return ToolpathTimeline.PointAt(piece, at / piece.Length);
            at -= piece.Length;
        }
        return pieces[^1].End;
    }

    /// <summary>Sodick: the heights TP and TN that the program gives on its way, each from a move of <see cref="ProgrammedMoves"/> on.</summary>
    public IReadOnlyList<(int FirstMove, double Program, double Next)> WirePlanes { get; init; } = [];

    /// <summary>
    /// The heights that U / V of a programmed move count between. A taper angle does not need them: it leans the wire between
    /// the heights of <see cref="Wire"/>, in which the part is drawn.
    /// </summary>
    public (double Program, double Next)? PlanesOf(int programmedMove)
    {
        if (programmedMove >= 0 && programmedMove < ProgrammedMoves.Count && ProgrammedMoves[programmedMove].Other is not null)
        {
            for (int i = WirePlanes.Count - 1; i >= 0; i--)
            {
                if (WirePlanes[i].FirstMove <= programmedMove)
                    return (WirePlanes[i].Program, WirePlanes[i].Next);
            }
        }
        return Wire is { TableToProgram: double tp, TableToNext: double tn } ? (tp, tn) : null;
    }

    /// <summary>True when compensation changed the path somewhere.</summary>
    public bool HasCompensation { get; init; }

    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    /// <summary>Number of lines in the source text.</summary>
    public int LineCount { get; }

    public Bounds3 Bounds { get; }

    public ToolpathStatistics Statistics { get; }

    private readonly Dictionary<int, double> _pauses = new();
    internal double PauseBefore(int index) => _pauses.GetValueOrDefault(index);

    /// <summary>Indexes in <see cref="ProgrammedMoves"/> of the moves written on a line.</summary>
    public IReadOnlyList<int> ProgrammedMovesOnLine(int line) =>
        _programmedByLine.TryGetValue(line, out var list) ? list : [];

    /// <summary>The last tool-centre move that a programmed move produced (-1 if none).</summary>
    public int LastMoveFor(int programmedIndex) =>
        programmedIndex >= 0 && programmedIndex < _lastMoveForProgrammed.Length ? _lastMoveForProgrammed[programmedIndex] : -1;

    /// <summary>Indexes of the moves produced by a zero-based source line (empty if none).</summary>
    public IReadOnlyList<int> MovesOnLine(int line) =>
        _movesByLine.TryGetValue(line, out var list) ? list : [];
}
