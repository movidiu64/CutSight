using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// A mill with a rotary table, the A axis (Fanuc, Haas): the part is indexed to an angle, or turns while the tool cuts. The program is read in
/// the coordinates of the machine; <see cref="RotaryPath"/> lays the moves on the part once compensation is worked out.
/// </summary>
public sealed partial class Interpreter
{
    private sealed class RotaryState(RotaryTable table)
    {
        public RotaryTable Table { get; } = table;

        /// <summary>Where the table is, degrees from the zero of G54, and where the next move takes it.</summary>
        public double A { get; set; }
        public double Target { get; set; }

        /// <summary>How far G91 takes it in each repeat of a cycle.</summary>
        public double Step { get; set; }

        /// <summary>The A of the work offsets that the program sets, degrees.</summary>
        public Dictionary<int, double> Work { get; } = [];

        /// <summary>From the zero of G54 to that of another work offset; its own offset does not count, as everything is drawn from it.</summary>
        public double ZeroOf(int code) => Work.TryGetValue(code, out double a) ? a - Work.GetValueOrDefault(54) : 0;

        public bool Turns => Math.Abs(Target - A) > 1e-9;
    }

    private sealed partial class State
    {
        /// <summary>The rotary table, once the program has an A.</summary>
        public RotaryState? Rotary { get; set; }

        /// <summary>The next move turns the table.</summary>
        public bool TurnsTable => Rotary is { Turns: true };

        /// <summary>A move with where the table is during it.</summary>
        private Move Turned(Move move)
        {
            if (Rotary is not { } rotary || Tilt is not null)
                return move;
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

        public RotaryState StartRotary(bool haas)
        {
            _haasFeed = haas;
            return Rotary = new RotaryState(Settings?.Rotary ?? new RotaryTable());
        }
    }

    /// <summary>The controls whose A is simulated.</summary>
    private bool HasRotary(State s) =>
        !s.IsWire && !_dialect.Turning && !_dialect.HeidenhainCycles && !_dialect.PhilipsCycles && !_dialect.LinuxCnc && !s.HasTilted;

    /// <summary>
    /// The A of a block. True when it is a place to go to with the moves of the block; what G28, G53 and G10 do with it is done where they are.
    /// </summary>
    private bool RotaryWord(Word word, List<int> gCodes, int line, State s)
    {
        var rotary = s.Rotary ?? s.StartRotary(_dialect.HaasRules == true);
        if (gCodes.Contains(100) || gCodes.Contains(280) || gCodes.Contains(300) || gCodes.Contains(530))
            return false;
        if (gCodes.Contains(520) || gCodes.Contains(920))
        {
            s.WarnOnce("rotary-shift", line, "A with G52 or G92 is not simulated: the zero of the table stays where it was.");
            return false;
        }
        double a = Angle(word);
        if (s.Settings?.Rotary is null && a != 0)
            s.InfoOnce("rotary", line, "A is read as a rotary table that turns the part: its axis along X is assumed at Y0 Z0 of G54, and A90 brings the front of the part (-Y) up to the tool. If it is not so, write where the axis is, such as (CUTSIGHT ROTARY Y0 Z-25), with REVERSED when the table turns the other way.");
        rotary.Step = s.Absolute ? 0 : a;
        rotary.Target = s.Absolute ? a + rotary.ZeroOf(s.WorkCode) : rotary.A + a;
        if (s.Motion != MotionRapid && s.Cycle == 0 && rotary.Turns && _dialect.HaasRules == true && s.FeedMode != InverseTimeFeed)
            s.InfoOnce("rotary-feed", line, "The feed of a move that turns A is taken as the speed of the tool on the part. The control reckons it with the diameter of its Setting 34, so its time may differ; with G93 the time is exact.");
        return true;
    }

    /// <summary>G28 and G53 with A: the table goes to its own zero, or to a place counted from it.</summary>
    private void RotaryHome(Dictionary<char, Word> words, bool toPlace, int line, State s)
    {
        if (!words.TryGetValue('A', out var word) || s.Rotary is not { } rotary)
            return;
        rotary.Target = (toPlace ? Angle(word) : 0) - rotary.Work.GetValueOrDefault(54);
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

    /// <summary>The moves of a program with a rotary table where they are on the part; the programmed ones too.</summary>
    private static IReadOnlyList<Move> PlaceRotary(IReadOnlyList<Move> path, State s)
    {
        if (!s.Moves.Exists(m => m.Turn is not null))
            return path;
        var placed = RotaryPath.Place(path);
        for (int i = 0; i < s.Moves.Count; i++)
            s.Moves[i] = RotaryPath.PlaceWhole(s.Moves[i]);
        return placed;
    }
}
