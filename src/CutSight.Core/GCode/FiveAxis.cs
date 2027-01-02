using System.Text.RegularExpressions;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// Mills with five axes: a tilting axis (A or B) and C, as tables or as heads; and those with one rotary axis other than a table A, which
/// <see cref="RotaryState"/> does. Tool centre point control (Fanuc G43.4 / G43.5, Haas G234, Heidenhain M128), the zero carried round with the part
/// (Haas G254), and the rotary axes turned square to a tilted plane (G53.1, G253, PLANE … TURN). After the operator's manuals Fanuc B-64484EN/05,
/// chapter 22, Haas Mill NGC 2025, 7.1.68 to 7.1.73, and TNC 640 ISO 9/2016, 12.2 to 12.5. The part stands still in the view; <see cref="AxesPath"/>
/// lays the moves on it once compensation is worked out.
/// </summary>
public sealed partial class Interpreter
{
    private sealed class AxesState(MachineAxes axes)
    {
        public MachineAxes Axes { get; } = axes;

        /// <summary>The program says how the machine is built; else it is assumed, with the axes through the zero of G54.</summary>
        public bool Given => !Axes.Assumed;

        /// <summary>Where the axes are, degrees from the zeros of G54, and where the next move takes them.</summary>
        public AxisAngles At { get; set; }
        public AxisAngles Target { get; set; }

        /// <summary>How far G91 takes them in each repeat of a cycle.</summary>
        public AxisAngles Step { get; set; }

        /// <summary>The control holds the tip on the programmed path while the axes turn: the coordinates are those of the part.</summary>
        public bool HoldsTip { get; set; }

        /// <summary>That begins after the block being read (G43.4), or ends after it (M129).</summary>
        public bool? HoldsNext { get; set; }

        /// <summary>I, J, K are the direction of the tool (G43.5).</summary>
        public bool ByVector { get; set; }

        /// <summary>Heidenhain TCPM with AXIS SPAT: A, B, C are spatial angles.</summary>
        public bool ByPlaneAngles { get; set; }

        /// <summary>Haas G254: the zero goes round with the part.</summary>
        public bool CarriesZero { get; set; }

        /// <summary>Heidenhain M126: a rotary axis goes the shorter way round.</summary>
        public bool Shorter { get; set; }

        /// <summary>A tilted plane is in force, even when it is not tilted (G68.2 with zeros).</summary>
        public bool HasPlane { get; set; }

        /// <summary>The height of the machine the head has gone home to; null once it has left it.</summary>
        public double? Home { get; set; }

        /// <summary>The highest place of the machine a move has gone to.</summary>
        public double Highest { get; set; } = double.NegativeInfinity;

        /// <summary>The angles of the work offsets that the program sets, by axis, and of G52 and G92 for all of them, degrees.</summary>
        public Dictionary<char, WorkAngles> Work { get; } = new() { ['A'] = new(), ['B'] = new(), ['C'] = new() };
        public Dictionary<char, double> Local { get; } = [];
        public Dictionary<char, double> Shifted { get; } = [];

        /// <summary>From the zero of the drawing to that of a work offset.</summary>
        public double ZeroOf(int code, char axis) => Work[axis].ZeroOf(code) + Local.GetValueOrDefault(axis) + Shifted.GetValueOrDefault(axis);

        public bool Turns => !Target.IsNear(At);

        public AxisAngles With(AxisAngles at, char axis, double angle) => axis == 'C' ? at with { Turn = angle } : at with { Tilt = angle };
    }

    private sealed partial class State
    {
        /// <summary>The rotary axes of a mill with five of them, or with one that is not a table A.</summary>
        public AxesState? Axes { get; set; }

        private AxesSpace Space => Tilt is not null || Axes!.HoldsTip ? AxesSpace.Part : Axes.CarriesZero ? AxesSpace.Carried : AxesSpace.Machine;

        /// <summary>What Tilt puts in the coordinates of the part, or what the machine does without it.</summary>
        private Vec3 ShownOnPart(Vec3 shown) =>
            Tilt is not null ? Tilt.Map.Apply(shown) : Axes is { } axes ? AxesStep.OnPart(shown, axes.At, axes.Axes, Space, Shift) : shown;

        private Vec3 PartAsShown(Vec3 onPart) =>
            Tilt is not null ? Tilt.Map.Inverse().Apply(onPart) : Axes is { } axes ? AxesStep.FromPart(onPart, axes.At, axes.Axes, Space, Shift) : onPart;

