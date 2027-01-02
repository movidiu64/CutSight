using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// A mill with a rotary table, the A axis (Fanuc, Haas): the part is indexed to an angle, or turns while the tool cuts. The program is read in
/// the coordinates of the machine; <see cref="RotaryPath"/> lays the moves on the part once compensation is worked out.
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>
    /// The angles of one axis in the work offsets that the program sets, degrees. The drawing counts from the zero of G54 as it was for the first
    /// moves, so a new angle of G54, or of the external offset (code 0), turns the axis for what follows, as on the machine.
    /// </summary>
    private sealed class WorkAngles
    {
        private readonly Dictionary<int, double> _table = [];
        private double? _drawnG54, _drawnExternal;

        /// <summary>A new angle of an offset. True when it is the first one of G54, and there are moves already: what the machine had for them is not known.</summary>
        public bool Set(int code, double angle, bool isAdded, bool hasMoves)
        {
            bool known = _table.TryGetValue(code, out double old);
            if (hasMoves && code == 54)
                _drawnG54 ??= old;
            if (hasMoves && code == 0)
                _drawnExternal ??= old;
            _table[code] = isAdded ? old + angle : angle;
            return hasMoves && code == 54 && !known && angle != 0;
        }

        /// <summary>Where the zero of a work offset is, from that of the drawing. One that nobody set is taken to be that of G54.</summary>
        public double ZeroOf(int code) =>
            (_table.TryGetValue(code, out double a) ? a - (_drawnG54 ?? _table.GetValueOrDefault(54)) : 0)
            + (_drawnExternal is double external ? _table.GetValueOrDefault(0) - external : 0);

        /// <summary>The zero of the drawing, from that of the machine.</summary>
        public double OnMachine => (_drawnG54 ?? _table.GetValueOrDefault(54)) + (_drawnExternal ?? _table.GetValueOrDefault(0));
    }

    private static void SayLateAngle(int line, State s) =>
        s.InfoOnce("g54-angle-late", line, "G54 gets its angle here, after the first moves. What the machine had before is not known: 0° is assumed for them.");

    private sealed class RotaryState(RotaryTable table)
    {
        public RotaryTable Table { get; } = table;

        /// <summary>Where the table is, degrees from the zero of G54, and where the next move takes it.</summary>
        public double A { get; set; }
        public double Target { get; set; }

        /// <summary>How far G91 takes it in each repeat of a cycle.</summary>
        public double Step { get; set; }

        /// <summary>The A of the work offsets that the program sets.</summary>
        public WorkAngles Work { get; } = new();

        /// <summary>From the zero of the drawing to that of a work offset.</summary>
        public double ZeroOf(int code) => Work.ZeroOf(code) + LocalShift + G92Shift;

        /// <summary>G52 A, and what G92 A shifts, for all work offsets.</summary>
        public double LocalShift { get; set; }
        public double G92Shift { get; set; }

        public bool Turns => Math.Abs(Target - A) > 1e-9;

        /// <summary>Haas G107: Y runs round this cylinder, from the G107 on.</summary>
        public RotaryWrap? Wrap { get; set; }
    }

    private sealed partial class State
    {
        /// <summary>The rotary table, once the program has an A.</summary>
        public RotaryState? Rotary { get; set; }

        /// <summary>The next move turns the table.</summary>
        public bool TurnsTable => Rotary is { Turns: true } || Axes is { Turns: true };

        /// <summary>A move with where the table is during it.</summary>
        private Move Turned(Move move)
        {
            if (Axes is { } axes)
                return OnAxes(move, axes);
            if (Rotary is not { } rotary || Tilt is not null)
                return move;
            if (rotary.Wrap is { } wrap)
            {
                rotary.A = rotary.Target = wrap.Angle(move.End.Y);
                return move with { Turn = new RotaryAngle(0, 0, rotary.Table, 0, 0, wrap) };
            }
            var (from, to) = (rotary.A, rotary.Target);
            rotary.A = to;
            double minutes = FeedMode == InverseTimeFeed && Feed > 0 && !move.IsRapid ? 1 / Feed : 0;
            // Head up at its home, the part turns clear of the tool, however large it is.
            bool home = move.IsRapid && from != to && HeadHomeAtStart && Math.Min(move.Start.Z, move.End.Z) >= SafeZ - Shift.Z - 1e-6;
            return move with
            {
                Turn = new RotaryAngle(from, to, rotary.Table, minutes, _haasFeed ? 0 : Inch ? 25.4 : 1),
                NotCutting = move.NotCutting || home,
            };
        }

        private bool _haasFeed;

        /// <summary>A bar whose middle the program gives, where it does not say where the table is: a chuck holds it round its axis.</summary>
        public StockBox? BarOfTable => Settings is { Rotary: null, StockOnAxis: false, Stock: { Shape: StockShape.Bar } bar } ? bar : null;

        public RotaryState StartRotary(bool haas)
        {
            _haasFeed = haas;
            return Rotary = new RotaryState(Settings?.Rotary ?? (BarOfTable is { } bar ? new RotaryTable(bar.CentreY, bar.CentreZ) : new RotaryTable()));
        }
    }

    /// <summary>The controls whose A is simulated.</summary>
    private bool HasRotary(State s) =>
        !s.IsWire && !_dialect.Turning && !_dialect.HeidenhainCycles && !_dialect.PhilipsCycles && !_dialect.LinuxCnc && !s.HasTilted && s.Axes is null;

    /// <summary>
    /// The A of a block. True when it is a place to go to with the moves of the block; what G28, G53 and G10 do with it is done where they are.
    /// </summary>
    private bool RotaryWord(Word word, List<int> gCodes, int line, State s)
    {
        var rotary = s.Rotary ?? s.StartRotary(_dialect.HaasRules == true);
        if (gCodes.Contains(100) || gCodes.Contains(280) || gCodes.Contains(300) || gCodes.Contains(530) || gCodes.Contains(1070))
            return false;
        if (gCodes.Contains(520) && rotary.Wrap is null)
        {
            rotary.LocalShift = Angle(word);
            return false;
        }
        if (gCodes.Contains(920) && rotary.Wrap is null)
        {
            // The table stays where it is and gets this angle; a G92 ends the G52 of its axes (Fanuc B-64604EN §7.3, Haas 2025 manual, p. 385).
            rotary.LocalShift = 0;
            rotary.G92Shift += rotary.A - Angle(word) - rotary.ZeroOf(s.WorkCode);
            return false;
        }
        if (rotary.Wrap is not null)
        {
            s.Warning(line, "A while G107 lays Y round the cylinder: the axis turns with Y already; this A is left out.");
            return false;
        }
        double a = Angle(word);
        if (a != 0)
            SayWhereTheTableIs(line, s);
        rotary.Step = s.Absolute ? 0 : a;
        rotary.Target = s.Absolute ? a + rotary.ZeroOf(s.WorkCode) : rotary.A + a;
        if (s.Motion != MotionRapid && s.Cycle == 0 && rotary.Turns && _dialect.HaasRules == true && s.FeedMode != InverseTimeFeed)
            s.InfoOnce("rotary-feed", line, "The feed of a move that turns A is taken as the speed of the tool on the part. The control reckons it with the diameter of its Setting 34, so its time may differ; with G93 the time is exact.");
        return true;
    }

    private static void SayWhereTheTableIs(int line, State s)
    {
        if (s.BarOfTable is { } bar)
            s.InfoOnce("rotary", line, $"A is read as a rotary table that turns the part: its axis is assumed in the middle of the bar, at Y{bar.CentreY:0.###} Z{bar.CentreZ:0.###} mm, and A90 brings the front of the part (-Y) up to the tool. If it is not so, write where the axis is, such as (CUTSIGHT ROTARY Y0 Z-25), with REVERSED when the table turns the other way.");
        else if (s.Settings?.Rotary is null)
            s.InfoOnce("rotary", line, "A is read as a rotary table that turns the part: its axis along X is assumed at Y0 Z0 of G54, and A90 brings the front of the part (-Y) up to the tool. If it is not so, write where the axis is, such as (CUTSIGHT ROTARY Y0 Z-25), with REVERSED when the table turns the other way.");
    }

    /// <summary>
    /// Haas G107 on a mill (manual 2025, p. 391): from here on Y runs round a cylinder about A, of radius R or diameter Q; alone it ends that.
    /// </summary>
    private void CylindricalMapping(Dictionary<char, Word> words, int line, State s)
    {
        EndMapping(line, s);
        bool about(char axis) => words.ContainsKey(axis);
        if (!about('R') && !about('Q'))
        {
            if ("XYZABC".Any(about))
                s.Error(line, "G107 without R, the radius of the cylinder, or Q, its diameter: what the control takes from its settings is not known here; the moves are shown flat.");
            return;
        }
        double radius = words.TryGetValue('R', out var r) ? Length(r, s) : Length(words['Q'], s) / 2;
        if (about('X') || about('Z') || about('B') || about('C') || !HasRotary(s))
        {
            s.Error(line, "G107 is simulated with Y laid round the A axis only: the moves are shown flat, not on the cylinder.");
            return;
        }
        if (radius <= 0)
        {
            s.Error(line, "G107: the radius of the cylinder has to be more than 0; the moves are shown flat.");
            return;
        }
        if (s.Compensation != CutterCompensation.Off)
            s.Error(line, "G107 while G41 / G42 is on: cancel the compensation with G40 first.");
        var rotary = s.Rotary ?? s.StartRotary(true);
        SayWhereTheTableIs(line, s);
        if ((words.TryGetValue('Y', out var y) && Math.Abs(Length(y, s) - s.Position.Y) > 1e-6)
            || (words.TryGetValue('A', out var a) && Math.Abs(Angle(a) + rotary.ZeroOf(s.WorkCode) - rotary.A) > 1e-6))
            s.Warning(line, "G107 with a Y or an A other than where the machine is: the manual does not say what the control does with it. Here the mapping begins where the tool is.");
        rotary.Wrap = new RotaryWrap(radius, s.Transform.Apply(s.Position).Y, rotary.A, rotary.Table);
        rotary.Target = rotary.A;
        s.WarnOnce("g107", line, $"G107: Y is laid round a cylinder of radius {radius / (s.Inch ? 25.4 : 1):0.###} about the A axis from here on, so that the drawing is not mirrored on the part (the manual shows no example of the direction). Try it on the machine above the part first.");
    }

    /// <summary>The end of G107: the machine's Y is where the mapping began, and the table where it brought it.</summary>
    private static void EndMapping(int line, State s)
    {
        if (s.Rotary is not { Wrap: { } wrap })
            return;
        if (s.Compensation != CutterCompensation.Off)
            s.Error(line, "G107 while G41 / G42 is on: cancel the compensation with G40 first.");
        s.Rotary.Wrap = null; // A is where the last move brought it
        s.Position = s.ToProgram(s.Transform.Apply(s.Position) with { Y = wrap.Y });
    }

    /// <summary>With G107 the zero in Z is often on top of the bar: then the cuts are near Z0, deep inside the cylinder that is assumed about Z0.</summary>
    private static void CheckMapping(State s)
    {
        if (s.Settings?.Rotary is not null)
            return;
        double unit = s.Inch ? 25.4 : 1;
        foreach (var move in s.Moves)
        {
            if (move.Turn?.Wrap is { } wrap && !move.IsRapid && Math.Min(move.Start.Z, move.End.Z) < wrap.Radius / 2)
            {
                s.WarnOnce("g107-zero", move.Line, $"G107: this cut is at Z{Math.Min(move.Start.Z, move.End.Z) / unit:0.###}, far inside the cylinder of radius {wrap.Radius / unit:0.###}. The zero in Z is probably on top of the part, not on the rotary axis: write (CUTSIGHT ROTARY Y0 Z{-wrap.Radius / unit:0.###}) into the program.");
                return;
            }
        }
    }

    /// <summary>G28 and G53 with A: the table goes to its own zero, or to a place counted from it.</summary>
    private void RotaryHome(Dictionary<char, Word> words, bool toPlace, int line, State s)
    {
        if (s.Axes is { } axes)
            AxesHome(words, toPlace, line, s, axes);
        if (!words.TryGetValue('A', out var word) || s.Rotary is not { } rotary)
            return;
        if (rotary.Wrap is not null)
        {
            s.Warning(line, "A goes to a place of the machine while G107 is on: the mapping ends here.");
            EndMapping(line, s);
        }
        rotary.Target = (toPlace ? Angle(word) : 0) - rotary.Work.OnMachine;
        Rotate(line, s);
    }

    /// <summary>The table turns and nothing else moves.</summary>
    private static void Rotate(int line, State s)
    {
        if (s.Moves.Count == 0)
            s.Rotary!.A = s.Rotary.Target;
        else
            AddLinear(MoveKind.Rapid, s.Position, line, s);
    }

    private static void TellManyTurns(double turns, int line, State s)
    {
        if (turns > RotaryPath.MostTurns)
            s.Error(line, $"A rotary axis turns {turns:0} times in one move: look at its number. The move is only drawn roughly.");
    }

    /// <summary>The same for a mill with five axes.</summary>
    private static IReadOnlyList<Move> PlaceAxes(IReadOnlyList<Move> path, State s)
    {
        if (!s.Moves.Exists(m => m.Step is not null))
            return path;
        foreach (var move in s.Moves)
        {
            if (move.Step is { } step)
                TellManyTurns(Math.Max(Math.Abs(step.To.Turn - step.From.Turn), Math.Abs(step.To.Tilt - step.From.Tilt)) / 360, move.Line, s);
        }
        var placed = AxesPath.Place(path);
        for (int i = 0; i < s.Moves.Count; i++)
            s.Moves[i] = AxesPath.PlaceWhole(s.Moves[i]);
        return placed;
    }

    /// <summary>The moves of a program with a rotary table where they are on the part; the programmed ones too.</summary>
    private static IReadOnlyList<Move> PlaceRotary(IReadOnlyList<Move> path, State s)
    {
        if (!s.Moves.Exists(m => m.Turn is not null))
            return path;
        foreach (var move in s.Moves)
            TellManyTurns(RotaryPath.TurnsOf(move), move.Line, s);
        var placed = RotaryPath.Place(path);
        for (int i = 0; i < s.Moves.Count; i++)
            s.Moves[i] = RotaryPath.PlaceWhole(s.Moves[i]);
        return placed;
    }
}
