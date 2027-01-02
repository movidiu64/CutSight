using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// Turning (Fanuc 0i-F lathe system, B-64604EN-1): G code system A, and B with its codes turned into those of A.
/// X is a diameter in the program and a radius here; the path is in the ZX plane, in <see cref="Lathe.Point"/>.
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>G32 and the cycles of group 01, in tenths: modal, and one ends the other.</summary>
    private const int Threading = 320, TurnCycle = 900, ThreadCycle = 920, FaceCycle = 940;

    private static readonly HashSet<int> TurningDrills = [810, 820, 830, 835, 836, 840, 850, 860, 870, 875, 876, 880, 890, 1840];

    /// <summary>Codes that need nothing here: they do not change the path, or only how the machine runs it.</summary>
    private static readonly HashSet<int> TurningAccepted =
        [250, 260, 610, 620, 630, 640, 690, 130, 131, 150, 402, 501, 502, 80, 90, 51, 41, 54, 110, 430, 1030, 1870, 2800, 2810];

    private static readonly Regex XWord = new(@"(?<![A-Z])X\s*([+-]?(?:\d+\.?\d*|\.\d+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The state of a lathe, besides what every machine has.</summary>
    private sealed partial class LatheState
    {
        /// <summary>G code system B: G90 / G91 for the distances, G94 / G95 for the feed, G77–G79 for the cycles.</summary>
        public bool SystemB { get; init; }

        public bool Haas { get; init; }

        /// <summary>Haas G171: X is a radius, until G170 (as set in the control), G172 (a diameter) or the end of the program.</summary>
        public bool RadiusX { get; set; }

        /// <summary>This block has G31: its move goes until a signal comes, and does not cut.</summary>
        public bool Skips { get; set; }

        /// <summary>Where home is drawn: outside everything the program does.</summary>
        public double HomeX { get; set; }
        public double HomeZ { get; set; }

        /// <summary>The tool is at home in this axis: where that is, only a G50 X Z says.</summary>
        public bool AtHomeX { get; set; } = true;
        public bool AtHomeZ { get; set; } = true;

        public bool SurfaceSpeedOn { get; set; }
        public double SurfaceSpeed { get; set; }

        /// <summary>Where G96 or its S stands.</summary>
        public int SurfaceSpeedLine { get; set; }
        public double? MaxSpeed { get; set; }

        /// <summary>System B: G91.</summary>
        public bool Incremental { get; set; }

        /// <summary>System B, G99: a drilling cycle ends at the R level.</summary>
        public bool ReturnToR { get; set; }

        /// <summary>0, or a modal code of its own: G32, G90, G92, G94, or a drilling cycle.</summary>
        public int Mode { get; set; }

        public double? CycleX { get; set; }
        public double? CycleZ { get; set; }
        public double CycleTaper { get; set; }
        public double? DrillEnd { get; set; }
        public double? DrillR { get; set; }

        /// <summary>Haas: Q, I, J and K of the drilling cycle, which stay for the next holes.</summary>
        public Dictionary<char, Word> DrillPecks { get; } = [];
        public double? DrillStart { get; set; }

        /// <summary>The run-out of threads in leads (parameter 5130, set by G76 P).</summary>
        public double RunOut { get; set; } = 1;

        /// <summary>G71 / G72: depth of a cut and escape (parameters 5132 / 5133).</summary>
        public double? CutDepth { get; set; }
        public double? Escape { get; set; }

        /// <summary>G73: the first distance from the figure and the number of cuts (5135–5137).</summary>
        public double PatternX { get; set; }
        public double PatternZ { get; set; }
        public int PatternTimes { get; set; } = 1;

        /// <summary>G74 / G75: the retract after a peck (5139).</summary>
        public double PeckRetract { get; set; } = 0.5;

        /// <summary>G76: finishing cuts, tool angle, least depth and finishing allowance (5140–5143).</summary>
        public int ThreadFinishes { get; set; } = 1;
        public double ThreadAngle { get; set; } = 60;
        public double ThreadLeast { get; set; }
        public double ThreadFinish { get; set; }

        /// <summary>The nose radius and the tip direction of an offset number (G10 P R Q).</summary>
        public Dictionary<int, double> NoseRadii { get; } = [];
        public Dictionary<int, double> NoseWear { get; } = [];
        public Dictionary<int, int> Tips { get; } = [];

        /// <summary>The comments since the last block with a move: one of them describes the tool that is called next.</summary>
        public List<string> Comments { get; } = [];

        public TurningFigure? Figure { get; set; }

        /// <summary>By tool: on which side of the figures that it roughed the part is. Their own moves are not in the path.</summary>
        public Dictionary<int, TurningPath.PartSide> FigureSides { get; } = [];

        /// <summary>A block with only an angle (,A): where it ends, the next block says.</summary>
        public (double Angle, int Line, MoveKind Kind, CornerCut? Corner)? OpenAngle { get; set; }

        /// <summary>The lead of the move being added; 0 when it is no thread.</summary>
        public double Lead { get; set; }

        /// <summary>G34 K, mm per turn; 0 with G32.</summary>
        public double LeadChange { get; set; }

        /// <summary>Q of the threading block that is read, degrees: it holds for that block only.</summary>
        public double StartAngle { get; set; }

        /// <summary>The last motion added, used again while nothing changes.</summary>
        public TurningMotion? Motion { get; set; }
    }

    /// <summary>The figure of G70–G73, between the blocks P and Q: it is run like the program, and the cycle takes its moves.</summary>
    private sealed record TurningFigure(int Code, int Line, int From, int To, Vec3 Start, int FirstMove)
    {
        public int StartPc { get; set; } = -1;
        public int EndPc { get; set; } = -1;
        public int ResumePc { get; set; }

        /// <summary>How many calls deep the cycle is: the subprograms of its figure are deeper.</summary>
        public int Depth { get; set; }

        /// <summary>A part of the figure is missing: nothing is cut with the rest.</summary>
        public bool Failed { get; set; }
        public double AllowanceX { get; init; }
        public double AllowanceZ { get; init; }

        /// <summary>The first block has both axes: G71 and G72 type II, with pockets.</summary>
        public bool TypeTwo { get; set; }

        // F, S and the rest of the cycle: G71–G73 use these all along, the ones in the figure are for G70.
        public double Feed { get; init; }
        public int FeedMode { get; init; }
        public double Spindle { get; init; }
        public double SurfaceSpeed { get; init; }
        public bool SurfaceSpeedOn { get; init; }
        public int Motion { get; init; }
        public int Messages { get; init; }
    }

    private sealed partial class State
    {
        /// <summary>Set for a lathe program.</summary>
        public LatheState? Lathe { get; set; }

        /// <summary>What a move of a lathe has besides the rest; the same instance while nothing changes.</summary>
        private TurningMotion TurningOf(LatheState lathe)
        {
            int offset = ActiveD ?? 0;
            var motion = new TurningMotion(lathe.SurfaceSpeedOn ? lathe.SurfaceSpeed : 0, lathe.MaxSpeed, FeedMode == FeedPerRevolution ? Feed : 0,
                lathe.Lead, offset, lathe.Tips.TryGetValue(offset, out int tip) ? tip : null, _options.TurningMachine?.Spindle)
            {
                LeadChange = lathe.Lead > 0 ? lathe.LeadChange : 0,
                StartAngle = lathe.Lead > 0 ? lathe.StartAngle : 0,
            };
            return lathe.Motion = motion == lathe.Motion ? lathe.Motion : motion;
        }

        /// <summary>The feed of a move of a lathe in mm/min: per revolution, times a speed that follows the diameter with G96.</summary>
        private double TurningFeed(TurningMotion motion, MoveKind kind, Vec3 start, Vec3 end, Vec3 centre, int line)
        {
            if (kind != MoveKind.Rapid && motion is { SurfaceSpeed: > 0, MaxSpeed: null })
            {
                InfoOnce("g96-limit", Lathe!.SurfaceSpeedLine, $"G96 without a limit (G50 S): towards the centre the spindle goes up to the highest speed of the machine. {(_options.TurningMachine is { Spindle: double most } machine ? (LocalText)$"For {machine.Name} that is {most:0} rpm." : $"{CutSight.Core.Toolpaths.Lathe.AssumedMaxSpeed:0} rpm is assumed for the time.")}");
            }
            if (motion.FeedPerTurn <= 0 && !motion.IsThread)
                return Feed;
            // The lead is along the axis with the longer way; the feed goes along the path.
            double turns = motion.IsThread ? motion.TurnsOver(CutSight.Core.Toolpaths.Lathe.LongerWay(start, end)) : 0;
            double feed = CutSight.Core.Toolpaths.Lathe.MinuteFeed(turns > 0 ? motion with { FeedPerTurn = Vec3.Distance(start, end) / turns } : motion, Spindle, kind, start, end, centre);
            if (feed <= 0 && Feed > 0)
            {
                WarnOnce("g95-speed", line, "Feed per revolution (G99) without a spindle speed (S): the machine does not move; the feed is read as mm/min.");
                return Feed;
            }
            return feed;
        }

        /// <summary>The nose radius for G41 / G42, mm: from G10, the offset table, or the tool.</summary>
        private double NoseRadius(LatheState lathe, int line)
        {
            if (DrivenRadius(lathe, line) is double cutter)
                return cutter;
            int offset = ActiveD ?? 0;
            if (offset == 0)
            {
                WarnOnce($"nose-offset-{Tool}", line, "G41 / G42 with offset number 0 (T0100): there the nose radius is always 0, so the programmed path is cut.");
                return 0;
            }
            double wear = lathe.NoseWear.GetValueOrDefault(offset);
            if (lathe.NoseRadii.TryGetValue(offset, out double radius))
                return radius + wear;
            var tool = _options.Tools.TryGetValue(Tool, out var configured) ? configured : Tools.GetValueOrDefault(Tool);
            if (tool?.Turning is { NoseRadius: double nose })
            {
                InfoOnce($"nose-{Tool}", line, $"Nose radius {nose:0.###} for T{Tool:00} taken from the {(Settings?.Tools.ContainsKey(Tool) == true ? (LocalText)"CUTSIGHT comment" : _options.Tools.ContainsKey(Tool) ? "tool table" : "tool comment")}.");
                return nose + wear;
            }
            WarnOnce($"nose-missing-{Tool}", line,
                $"The nose radius of T{Tool:00} is not known, so the programmed path is shown without G41 / G42. Write it in a comment, such as (CUTSIGHT T{Tool} CNMG120408) or (CUTSIGHT T{Tool} R0.8 TIP3).");
            return 0;
        }
    }

    // ---------------------------------------------------------------- before the program runs

    /// <summary>Whether the program is written in G code system B or not, from codes that mean something else in A.</summary>
    private static (bool B, int Line, string Code)? SystemOf(string[] lines)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            string code = CodeOf(lines[i]);
            bool Has(string pattern) => Regex.IsMatch(code, @"(?<![A-Z])" + pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (Has(@"G\s*0*50(?![\d.])") && Has(@"S\s*\d"))
                return (false, i, "G50 S");
            if (Has(@"G\s*0*92(?![\d.])") && Has(@"S\s*\d") && !Has(@"[XZUW]\s*[-+.\d]"))
                return (true, i, "G92 S");
            if (Has(@"G\s*0*91(?![\d.])"))
                return (true, i, "G91");
            if (Regex.Match(code, @"(?<![A-Z])G\s*0*(33|7[789])(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) is { Success: true } only)
                return (true, i, $"G{only.Groups[1].Value}"); // system A has none of them
            if (Has(@"G\s*0*90(?![\d.])") && (Has(@"G\s*0*[0-3](?![\d.])") || !Has(@"[XZUW]\s*[-+.\d#\[]")))
                return (true, i, "G90");
            if (Has(@"G\s*0*9[45](?![\d.])") && !Has(@"[XZUW]\s*[-+.\d#\[]"))
                return (true, i, Has(@"G\s*0*94") ? "G94" : "G95");
        }
        return null;
    }

    private static string CodeOf(string line)
    {
        int semicolon = line.IndexOf(';');
        return Lexer.WithoutOutput(Regex.Replace(semicolon >= 0 ? line[..semicolon] : line, @"\([^)]*\)?", " "));
    }

    private void StartLathe(string[] lines, bool inch, State s)
    {
        double highest = 0, furthest = 0, lowest = 0;
        double scale = inch ? 25.4 : 1;
        bool radius = _dialect.HaasRules == true && lines.Any(l => RadiusCode.IsMatch(CodeOf(l)));
        foreach (string text in lines)
        {
            string code = CodeOf(text);
            if (DwellCode.IsMatch(code))
                continue; // G04 X is a time
            double Value(string number) => double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
                ? v * scale * (_numbersWithoutPointAreIncrements && !number.Contains('.') ? inch ? _dialect.LeastIncrementInch : _dialect.LeastIncrementMetric : 1) : 0;
            foreach (Match m in XWord.Matches(code))
                highest = Math.Max(highest, Value(m.Groups[1].Value) / (radius ? 1 : 2));
            foreach (Match m in ZWord.Matches(code))
                (furthest, lowest) = (Math.Max(furthest, Value(m.Groups[1].Value)), Math.Min(lowest, Value(m.Groups[1].Value)));
        }
        var system = _dialect.HaasRules == true ? null : SystemOf(lines); // Haas has only A
        s.Lathe = new LatheState { SystemB = system?.B == true, Haas = _dialect.HaasRules == true, ThreadLeast = _dialect.HaasRules == true ? 0.0254 : 0, HomeX = highest + 25, HomeZ = furthest + 50 };
        if (FindSecond(lines, s.Lathe.Haas, s.Settings, lowest - 50) is { } second)
        {
            // The tools go over the second chuck too: home is drawn clear of it.
            s.Lathe.Second = second;
            s.Lathe.HomeX = Math.Max(highest + 100, (s.Settings?.Fixture.SecondChuck?.Diameter ?? 0) / 2 + 25);
        }
        // Numbers from variables and from other files are not in the text: the bar that is given, and where the tools went the time before.
        if (s.Settings?.Stock is { } bar)
            s.Lathe.HomeX = Math.Max(s.Lathe.HomeX, bar.Diameter / 2 + 25);
        if (_reached is { } far)
            (s.Lathe.HomeX, s.Lathe.HomeZ) = (Math.Max(s.Lathe.HomeX, far.X + 25), Math.Max(s.Lathe.HomeZ, far.Z + 50));
        if (system is (true, int at, string code2))
            s.Info(at, $"Read in G code system B, because of {code2}: G90 / G91 are absolute and incremental, G94 / G95 the feed, G77, G78 and G79 the cycles.");
        s.Plane = Plane.ZX;
        s.FeedMode = FeedPerRevolution;
        s.SafeZ = s.Lathe.HomeZ;
        if (_options.InitialPosition is null)
            s.Position = Lathe.Point(s.Lathe.HomeZ, s.Lathe.HomeX);
    }

    /// <summary>How far out the tools went when the program ran the first time, where that is as far as home was drawn.</summary>
    private Vec3? _reached;

    /// <summary>The program goes as far as home, or further: with numbers from variables or from other files, home is drawn in the part.</summary>
    private static Vec3? ReachedOutsideHome(State s)
    {
        if (s.Lathe is not { Second: null } lathe)
            return null;
        double x = 0, z = double.NegativeInfinity;
        for (int i = 0; i < s.Moves.Count; i++)
        {
            var end = s.Moves[i].End + s.MoveShifts[i];
            if (Math.Abs(end.X - lathe.HomeX) > 1e-6)
                x = Math.Max(x, Math.Abs(end.X));
            if (Math.Abs(end.Z - lathe.HomeZ) > 1e-6)
                z = Math.Max(z, end.Z);
        }
        return x > lathe.HomeX - 5 || z > lathe.HomeZ - 5 ? new Vec3(x, 0, z) : null;
    }

    private static readonly Regex RadiusCode = new(@"(?<![A-Z])G\s*171(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex DwellCode = new(@"(?<![A-Z])G\s*0*4(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // ---------------------------------------------------------------- one block

    /// <summary>A length that is a diameter in the program, as a radius in mm. After G171 of a Haas it is a radius already.</summary>
    private double FromDiameter(Word w, State s) => s.Lathe is { RadiusX: true } ? Length(w, s) : Length(w, s) / 2;

    /// <summary>A length in thousandths without a point (P and Q of G74–G76, Q of G83).</summary>
    private static double FromThousandths(Word w, State s) =>
        w.Value * (w.HasDecimalPoint ? s.Inch ? 25.4 : 1 : s.Inch ? 0.0001 * 25.4 : 0.001);

    /// <summary>The end of a move: X and Z absolute (from the zero with G90 in system B), U and W from where the tool is.</summary>
    private Vec3 TurningTarget(Dictionary<char, Word> words, State s)
    {
        var lathe = s.Lathe!;
        var p = s.Position;
        double Across(Word w) => lathe is { Map: LatheMap.Polar, PolarRadius: true } ? Length(w, s) : FromDiameter(w, s);
        double x = words.TryGetValue('X', out var xw) ? Across(xw) + (lathe.Incremental ? p.X : 0)
            : words.TryGetValue('U', out var uw) && !lathe.SystemB ? p.X + Across(uw) : p.X;
        double z = words.TryGetValue('Z', out var zw) ? Length(zw, s) + (lathe.Incremental ? p.Z : 0)
            : words.TryGetValue('W', out var ww) && !lathe.SystemB ? p.Z + Length(ww, s) : p.Z;
        return new Vec3(x, DrivenY(words, s), z);
    }

    private static void TurnTo(MoveKind kind, Vec3 target, int line, State s, Vec3 centre = default, double lead = 0)
    {
        var lathe = s.Lathe!;
        if (target.ApproximatelyEquals(s.Position) && (s.IsInsert || lathe.Map != LatheMap.Machine || Math.Abs(lathe.TargetC - lathe.C) < 1e-9))
        {
            s.Position = target;
            lathe.C = lathe.Map == LatheMap.Machine ? lathe.TargetC : lathe.C;
            return;
        }
        int before = s.Moves.Count;
        if (lathe.Skips && kind == MoveKind.Linear)
        {
            s.AddProbing(target, line);
        }
        else if (kind is not (MoveKind.Rapid or MoveKind.Linear) || lead != 0 || !s.GoesBackFromProbe(kind, target, line))
        {
            lathe.Lead = lead;
            s.AddTurning(kind, s.Position, target, centre, line);
            lathe.Lead = 0;
        }
        s.Position = target;
        lathe.AtHomeX &= Math.Abs(target.X - s.Moves[before].Start.X) < 1e-9;
        lathe.AtHomeZ &= Math.Abs(target.Z - s.Moves[before].Start.Z) < 1e-9;
    }

    /// <summary>The moves of a cycle, which the compensation in force does not touch.</summary>
    private static void RunSteps(IEnumerable<CycleStep> steps, int code, int line, State s, double lead = 0)
    {
        var (compensation, cycle) = (s.Compensation, s.Cycle);
        s.Compensation = CutterCompensation.Off;
        s.Cycle = code;
        foreach (var step in steps)
            TurnTo(step.Kind, step.End, line, s, step.Center, step.Thread ? lead : 0);
        (s.Compensation, s.Cycle) = (compensation, cycle);
    }

    private void TurningCodes(Block block, List<int> gCodes, List<int> mCodes, Dictionary<char, Word> words, int line, State s)
    {
        var lathe = s.Lathe!;
        if (lathe.Haas && (mCodes.Contains(23) || mCodes.Contains(24)))
            lathe.RunOut = mCodes.Contains(24) ? 0 : 1; // the run-out of threads off and on
        if (lathe.Haas)
        {
            // Before any word of the block is read: X and U of this block count already.
            if (gCodes.Remove(1700))
            {
                lathe.RadiusX = false;
                s.InfoOnce("g170", line, "G170 (X as set in the control): Setting 285 is not known here, X is read as a diameter, its usual value.");
            }
            if (gCodes.Remove(1710))
            {
                lathe.RadiusX = true;
                s.InfoOnce("g171", line, "G171: X and U are radii from here on, until G170, G172 or the end of the program. U of the roughing cycles (the finishing allowance) is assumed to be one too.");
            }
            if (gCodes.Remove(1720))
                lathe.RadiusX = false;
        }
        if (lathe.Haas && (mCodes.Contains(21) || mCodes.Contains(22)))
            s.TailstockBack = mCodes.Contains(22);
        if (lathe.SystemB)
        {
            for (int i = 0; i < gCodes.Count; i++)
            {
                gCodes[i] = gCodes[i] switch
                {
                    770 => TurnCycle, 780 => ThreadCycle, 790 => FaceCycle, 330 => Threading,
                    900 => 9001, 910 => 9002, 940 => 980, 950 => 990, 980 => 9003, 990 => 9004, 920 => 500, var g => g,
                };
            }
        }
        if (gCodes.Contains(100))
        {
            TurningOffset(words, line, s);
            return;
        }
        StartSpindles(mCodes, s);
        SecondAxis(words, gCodes.Contains(280) || gCodes.Contains(300) || gCodes.Contains(530), line, s);
        TurningTool(block, words, line, s);

        int once = 0; // a code of group 00: this block only
        (int Motion, int Mode)? afterSkip = null;
        bool driven = false;
        if (lathe.Haas)
        {
            lathe.Live = (lathe.Live || mCodes.Contains(133) || mCodes.Contains(134)) && !mCodes.Contains(135);
            if (lathe.Live && mCodes.Exists(m => m is 133 or 134))
                s.Turn = mCodes.Contains(133) ? SpindleTurn.Clockwise : SpindleTurn.CounterClockwise;
            if (mCodes.Contains(135))
                s.Turn = SpindleTurn.Stopped;
            if (mCodes.Exists(m => m is 133 or 134) && words.TryGetValue('P', out var live))
                s.Spindle = live.Value;
        }
        foreach (int g in gCodes)
        {
            switch (g)
            {
                case 200 or 210:
                    if (g == 200 != s.Inch && s.Moves.Count > 0)
                        s.Warning(line, "G20 / G21 switch the units during the program: the control does not allow it (set them once, at the start).");
                    s.Inch = g == 200;
                    break;
                case 0 or 10 or 20 or 30:
                    s.Motion = g;
                    EndMode(lathe);
                    break;
                case Threading or TurnCycle or ThreadCycle or FaceCycle:
                    if (lathe.Mode != g)
                        EndMode(lathe);
                    lathe.Mode = g;
                    lathe.LeadChange = 0;
                    s.Motion = MotionLinear;
                    break;
                case 340 when !lathe.Haas:
                    if (lathe.Mode != Threading)
                        EndMode(lathe);
                    lathe.Mode = Threading;
                    if (words.TryGetValue('K', out var change))
                        lathe.LeadChange = Length(change, s);
                    s.Motion = MotionLinear;
                    break;
                case 140 or 150 when lathe is { Haas: true, Second: not null }:
                    if (g == 140)
                        StartSecond(mirrored: true, line, s);
                    else
                        EndSecond(line, s);
                    break;
                case 1980 or 1990 when lathe is { Haas: true, Second: { } both }:
                    both.Together = g == 1990;
                    both.OtherTurn = g == 1990 ? s.Turn : both.OtherTurn;
                    break;
                case 511 when lathe.Second is not null && !lathe.Haas && words.TryGetValue('Z', out var mirror) && Math.Abs(mirror.Value) < 1e-9 && !words.ContainsKey('X'):
                    MirrorSecond(true, s);
                    once = -1;
                    break;
                case 501 when lathe.MirrorZ:
                    MirrorSecond(false, s);
                    once = -1;
                    break;
                case 1050 when lathe.Haas:
                    s.WarnOnce("bar-feeder", line, "G105 (bar feeder) is left out: the bar stays where the program began with it.");
                    driven = true;
                    break;
                case 2000 when lathe.Haas:
                    s.InfoOnce("g200", line, "G200 (change of the tool on the way) is shown as a change where the tool stands, and then the rapid to X and Z.");
                    once = g;
                    break;
                case 310 when !"XZUW".Any(words.ContainsKey) && lathe.Second is not null:
                    break; // the second spindle is pushed on: no move of the slides
                case 310:
                    CheckSkip(words, line, s);
                    afterSkip = (s.Motion, lathe.Mode); // group 00: this block only
                    (s.Motion, lathe.Mode, lathe.Skips) = (MotionLinear, 0, true);
                    break;
                case 730 when !words.ContainsKey('P') && words.ContainsKey('Q') && (words.ContainsKey('Z') || words.ContainsKey('W')):
                    StartDrill(830, s); // chip breaking, as programs have it
                    break;
                case 40 or 280 or 300 or 500 or 520 or 530 or 650 or 660 or 700 or 710 or 720 or 730 or 740 or 750 or 760:
                    if (g != 40)
                        (lathe.CycleX, lathe.CycleZ, lathe.CycleTaper) = (null, null, 0); // the values of G90, G92 and G94 are cleared (§4.1.6)
                    once = g;
                    break;
                case 400 or 410 or 420 when lathe.Figure is { Code: not 700 } rough && !lathe.Haas:
                    if (g != 400)
                    {
                        s.WarnOnce("nose-in-figure", line, $"{FormatG(g)} between the blocks of the figure: {FormatG(rough.Code)} roughs without it, as when bit 2 of parameter 5106 is 1; " +
                            $"else the control stops here (alarm PS0325). Written before {FormatG(rough.Code)}, with G40 after the figure, it is always used.");
                    }
                    break;
                case 400: s.Compensation = CutterCompensation.Off; break;
                case 410: s.Compensation = CutterCompensation.Left; break;
                case 420: s.Compensation = CutterCompensation.Right; break;
                case 540 or 550 or 560 or 570 or 580 or 590:
                    SelectWork(g / 10, line, s);
                    break;
                case 541 or 1540:
                    SelectWork(words.TryGetValue('P', out var ep) ? 1000 + (int)Math.Round(ep.Value) : 1001, line, s);
                    break;
                case >= 1100 and <= 1290 when lathe.Haas && g % 10 == 0 && g is not (1120 or 1130):
                    SelectWork(1000 + g / 10 - 109, line, s); // Haas G110 = G154 P1, G111 = P2, G114 = P5 …
                    break;
                case 270 or 290:
                    once = g;
                    break;
                case 220 or 230:
                    if (g == 220)
                        s.InfoOnce("g22", line, "G22 (limits of the travel): the box is not checked here.");
                    once = -1;
                    break;
                case 51:
                    once = -1; // X0 Z0 only name the axes
                    break;
                case 503 or 921:
                    s.G92Shift = s.LocalShift = Vec3.Zero;
                    s.UpdateShift();
                    once = -1;
                    break;
                case 501 or 511:
                    s.WarnOnce("lathe-mirror", line, $"{FormatG(g)} (mirror) is simulated on a lathe for the second spindle only (Z0): the path is drawn as programmed.");
                    once = -1;
                    break;
                case 960 or 970:
                    lathe.SurfaceSpeedOn = g == 960;
                    break;
                case 980: s.FeedMode = FeedPerMinute; break;
                case 990: s.FeedMode = FeedPerRevolution; break;
                case 9001 or 3900: lathe.Incremental = false; break;
                case 9002 or 3910: lathe.Incremental = true; break;
                case 9003: lathe.ReturnToR = false; break;
                case 9004: lathe.ReturnToR = true; break;
                case 800:
                    if (IsDrill(lathe.Mode, lathe))
                        EndMode(lathe);
                    break;
                case 670: s.ModalMacro = null; break;
                case 170 or 180 or 190:
                    if (lathe.Map == LatheMap.Polar || (lathe.Map == LatheMap.Cylinder && g == 170))
                    {
                        s.Error(line, $"{FormatG(g)}: the plane cannot be chosen while G12.1 or G07.1 is on; it is left out.");
                        break;
                    }
                    s.Plane = g switch { 170 => Plane.XY, 190 => Plane.YZ, _ => Plane.ZX };
                    lathe.PlaneSaid = g != 180;
                    break;
                case 71 or 1070:
                    Cylindrical(words, line, s);
                    return;
                case 121 or 1120:
                    StartPolar(block, words, line, s);
                    return;
                case 131 or 1130:
                    NoCompensation("G13.1", line, s);
                    EndInterpolation(s);
                    break;
                case 680:
                    s.WarnOnce("g68-lathe", line, "G68 (mirror image for a double turret, or a balanced cut) is not simulated: the path is drawn as programmed.");
                    break;
                case 360 or 370 or 361 or 371 or 372:
                    s.InfoOnce("g36", line, $"G{g / 10} (automatic tool offset) is left out: its result is only on the machine.");
                    driven = true;
                    break;
                default:
                    if (IsDrill(g, lathe))
                        StartDrill(g, s);
                    else if (!TurningAccepted.Contains(g) && !AcceptedCodes.Contains(g))
                        s.WarnOnce($"unknown-g{g}", line, $"Unknown G-code {FormatG(g)}.");
                    break;
            }
        }

        if (once is 650 or 660)
        {
            if (once == 650)
                MacroCall(words, line, s, _numbersWithoutPointAreIncrements);
            else
                SetModalMacro(words, line, s);
            return;
        }

        bool cycleWithP = once is 700 or 710 or 720 or 730; // S, F and T are of the cycle, set here as well
        if (words.TryGetValue('S', out var sw))
        {
            if (once == 500)
                lathe.MaxSpeed = sw.Value; // G50 S: the limit of G96
            else if (lathe.SurfaceSpeedOn)
                (lathe.SurfaceSpeed, lathe.SurfaceSpeedLine) = (s.Inch ? sw.Value * 0.3048 : sw.Value, line); // feet/min in inches
            else
                s.Spindle = sw.Value;
        }
        if (words.TryGetValue('F', out var f))
        {
            s.Feed = s.Inch ? f.Value * 25.4 : f.Value;
            if (!gCodes.Contains(980) && !gCodes.Contains(990) && !_feedModeSaid && lathe.Mode is not (Threading or ThreadCycle) && once != 760 && !lathe.Haas)
                s.InfoOnce("feed-mode", line, "No G98 or G99 in the program: F is read as mm per revolution (G99), what a lathe starts with; parameter 3402 can change it.");
        }

        bool hasOther = DrivenWords(words, line, s);
        if (driven)
            once = -1;

        bool hasX = words.ContainsKey('X') || (words.ContainsKey('U') && !lathe.SystemB);
        bool hasZ = words.ContainsKey('Z') || (words.ContainsKey('W') && !lathe.SystemB);
        int before = s.Moves.Count;
        switch (once)
        {
            case -1:
                break;
            case 40:
                TurningDwell(words, line, s);
                break;
            case 2000:
                foreach (char way in "UW")
                    words.Remove(way);
                TurnTo(MoveKind.Rapid, TurningTarget(words, s), line, s);
                break;
            case 500:
                if (words.TryGetValue('C', out var given))
                    lathe.ZeroC = lathe.C - Angle(given);
                lathe.TargetC = lathe.C;
                if (hasX || hasZ)
                    TurningOrigin(words, s);
                break;
            case 520:
            {
                var l = s.LocalShift;
                s.LocalShift = Lathe.Point(words.TryGetValue('Z', out var lz) ? Length(lz, s) : l.Z, words.TryGetValue('X', out var lx) ? FromDiameter(lx, s) : l.X);
                s.UpdateShift();
                break;
            }
            case 530:
                GoHome(hasX, hasZ, line, s, words.ContainsKey('Y'));
                break;
            case 270:
                if (hasX || hasZ || hasOther)
                    TurnTo(MoveKind.Rapid, TurningTarget(words, s), line, s);
                s.InfoOnce("g27", line, "G27 (reference point check): the rapid to its point is shown. The control stops with an alarm when that is not the reference point; where it is on the machine is not known here.");
                break;
            case 290:
                if (s.ReferenceVia is { } via)
                {
                    // U and W count from the point of the G28.
                    var at = s.Position;
                    var through = new Vec3(hasX ? via.X : at.X, at.Y, hasZ ? via.Z : at.Z);
                    TurnTo(MoveKind.Rapid, through, line, s);
                    TurnTo(MoveKind.Rapid, TurningTarget(words, s), line, s);
                }
                else
                {
                    s.WarnOnce("g29", line, "G29 without a G28 before it: there is no point to go through, so it is drawn straight to its own point.");
                    TurnTo(MoveKind.Rapid, TurningTarget(words, s), line, s);
                }
                break;
            case 280 or 300:
                if (!hasX && !hasZ && !hasOther && lathe.Haas && !"BCH".Any(words.ContainsKey))
                {
                    s.InfoOnce("g28-all", line, "G28 without an axis: Haas sends all axes to the machine zero at once.");
                    (hasX, hasZ) = (true, true);
                }
                else if (hasX || hasZ || hasOther)
                {
                    TurnTo(MoveKind.Rapid, TurningTarget(words, s), line, s);
                    var (last, p) = (s.ReferenceVia ?? s.Position, s.Position);
                    s.ReferenceVia = new Vec3(hasX ? p.X : last.X, p.Y, hasZ ? p.Z : last.Z);
                }
                if (words.ContainsKey('C') || words.ContainsKey('H'))
                    lathe.TargetC = 0; // home of the C axis
                GoHome(hasX, hasZ, line, s, words.ContainsKey('Y') || words.ContainsKey('V'));
                break;
            case 700 or 710 or 720 or 730:
                TurningRepeat(once, words, line, s);
                break;
            case 740 or 750:
                TurningPeck(once, words, line, s);
                break;
            case 760:
                TurningThread(words, line, s);
                break;
            default:
                if (lathe.Mode is TurnCycle or FaceCycle or ThreadCycle)
                {
                    if (hasX || hasZ || words.ContainsKey('R'))
                        SimpleCycle(words, line, s);
                }
                else if (lathe.Mode is not 0 and not Threading)
                {
                    if (hasX || hasZ || hasOther)
                        TurningDrill(words, line, s);
                }
                else
                {
                    TurningMove(words, hasX, hasZ, hasOther, line, s);
                }
                break;
        }
        if (afterSkip is { } modal)
            (s.Motion, lathe.Mode, lathe.Skips) = (modal.Motion, modal.Mode, false);
        if (s.Moves.Count > before || cycleWithP)
            lathe.Comments.Clear();

        SecondCodes(mCodes, line, s);
        foreach (int m in mCodes)
        {
            switch (m)
            {
                case 2 or 30:
                    s.Ended = true;
                    break;
                case 5 or 19 or 105 or 119 or 205 or 206:
                    StopSpindles(m, s);
                    if (m == 19 && lathe.Haas && (words.TryGetValue('P', out var turned) || words.TryGetValue('R', out turned)))
                        (lathe.TargetC, lathe.C) = (turned.Value, turned.Value); // M19: the spindle stops at an angle (Haas p. 440)
                    break;
                case 98:
                    s.Call = SubprogramCall(words, line, s);
                    break;
                case 97 when lathe.Haas && words.TryGetValue('P', out var lp):
                    s.Call = ((int)Math.Round(lp.Value), words.TryGetValue('L', out var ll) ? (int)Math.Round(ll.Value) : 1);
                    s.CallLocal = true;
                    break;
                case 99:
                    s.Return = true;
                    if (words.TryGetValue('P', out var rp))
                        s.ReturnSequence = (int)Math.Round(rp.Value);
                    break;
            }
        }
        if (gCodes.Contains(310))
            s.SkipLine = line;
        if ((hasX || hasZ) && once is not (500 or 520))
            CallModalMacro(s);
    }

    /// <summary>A G98 or G99 (G94, G95) stands somewhere in the program.</summary>
    private bool _feedModeSaid;

    private static void EndMode(LatheState lathe)
    {
        lathe.Mode = 0;
        lathe.CycleX = lathe.CycleZ = lathe.DrillEnd = lathe.DrillR = lathe.DrillStart = null;
        lathe.DrillPecks.Clear();
        lathe.CycleTaper = 0;
    }

    /// <summary>T0101: tool 1 with offset 1. Offset 0 cancels it; the tool stays.</summary>
    private static void TurningTool(Block block, Dictionary<char, Word> words, int line, State s)
    {
        var lathe = s.Lathe!;
        if (words.ContainsKey('O'))
        {
            lathe.Comments.Clear(); // the name of the program is no tool
            return;
        }
        if (!words.TryGetValue('T', out var t))
        {
            if (block.Comment is { } note)
                lathe.Comments.Add(note);
            return;
        }
        int value = (int)Math.Round(t.Value);
        int tool = value / 100, offset = value % 100;
        if (value is > 0 and < 100)
        {
            tool = value;
            s.InfoOnce("t-short", line, $"T{value}: read as tool {value} with offset {value}. A lathe takes both in one number (T{value:00}{value:00}).");
        }
        if (value == 0)
            tool = s.Tool;
        s.ActiveD = offset;
        s.PendingTool = tool;
        if (tool == 0 || (tool == s.Tool && offset == 0))
            return;
        if (tool != s.Tool || lathe.Comments.Count > 0)
            s.ToolChanges.Add(new ToolChange(line, tool, s.Moves.Count));
        if (tool != s.Tool)
            s.EndDriven();
        s.Tool = tool;
        if (block.Comment is { } own)
            lathe.Comments.Add(own);
        ReadTurningTool(lathe.Comments, tool, s);
        s.ToolCommentWindow = (tool, line + 2);
    }

    /// <summary>The tool from the comments above its T word, unless a tool list or a CUTSIGHT comment has it.</summary>
    private static void ReadTurningTool(List<string> comments, int tool, State s)
    {
        if (s.Tools.ContainsKey(tool) || comments.Count == 0)
            return;
        if (ToolDefinition.FromTurningComment(tool, string.Join(" - ", comments.TakeLast(3)), s.Inch ? 25.4 : 1) is { } definition)
            s.Tools[tool] = definition;
    }

    /// <summary>A comment on its own line: an entry of a tool list "(T0101 CNMG120408 …)", or the description of a tool near its T word.</summary>
    private static void TurningComment(string comment, int line, State s)
    {
        var match = ToolAtCommentStart.Match(comment);
        if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
        {
            int tool = number >= 100 ? number / 100 : number;
            if (ToolDefinition.FromTurningComment(tool, comment[match.Length..], s.Inch ? 25.4 : 1) is { } definition)
                s.Tools[tool] = definition;
            return;
        }
        if (s.ToolCommentWindow is { } window && line <= window.UntilLine && !s.Tools.ContainsKey(window.Tool))
        {
            s.Lathe!.Comments.Add(comment);
            ReadTurningTool(s.Lathe.Comments, window.Tool, s);
            return;
        }
        s.Lathe!.Comments.Add(comment);
    }

    private void TurningDwell(Dictionary<char, Word> words, int line, State s)
    {
        if (words.TryGetValue('P', out var p))
            s.Dwell(p.HasDecimalPoint ? p.Value : p.Value / 1000, line);
        else if (words.TryGetValue('X', out var x) || words.TryGetValue('U', out x))
            s.Dwell(_numbersWithoutPointAreIncrements && !x.HasDecimalPoint ? x.Value * 0.001 : x.Value, line);
        else
            s.Warning(line, "G04 without P, X or U: dwell time not known.");
    }

    /// <summary>
    /// G50 X Z (G92 in system B): the place of the tool gets these coordinates. At home they only say where home is, so the
    /// part stays where it is drawn; elsewhere the zero moves, as for the next part of a bar.
    /// </summary>
    private void TurningOrigin(Dictionary<char, Word> words, State s)
    {
        var lathe = s.Lathe!;
        var p = s.Position;
        var given = TurningTarget(words, s);
        var shift = new Vec3(lathe.AtHomeX ? 0 : p.X - given.X, 0, lathe.AtHomeZ ? 0 : p.Z - given.Z);
        s.G92Shift += shift;
        s.UpdateShift();
        s.Position = given;
    }

    /// <summary>G28, G30 and G53: home is not known here, it is drawn outside everything the program does.</summary>
    private static void GoHome(bool x, bool z, int line, State s, bool y = false)
    {
        var lathe = s.Lathe!;
        var home = new Vec3(x ? lathe.HomeX - s.Shift.X : s.Position.X, y ? 0 : s.Position.Y, z ? HomeZ(lathe) - s.Shift.Z : s.Position.Z);
        if (s.Moves.Count == 0)
            s.Position = home;
        else
            TurnTo(MoveKind.Rapid, home, line, s);
        lathe.AtHomeX |= x;
        lathe.AtHomeZ |= z;
    }

    /// <summary>G10 L2 P: a work offset; G10 P X Z R Q: a tool offset, of which the nose radius and the tip direction matter here.</summary>
    private void TurningOffset(Dictionary<char, Word> words, int line, State s)
    {
        if (!words.TryGetValue('P', out var pw))
            return;
        int n = (int)Math.Round(pw.Value);
        int kind = words.TryGetValue('L', out var lw) ? (int)Math.Round(lw.Value) : 0;
        if (kind is 2 or 20)
        {
            int code = kind == 20 ? 1000 + n : n == 0 ? 0 : 53 + n;
            if (code is < 0 or (> 59 and < 1000))
                return;
            var old = s.WorkTable.GetValueOrDefault(code);
            bool added = s.Lathe!.Incremental || words.ContainsKey('U') || words.ContainsKey('W');
            double x = words.TryGetValue('X', out var xw) ? FromDiameter(xw, s) + (s.Lathe.Incremental ? old.X : 0) : words.TryGetValue('U', out var uw) ? old.X + FromDiameter(uw, s) : old.X;
            double z = words.TryGetValue('Z', out var zw) ? Length(zw, s) + (s.Lathe.Incremental ? old.Z : 0) : words.TryGetValue('W', out var ww) ? old.Z + Length(ww, s) : old.Z;
            s.SetWork(code, Lathe.Point(z, x), line, added);
            return;
        }
        bool haas = s.Lathe!.Haas;
        if (haas ? kind is not (0 or 1 or 10 or 11) : kind != 0)
            return;
        // P1–P9999 is the wear, 10000 + n the geometry; where there is only one table, P n is all there is. Haas says it with L10, and L1 or L11.
        bool geometry = haas && kind != 0 ? kind == 10 : n > 10000, wear = haas && kind is 1 or 11;
        int offset = n > 10000 ? n - 10000 : n;
        if (words.TryGetValue('R', out var r))
        {
            double radius = Length(r, s);
            if (geometry || (!wear && !s.Lathe.NoseRadii.ContainsKey(offset)))
                s.Lathe.NoseRadii[offset] = radius;
            else
                s.Lathe.NoseWear[offset] = radius;
        }
        if (words.TryGetValue('Q', out var q) && Math.Round(q.Value) is >= 0 and <= 9)
            s.Lathe!.Tips[offset] = (int)Math.Round(q.Value);
        if (words.ContainsKey('X') || words.ContainsKey('Z') || words.ContainsKey('U') || words.ContainsKey('W'))
            s.InfoOnce("g10-tool", line, "G10 P: the lengths of the tool are set on the machine; the path is drawn for a tool that is measured right.");
    }

    // ---------------------------------------------------------------- G00–G03, G32

    /// <summary>C on a straight cut along one axis is a chamfer when the control has no C axis (parameter 3405).</summary>
    private static bool IsChamferC(Dictionary<char, Word> words, State s) =>
        s.Motion == MotionLinear && s.Lathe is { Mode: 0, Map: LatheMap.Machine } lathe && !words.ContainsKey('H') && words['C'].Value != 0
        && !s.TurnsItself && (s.IsInsert || !lathe.Engaged)
        && (words.ContainsKey('X') || words.ContainsKey('U')) != (words.ContainsKey('Z') || words.ContainsKey('W'));

    /// <summary>
    /// Q of a threading block: how far the spindle turns past its mark before the thread begins, in thousandths of a degree and without a
    /// point (§3.6; Haas p. 339). It holds for its block only.
    /// </summary>
    private static double StartAngle(Dictionary<char, Word> words, int line, State s)
    {
        if (!words.TryGetValue('Q', out var q))
            return 0;
        if (q.HasDecimalPoint)
            s.WarnOnce("thread-q", line, $"Q{q.Value:0.###} of a thread is written without a point, in thousandths of a degree (Q180000 for half a turn); it is read as degrees.");
        return Math.Min(360, Math.Abs(q.Value) * (q.HasDecimalPoint ? 1 : 0.001)) % 360;
    }

    private void TurningMove(Dictionary<char, Word> words, bool hasX, bool hasZ, bool hasOther, int line, State s)
    {
        var lathe = s.Lathe!;
        bool arc = s.Motion is MotionCw or MotionCcw && lathe.Mode == 0;
        bool angle = !arc && (words.TryGetValue(Lexer.CommaA, out var a) || words.TryGetValue('A', out a));
        if (!hasX && !hasZ && !hasOther && !angle && !(arc && (words.ContainsKey('I') || words.ContainsKey('J') || words.ContainsKey('K'))))
            return;
        if (lathe.Figure is { } figure && figure.StartPc >= 0 && s.Moves.Count == figure.FirstMove && !figure.TypeTwo)
        {
            figure.TypeTwo = hasX && hasZ;
            if (arc)
                s.Error(line, $"{FormatG(figure.Code)}: the first block of the figure needs G00 or G01 (alarm PS0065).");
        }
        var kind = s.Motion == MotionRapid ? MoveKind.Rapid : MoveKind.Linear;
        if (kind != MoveKind.Rapid && s.Feed <= 0)
            s.Error(line, "Feed move without a feed rate (F).");
        int before = s.Moves.Count;
        var from = s.Position;
        if (arc && (s.Plane != Plane.ZX || lathe.Map == LatheMap.Cylinder))
        {
            DrivenArc(words, line, s);
        }
        else if (arc)
        {
            TurningArc(words, line, s);
        }
        else if (angle || lathe.OpenAngle is not null)
        {
            double degrees = 0;
            if (angle)
                degrees = words.TryGetValue(Lexer.CommaA, out a) || words.TryGetValue('A', out a) ? Angle(a) : 0;
            var corner = CornerWord(words, false, false, s);
            if (!hasX && !hasZ)
            {
                lathe.OpenAngle = (degrees, line, kind, corner);
                return;
            }
            if (AngleEnd(words, angle ? degrees : null, hasX, hasZ, line, s) is not { } end)
                return;
            TurnTo(kind, end, line, s);
            NoteCorner(corner, line, s, before);
            return;
        }
        else
        {
            double lead = lathe.Mode == Threading ? s.Feed : 0;
            if (lead > 0 && !words.ContainsKey('F') && words.ContainsKey('E'))
                s.WarnOnce("g32-e", line, "G32 with E (threads per inch) is not read; the lead of F is used.");
            var target = TurningTarget(words, s);
            if (lead > 0)
            {
                lathe.StartAngle = StartAngle(words, line, s);
                if (lathe.LeadChange < 0 && lead * lead + 2 * lathe.LeadChange * Lathe.LongerWay(from, target) <= 0)
                {
                    s.Error(line, "G34: the lead gets down to nothing before the end of the thread (alarm PS0313); K is left out.");
                    lathe.LeadChange = 0;
                }
            }
            TurnTo(kind, target, line, s, lead: lead);
            lathe.StartAngle = 0;
        }
        bool oneAxis = hasX != hasZ && s.Motion == MotionLinear && lathe.Mode == 0 && lathe.Map == LatheMap.Machine && (s.IsInsert || !lathe.Engaged);
        NoteCorner(CornerWord(words, oneAxis && hasX, oneAxis && hasZ, s), line, s, before);
    }

    private void NoteCorner(CornerCut? corner, int line, State s, int before)
    {
        if (corner is not { } cut)
            return;
        if (s.Moves.Count == before || s.Moves[^1].IsRapid)
            s.Warning(line, "A chamfer or a round needs a cutting move (G01) in its block; it is left out.");
        else if (cut.Size > 0)
            s.Corners[s.Moves.Count - 1] = cut;
    }

    /// <summary>,C and ,R, and on a move along one axis also I, K or C (chamfer) and R (round): the sign only says the way the next block goes.</summary>
    private CornerCut? CornerWord(Dictionary<char, Word> words, bool alongX, bool alongZ, State s)
    {
        if (words.TryGetValue(Lexer.CommaC, out var c))
            return new CornerCut(Math.Abs(Length(c, s)), CornerKind.Chamfer);
        if (words.TryGetValue(Lexer.CommaR, out var r))
            return new CornerCut(Math.Abs(Length(r, s)), CornerKind.Round);
        if (!alongX && !alongZ)
            return null;
        if (words.TryGetValue(alongX ? 'K' : 'I', out var i) || words.TryGetValue('C', out i))
            return new CornerCut(Math.Abs(Length(i, s)), CornerKind.Chamfer);
        return words.TryGetValue('R', out var round) ? new CornerCut(Math.Abs(Length(round, s)), CornerKind.Round) : null;
    }

    /// <summary>
    /// Direct drawing dimensions (§4.8): ,A is the angle of the line from +Z. With one axis it gives the other; a block with only an
    /// angle ends where the line of the next block, which has its end and its angle, starts.
    /// </summary>
    private Vec3? AngleEnd(Dictionary<char, Word> words, double? degrees, bool hasX, bool hasZ, int line, State s)
    {
        var lathe = s.Lathe!;
        var end = TurningTarget(words, s);
        static (double Z, double X) Way(double degrees) => (Math.Cos(degrees * Math.PI / 180), Math.Sin(degrees * Math.PI / 180));
        if (lathe.OpenAngle is { } open)
        {
            lathe.OpenAngle = null;
            if (degrees is not double second || !hasX || !hasZ)
            {
                s.Error(open.Line, "A line with only an angle (,A) needs X, Z and ,A in the next block (§4.8 of the manual); it is left out.");
                return end;
            }
            var (z1, x1) = Way(open.Angle);
            var (z2, x2) = Way(second);
            double cross = z1 * x2 - x1 * z2;
            if (Math.Abs(cross) < 1e-9)
            {
                s.Error(open.Line, "The two lines given with ,A run in the same direction: they do not meet.");
                return end;
            }
            var way = end - s.Position;
            double t = (way.Z * x2 - way.X * z2) / cross;
            int before = s.Moves.Count;
            TurnTo(open.Kind, Lathe.Point(s.Position.Z + z1 * t, s.Position.X + x1 * t), open.Line, s);
            NoteCorner(open.Corner, open.Line, s, before);
            return end;
        }
        if (degrees is not double angle || (hasX && hasZ))
            return end;
        var (z, x) = Way(angle);
        double run = hasX ? x : z, distance = hasX ? end.X - s.Position.X : end.Z - s.Position.Z;
        if (Math.Abs(run) < 1e-9)
        {
            s.Error(line, $"A line at {angle:0.###}° does not reach the given {(hasX ? 'X' : 'Z')}.");
            return null;
        }
        double length = distance / run;
        return Lathe.Point(s.Position.Z + z * length, s.Position.X + x * length);
    }

    private void TurningArc(Dictionary<char, Word> words, int line, State s)
    {
        var start = s.Position;
        var end = TurningTarget(words, s);
        var kind = s.Motion == MotionCw ? MoveKind.ArcClockwise : MoveKind.ArcCounterClockwise;
        double cz, cx;
        if (words.TryGetValue('R', out var rw))
        {
            double r = Length(rw, s), distance = Math.Sqrt((end.X - start.X) * (end.X - start.X) + (end.Z - start.Z) * (end.Z - start.Z)); // a Y of its own does not count
            if (distance < ArcMath.FullCircleTolerance)
            {
                s.Error(line, "An R arc cannot be a full circle; use I/J/K.");
                s.Position = end;
                return;
            }
            if (RadiusCentre(start.Z, start.X, end.Z, end.X, r, kind) is not var (z, x))
            {
                s.Error(line, $"Arc radius R{Math.Abs(r):0.###} is smaller than half the distance to the end point ({distance / 2:0.###}).");
                s.Position = end;
                return;
            }
            (cz, cx) = (z, x);
        }
        else if (words.ContainsKey('I') || words.ContainsKey('K'))
        {
            // I and K are radius values, from the start point (§ of G02 / G03).
            cx = start.X + (words.TryGetValue('I', out var iw) ? Length(iw, s) : 0);
            cz = start.Z + (words.TryGetValue('K', out var kw) ? Length(kw, s) : 0);
        }
        else
        {
            s.Error(line, "Arc needs a centre (K/I) or a radius (R).");
            s.Position = end;
            return;
        }
        var centre = new Vec3(cx, start.Y, cz);
        if (centre.ApproximatelyEquals(start))
        {
            s.Error(line, "Arc centre coincides with the start point (zero radius).");
            s.Position = end;
            return;
        }
        s.AddTurning(kind, start, end, centre, line);
        s.Position = end;
        s.Lathe!.AtHomeX = s.Lathe.AtHomeZ = false;
        var (r0, r1) = ArcMath.Radii(s.Moves[^1]);
        if (Math.Abs(r0 - r1) > _dialect.ArcRadiusTolerance)
        {
            double scale = s.Inch ? 1 / 25.4 : 1;
            string unit = s.Inch ? "in" : "mm";
            s.Error(line, $"Arc end point is not on the circle: start radius {r0 * scale:0.######} {unit}, end radius {r1 * scale:0.######} {unit}. Difference {Math.Abs(r0 - r1):0.#######} mm exceeds {_dialect.ArcRadiusTolerance:0.#######} mm.");
        }
    }

    // ---------------------------------------------------------------- G90, G92, G94

    private void SimpleCycle(Dictionary<char, Word> words, int line, State s)
    {
        var lathe = s.Lathe!;
        var start = s.Position;
        var target = TurningTarget(words, s);
        if (words.ContainsKey('X') || (words.ContainsKey('U') && !lathe.SystemB))
            lathe.CycleX = target.X;
        if (words.ContainsKey('Z') || (words.ContainsKey('W') && !lathe.SystemB))
            lathe.CycleZ = target.Z;
        // R of the manual; I (G90, G92) and K (G94) are the same word on other controls.
        if (words.TryGetValue('R', out var r) || words.TryGetValue(lathe.Mode == FaceCycle ? 'K' : 'I', out r))
            lathe.CycleTaper = Length(r, s);
        if (lathe.CycleX is not double x || lathe.CycleZ is not double z)
        {
            s.Warning(line, $"{FormatG(lathe.Mode)} needs X (U) and Z (W): nothing is cut until both are given.");
            return;
        }
        if (s.Feed <= 0)
            s.Error(line, "Feed move without a feed rate (F).");
        var end = Lathe.Point(z, x);
        if (lathe.Mode == ThreadCycle)
        {
            RunOutNote(line, s);
            lathe.StartAngle = StartAngle(words, line, s);
            RunSteps(TurningCycles.ThreadPass(start, Lathe.Point(start.Z, x + lathe.CycleTaper), end, lathe.RunOut * s.Feed), ThreadCycle, line, s, s.Feed);
            lathe.StartAngle = 0;
            return;
        }
        Vec3 first = lathe.Mode == TurnCycle ? Lathe.Point(start.Z, x + lathe.CycleTaper) : Lathe.Point(z + lathe.CycleTaper, start.X);
        var last = lathe.Mode == TurnCycle ? Lathe.Point(z, start.X) : Lathe.Point(start.Z, x);
        var (compensation, cycle) = (s.Compensation, s.Cycle);
        if (compensation != CutterCompensation.Off)
        {
            // The part lies the way the tool goes in; which of G41 and G42 is written does not matter (§4.1.5).
            double cut = lathe.Mode == TurnCycle ? z - start.Z : x - start.X, into = lathe.Mode == TurnCycle ? x - start.X : z - start.Z;
            bool left = cut * into > 0 == (lathe.Mode == FaceCycle);
            s.Compensation = left ? CutterCompensation.Left : CutterCompensation.Right;
        }
        s.Cycle = lathe.Mode;
        TurnTo(MoveKind.Rapid, first, line, s);
        TurnTo(MoveKind.Linear, end, line, s);
        TurnTo(MoveKind.Linear, last, line, s);
        s.Compensation = CutterCompensation.Off;
        TurnTo(MoveKind.Rapid, start, line, s);
        (s.Compensation, s.Cycle) = (compensation, cycle);
    }

    private static void RunOutNote(int line, State s)
    {
        if (s.Lathe!.RunOut <= 0)
            return;
        s.InfoOnce("run-out", line, s.Lathe.Haas
            ? (LocalText)"The thread runs out at 45° over its lead, as settings 95 and 96 have it at first (M24 switches it off)."
            : $"The thread runs out at 45° over {s.Lathe.RunOut:0.#} × its lead: assumed, the control has it in parameter 5130 (G76 P sets it).");
    }

    // ---------------------------------------------------------------- G70–G76

    private void TurningRepeat(int code, Dictionary<char, Word> words, int line, State s)
    {
        var lathe = s.Lathe!;
        bool hasFigure = words.TryGetValue('P', out var p) & words.TryGetValue('Q', out var q);
        if (!hasFigure)
        {
            // The first of the two blocks: U W R are the depth, the escape and the like.
            if (code == 700)
            {
                s.Error(line, "G70 without P and Q: the blocks of the figure are not given.");
            }
            else if (code == 730)
            {
                if (words.TryGetValue('U', out var i)) lathe.PatternX = Length(i, s);
                if (words.TryGetValue('W', out var k)) lathe.PatternZ = Length(k, s);
                if (words.TryGetValue('R', out var d)) lathe.PatternTimes = Math.Clamp((int)Math.Round(d.Value), 1, 1000);
            }
            else
            {
                if (words.TryGetValue(code == 710 ? 'U' : 'W', out var d)) lathe.CutDepth = Math.Abs(Length(d, s));
                if (words.TryGetValue('R', out var e)) lathe.Escape = Math.Abs(Length(e, s));
            }
            return;
        }
        if (lathe.Figure is not null)
        {
            s.Error(line, $"{FormatG(code)} inside the figure of another cycle: it is left out.");
            return;
        }
        if (code is 710 or 720 && words.TryGetValue('D', out var oneBlock))
            lathe.CutDepth = Math.Abs(oneBlock.HasDecimalPoint || lathe.Haas ? Length(oneBlock, s) : FromThousandths(oneBlock, s)); // all in one block (Haas, older Fanuc)
        if (code == 730 && words.TryGetValue('D', out var times))
        {
            lathe.PatternTimes = Math.Clamp((int)Math.Round(times.Value), 1, 1000);
            if (words.TryGetValue('I', out var i)) lathe.PatternX = Length(i, s);
            if (words.TryGetValue('K', out var k)) lathe.PatternZ = Length(k, s);
        }
        s.CarryPart(); // before the first move that the cycle takes for its own
        lathe.Figure = new TurningFigure(code, line, (int)Math.Round(p.Value), (int)Math.Round(q.Value), s.Position, s.Moves.Count)
        {
            AllowanceX = code != 700 && words.TryGetValue('U', out var u) ? FromDiameter(u, s) : 0,
            AllowanceZ = code != 700 && words.TryGetValue('W', out var w) ? Length(w, s) : 0,
            Feed = s.Feed,
            FeedMode = s.FeedMode,
            Spindle = s.Spindle,
            SurfaceSpeed = lathe.SurfaceSpeed,
            SurfaceSpeedOn = lathe.SurfaceSpeedOn,
            Motion = s.Motion,
            Messages = s.Diagnostics.Count,
        };
    }

    /// <summary>Finds the figure of the cycle in the block just run; the next block to run is its first one.</summary>
    private static int StartFigure(TurningFigure figure, List<Block> blocks, int pc, int mainEnd, IEnumerable<int> externalStarts, State s)
    {
        int? start = FindSequence(blocks, pc, mainEnd, externalStarts, figure.From, onwards: true);
        int? end = start is int at ? FindSequence(blocks, at, mainEnd, externalStarts, figure.To, onwards: true) : null;
        if (start is int from && figure.From == figure.To)
            end = from;
        if (start is not int first || end is not int last || last < first)
        {
            s.Error(figure.Line, $"{FormatG(figure.Code)} P{figure.From} Q{figure.To}: there are no blocks N{figure.From} to N{figure.To} in this program; the cycle is left out.");
            s.Lathe!.Figure = null;
            return pc + 1;
        }
        (figure.StartPc, figure.EndPc) = (first, last);
        // After roughing the block after Q is next, after G70 the one after G70 (§4.2.1, §4.2.4).
        figure.ResumePc = figure.Code != 700 && last > pc ? last + 1 : pc + 1;
        return first;
    }

    /// <summary>
    /// A call between the blocks P and Q: a Haas runs the subprogram as a part of the figure (Lathe 2025, G70), a Fanuc has none there
    /// (B-64604EN-1/01 §4.2.8).
    /// </summary>
    private static bool MayCallInFigure(TurningFigure figure, bool last, Block block, State s)
    {
        string code = s.CallLocal ? "M97" : block.Words.Any(w => w is { Letter: 'M', Value: 98 }) ? "M98" : "G65";
        if (s.Lathe!.Haas && !last)
            return true;
        figure.Failed = true;
        s.Error(block.Line, s.Lathe.Haas
            ? (LocalText)$"{code} in the last block of the figure of {FormatG(figure.Code)}: whether the subprogram still belongs to it is not known, so the cycle is left out. Write the call in a block before N{figure.To}."
            : $"{code} between the blocks P and Q of {FormatG(figure.Code)}: no subprogram or macro can be called there (§4.2.8 of the manual), and the control stops. The cycle is left out.");
        return false;
    }

    /// <summary>The figure has run: G70 leaves it as it is, G71–G73 cut it in many passes.</summary>
    private void FinishFigure(TurningFigure figure, State s)
    {
        var lathe = s.Lathe!;
        lathe.Figure = null;
        if (lathe.OpenAngle is { } open)
        {
            lathe.OpenAngle = null;
            s.Error(open.Line, "A line with only an angle (,A) needs X, Z and ,A in the next block (§4.8 of the manual); it is left out.");
        }
        if (figure.Failed)
        {
            RemoveMoves(figure.FirstMove, s);
            s.Position = figure.Start;
            TakeBack();
            return;
        }
        if (s.Moves.Count == figure.FirstMove)
        {
            s.Error(figure.Line, $"{FormatG(figure.Code)}: there is no move between N{figure.From} and N{figure.To}; the cycle is left out.");
            return;
        }
        if (figure.Code == 700)
        {
            var compensation = s.Compensation;
            s.Compensation = CutterCompensation.Off;
            TurnTo(MoveKind.Rapid, figure.Start, figure.Line, s);
            s.Compensation = compensation;
            s.Motion = figure.Motion;
            return;
        }

        if (s.Corners.Keys.Any(k => k >= figure.FirstMove))
            CutTurningCorners(s, figure.FirstMove);
        var shape = s.Moves.GetRange(figure.FirstMove, s.Moves.Count - figure.FirstMove);
        var side = TurningPath.SideOf(shape, s.Moves.ElementAtOrDefault(figure.FirstMove - 1));
        lathe.FigureSides[shape[0].Tool] = lathe.FigureSides.GetValueOrDefault(shape[0].Tool) + side;
        bool departs = shape[^1].Compensation == CutterCompensation.Off && shape.Exists(m => m.Compensation != CutterCompensation.Off); // G40 in the last block
        RemoveMoves(figure.FirstMove, s);
        if (shape.Exists(m => m.Compensation != CutterCompensation.Off && m.CompensationRadius > 0))
            shape = TurningPath.Compensate(shape, s.Diagnostics, _options.OutsideCorners == OutsideCorners.Straight,
                m => m.Turning?.Tip ?? ToolTip(m.Tool, s) ?? side.Tip).ToList();
        s.Position = figure.Start;
        TakeBack();
        if (figure.Feed <= 0)
            s.Error(figure.Line, "Feed move without a feed rate (F).");

        if (figure.Code == 730)
        {
            RunSteps(TurningCycles.Repeat(shape, lathe.PatternTimes, lathe.PatternX, lathe.PatternZ, figure.AllowanceX, figure.AllowanceZ), 730, figure.Line, s);
            return;
        }
        string g = FormatG(figure.Code);
        if (lathe.CutDepth is not > 1e-3)
        {
            s.Error(figure.Line, $"{g}: the depth of a cut is not given ({(figure.Code == 710 ? "G71 U… R…" : "G72 W… R…")} in the block before); the cycle is left out.");
            return;
        }
        if (lathe.Escape is null)
            s.InfoOnce("g71-escape", figure.Line, lathe.Haas
                ? (LocalText)$"{g} without the escape R: 0.5 mm is assumed, the control has it in setting 287."
                : $"{g} without the escape R: 0.5 mm is assumed, the control has it in parameter 5133.");
        bool facing = figure.Code == 720;
        double into = facing ? shape[0].End.Z - shape[0].Start.Z : shape[0].End.X - shape[0].Start.X;
        if (Math.Abs(into) < 1e-9)
        {
            s.Error(figure.Line, facing
                ? (LocalText)$"G72: the first block of the figure does not move Z (alarm PS0325); the cycle is left out."
                : $"G71: the first block of the figure does not move X (alarm PS0325); the cycle is left out.");
            return;
        }
        double left = facing ? figure.AllowanceZ : figure.AllowanceX;
        if (left * into > 1e-9)
            s.Warning(figure.Line, $"{g}: the sign of the allowance {(facing ? 'W' : 'U')} takes the roughing deeper than the figure, not less deep: the part would be cut too small.");
        var (steps, faults) = TurningCycles.Remove(shape, facing, figure.TypeTwo, lathe.CutDepth.Value, lathe.Escape ?? 0.5, figure.AllowanceX, figure.AllowanceZ, departs);
        if ((faults & FigureFault.BackAlongCut) != 0)
            s.Error(figure.Line, $"{g}: the figure turns back in {(facing ? 'X' : 'Z')}, the control stops (alarm PS0064).");
        if ((faults & FigureFault.Pocket) != 0)
        {
            s.Error(figure.Line, $"{g}: the figure has a pocket, but its first block has only {(facing ? 'Z' : 'X')} (type I): the control stops (alarm PS0329). " +
                $"For type II write {(facing ? "U0" : "W0")} in the block N{figure.From} too; it is drawn so.");
        }
        if ((faults & FigureFault.AboveStart) != 0)
            s.Error(figure.Line, $"{g}: the figure goes further out than the start point of the cycle, where nothing can be cut (§4.2.1).");
        RunSteps(steps, figure.Code, figure.Line, s);

        // F and S in the figure are for G70; the cycle has its own.
        void TakeBack()
        {
            (s.Feed, s.FeedMode, s.Spindle, s.Motion) = (figure.Feed, figure.FeedMode, figure.Spindle, figure.Motion);
            (lathe.SurfaceSpeed, lathe.SurfaceSpeedOn) = (figure.SurfaceSpeed, figure.SurfaceSpeedOn);
        }
    }

    /// <summary>The tip direction of a tool, when its comment or the table says it.</summary>
    private int? ToolTip(int tool, State s) =>
        (_options.Tools.TryGetValue(tool, out var configured) ? configured : s.Tools.GetValueOrDefault(tool))?.Turning?.Tip;

    /// <summary><see cref="CutCorners"/> in the ZX plane.</summary>
    private static void CutTurningCorners(State s, int first = 0)
    {
        for (int i = first; i < s.Moves.Count; i++)
            s.Moves[i] = CutterCompensator.ToXy(s.Moves[i]) with { OwnPlane = s.Moves[i].Plane };
        CutCorners(s, first);
        for (int i = first; i < s.Moves.Count; i++)
        {
            var move = CutterCompensator.FromXy(s.Moves[i], s.Moves[i].OwnPlane ?? Plane.ZX) with { OwnPlane = null };
            // With G96 the feed is the mean over the diameters of a move: each piece at a corner has its own.
            if (move is { IsRapid: false, Turning: { SurfaceSpeed: > 0, FeedPerTurn: > 0, IsThread: false } motion })
                move = move with { Feed = Lathe.MinuteFeed(motion, move.SpindleSpeed, move.Kind, move.Start, move.End, move.Center) };
            s.Moves[i] = move;
        }
        foreach (int index in s.Corners.Keys.Where(k => k >= first).ToList())
            s.Corners.Remove(index);
    }

    private void TurningPeck(int code, Dictionary<char, Word> words, int line, State s)
    {
        var lathe = s.Lathe!;
        bool alongX = code == 750;
        bool hasEnd = words.Keys.Any(k => k is 'X' or 'Z' or 'U' or 'W');
        if (!hasEnd)
        {
            if (words.TryGetValue('R', out var e))
                lathe.PeckRetract = Math.Abs(Length(e, s));
            return;
        }
        var end = TurningTarget(words, s);
        // P steps in X, Q in Z; I and K in one-block programs.
        double Step(char fanuc, char other) => words.TryGetValue(fanuc, out var w) ? Math.Abs(FromThousandths(w, s))
            : words.TryGetValue(other, out w) ? Math.Abs(Length(w, s)) : 0;
        double p = Step('P', 'I'), q = Step('Q', 'K');
        // D is the relief of a Haas and of programs that have the whole cycle in one block, without a sign; R that of the others.
        double relief = lathe.Haas && words.TryGetValue('D', out var d) ? Math.Abs(Length(d, s)) : words.TryGetValue('R', out d) ? Length(d, s)
            : words.TryGetValue('D', out d) ? Math.Abs(d.HasDecimalPoint ? Length(d, s) : FromThousandths(d, s)) : 0;
        if (s.Feed <= 0)
            s.Error(line, "Feed move without a feed rate (F).");
        double width = alongX ? Math.Abs(end.Z - s.Position.Z) : Math.Abs(end.X - s.Position.X);
        if (width > 1e-6 && (alongX ? q : p) <= 0)
            s.Warning(line, $"{FormatG(code)}: the step to the next groove ({(alongX ? 'Q' : 'P')}) is not given; only the first and the last are cut.");
        RunSteps(TurningCycles.Peck(s.Position, end, alongX, alongX ? p : q, alongX ? q : p, lathe.PeckRetract, relief), code, line, s);
    }

    private void TurningThread(Dictionary<char, Word> words, int line, State s)
    {
        var lathe = s.Lathe!;
        bool hasEnd = words.Keys.Any(k => k is 'X' or 'Z' or 'U' or 'W');
        if (!hasEnd)
        {
            if (words.TryGetValue('P', out var mra))
            {
                int value = (int)Math.Round(mra.Value);
                lathe.ThreadFinishes = Math.Max(1, value / 10000);
                lathe.RunOut = value / 100 % 100 / 10.0;
                lathe.ThreadAngle = value % 100;
            }
            if (words.TryGetValue('Q', out var least))
                lathe.ThreadLeast = Math.Abs(FromThousandths(least, s));
            if (words.TryGetValue('R', out var finish))
                lathe.ThreadFinish = Math.Abs(Length(finish, s));
            return;
        }
        var start = s.Position;
        var end = TurningTarget(words, s);
        bool oneBlock = words.ContainsKey('K') || words.ContainsKey('D');
        double height = oneBlock ? words.TryGetValue('K', out var k) ? Math.Abs(Length(k, s)) : 0 : words.TryGetValue('P', out k) ? Math.Abs(FromThousandths(k, s)) : 0;
        double first = oneBlock ? words.TryGetValue('D', out var d) ? Math.Abs(d.HasDecimalPoint ? Length(d, s) : FromThousandths(d, s)) : 0 : words.TryGetValue('Q', out d) ? Math.Abs(FromThousandths(d, s)) : 0;
        double taper = words.TryGetValue(oneBlock ? 'I' : 'R', out var i) ? Length(i, s) : 0;
        double angle = oneBlock && words.TryGetValue('A', out var aw) ? aw.Value : lathe.Haas ? 0 : lathe.ThreadAngle; // Haas: 0 when there is no A
        // In one block P says how the cuts go: 2 and 4 on both flanks in turn, 3 and 4 as deep each time.
        int way = oneBlock && words.TryGetValue('P', out var pw) ? (int)Math.Round(pw.Value) : 1;
        double lead = s.Feed;
        if (height <= 0 || first <= 0 || lead <= 0 || Math.Abs(end.Z - start.Z) < 1e-9)
        {
            s.Error(line, "G76 needs the height of the thread (P), the depth of the first cut (Q), the lead (F) and an end in Z; it is left out.");
            return;
        }
        double finishing = Math.Min(lathe.ThreadFinish, height);
        int outside = start.X > end.X ? 1 : -1; // −1: an inside thread
        double crest = end.X + outside * height;
        if ((start.X - crest) * outside < -1e-6)
            s.Warning(line, "G76 starts inside the material of the thread: the start point is not clear of its crest.");
        int along = end.Z < start.Z ? -1 : 1;
        double slope = Math.Tan(Math.Clamp(angle, 0, 120) / 2 * Math.PI / 180);
        if (lathe.Haas)
        {
            s.InfoOnce("g76-settings", line, "The finish allowance of threads (Setting 289, 86 on older controls) and the least cut (Setting 99) of the machine are not known: the cuts of G76 are drawn without an allowance and with at least 0.0254 mm, as Setting 99 is at first.");
        }
        // Without an allowance the last cut of a Haas is already the finishing one; Fanuc repeats it, as often as P says.
        int finishes = lathe.Haas && finishing <= 0 ? 0 : lathe.ThreadFinishes;
        var steps = new List<CycleStep>();
        int cut = 0;
        foreach (double depth in TurningCycles.ThreadDepths(height, first, lathe.ThreadLeast, finishing, finishes, evenly: way is 3 or 4))
        {
            // One flank cuts: a shallower cut stands back along the flank; with both, the next one stands forward along the other.
            int side = way is 2 or 4 && ++cut % 2 == 0 ? 1 : -1;
            double z = start.Z + side * along * (height - depth) * slope;
            var bottom = Lathe.Point(end.Z, crest - outside * depth);
            steps.AddRange(TurningCycles.ThreadPass(start, Lathe.Point(z, bottom.X + taper), bottom, lathe.RunOut * lead));
        }
        // In two blocks Q is the first cut there; in one block it is free for the angle.
        lathe.StartAngle = oneBlock ? StartAngle(words, line, s) : 0;
        RunSteps(steps, 760, line, s, lead);
        lathe.StartAngle = 0;
    }

    // ---------------------------------------------------------------- G80–G89

    private static void StartDrill(int g, State s)
    {
        var lathe = s.Lathe!;
        if (lathe.Mode != g)
            EndMode(lathe);
        lathe.Mode = g;
    }

    /// <summary>G83, G84, G85 along Z and G87, G88, G89 along X (§4.3), and G81, G82, G86 as programs have them.</summary>
    private void TurningDrill(Dictionary<char, Word> words, int line, State s)
    {
        var lathe = s.Lathe!;
        bool side = lathe.Haas ? HaasSideDrills.Contains(lathe.Mode) : FanucSideDrills.Contains(lathe.Mode);
        var target = TurningTarget(words, s);
        lathe.DrillStart ??= side ? s.Position.X : s.Position.Z;
        double start = lathe.DrillStart.Value;
        bool hasEnd = side ? words.ContainsKey('X') || words.ContainsKey('U') : words.ContainsKey('Z') || words.ContainsKey('W');
        double given = side ? target.X : target.Z;
        if (words.TryGetValue('R', out var r))
        {
            // R is a distance from where the cycle starts (a radius value); a plane in Z on Haas, and in programs where the distance would go away from the hole.
            double value = side && lathe.Haas ? FromDiameter(r, s) : Length(r, s), level = start + value;
            double bottom = hasEnd ? given : lathe.DrillEnd ?? start;
            bool away = (level - start) * (bottom - start) < -1e-9;
            if (lathe.Haas || lathe.SystemB && !lathe.Incremental || away)
            {
                if (away && !lathe.Haas)
                    s.InfoOnce("drill-r", line, $"R{r.Value:0.###} of the drilling cycle is read as a position: as a distance from the start point (Fanuc) it would go away from the hole.");
                level = value;
            }
            lathe.DrillR = level;
        }
        double rLevel = lathe.DrillR ?? start;
        if (hasEnd)
        {
            char incremental = side ? 'U' : 'W';
            lathe.DrillEnd = words.TryGetValue(incremental, out var distance) && !lathe.SystemB ? rLevel + (side ? FromDiameter(distance, s) : Length(distance, s)) : given;
        }
        if (lathe.DrillEnd is not double end)
        {
            s.Error(line, "Canned cycle without a hole depth (Z).");
            return;
        }
        if (s.Feed <= 0)
            s.Error(line, "Feed move without a feed rate (F).");
        double other = side ? target.Z : target.X;
        Vec3 At(double depth) => side ? new Vec3(depth, target.Y, other) : new Vec3(other, target.Y, depth);
        var steps = new List<CycleStep> { CycleStep.Rapid(At(side ? s.Position.X : s.Position.Z)), CycleStep.Rapid(At(rLevel)) };
        if (lathe.Haas)
        {
            // Each hole of a Haas has the pecks of the one before until others are given; on a Fanuc one without Q is drilled in one go (§4.3.1).
            if (words.ContainsKey('I'))
                lathe.DrillPecks.Remove('Q');
            foreach (char letter in "QIJK")
            {
                if (words.TryGetValue(letter, out var word))
                    lathe.DrillPecks[letter] = word;
            }
            words = new(words.Concat(lathe.DrillPecks.Where(p => !words.ContainsKey(p.Key))));
        }
        double peck = words.TryGetValue('Q', out var q) && lathe.Mode is not (840 or 880 or 1840 or 950 or 1860 or 1950 or 1960) ? Math.Abs(FromThousandths(q, s)) : 0;
        double way = Math.Abs(end - rLevel);
        int down = end < rLevel ? -1 : 1;
        bool full = lathe.Mode is 836 or 876 || lathe.Haas;
        // Haas: the first peck I gets smaller by J each time, down to K.
        double less = 0, least = peck;
        bool shrinking = lathe.Haas && lathe.Mode is 830 or 2430 && peck <= 0 && words.ContainsKey('I');
        if (shrinking)
        {
            double Peck(char letter) => words.TryGetValue(letter, out var w) ? Math.Abs(Length(w, s)) : 0;
            (peck, less, least) = (Peck('I'), Peck('J'), Peck('K'));
        }
        if (peck > 1e-3)
        {
            double next = peck;
            for (double depth = peck; depth < way - 1e-6; depth += next)
            {
                next = Math.Max(next - less, Math.Max(least, 0.01));
                steps.Add(CycleStep.Feed(At(rLevel + down * depth)));
                if (full)
                    steps.Add(CycleStep.Rapid(At(rLevel)));
                steps.Add(CycleStep.Rapid(At(rLevel + down * (depth - Math.Min(_dialect.PeckClearance, next / 2)))));
            }
        }
        steps.Add(CycleStep.Feed(At(end)));
        bool feedOut = lathe.Mode is 840 or 850 or 880 or 890 or 1840 or 950 or 1860 or 1950 or 1960 or 2450 or 2490;
        steps.Add(feedOut ? CycleStep.Feed(At(rLevel)) : CycleStep.Rapid(At(rLevel)));
        if (!lathe.ReturnToR)
            steps.Add(CycleStep.Rapid(At(start)));
        int repeats = (!shrinking && words.TryGetValue('K', out var k)) || words.TryGetValue('L', out k) ? Math.Clamp((int)Math.Round(k.Value), 0, 9999) : 1;
        if (repeats > 0)
            RunSteps(steps, lathe.Mode, line, s);
        // With H each time is as far round as the one before; without it they would all be the same hole.
        double around = words.TryGetValue('H', out var h) && !lathe.SystemB || words.TryGetValue('C', out h) && lathe.Incremental ? Angle(h) : 0;
        for (int i = 1; i < repeats && around != 0; i++)
        {
            lathe.TargetC = lathe.C + around;
            RunSteps(steps, lathe.Mode, line, s);
        }
        if (words.TryGetValue('P', out var dwell) && dwell.Value > 0)
            s.Dwell(dwell.HasDecimalPoint ? dwell.Value : dwell.Value / 1000, line);
    }
}