        /// <summary>Changes what the coordinates are counted from; the tool stays where it is on the part.</summary>
        public void Recount(Action change)
        {
            var here = OnPart();
            change();
            StandAt(here);
        }

        /// <summary>A move with where the rotary axes are during it.</summary>
        private Move OnAxes(Move move, AxesState axes)
        {
            var (from, to, space) = (axes.At, axes.Target, Space);
            axes.At = to;
            double minutes = FeedMode == InverseTimeFeed && Feed > 0 && !move.IsRapid ? 1 / Feed : 0;
            var step = new AxesStep(from, to, axes.Axes, space, Shift, minutes, _haasFeed ? 0 : Inch ? 25.4 : 1);
            var start = axes.Axes.OnMachine(step.OnPart(Tilt?.Map.Apply(move.Start + Shift) ?? move.Start + Shift, from), from);
            var end = axes.Axes.OnMachine(step.OnPart(Tilt?.Map.Apply(move.End + Shift) ?? move.End + Shift, to), to);
            return Watched(move, axes, step, start.Z, end.Z) with { Step = step };
        }

        /// <summary>What is known of a move: it does not touch anything at the height of the home, and it cannot be checked where the place of the axes is not known.</summary>
        private Move Watched(Move move, AxesState axes, AxesStep step, double startZ, double endZ)
        {
            var (from, to) = (step.From, step.To);
            bool home = move.IsRapid && HeadHomeAtStart && axes.Home is double height && Math.Min(startZ, endZ) >= height - 1e-6;
            if (!home)
                axes.Home = null;
            axes.Highest = Math.Max(axes.Highest, Math.Max(startZ, endZ));
            if (home || move.NotCutting)
                return move with { NotCutting = true };
            bool turned = !from.IsNear(default) || !to.IsNear(default);
            if (Tilt is null && (!turned || step.Space == AxesSpace.Part))
                return CheckSide(move, axes, to);
            if (step.Space == AxesSpace.Part)
            {
                if (!move.IsRapid && !axes.HoldsTip && (axes.Axes.ToolAxis(to) - ToolAxis).Length > 1e-3)
                    WarnOnce($"axes-square-{SettledTilts}", move.Line, "The tool does not stand square on the tilted plane here: the rotary axes have not been turned to it (G53.1 on Fanuc, G253 on Haas, TURN, MOVE or the axes with L on Heidenhain). It is drawn as it stands.", DiagnosticSeverity.Error);
                return move;
            }
            bool leans = axes.Axes.HasHead && (from.Tilt != 0 || to.Tilt != 0);
            if (leans)
            {
                if (move.IsRapid)
                    WarnOnce("axes-head-rapid", move.Line, "Moves with the head tilted and without tool centre point control: where the tip goes depends on the length of the tool and of the head, which are not known. They are drawn as if the tip were at the programmed place, and are not checked for contact.");
                else
                    WarnOnce("axes-head", move.Line, "This cuts with the head tilted and without tool centre point control or a tilted plane: where the tip is depends on the length of the tool and of the head, which are not known. It is drawn as if the tip were at the programmed place.", DiagnosticSeverity.Error);
                return move with { NotCutting = move.IsRapid };
            }
            if (axes.Given || step.Space == AxesSpace.Carried)
                return move;
            if (!move.IsRapid)
            {
                WarnOnce("axes-centre", move.Line, "This cuts with a rotary table turned and with coordinates of the machine: where it is on the part depends on where the rotary axes are. They are assumed through the zero of G54. Write where they are, such as (CUTSIGHT AXES A TABLE Y0 Z-50 C TABLE X0 Y0).");
                return move;
            }
            InfoOnce("axes-rapid", move.Line, "Rapids with a rotary table turned and with coordinates of the machine are not checked for contact, as the place of the rotary axes is not given: write it, such as (CUTSIGHT AXES A TABLE Y0 Z-50 C TABLE X0 Y0).");
            return move with { NotCutting = true };
        }

        /// <summary>G41 and G42 work in X and Y; beside a tool that leans that is another place.</summary>
        private Move CheckSide(Move move, AxesState axes, AxisAngles at)
        {
            if (move.Compensation != CutterCompensation.Off && !move.IsRapid && Math.Abs(at.Tilt) > 1e-6)
                WarnOnce("axes-side", move.Line, "G41 / G42 with a tilted tool and tool centre point control: the offset is drawn in X and Y, not at right angles to the tool. Compensation in space is not simulated.", DiagnosticSeverity.Error);
            return move;
        }

