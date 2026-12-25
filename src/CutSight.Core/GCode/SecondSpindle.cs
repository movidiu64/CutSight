using System.Text.RegularExpressions;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// A second spindle (sub-spindle) on a lathe. Haas: G14 / G15, G198 / G199, M110 / M111, M143–M145 and the axis B (96-8910, p. 257–260, 336, 409–411,
/// 436 and 452). Fanuc itself has no codes for it, they are those of the builder of the machine: the chuck codes of DN Solutions / Doosan
/// and Mori Seiki are known, and the second side begins with its own work offset. The program is read in the coordinates of the side it is on;
/// <see cref="SecondSidePath"/> lays the moves on the part.
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>What closes and opens the two chucks, in M codes.</summary>
    /// <param name="Name">Of the builder; null for a program where nothing tells it.</param>
    /// <param name="Axis">The letter the axis of the second spindle can have besides B.</param>
    /// <param name="Turn">The first of the three M codes that turn the second spindle while its side is worked: forward, backward and stop; null when they are not known.</param>
    private sealed record ChuckCodes(string? Name, int Close, int Open, int MainClose, int MainOpen, char? Axis = null, int? Turn = null)
    {
        /// <summary>The second spindle has codes of its own at any time, and M03 / M04 / M05 are always of the main one.</summary>
        public bool TurnsApart => Turn > 5;

        /// <summary>After G14 the second spindle has M03 / M04 / M05.</summary>
        public static ChuckCodes Haas { get; } = new("Haas", 110, 111, 10, 11, Turn: 3);

        /// <summary>
        /// PUMA MX Programming Examples, p. 21–24: M168 / M169 the right chuck, M68 / M69 the left one, axis A (or B). M103 / M104 / M105 turn the right
        /// spindle, M203 / M204 both alike (M213 / M214 also at the same angle) until M205 stops them or M206 lets them go.
        /// </summary>
        public static ChuckCodes Doosan { get; } = new("DN Solutions / Doosan", 168, 169, 68, 69, 'A', 103);

        /// <summary>NL series, programming manual: M210 / M211 the chuck of spindle 2, M10 / M11 that of spindle 1.</summary>
        public static ChuckCodes MoriSeiki { get; } = new("Mori Seiki", 210, 211, 10, 11);

        public static ChuckCodes None { get; } = new(null, -1, -1, -1, -1);
    }

    /// <summary>The second spindle while a program is read.</summary>
    private sealed class SecondSpindle(ChuckCodes codes)
    {
        public ChuckCodes Codes { get; } = codes;

        /// <summary>From here on the program works on the second side, the part being in the second spindle.</summary>
        public bool Active { get; set; }

        /// <summary>The program of the second side has Z− into the part.</summary>
        public bool Mirrored { get; set; }

        /// <summary>The second side began with another work offset; it ends when the first one is chosen again.</summary>
        public bool ByOffset { get; set; }

        /// <summary>The chucks: of the main spindle and of the second one.</summary>
        public bool MainHolds { get; set; } = true;
        public bool Holds { get; set; }

        /// <summary>The move and the work offset at which the second chuck closed on the part, and where its axis was.</summary>
        public int HeldFrom { get; set; }
        public int HeldLine { get; set; }
        public int HeldWork { get; set; } = 54;
        public double? HeldAt { get; set; }

        /// <summary>Where the axis of the second spindle is; null: at home, or not known.</summary>
        public double? At { get; set; }

        /// <summary>The furthest place it was at since its chuck opened: it comes from there when it closes. Home at the start.</summary>
        public double Furthest { get; set; } = double.PositiveInfinity;

        /// <summary>How far it has gone away with the part; infinite for its home, whose place no program gives.</summary>
        public double Away { get; set; }

        /// <summary>The last block with its axis, and how many moves there were by then.</summary>
        public (int Line, int Moves) Axis { get; set; } = (-1, -1);

        /// <summary>How far it has pulled the bar out of the open main chuck since that opened, mm.</summary>
        public double Pulled { get; set; }

        /// <summary>How far the main chuck has gone along the part because of that.</summary>
        public double MainMoved { get; set; }

        /// <summary>The part has left the main spindle.</summary>
        public bool Taken { get; set; }

        /// <summary>The second side comes first in the program: its part is that of the run before.</summary>
        public bool Early { get; set; }

        public (double Z, double Right, int Move)? CutOff { get; set; }

        /// <summary>Both spindles turn together (G199).</summary>
        public bool Together { get; set; }

        /// <summary>How the spindle turns whose turn it is not to cut.</summary>
        public SpindleTurn OtherTurn { get; set; }

        /// <summary>The part moves before the next move of the program: the line where it was told to.</summary>
        public int? Carry { get; set; }

        /// <summary>Put aside while the second side is on.</summary>
        public (Vec3 Local, Vec3 Origin) Main { get; set; }

        public List<SpindleStage> Stages { get; } = [];

        /// <summary>The work offsets that moves of the second side were made in, with the line of the first.</summary>
        public Dictionary<int, int> Used { get; } = [];

        public double HomeLeft { get; init; }

        /// <summary>Corners were put between the moves: what points at a move goes along.</summary>
        /// <param name="before">How many of them came after the moves up to one.</param>
        public void Inserted(Func<int, int> before)
        {
            HeldFrom += before(HeldFrom - 1);
            if (CutOff is { } cut)
                CutOff = cut with { Move = cut.Move + before(cut.Move - 1) };
            for (int i = 0; i < Stages.Count; i++)
                Stages[i] = Stages[i] with { FromMove = Stages[i].FromMove + before(Stages[i].FromMove - 1) };
        }
    }

    private sealed partial class LatheState
    {
        /// <summary>Null when nothing in the program is of a second spindle.</summary>
        public SecondSpindle? Second { get; set; }

        /// <summary>G51.1 Z0: Z is mirrored by the program itself.</summary>
        public bool MirrorZ { get; set; }

        /// <summary>A work offset that is not known was chosen while the part may already be in the second spindle: said once the main one cuts with it.</summary>
        public (int Code, int Line)? UnknownWork { get; set; }
    }

    private static readonly Regex HaasSecond = new(@"(?<![A-Z])(?:G\s*0*(?:14|19[89])|M\s*0*(?:11[01]|14[345]))(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex DoosanSecond = new(@"(?<![A-Z])M\s*0*16[89](?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex MoriSecond = new(@"(?<![A-Z])M\s*0*21[01](?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The program was read once, and its second side only makes sense in a mirror.</summary>
    private bool _secondMirrored;

    /// <summary>Whether a second spindle is in the program, from its codes and comments, and whose.</summary>
    private static SecondSpindle? FindSecond(string[] lines, bool haas, ProgramSettings? settings, double homeLeft)
    {
        string[] codes = [.. lines.Select(CodeOf)];
        if (haas)
            return codes.Any(HaasSecond.IsMatch) || settings?.Spindles.Count > 0 ? new(ChuckCodes.Haas) { HomeLeft = homeLeft } : null;
        var builder = codes.Any(DoosanSecond.IsMatch) ? ChuckCodes.Doosan : codes.Any(MoriSecond.IsMatch) ? ChuckCodes.MoriSeiki : settings?.Spindles.Count > 0 ? ChuckCodes.None : null;
        return builder is null ? null : new(builder) { HomeLeft = homeLeft };
    }

    // ---------------------------------------------------------------- the blocks

    /// <summary>The axis of the second spindle: its word goes out of the block, for the slides do not move with it.</summary>
    /// <param name="home">G28, G30 or G53: a place of the machine.</param>
    private void SecondAxis(Dictionary<char, Word> words, bool home, int line, State s)
    {
        if (s.Lathe is not { Second: { } two } lathe)
            return;
        bool own = "XZUWYVCH".Any(words.ContainsKey);
        // A of a line is its angle; alone in a block it can only be the axis.
        char? letter = words.ContainsKey('B') ? 'B' : two.Codes.Axis is char a && words.ContainsKey(a) && !own && !"IJKR".Any(words.ContainsKey) ? a : null;
        if (letter is not char axis)
            return;
        double at = Length(words[axis], s);
        words.Remove(axis);
        two.Axis = (line, s.Moves.Count);
        if (!two.Holds)
        {
            two.At = home ? null : at;
            two.Furthest = home ? double.PositiveInfinity : Math.Max(two.Furthest, at);
            return;
        }
        // As far as it goes: home, or a way that nobody knows.
        double? way = home ? double.PositiveInfinity : two.HeldAt is double held ? at - held : two.At is not null ? double.PositiveInfinity : null;
        two.At = home ? null : at;
        if (way is not double gone)
            return;
        MovedAway(gone, line, s);
        if (!two.Taken || two.Away == gone)
            return;
        two.Away = gone;
        Slide(two, line, s, false, true);
    }

    /// <summary>The second spindle goes with the part in its chuck.</summary>
    /// <param name="way">From where the chuck closed, away from the main spindle.</param>
    private void MovedAway(double way, int line, State s)
    {
        var two = s.Lathe!.Second!;
        if (two.Taken || way <= 1e-6)
            return;
        if (two.CutOff is not null || FindCutOff(two.HeldFrom, s) is not null)
            TakePart(line, s);
        else if (!two.MainHolds && double.IsFinite(way))
        {
            two.Pulled = way;
            if (!MainCutsAgain(line, two, s))
                TakePart(line, s, whole: true); // nothing of the part is left in the main chuck
        }
        else if (!two.MainHolds)
            TakePart(line, s);
        else if (way > 1) // less than that only pulls on the bar before the cut-off
            TakePart(line, s);
    }

    /// <summary>The M codes of the chucks and of the second spindle, after the moves of the block.</summary>
    private void SecondCodes(List<int> mCodes, int line, State s)
    {
        if (s.Lathe is not { Second: { } two } lathe)
            return;
        var codes = two.Codes;
        foreach (int m in mCodes)
        {
            if (m == codes.Close && !two.Holds)
            {
                (two.Holds, two.HeldFrom, two.HeldLine, two.HeldWork, two.HeldAt, two.Pulled) = (true, s.Moves.Count, line, s.WorkCode, two.At, 0);
                if (codes.Turn is not null && s.Turn != SpindleTurn.Stopped && !two.Together && two.OtherTurn != s.Turn && !two.Active)
                    s.WarnOnce("second-stands", line, $"The second chuck closes on a bar that turns, but its own spindle stands: turn both alike first (M{(lathe.Haas ? 143 : codes.Turn)} / M{(lathe.Haas ? 144 : codes.Turn + 1)}), or stop them.");
                if (!lathe.Haas)
                    s.InfoOnce("second-codes", line, $"M{codes.Close} / M{codes.Open} are read as the chuck of a second spindle, as on lathes of {codes.Name}: the codes for it are those of the builder of the machine.");
                if (two.Taken)
                {
                    Stage(two, s, false, true);
                    continue;
                }
                // It comes from where it was before, on the block of its axis when nothing moved since.
                Slide(two, two.Axis.Moves == s.Moves.Count ? two.Axis.Line : line, s, two.MainHolds, true, from: two.Furthest - (two.At ?? 0));
                two.HeldFrom = s.Moves.Count;
            }
            else if (m == codes.Open && two.Holds)
            {
                two.Holds = false;
                two.Furthest = two.At ?? double.PositiveInfinity;
                Stage(two, s, !two.Taken, false);
            }
            else if (m == codes.MainOpen && two.MainHolds)
            {
                two.MainHolds = false;
                if (two.Holds && !two.Taken)
                    Stage(two, s, false, true);
            }
            else if (m == codes.MainClose && !two.MainHolds)
            {
                two.MainHolds = true;
                if (!two.Holds || two.Taken || two.Active)
                    continue;
                if (two.Pulled > 1e-6)
                    PullBar(two, line, s);
                Stage(two, s, true, true);
            }
            if (!lathe.Haas)
                continue;
            if (two.Active && m is 112 or 119 or 143 or 144 or 145)
            {
                s.Error(line, $"M{m} while G14 is on: the control stops with an alarm (Haas, p. 336). After G14 the second spindle has the codes of the main one: M03, M04, M05 and M19.");
            }
            else if (m is 143 or 144 or 145)
            {
                two.OtherTurn = m switch { 143 => SpindleTurn.Clockwise, 144 => SpindleTurn.CounterClockwise, _ => SpindleTurn.Stopped };
            }
        }
    }

    /// <summary>What starts the spindles, before the moves of the block.</summary>
    private static void StartSpindles(List<int> mCodes, State s)
    {
        if (s.Lathe?.Second is not { Codes.TurnsApart: true } two)
        {
            s.StartSpindle(mCodes);
            return;
        }
        foreach (int m in mCodes)
        {
            bool both = m is 203 or 204 or 213 or 214;
            if (m is 3 or 13 or 4 or 14 or 103 or 104 || both)
                TurnSpindles(two, s, m % 10 == 3 ? SpindleTurn.Clockwise : SpindleTurn.CounterClockwise, m < 100 || both, m > 100);
            two.Together |= both;
        }
    }

    /// <summary>What stops them, after its moves: M05, M19 and those of the builder.</summary>
    private static void StopSpindles(int m, State s)
    {
        if (s.Lathe?.Second is not { Codes.TurnsApart: true } two)
        {
            if (m is 5 or 19)
                s.Turn = SpindleTurn.Stopped;
            return;
        }
        if (m is 5 or 19 or 105 or 119 or 205)
            TurnSpindles(two, s, SpindleTurn.Stopped, m < 100 || m == 205 || two.Together, m > 100 || two.Together);
        two.Together &= m is not (205 or 206);
    }

    private static void TurnSpindles(SecondSpindle two, State s, SpindleTurn turn, bool main, bool second)
    {
        if (two.Active ? second : main)
            s.Turn = turn;
        if (two.Active ? main : second)
            two.OtherTurn = turn;
    }

    /// <summary>From here on this holds the part. In the view the main spindle stands still until the second side begins, and from then on the part.</summary>
    private static void Stage(SecondSpindle two, State s, bool main, bool second, double? cutAt = null)
    {
        if (two.Stages.Count == 0 && s.Moves.Count > 0)
            two.Stages.Add(new SpindleStage(0, true, false));
        // What changes twice before the next move counts as it is by then.
        var same = two.Stages.LastOrDefault(t => t.FromMove == s.Moves.Count);
        two.Stages.RemoveAll(t => t.FromMove == s.Moves.Count);
        var last = two.Stages.LastOrDefault();
        two.Stages.Add(new SpindleStage(s.Moves.Count, main, second, two.Active ? two.MainMoved - two.Away : two.MainMoved, cutAt ?? same?.CutAt)
        {
            SecondMoved = two.Active ? 0 : two.Away,
            MainBefore = same?.MainBefore ?? last?.MainMoved ?? 0,
            SecondBefore = same?.SecondBefore ?? last?.SecondMoved ?? 0,
            Taken = two.Taken,
            NoMain = two.Early && !main,
        });
    }

    /// <summary>The same, once the second spindle has gone to its place: the tool stands meanwhile, on a move of its own.</summary>
    /// <param name="from">Where it comes from when it was not there before.</param>
    private static void Slide(SecondSpindle two, int line, State s, bool main, bool second, double? from = null)
    {
        s.CarryPart();
        Stage(two, s, main, second);
        if (from is double before)
            two.Stages[^1] = two.Stages[^1] with { SecondBefore = before };
        // While G41 / G42 is on, a move that goes nowhere would be a corner of the path.
        if (s.Moves.Count == 0 || s.Compensation != CutterCompensation.Off || two.Stages[^1] is var stage && stage.SecondBefore == stage.SecondMoved && stage.MainBefore == stage.MainMoved)
            return;
        s.StandWhileSecondSlides(line);
    }

    /// <summary>
    /// The bar pulled out of the main chuck, which closes on it again further on: the zero of the main side and the chuck go back along the part.
    /// </summary>
    private static void PullBar(SecondSpindle two, int line, State s)
    {
        s.InfoOnce($"bar-pull-{line}", line, $"The second spindle has pulled the bar {two.Pulled:0.###} mm out of the main chuck: from here on the program of the main side works that much further along it.");
        two.MainMoved -= two.Pulled;
        two.HeldAt += two.Pulled;
        two.Pulled = 0;
        two.Carry ??= line;
        s.MoveLatheZero();
    }

    /// <summary>Whether the main side goes on cutting after a line, before the second side or the end of the program.</summary>
    private static bool MainCutsAgain(int line, SecondSpindle two, State s)
    {
        int motion = s.Motion;
        foreach (var block in s.Blocks.SkipWhile(b => b.Line <= line))
        {
            if (s.Settings?.Spindles.ContainsKey(block.Line) == true)
                return false;
            foreach (var word in block.Words)
            {
                int code = (int)Math.Round(word.Value * 10);
                if (word.Letter == 'M' && code is 20 or 300 or 990)
                    return false;
                if (word.Letter == 'M' && code is 980 or 970)
                    return true; // a subprogram: most likely
                if (word.Letter != 'G')
                    continue;
                if (code == 140 || code is 540 or 550 or 560 or 570 or 580 or 590 && code != 10 * two.HeldWork)
                    return false;
                motion = code is 0 or 10 or 20 or 30 ? code : code is >= 700 and < 800 or 900 or 920 or 940 ? MotionLinear : motion;
            }
            if (motion != MotionRapid && block.Words.Any(w => w.Letter is 'X' or 'Z' or 'U' or 'W') && !block.Words.Any(w => w.Letter == 'G' && w.Value is 4 or 28 or 53))
                return true;
        }
        return false;
    }

    /// <summary>The part leaves the main spindle, cut off or as a whole.</summary>
    private void TakePart(int line, State s, bool whole = false)
    {
        var two = s.Lathe!.Second!;
        if (two.Taken || two.Early)
            return;
        two.CutOff ??= FindCutOff(two.Holds ? two.HeldFrom : 0, s);
        if (!two.Holds && two.CutOff is null && !s.Moves.Exists(m => !m.IsRapid))
        {
            two.Early = true;
            two.Away = 0;
            s.InfoOnce("second-early", line, "The second side comes first in the program: it is of the part of the run before. It is drawn on the part that the program makes after it.");
            Stage(two, s, false, true);
            return;
        }
        if (!two.Holds && two.Codes.Close > 0)
            s.WarnOnce("second-not-held", line, $"The second chuck is never closed on the part (M{two.Codes.Close}) before its second side begins: the part is taken as it is here.");
        else if (two.CutOff is null && FindCutOff(0, s) is { } early)
            s.Error(s.Moves[early.Move].Line, $"The part is cut off here, before the second chuck holds it (M{two.Codes.Close} in line {two.HeldLine + 1}): it falls.");
        else if (two is { CutOff: null, Holds: true, MainHolds: true } && !whole)
            Told(two.Codes.Name is "Haas", $"The second spindle takes the part while the main chuck still holds it (M{two.Codes.MainOpen} opens that), and nothing has cut it off since M{two.Codes.Close} in line {two.HeldLine + 1}.");
        two.Taken = true;
        if (two.CutOff is { } cut)
            AssumeBlade(cut.Move, s);
        Stage(two, s, false, true, two.CutOff?.Right);

        void Told(bool sure, LocalText message)
        {
            if (sure)
                s.Error(line, message);
            else
                s.Warning(line, message);
        }
    }

    /// <summary>The second side begins: the tools work on the part in the second spindle.</summary>
    private void StartSecond(bool mirrored, int line, State s)
    {
        var lathe = s.Lathe!;
        var two = lathe.Second!;
        if (two.Active)
            return;
        if (s.Compensation != CutterCompensation.Off)
            s.Error(line, "The second side begins while G41 / G42 is on: G40 has to come first.");
        if (!two.Taken)
        {
            // Nothing in the program moves it away; its side could not be worked on beside the main chuck.
            two.Away = double.PositiveInfinity;
            if (two is { Holds: true, HeldAt: not null })
                s.WarnOnce("second-stays", line, "The second spindle is not told to move away with the part before its side begins. It is assumed that it does.");
        }
        TakePart(line, s);
        two.Active = true;
        two.Mirrored = mirrored;
        two.Main = (s.LocalShift, s.G92Shift);
        (s.Turn, two.OtherTurn) = (two.OtherTurn, s.Turn);
        lathe.UnknownWork = null;
        double x = s.Position.X + s.Shift.X;
        (s.LocalShift, s.G92Shift) = (Vec3.Zero, Vec3.Zero);
        s.MoveLatheZero();
        s.Position = Lathe.Point(HomeZ(lathe), x);
        (lathe.AtHomeZ, two.Carry) = (true, line);
        Stage(two, s, false, true);
    }

    /// <summary>The program goes back to the main spindle.</summary>
    private static void EndSecond(int line, State s)
    {
        var lathe = s.Lathe!;
        if (lathe.Second is not { Active: true } two)
            return;
        (two.Active, two.ByOffset) = (false, false);
        (s.Turn, two.OtherTurn) = (two.OtherTurn, s.Turn);
        double x = s.Position.X + s.Shift.X;
        (s.LocalShift, s.G92Shift) = (two.Main.Local, two.Main.Origin);
        s.MoveLatheZero();
        s.Position = Lathe.Point(lathe.HomeZ - s.Shift.Z, x - s.Shift.X);
        (lathe.AtHomeZ, two.Carry) = (true, line);
        Stage(two, s, two.Early, !two.Early && two.Holds);
    }

    /// <summary>Home of the Z slide in the coordinates of the side the program is on, without the shifts.</summary>
    private static double HomeZ(LatheState lathe) => lathe.Second is { Active: true, Mirrored: false } two ? two.HomeLeft : lathe.HomeZ;

    /// <summary>Z turned over on the second side by the program itself (G51.1 Z0), or back.</summary>
    private static void MirrorSecond(bool on, State s)
    {
        var lathe = s.Lathe!;
        lathe.MirrorZ = on;
        if (lathe.Second is not { Active: true } two || two.Mirrored == on)
            return;
        double z = -(s.Position.Z + s.Shift.Z);
        two.Mirrored = on;
        s.Position = s.Position with { Z = z - s.Shift.Z };
        if (lathe.AtHomeZ)
            s.Position = s.Position with { Z = HomeZ(lathe) - s.Shift.Z };
    }

    /// <summary>
    /// Another work offset. On a Fanuc nothing else tells that the second side begins: the part is in the second spindle, and its program has a zero of its own.
    /// </summary>
    /// <returns>True when it is one of the second side, whose place is not that of the table of the machine.</returns>
    private bool SecondOffset(int code, int line, State s)
    {
        if (s.Lathe is not { Second: { } two } lathe)
            return false;
        if (!two.Active && !lathe.Haas && two.Holds && code != two.HeldWork && (two.Taken || !two.MainHolds || FindCutOff(two.HeldFrom, s) is not null))
        {
            StartSecond(_secondMirrored || lathe.MirrorZ, line, s);
            two.ByOffset = true;
            string name = WorkName(code);
            s.InfoOnce("second-by-offset", line, two.Mirrored
                ? $"{name}: from here on the program works on the second side, for the second spindle has the part. Its Z is read with Z− into the part."
                : (LocalText)$"{name}: from here on the program works on the second side, for the second spindle has the part. Its Z is read with Z+ into the part.");
        }
        else if (two is { Active: true, ByOffset: true } && code == two.HeldWork)
        {
            EndSecond(line, s);
        }
        if (two.Active)
        {
            // The slide stays where it is; from here on it is measured from the other zero, when both are known.
            if (GivenZero(s.WorkCode, s) is double before && GivenZero(code, s) is double after)
                s.Position += new Vec3(0, 0, two.Mirrored ? after - before : before - after);
            s.WorkCode = code;
            return true;
        }
        if (code == 54 || s.WorkTable.ContainsKey(code) || !(two.Holds || two.Taken || lathe.Haas))
            return false;
        lathe.UnknownWork = (code, line); // G55 before the G14 that it is for
        s.WorkCode = code;
        s.UpdateShift();
        return true;
    }

    private static string WorkName(int code) => code >= 1000 ? $"G54.1 P{code - 1000}" : $"G{code}";

    /// <summary>The zero of the second side as a CUTSIGHT comment has it, on the part.</summary>
    private static double? GivenZero(int code, State s) =>
        code != 54 && s.Settings?.WorkOffsets.TryGetValue(code, out var given) == true ? given.Z - s.Settings.WorkOffsets.GetValueOrDefault(54).Z : null;

    /// <summary>(CUTSIGHT SPINDLE 2) and (CUTSIGHT SPINDLE 1): what the control is told by codes that only the builder of the machine knows.</summary>
    private void SpindleComment(int line, State s)
    {
        if (s.Lathe is not { Second: { } two } lathe || s.Settings?.Spindles.TryGetValue(line, out int number) != true)
            return;
        if (number == 2)
            StartSecond(lathe.Haas || _secondMirrored || lathe.MirrorZ, line, s);
        else
            EndSecond(line, s);
    }

    private sealed partial class State
    {
        /// <summary>The zero of a lathe is another one: the program goes on with the same numbers from there.</summary>
        public void MoveLatheZero()
        {
            var position = Position;
            UpdateShift();
            Position = position;
        }

        /// <summary>The part goes to where the next move finds it, as a move of the tool along the part.</summary>
        public void CarryPart()
        {
            if (Lathe is not { Second: { Carry: int line } two } lathe)
                return;
            two.Carry = null;
            // Where it comes from is not in the coordinates of this side: PlaceSecond joins it to the move before.
            if (Moves.Count > 0)
                Append(new Move(Moves.Count, line, MoveKind.Rapid, Position, Position, Vec3.Zero, Plane.ZX, 0, Tool, Spindle, CutterCompensation.Off) { Turning = TurningOf(lathe), Carried = true });
        }

        /// <summary>The second spindle goes along Z, the tool stands. How far it goes is counted once the program is read.</summary>
        public void StandWhileSecondSlides(int line) =>
            Append(new Move(Moves.Count, line, MoveKind.Rapid, Position, Position, Vec3.Zero, Plane.ZX, 0, Tool, Spindle, CutterCompensation.Off, NotCutting: true) { Turning = TurningOf(Lathe!), Slides = 1 });

        /// <summary>A move of a lathe with a second spindle: which side of the part it is on.</summary>
        private Move OnItsSide(LatheState lathe, SecondSpindle two, Move move)
        {
            if (two.Active)
            {
                two.Used.TryAdd(WorkCode, move.Line);
                return move with { Second = new SecondSide(double.NaN, two.Mirrored) };
            }
            if (two.Taken)
            {
                if (!move.IsRapid)
                {
                    WarnOnce("next-part", move.Line, lathe.Haas
                        ? "The part is in the second spindle, and the main one goes on cutting: that is the next part, whose cuts are not shown in the stock."
                        : (LocalText)"The part is in the second spindle, and the main one goes on cutting: that is the next part, whose cuts are not shown in the stock. If the second side begins here, write (CUTSIGHT SPINDLE 2) in the line before.");
                }
                return move with { NotCutting = true };
            }
            if (move.IsRapid)
                return move;
            if (lathe.UnknownWork is var (code, at))
            {
                lathe.UnknownWork = null;
                SayUnknownWork(code, at, this);
            }
            if (two is { Codes.Turn: not null, Holds: true, MainHolds: true, Together: false } && Turn != SpindleTurn.Stopped && two.OtherTurn != Turn)
            {
                WarnOnce("second-together", move.Line, lathe.Haas
                    ? "Both chucks hold the part, but only the main spindle is told to turn: G199 couples the two before the cut-off (Haas, p. 409)."
                    : (LocalText)"Both chucks hold the part, but only the main spindle is told to turn: M203 couples the two before the cut-off (DN Solutions / Doosan).");
            }
            return move;
        }
    }

    // ---------------------------------------------------------------- the cut-off

    /// <summary>
    /// The feed move that cuts the part off: straight across to the axis, or into the hole of the part, behind what was cut before. With the Z of the
    /// program, and that of the right side of the blade, where the part ends.
    /// </summary>
    private (double Z, double Right, int Move)? FindCutOff(int from, State s)
    {
        double highest = double.NegativeInfinity;
        (double Z, double Right, int Move)? found = null;
        for (int i = 0; i < s.Moves.Count; i++)
        {
            var move = s.Moves[i];
            if (move.IsRapid || move.Second is not null || move.NotCutting || move.Carried)
                continue;
            double z = move.End.Z + s.MoveShifts[i].Z;
            bool across = Math.Abs(move.Start.Z - move.End.Z) < 1e-6 && Math.Abs(move.End.X) < Math.Abs(move.Start.X) - 1e-6;
            var tool = Known(move.Tool, s);
            if (i >= from && across && tool is null or { Turning: not null } && z < highest - 1 && Math.Abs(move.End.X) <= Math.Max(0.5, HoleAt(z, i, s) + 0.01))
            {
                var blade = tool?.Turning ?? new TurningTool(TurningToolKind.Groove);
                if ((move.Turning?.Tip ?? blade.Tip) is int tip)
                    blade = blade with { Tip = tip };
                // Anything but a blade leaves no wall of its own beside it: the nose is as far as the part goes.
                double right = blade.Kind == TurningToolKind.Groove ? TurningOutline.Insert(blade).Max(p => p.Z) : 0;
                found = (z, z + right, i);
            }
            highest = Math.Max(highest, Math.Max(move.Start.Z, move.End.Z) + s.MoveShifts[i].Z);
        }
        return found;
    }

    private ToolDefinition? Known(int tool, State s) => _options.Tools.GetValueOrDefault(tool) ?? s.Tools.GetValueOrDefault(tool);

    /// <summary>The radius of the hole that the program or the bar has at a Z, before a move.</summary>
    private double HoleAt(double z, int before, State s)
    {
        double hole = s.Settings?.Stock is { Bore: > 0 } bar ? bar.Bore / 2 : 0;
        for (int i = 0; i < before; i++)
        {
            var move = s.Moves[i];
            if (move.IsRapid || Math.Min(move.Start.Z, move.End.Z) + s.MoveShifts[i].Z > z + 1e-6 || Known(move.Tool, s) is not { } tool)
                continue;
            if (tool.Turning is null && Math.Abs(move.End.X) < 1e-6 && Math.Abs(move.End.Y) < 1e-6)
                hole = Math.Max(hole, tool.Diameter / 2);
            else if (tool.Turning is { Inside: true } && Math.Max(move.Start.Z, move.End.Z) + s.MoveShifts[i].Z >= z)
                hole = Math.Max(hole, Math.Min(Math.Abs(move.Start.X), Math.Abs(move.End.X)));
        }
        return hole;
    }

    /// <summary>What cuts the part off is a blade, also when nothing describes it.</summary>
    private void AssumeBlade(int move, State s)
    {
        int tool = s.Moves[move].Tool;
        if (Known(tool, s) is null)
            s.Tools[tool] = new ToolDefinition(tool, ToolShape.Turning, 0, Description: "assumed") { Turning = new TurningTool(TurningToolKind.Groove) };
    }

    // ---------------------------------------------------------------- after the program

    /// <summary>On a Fanuc: whether the second side only makes sense with Z− into the part, though nothing in the program mirrors it.</summary>
    private bool IsSecondMirrored(State s)
    {
        if (_secondMirrored || s.Lathe is not { Haas: false, Second: { Used.Count: > 0 } })
            return false;
        double low = 0, high = 0;
        for (int i = 0; i < s.Moves.Count; i++)
        {
            if (s.Moves[i] is not { IsRapid: false, Second.Mirrored: false } move)
                continue;
            (low, high) = (Math.Min(low, move.End.Z + s.MoveShifts[i].Z), Math.Max(high, move.End.Z + s.MoveShifts[i].Z));
        }
        return -low > high + 1;
    }

    /// <summary>Where the zeros of the second side are on the part, by work offset.</summary>
    private Dictionary<int, double> SecondZeros(State s)
    {
        var zeros = new Dictionary<int, double>();
        var two = s.Lathe!.Second!;
        if (two.Early && two.CutOff is null && (two.CutOff = FindCutOff(0, s)) is { } cut)
        {
            AssumeBlade(cut.Move, s);
            if (two.Stages.FindIndex(t => t is { Main: false, Second: true }) is >= 0 and var early)
                two.Stages[early] = two.Stages[early] with { CutAt = cut.Right };
        }
        if (s.Moves.Find(m => m is { Second: not null, Driven: not null }) is { } turned)
            s.Warning(turned.Line, "Driven tools on the second side: it is assumed that C turns the part the same way in the second spindle, and that its C0 is at the same place of the part. Check that against the first side.");
        double? assumed = null;
        foreach (var (code, line) in two.Used)
        {
            if (GivenZero(code, s) is double given)
            {
                zeros[code] = given;
                continue;
            }
            zeros[code] = assumed ??= Assumed(code, line);
        }
        return zeros;

        double Assumed(int code, int line)
        {
            // G54 says where everything else is measured from, so a comment can only be for another one.
            string name = WorkName(code == 54 ? 55 : code);
            if (two.CutOff is { } off)
            {
                s.Info(line, $"The zero of the second side is assumed where the part is cut off, at Z{off.Right:0.###} of the first side. If the face is cut further there, write where the zero is, such as (CUTSIGHT {name} Z{off.Right + 0.5:0.###}).");
                return off.Right;
            }
            if (s.Settings?.Stock is { } bar)
            {
                s.Info(line, $"The zero of the second side is assumed at the end of the stock, at Z{bar.Min.Z:0.###} of the first side. Write another in a comment, such as (CUTSIGHT {name} Z{bar.Min.Z + 1:0.###}).");
                return bar.Min.Z;
            }
            // Nothing says how long the part is: as long as what the two sides cut.
            double low = 0, deep = 0;
            for (int i = 0; i < s.Moves.Count; i++)
            {
                if (s.Moves[i] is not { IsRapid: false, NotCutting: false } move)
                    continue;
                double z = move.End.Z + s.MoveShifts[i].Z;
                if (move.Second is null)
                    low = Math.Min(low, z);
                else
                    deep = Math.Max(deep, move.Second.Mirrored ? -z : z);
            }
            s.Warning(line, $"Nothing says how long the part is: Z{low - deep:0.###} is assumed for the zero of the second side, so that the cuts of the two sides meet. Write where it is on the first side, such as (CUTSIGHT {name} Z-80), and the stock.");
            return low - deep;
        }
    }

    /// <summary>The chucks by the moves of the tool path, of which there can be more than in the program, and with a place for the home of the second one.</summary>
    private static IReadOnlyList<SpindleStage> StagesOf(SecondSpindle two, State s, IReadOnlyList<Move> path, IReadOnlyDictionary<int, ToolDefinition> tools)
    {
        var stages = new List<SpindleStage>();
        int at = 0;
        foreach (var stage in two.Stages)
        {
            while (at < path.Count && path[at].ProgramIndex < stage.FromMove)
                at++;
            stages.Add(stage with { FromMove = at });
        }
        // Home is where its axis has 0, and at least so far that nothing there is in the way of a tool.
        double zero = two.HeldAt is < 0 and double held ? -held : 0, home = Math.Max(100, zero);
        double partFrom = two.CutOff?.Right ?? s.Settings?.Stock?.Min.Z ?? -60;
        double barTo = Math.Max(two.CutOff?.Z ?? double.NegativeInfinity, two.MainMoved + (s.Settings?.Fixture.Chuck?.Face ?? s.Settings?.Stock?.Min.Z ?? -60));
        SpindleStage? first = null;
        for (int k = 0; k < stages.Count; k++)
        {
            var stage = stages[k];
            foreach (double way in new[] { stage.SecondMoved, stage.SecondBefore, two.MainMoved - stage.MainMoved })
                home = double.IsFinite(way) ? Math.Max(home, way) : home;
            if (!stage.Taken || double.IsFinite(stage.SecondMoved) && double.IsFinite(stage.MainMoved))
                continue;
            first ??= stage;
            for (int i = stage.FromMove; i < path.Count && (k + 1 == stages.Count || i < stages[k + 1].FromMove); i++)
            {
                var move = path[i];
                if (move.Carried || move.Slides > 0)
                    continue;
                double reach = tools.GetValueOrDefault(move.Tool) is { } tool ? Machining.TurnedStock.PartsOf(tool).SelectMany(p => p.Shape).Max(p => Math.Max(Math.Abs(p.Z), move.Driven is null ? 0 : Math.Abs(p.R))) : 0;
                home = Math.Max(home, 10 + reach + (move.Second is null ? Math.Max(move.Start.Z, move.End.Z) - partFrom : barTo - Math.Min(move.Start.Z, move.End.Z)));
            }
        }
        if (first is not null)
        {
            int line = path.Count == 0 ? 0 : path[Math.Min(first.FromMove, path.Count - 1)].Line;
            s.InfoOnce("second-home", line, home == zero
                ? $"The home of the second spindle is taken to be 0 of its axis: it goes {home:0.###} mm away with the part, and the tools are checked against it there."
                : (LocalText)$"How far the second spindle goes away with the part is not known: it is drawn {home:0.###} mm away, clear of the tools.");
        }
        return [.. stages.Select(t => t with
        {
            MainMoved = Known(t.MainMoved), SecondMoved = Known(t.SecondMoved), MainBefore = Known(t.MainBefore), SecondBefore = Known(t.SecondBefore),
        })];

        double Known(double place) => double.IsPositiveInfinity(place) ? home : double.IsNegativeInfinity(place) ? two.MainMoved - home : place;
    }

    /// <summary>The moves with how far the second spindle goes on them, or the view with it.</summary>
    /// <param name="stagesOf">The tool path that the stages count in, when these are the moves of the program.</param>
    private static List<Move> Slid(IReadOnlyList<Move> moves, IReadOnlyList<SpindleStage> stages, IReadOnlyList<Move>? stagesOf = null)
    {
        var ways = new Dictionary<int, double>();
        foreach (var t in stages)
        {
            int index = stagesOf is null || t.FromMove >= stagesOf.Count ? t.FromMove : stagesOf[t.FromMove].ProgramIndex;
            ways[index] = Math.Max(Math.Abs(t.MainMoved - t.MainBefore), Math.Abs(t.SecondMoved - t.SecondBefore));
        }
        return [.. moves.Select((m, i) => m.Carried || m.Slides > 0 ? m with { Slides = ways.GetValueOrDefault(i) } : m)];
    }

    private static double? SecondHomeOf(IReadOnlyList<Move> path, State s) => path.FirstOrDefault(m => m.Second is not null)?.Second is { } side ? side.OnPart(side.Mirrored ? s.Lathe!.HomeZ : s.Lathe!.Second!.HomeLeft) : null;

    /// <summary>The moves of the second side on the part, and between the sides the way that the part goes.</summary>
    private static IReadOnlyList<Move> PlaceSecond(IReadOnlyList<Move> path, State s, IReadOnlyDictionary<int, double> zeros)
    {
        var placed = new List<Move>(path.Count);
        foreach (var move in path)
        {
            var at = move.Second is { } side ? SecondSidePath.Place(move, side with { Zero = zeros[s.Modes[move.ProgramIndex].WorkCode] }) : move;
            placed.Add(at.Carried && placed.Count > 0 ? at with { Start = placed[^1].End } : at);
        }
        return placed;
    }
}