        /// <summary>How many tilted planes there have been: what is wrong with one is said for each.</summary>
        public int SettledTilts { get; private set; }

        private void Store(Move move, Vec3 shift)
        {
            Moves.Add(move);
            MoveShifts.Add(shift);
            NoteStates();
            var mode = new ModalState(!Absolute, WorkCode, Cycle, ActiveD, Condition, Turn,
                LengthOn && LengthRegister != 0 && !IsWire ? LengthRegister : null) { SetAt = SetAtOf(move), TailstockBack = TailstockBack,
                SpindleCode = Lathe?.Second is { Active: true, Codes: var codes } ? codes.Turn ?? (Turn == SpindleTurn.Stopped ? null : 3) : 3 };
            Modes.Add(Modes.Count > 0 && Modes[^1] == mode ? Modes[^1] : mode); // the same instance while nothing changes
        }

        /// <summary>A move between two places of the machine, whatever the coordinates of the program are.</summary>
        private void MoveOnMachine(Vec3 from, Vec3 to, AxisAngles angles, MoveKind kind, int line, bool isKnown)
        {
            var axes = Axes!;
            var step = new AxesStep(axes.At, angles, axes.Axes, AxesSpace.Machine, default, 0, Inch ? 25.4 : 1);
            var move = new Move(Moves.Count, line, kind, from, to, Vec3.Zero, Plane.XY, kind == MoveKind.Rapid ? 0 : MinuteFeed(line), Tool, Spindle, CutterCompensation.Off,
                NotCutting: !isKnown) { Step = step };
            bool home = HeadHomeAtStart && axes.Home is double height && Math.Min(from.Z, to.Z) >= height - 1e-6;
            if (!home)
                axes.Home = null;
            axes.Highest = Math.Max(axes.Highest, Math.Max(from.Z, to.Z));
            Store(home ? move with { NotCutting = true } : move, Vec3.Zero);
            axes.At = axes.Target = angles;
        }

        /// <summary>The rotary axes turn and the slides stand still.</summary>
        public void TurnTo(AxisAngles angles, int line, MoveKind kind = MoveKind.Rapid)
        {
            var axes = Axes!;
            if (Moves.Count == 0)
            {
                axes.At = axes.Target = angles;
                return;
            }
            axes.Target = axes.At;
            if (axes.At.IsNear(angles))
                return;
            var place = axes.Axes.OnMachine(OnPart(), axes.At);
            bool isKnown = axes.Given && !axes.Axes.HasHead;
            if (!isKnown && axes.Home is null)
                InfoOnce("axes-turn", line, axes.Axes.HasHead
                    ? "How the tip swings when the head turns depends on the length of the tool and of the head: this turn is not checked for contact."
                    : "The rotary axes turn with the tool over the part: where they are is not given, so this turn is not checked for contact. Write it, such as (CUTSIGHT AXES A TABLE Y0 Z-50 C TABLE X0 Y0).");
            MoveOnMachine(place, place, angles, kind, line, isKnown);
            StandAt(axes.Axes.OnPart(place, axes.At));
        }

        /// <summary>The rotary axes turn while the tool stays on its place of the part, or a point further up along it does.</summary>
        /// <param name="up">How far that point is above the tip, mm.</param>
        public void TurnAbout(AxisAngles angles, double up, MoveKind kind, int line)
        {
            var axes = Axes!;
            if (Moves.Count == 0)
            {
                axes.At = axes.Target = angles;
                return;
            }
            var (from, still) = (axes.At, OnPart() + axes.Axes.ToolAxis(axes.At) * up);
            var held = axes.HoldsTip;
            axes.HoldsTip = true;
            int count = up == 0 ? 1 : (int)Math.Clamp(Math.Ceiling(from.To(angles) / 5), 1, 200);
            for (int i = 1; i <= count; i++)
            {
                axes.Target = AxisAngles.Lerp(from, angles, (double)i / count);
                var tip = still - axes.Axes.ToolAxis(axes.Target) * up;
                AddLinear(kind, ToProgram(PartAsShown(tip) - Shift), line, this);
            }
            Recount(() => axes.HoldsTip = held);
        }

        /// <summary>The head goes home along the Z of the machine, however the axes stand.</summary>
        public void GoHomeOnMachine(int line)
        {
            var axes = Axes!;
            double height = Math.Max(SafeZ, axes.Highest + 25);
            if (Moves.Count == 0)
            {
                Position = Position with { Z = SafeZ - Shift.Z };
                axes.Home = SafeZ;
                return;
            }
            if (axes.Home is not null)
                return;
            var place = axes.Axes.OnMachine(OnPart(), axes.At);
            axes.Target = axes.At;
            bool isKnown = axes.At.IsNear(default) || axes.HoldsTip || Tilt is not null || axes.Given;
            if (ProbeStartAbove(place) is { } start && start.Z < height)
            {
                MoveOnMachine(place, start, axes.At, MoveKind.Rapid, line, isKnown: false); // back out of a probing move, without contact
                place = start;
            }
            MoveOnMachine(place, place with { Z = height }, axes.At, MoveKind.Rapid, line, isKnown);
            StandAt(axes.Axes.OnPart(place with { Z = height }, axes.At));
            axes.Home = height;
        }
    }

    private static readonly Regex AxisLetter = new(@"(?<![A-Z#\[,])([ABC])\s*=?\s*[-+]?\s*(?:[\d.#\[]|Q\s*\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex MacroArguments = new(@"G\s*0*6[56](?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex HeidenhainTilt = new(@"(?<![A-Z])G\s*0*80(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex HoldsTheTip = new(@"(?<![A-Z])G\s*0*(?:43\.[45]|234|53\.6)(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex HoldsTheTipByM = new(@"(?<![A-Z])M\s*0*128(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex TurnsBothAxes = new(@"(?<![A-Z])G\s*0*(?:43\.5|53\.[16]|253)(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The rotary axes of the machine, before the first block: those of the CUTSIGHT comment, else the ones the program has words for. A program
    /// with A alone keeps to the table of <see cref="RotaryState"/>, and one that only tilts its working plane has no rotary axes of its own.
    /// </summary>
    private void StartAxes(string[] lines, State s)
    {
        if (s.IsWire || _dialect.Turning || _dialect.PhilipsCycles || _dialect.LinuxCnc)
            return;
        var letters = new List<char>();
        bool holds = false, both = _heidenhain?.Vectors.Count > 0;
        int first = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            string code = CodeOf(lines[i]);
            if (code.Length == 0 || MacroArguments.IsMatch(code))
                continue;
            int before = letters.Count;
            if (!(_dialect.HeidenhainCycles && HeidenhainTilt.IsMatch(code)))
                letters.AddRange(AxisLetter.Matches(code).Select(m => char.ToUpperInvariant(m.Groups[1].Value[0])));
            bool here = (_dialect.HeidenhainCycles ? HoldsTheTipByM : HoldsTheTip).IsMatch(code);
            holds |= here;
            both |= !_dialect.HeidenhainCycles && TurnsBothAxes.IsMatch(code);
            if (first < 0 && (here || letters.Skip(before).Any(l => l != 'A' || _dialect.HeidenhainCycles)))
                first = i;
        }
        bool has(char letter) => letters.Contains(letter);
        if (s.Settings?.Axes is { } own)
        {
            s.StartAxes(new AxesState(own), _dialect.HaasRules == true);
            return;
        }
        if (!has('B') && !has('C') && !holds && !(has('A') && _dialect.HeidenhainCycles))
            return;
        if (_heidenhain?.SpatialTips.Count > 0)
            (letters, both) = (['A'], true); // its angles are those of the plane, not of the axes
        char tilt = has('B') && !(has('A') && letters.IndexOf('A') < letters.IndexOf('B')) ? 'B' : 'A';
        if (has('A') && has('B') && !has('C'))
            return; // another machine: that B is not simulated is said where it stands
        bool tilts = has(tilt) || both, turns = has('C') || both;
        if (!tilts && !turns)
            return; // tool centre point control, and nothing that turns
        var table = tilt == 'A' ? s.Settings?.Rotary : null;
        var axes = new MachineAxes(tilts ? new RotaryAxis(tilt, Centre: new Vec3(0, table?.Y ?? 0, table?.Z ?? 0), Reversed: table?.Reversed ?? false) : null, turns ? new RotaryAxis('C') : null) { Assumed = true };
        s.StartAxes(new AxesState(axes), _dialect.HaasRules == true);
        LocalText which = tilts && turns ? (LocalText)$"{tilt} and C are read as rotary tables, C on top of {tilt}" : $"{(tilts ? tilt : 'C')} is read as a rotary table";
        s.InfoOnce("axes", Math.Max(first, 0), $"{which}, through the zero of G54; positive angles as in ISO 841. With tool centre point control the path on the part does not depend on where they are, otherwise it does. If the machine is another one, write it, such as (CUTSIGHT AXES {(tilts ? tilt : 'A')} TABLE {(tilt == 'B' ? 'X' : 'Y')}0 Z-50 C TABLE X0 Y0), with HEAD for an axis that turns the tool.");
    }

    private sealed partial class State
    {
        public void StartAxes(AxesState axes, bool haas)
        {
            (Axes, _haasFeed) = (axes, haas);
            if (HeadHomeAtStart)
                axes.Home = SafeZ;
        }
    }

    /// <summary>
    /// A, B or C of a block on a mill with five axes. True when it is a place to go to with the moves of the block; what G28, G53 and G10 do with it is
    /// done where they are.
    /// </summary>
    private bool AxisWord(char letter, Word word, List<int> gCodes, int line, State s, AxesState axes)
    {
        if (axes.ByPlaneAngles && axes.HoldsTip && !gCodes.Contains(530))
            return true; // not angles of the axes
        if (axes.Axes[letter] is not { } axis)
        {
            if (Math.Abs(word.Value) < 1e-9)
                return false;
            s.WarnOnce($"axis{letter}", line, axes.Given
                ? $"The machine of the CUTSIGHT AXES comment has no {letter} axis: this {letter} is left out."
                : axes.Axes.Tilt is null ? $"{letter} is not taken for an axis of this program: it is left out. If the machine has it, write its axes in a comment, such as (CUTSIGHT AXES A TABLE Y0 Z-50 C TABLE X0 Y0)."
                : (LocalText)$"{letter} together with {axes.Axes.Tilt.Letter} is not simulated: a mill with five axes has one of A and B, and C. This {letter} is left out.", DiagnosticSeverity.Error);
            return false;
        }
        double angle = Angle(word);
        if (gCodes.Contains(100) || gCodes.Contains(280) || gCodes.Contains(300) || gCodes.Contains(530) || gCodes.Contains(1070))
            return false;
        if (gCodes.Contains(520))
        {
            axes.Local[letter] = angle;
            return false;
        }
        if (gCodes.Contains(920))
        {
            // The axis stays where it is and gets this angle; a G92 ends the G52 of its axes (Fanuc B-64604EN §7.3, Haas 2025 manual, p. 385).
            if (!_dialect.HeidenhainCycles)
                axes.Local[letter] = 0;
            axes.Shifted[letter] = axes.Shifted.GetValueOrDefault(letter) + axes.Axes.AngleOf(letter, axes.At) - angle - axes.ZeroOf(s.WorkCode, letter);
            return false;
        }
        bool absolute = s.Absolute && _heidenhain?.IncrementalByLine.GetValueOrDefault(line)?.Contains(letter) != true;
        double at = axes.Axes.AngleOf(letter, axes.At), to = absolute ? angle + axes.ZeroOf(s.WorkCode, letter) : at + angle;
        if (axes.Shorter && absolute)
            to = at + Math.IEEERemainder(to - at, 360);
        if (axes.HoldsTip && s.Motion == MotionRapid && _dialect.HaasRules == true && Math.Abs(to - at) > 1e-9)
            s.WarnOnce("axes-haas-rapid", line, "A rapid that turns an axis under G234: Haas does not hold the tip on its path meanwhile (2025, p. 415), so the tool may go another way than drawn. Turn the axes with G01, or before G234.");
        axes.Step = axes.With(axes.Step, letter, absolute ? 0 : angle);
        axes.Target = axes.With(axes.Target, letter, to);
        CheckTravel(axis, to, line, s);
        if (axes.HoldsTip && s.Motion != MotionRapid && Math.Abs(to - at) > 180 + 1e-6)
            s.WarnOnce("axes-far", line, $"{letter} turns {Math.Abs(to - at):0.#}° in one cutting move. A control that takes the shorter way round (roll-over) turns {Math.Abs(Math.IEEERemainder(to - at, 360)):0.#}° instead, and the tool leans another way meanwhile: check which one the machine does.");
        return true;
    }

    private static void CheckTravel(RotaryAxis axis, double angle, int line, State s)
    {
        if (!axis.Reaches(angle))
            s.Error(line, $"{axis.Letter}{angle:0.###} is outside the travel of the axis ({axis.Min?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? "…"} to {axis.Max?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? "…"}).");
    }

    /// <summary>What the words of a block do with the rotary axes before its moves. True when the moves of the block turn them.</summary>
    private bool TurnAxes(Dictionary<char, Word> words, List<int> gCodes, bool turns, int line, State s, AxesState axes)
    {
        bool isPlain = !gCodes.Exists(g => g is 100 or 280 or 300 or 530 or 520 or 920 or 682 or 683 or 684 or 2680 or 531 or 536 or 2530);
        if (isPlain && axes.ByPlaneAngles && turns)
        {
            // TCPM with AXIS SPAT: the words are angles of the plane the tool stands square on.
            double At(char letter) => words.TryGetValue(letter, out var w) ? w.Value : 0;
            return PointTool(Spatial(At('A'), At('B'), At('C')).ApplyLinear(new Vec3(0, 0, 1)), line, s, axes);
        }
        if (isPlain && _heidenhain?.Vectors.GetValueOrDefault(line) is { Count: 3 } vector)
            return PointTool(new Vec3(vector[0].In(s.QValueOf), vector[1].In(s.QValueOf), vector[2].In(s.QValueOf)), line, s, axes) || turns;
        if (isPlain && axes.ByVector && axes.HoldsTip && "IJK".Any(words.ContainsKey))
        {
            if (s.Motion is MotionCw or MotionCcw && !words.ContainsKey('R'))
            {
                s.Error(line, "With G43.5 I, J and K are the direction of the tool, also on an arc: its radius is given with R (Fanuc B-64484EN/05, 22.1). The tool is drawn as it stood.");
                return turns;
            }
            double At(char letter) => words.Remove(letter, out var w) ? w.Value : 0;
            return PointTool(new Vec3(At('I'), At('J'), At('K')), line, s, axes) || turns;
        }
        if (!isPlain || !turns || axes.HoldsTip || !(axes.CarriesZero || s.Tilt is not null))
            return turns;
        // The coordinates do not follow the axes: they turn alone, and the slides go on from there.
        if (s.Tilt is not null && !_dialect.HeidenhainCycles)
            s.WarnOnce("axes-in-plane", line, "Rotary axes turned by hand in a tilted plane: Fanuc and Haas do not reckon with it. Use G53.1 (G253 on Haas) to turn them square to the plane.");
        s.TurnTo(axes.Target, line, s.Motion == MotionRapid ? MoveKind.Rapid : MoveKind.Linear);
        return false;
    }

    /// <summary>Turns the axes so that the tool stands along a direction of the coordinates in force, with the next move.</summary>
    private static bool PointTool(Vec3 direction, int line, State s, AxesState axes)
    {
        if (!s.Transform.IsIdentity)
            direction = s.Transform.ApplyLinear(direction);
        if (s.Tilt is { } tilt)
            direction = tilt.Map.ApplyLinear(direction);
        if (axes.Axes.Along(direction, axes.At) is not { } angles)
        {
            s.Error(line, "The rotary axes of this machine cannot bring the tool along this direction: it is drawn as it stood.");
            return false;
        }
        axes.Target = angles;
        return axes.Turns;
    }

    /// <summary>The rotary axes turn until the tool stands square on the tilted plane (Fanuc G53.1, Haas G253); with a distance the tool stays on its place (G53.6).</summary>
    private static AxisAngles? SquareToPlane(int line, State s, AxesState axes, TiltSign sign = TiltSign.Any)
    {
        var direction = s.Tilt?.Map.ApplyLinear(new Vec3(0, 0, 1)) ?? new Vec3(0, 0, 1);
        if (axes.Axes.Along(direction, axes.At, sign) is { } angles)
            return angles;
        s.Error(line, "The rotary axes of this machine cannot turn the tool square to this plane: they stay as they are.");
        return null;
    }

    private void StandSquare(int code, Dictionary<char, Word> words, int line, State s, AxesState axes)
    {
        if (!axes.HasPlane)
        {
            s.Error(line, code == 2530 ? "G253 without a tilted plane (G268) before it: the control stops." : (LocalText)$"{FormatG(code)} without a tilted plane (G68.2) before it: the control stops (PS5458).");
            return;
        }
        if (SquareToPlane(line, s, axes) is not { } angles)
            return;
        if (code != 536)
        {
            s.TurnTo(angles, line, s.Motion == MotionRapid ? MoveKind.Rapid : MoveKind.Linear);
            return;
        }
        // G53.6: the tip, or a point R above it, stays on its place of the part; X, Y, Z are where the tip ends.
        s.TurnAbout(angles, words.TryGetValue('R', out var r) ? Length(r, s) : 0, s.Motion == MotionRapid ? MoveKind.Rapid : MoveKind.Linear, line);
        if ("XYZ".Any(words.ContainsKey))
            AddLinear(s.Motion == MotionRapid ? MoveKind.Rapid : MoveKind.Linear, Target(words, s), line, s);
    }

    /// <summary>The codes that say what the coordinates are counted from on a mill with five axes, at the start of a block.</summary>
    private void AxesCodes(List<int> gCodes, List<int> mCodes, int line, State s, AxesState axes)
    {
        if (axes.HoldsTip && !_dialect.HeidenhainCycles && gCodes.Exists(g => g is 490 or 430 or 440))
            s.Recount(() => (axes.HoldsTip, axes.ByVector) = (false, false));
        foreach (int g in _dialect.HeidenhainCycles ? [] : gCodes)
        {
            switch (g)
            {
                case 434 or 435 or 2340:
                    // The move of this block is made with the length alone (B-64484EN/05, 22.1, p. 751): the tip is held from the next one on.
                    s.LengthOn = true;
                    (axes.HoldsNext, axes.ByVector) = (true, g == 435);
                    if (g == 2340 && axes.CarriesZero)
                        s.Error(line, "G234 cannot be used with G254 (Haas 2025, p. 418): cancel it with G255 first.");
                    if (!axes.At.IsNear(default) && !axes.HoldsTip)
                        s.InfoOnce("axes-start", line, g == 2340
                            ? "G234 starts with the rotary axes turned: some Haas mills want them at 0 there (2025, p. 414). The coordinates are taken as those of the part with the tables at 0."
                            : (LocalText)"The tool centre point control starts with the rotary axes turned: the coordinates are taken as those of the part with the tables at 0. On the control that depends on parameter 19754#5.");
                    break;
                case 2540 when !axes.CarriesZero:
                    s.Recount(() => axes.CarriesZero = true);
                    break;
                case 2550 when axes.CarriesZero:
                    s.Recount(() => axes.CarriesZero = false);
                    break;
            }
        }
        if (!_dialect.HeidenhainCycles)
            return;
        if (mCodes.Contains(128) && !axes.HoldsTip)
            s.Recount(() => axes.HoldsTip = true);
        if (mCodes.Contains(128))
            axes.ByPlaneAngles = _heidenhain?.SpatialTips.Contains(line) == true;
        if (mCodes.Contains(129))
            axes.HoldsNext = false;
        if (mCodes.Contains(126))
            axes.Shorter = true;
        if (mCodes.Contains(127))
            axes.Shorter = false;
        if (mCodes.Contains(94))
        {
            // The angles shown are brought under 360; the axes stay where they are.
            double Less(double a) => a - 360 * Math.Floor(a / 360 + 1e-12);
            axes.At = axes.Target = new AxisAngles(axes.At.Tilt, Less(axes.At.Turn));
        }
    }

    /// <summary>The tool centre point control of G43.4 begins after its block, and that of M129 ends after it.</summary>
    private static void SettleAxes(State s)
    {
        if (s.Axes is not { HoldsNext: { } holds } axes)
            return;
        axes.HoldsNext = null;
        if (axes.HoldsTip != holds)
            s.Recount(() => axes.HoldsTip = holds);
        if (!holds)
            axes.ByPlaneAngles = false;
    }

    /// <summary>G28 and G53 with A, B, C: the axes go to their own zero, or to a place counted from it.</summary>
    private void AxesHome(Dictionary<char, Word> words, bool toPlace, int line, State s, AxesState axes)
    {
        var target = axes.At;
        foreach (char letter in "ABC")
        {
            if (!words.TryGetValue(letter, out var word) || axes.Axes[letter] is not { } axis)
                continue;
            double to = (toPlace ? Angle(word) : 0) - axes.Work[letter].OnMachine;
            if (toPlace)
                CheckTravel(axis, to, line, s);
            target = axes.With(target, letter, to);
        }
        s.TurnTo(target, line);
    }
}
