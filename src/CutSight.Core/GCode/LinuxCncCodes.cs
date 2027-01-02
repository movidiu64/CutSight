using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

// LinuxCNC: the codes it has, or reads in its own way (G-code and M-code pages of its documentation).
public sealed partial class Interpreter
{
    private const int LinuxCncTap = 331, LinuxCncThread = 330, LinuxCncSpline = 50, LinuxCncQuadratic = 51,
        LinuxCncNurbs = 52, LinuxCncNurbsEnd = 53;

    /// <summary>Modal groups of LinuxCNC's G-codes (code × 10 → group); a code that is not here does not exist there.</summary>
    private static readonly Dictionary<int, string> LinuxCncGroups = Groups(
        ("motion", [0, 10, 20, 30, 330, 331, 382, 383, 384, 385, 50, 51, 52, 53, 730, 740, 760, 800, 810, 820, 830, 840, 850, 860, 870, 880, 890,
            700, 710, 711, 712, 720, 721, 722]),
        ("non-modal", [40, 100, 280, 281, 300, 301, 520, 530, 920, 921, 922, 923]),
        ("plane", [170, 180, 190, 171, 181, 191]),
        ("distance", [900, 910]),
        ("arc distance", [901, 911]),
        ("feed rate mode", [930, 940, 950]),
        ("units", [200, 210]),
        ("cutter compensation", [400, 410, 420, 411, 421]),
        ("tool length", [430, 431, 432, 490]),
        ("return level", [980, 990]),
        ("coordinate system", [540, 550, 560, 570, 580, 590, 591, 592, 593]),
        ("path control", [610, 611, 640]),
        ("spindle speed mode", [960, 970]),
        ("lathe diameter", [70, 80]));

    private static Dictionary<int, string> Groups(params (string Name, int[] Codes)[] groups) =>
        groups.SelectMany(g => g.Codes.Select(c => (c, g.Name))).ToDictionary(x => x.c, x => x.Name);

    private static bool IsLinuxCncProbe(int code) => code is >= 382 and <= 385;

    /// <summary>
    /// The codes of a block that LinuxCNC has or reads in its own way are carried out and taken out of the block; the
    /// others are left for the common reading. Returns the moves to run after the block's F, S, T and M6.
    /// </summary>
    /// <param name="skip">The block's X / Y / Z are not a plain move.</param>
    private Action? LinuxCncCodes(List<int> gCodes, List<int> mCodes, Dictionary<char, Word> words, int line, State s, out bool skip)
    {
        var p = s.LinuxCnc!;
        skip = false;
        s.HhArcDegrees = null;
        s.ArcTurns = 1;
        LinuxCncConflicts(gCodes, line, s);

        // Settings, in the order LinuxCNC carries them out.
        if (gCodes.Remove(960))
        {
            s.WarnOnce("lcnc-g96", line, "G96 (constant surface speed) is for lathes: the spindle speed is not worked out from it.");
            words.Remove('S');
            words.Remove('D');
        }
        gCodes.Remove(970);
        LinuxCncModeCodes(mCodes, words, line, s);
        if (gCodes.Remove(40))
        {
            if (words.Remove('P', out var seconds))
                s.Dwell(seconds.Value, line);
            else
                s.Error(line, "G4 needs P, the pause in seconds.");
        }
        foreach (int code in gCodes.Where(g => g is 171 or 181 or 191).ToList())
        {
            s.WarnOnce("lcnc-uvw-plane", line, $"{FormatG(code)} (a plane of U, V and W) is not simulated.");
            gCodes.Remove(code);
        }
        if (gCodes.Remove(200))
            s.Inch = true;
        if (gCodes.Remove(210))
            s.Inch = false;
        if (gCodes.Remove(70))
            s.WarnOnce("lcnc-g7", line, "G7 (X as a diameter) is for lathes and is not simulated: X is read as it is written.");
        gCodes.Remove(80);
        LinuxCncCompensation(gCodes, words, line, s);
        // G40, G41 and G42 come before the codes below, G93 to G95 before the motion.
        bool compensated = !gCodes.Contains(400) && (s.Compensation != CutterCompensation.Off || gCodes.Contains(410) || gCodes.Contains(420));
        bool inverseTime = gCodes.Contains(930) || (s.FeedMode == InverseTimeFeed && !gCodes.Contains(940) && !gCodes.Contains(950));
        if (gCodes.Contains(530) && compensated)
            LinuxCncNotCompensated(530, line, s);
        if (gCodes.Contains(430) && words.TryGetValue('H', out var register) && register.Value < 0)
            s.Error(line, "G43 with a negative H: LinuxCNC stops with an error.");
        foreach (int code in gCodes.Where(g => g is 431 or 432).ToList())
        {
            s.InfoOnce("length-offset", line, "G43.1 / G43.2: the path shows the tool tip. The length given is assumed to be the right one.");
            (s.LengthOn, s.LengthRegister) = (true, s.Tool); // a length of its own for this tool
            gCodes.Remove(code);
            skip = true;
        }
        if (gCodes.Remove(640))
        {
            words.Remove('P');
            words.Remove('Q');
        }
        foreach (int code in gCodes.Where(g => LinuxCncGroups.GetValueOrDefault(g) == "coordinate system").ToList())
        {
            int system = code > 590 ? code : code / 10;
            if (compensated)
                LinuxCncNotCompensated(code, line, s);
            if (system != 54 && !s.WorkTable.ContainsKey(system))
                s.WarnOnce($"work-{system}", line, system < 60
                    ? (LocalText)$"{FormatG(code)}: its offset is not known, so this part is drawn on top of G54. Set it with G10 L2 / L20 in the program or in the viewer (Setup)."
                    : $"{FormatG(code)}: its offset is not known, so this part is drawn on top of G54. Set it with G10 L2 / L20 in the program.");
            s.Reframe(() => s.WorkCode = system);
            gCodes.Remove(code);
        }
        // G90 and G91 hold for the codes below already.
        if (gCodes.Contains(900))
            s.Absolute = true;
        else if (gCodes.Contains(910))
            s.Absolute = false;
        LinuxCncPolar(words, line, s);

        // Codes that use the block's axis words themselves; the motion mode stays as it is.
        int? own = gCodes.Cast<int?>().FirstOrDefault(g => g is 100 or 280 or 281 or 300 or 301 or 520 or 920 or 921 or 922 or 923);
        int? motion = gCodes.Cast<int?>().LastOrDefault(g => LinuxCncGroups.GetValueOrDefault(g!.Value) == "motion");
        if (own is int nonModal)
        {
            gCodes.Remove(nonModal);
            if (motion is int beside && beside != 800)
            {
                if (nonModal is not (921 or 922 or 923 or 281 or 301))
                    s.Error(line, $"{FormatG(nonModal)} and {FormatG(beside)} both use the axes of the block: LinuxCNC stops with an error; {FormatG(nonModal)} is used.");
            }
            bool axisWords = nonModal is not (921 or 922 or 923 or 281 or 301);
            if (axisWords)
                skip = true;
            LinuxCncOffsets(nonModal, words, line, s);
            if (axisWords)
            {
                if (motion is not null)
                    p.Motion = motion == 800 ? null : motion;
                return nonModal is 280 or 300 ? () => LinuxCncHome(nonModal, words, line, s) : null;
            }
        }
        if (skip)
            return null;

        bool axes = words.ContainsKey('X') || words.ContainsKey('Y') || words.ContainsKey('Z');
        int? before = p.Motion;
        if (motion is int given)
            p.Motion = given is 800 or LinuxCncNurbsEnd ? null : given;
        int? now = motion ?? (axes || words.ContainsKey('I') || words.ContainsKey('J') || words.ContainsKey('K') || words.ContainsKey('R') ? p.Motion : null);
        if (now != LinuxCncSpline && (now is not null || motion is not null))
            p.SplineEnd = null;
        if (p.Nurbs is not null && now is not (null or LinuxCncNurbs or LinuxCncNurbsEnd))
        {
            s.Error(line, "G5.2 is not ended with G5.3 before the next move: the curve is left out.");
            s.Position = p.Nurbs.Value.Points[0].Point;
            p.Nurbs = null;
        }

        if (inverseTime && now is 10 or 20 or 30 && (axes || now != 10) && !words.ContainsKey('F'))
            s.Error(line, $"G93 (inverse time): every line with G1, G2 or G3 needs its own F. LinuxCNC stops with an error; {(s.Feed > 0 ? (LocalText)"the F of before is used" : "the time of the move is not known")}.");

        switch (now)
        {
            case null:
                if (axes)
                {
                    s.Error(line, "X, Y or Z without a motion code in force (after G80 or at the start of the program): LinuxCNC stops with an error; the move is left out.");
                    skip = true;
                }
                return null;
            case 800:
                if (axes && !gCodes.Contains(530))
                {
                    s.Error(line, "G80 with X, Y or Z in its block: LinuxCNC stops with an error; the axes are left out.");
                    skip = true;
                }
                return null;
            case 20 or 30:
                if (words.Remove('P', out var turns))
                {
                    if (turns.Value < 1 || Math.Abs(turns.Value - Math.Round(turns.Value)) > 1e-6 || turns.Value > MaxHelixTurns)
                        s.Error(line, $"{FormatG(now.Value)} P (the turns) must be a whole number from 1; one turn is drawn.");
                    else
                        s.ArcTurns = (int)Math.Round(turns.Value);
                }
                if (s.ArcCenterAbsolute && !words.ContainsKey('R'))
                {
                    var (u, v) = s.Plane switch { Plane.XY => ('I', 'J'), Plane.ZX => ('I', 'K'), _ => ('J', 'K') };
                    if (words.ContainsKey(u) != words.ContainsKey(v))
                        s.Error(line, $"With G90.1 the centre needs both {u} and {v}: LinuxCNC stops with an error.");
                }
                return null;
            case 0 or 10:
                return null;
            case 870 or 880:
                s.Error(line, $"{FormatG(now.Value)} does not exist in LinuxCNC: it stops with an error; the hole is left out.");
                break;
            case (>= 700 and <= 722) or 760:
                s.WarnOnce($"lcnc-{now}", line, $"{FormatG(now.Value)} is a lathe cycle in LinuxCNC; it is not simulated.");
                break;
            case >= 730 and <= 890:
                if (LinuxCncCycle(now.Value, before, compensated, inverseTime, words, line, s))
                    return null;
                break;
            default:
            {
                // Spindle-synchronized moves, probing and splines.
                int code = now.Value;
                gCodes.Remove(code);
                s.EndCycle();
                skip = true;
                return () => LinuxCncMotion(code, words, line, s);
            }
        }
        gCodes.Remove(now.Value);
        skip = true;
        return null;
    }

    private static void LinuxCncNotCompensated(int code, int line, State s) =>
        s.Error(line, $"{FormatG(code)} with cutter compensation on: LinuxCNC stops with an error.");

    /// <summary>Codes LinuxCNC does not have, and two codes of one group in a block: it stops there with an error.</summary>
    private static void LinuxCncConflicts(List<int> gCodes, int line, State s)
    {
        var seen = new Dictionary<string, int>();
        foreach (int g in gCodes.ToList())
        {
            if (!LinuxCncGroups.TryGetValue(g, out string? group))
            {
                s.Error(line, $"{FormatG(g)} is not a LinuxCNC code: it stops with an error; the code is left out.");
                gCodes.RemoveAll(c => c == g);
            }
            else if (seen.TryGetValue(group, out int other))
            {
                s.Error(line, $"{FormatG(other)} and {FormatG(g)} are in the same block and the same group ({group}): LinuxCNC stops with an error; the last one is used.");
                gCodes.Remove(other);
                seen[group] = g;
            }
            else
            {
                seen[group] = g;
            }
        }
    }

    /// <summary>M61, M70–M73, inputs and the machine's own M-codes.</summary>
    private static void LinuxCncModeCodes(List<int> mCodes, Dictionary<char, Word> words, int line, State s)
    {
        var p = s.LinuxCnc!;
        var frame = p.Frames.Peek();
        foreach (int m in mCodes)
        {
            switch (m)
            {
                case 61:
                    if (words.Remove('Q', out var tool))
                    {
                        s.Tool = s.PendingTool = (int)Math.Round(tool.Value);
                        s.ToolChanges.Add(new ToolChange(line, s.Tool, s.Moves.Count));
                    }
                    else
                    {
                        s.Error(line, "M61 needs Q, the number of the tool in the spindle.");
                    }
                    break;
                case 70 or 73:
                    frame.Saved = KeepModes(s);
                    frame.RestoreAtEnd = m == 73;
                    if (m == 73 && p.Frames.Count == 1)
                        s.InfoOnce("lcnc-m73", line, "M73 in the main program: the state is kept, but it only comes back at the end of a subroutine.");
                    break;
                case 71:
                    frame.Saved = null;
                    break;
                case 72:
                    if (frame.Saved is { } modes)
                        RestoreModes(modes, s);
                    else
                        s.Error(line, "M72 without a state kept by M70 at this level: LinuxCNC stops with an error.");
                    break;
                case 66:
                    p.Set(5399, 0);
                    s.InfoOnce("lcnc-m66", line, "M66 (wait for an input) is not simulated: #5399 is 0.");
                    break;
                case >= 100 and <= 199:
                    s.InfoOnce($"lcnc-m{m}", line, $"M{m} runs a program of the machine's owner; what it does is not known here.");
                    break;
                case 97:
                    s.Error(line, "M97 is not a LinuxCNC code: it stops with an error.");
                    break;
            }
        }
        mCodes.RemoveAll(m => m is 97 or 199);
    }

    /// <summary>G40, G41 / G42 (D a tool, else the tool in the spindle) and G41.1 / G42.1 (D a diameter).</summary>
    private void LinuxCncCompensation(List<int> gCodes, Dictionary<char, Word> words, int line, State s)
    {
        if (gCodes.Contains(400))
            (s.CutterRadius, s.ActiveD) = (null, null);
        int code = gCodes.FirstOrDefault(g => g is 410 or 420 or 411 or 421);
        if (code == 0)
            return;
        if (s.Compensation != CutterCompensation.Off)
            s.Error(line, $"{FormatG(code)} while cutter compensation is on already: LinuxCNC stops with an error (G40 first).");
        if (s.Plane == Plane.YZ && !gCodes.Contains(170) && !gCodes.Contains(180))
            s.Error(line, "Cutter compensation does not work in the YZ plane (G19): LinuxCNC stops with an error.");
        bool has = words.Remove('D', out var d);
        (s.CutterRadius, s.ActiveD) = (null, null);
        if (code is 411 or 421)
        {
            gCodes.Remove(code);
            // A D below zero is the other side.
            gCodes.Add(code == 411 == (!has || d.Value >= 0) ? 410 : 420);
            if (has)
                s.CutterRadius = Math.Abs(Length(d, s)) / 2;
            else
                s.Error(line, $"{FormatG(code)} needs D, the cutter's diameter.");
            return;
        }
        int tool = has && d.Value != 0 ? (int)Math.Round(d.Value) : s.Tool;
        if (s.KnownToolRadius(tool) is double radius && (has || s.DGeometry.ContainsKey(tool) || _options.CutterRadii.ContainsKey(tool)))
        {
            s.CutterRadius = Math.Abs(radius);
            if (radius < 0) // the other side
            {
                gCodes.Remove(code);
                gCodes.Add(code == 410 ? 420 : 410);
            }
        }
        else if (has && tool != s.Tool)
            s.ActiveD = tool; // a tool that is not known: said when a move needs its radius
    }

    /// <summary>Polar coordinates @ (distance) and ^ (angle) from X0 Y0, as X and Y words; with G91 they add to the point's own.</summary>
    private void LinuxCncPolar(Dictionary<char, Word> words, int line, State s)
    {
        s.LinuxCncPolarStep = null;
        bool hasRadius = words.Remove('@', out var radius), hasAngle = words.Remove('^', out var angle);
        if (!hasRadius && !hasAngle)
            return;
        if (s.Plane != Plane.XY || words.ContainsKey('X') || words.ContainsKey('Y'))
        {
            s.Error(line, "Polar coordinates (@ and ^) work in the XY plane, without X and Y in the block; they are left out.");
            return;
        }
        if (!s.Absolute)
        {
            var step = (Radius: hasRadius ? Length(radius, s) : 0, Angle: hasAngle ? angle.Value : 0);
            s.LinuxCncPolarStep = step;
            PutPolar(words, step.Radius, step.Angle, s);
            return;
        }
        var from = s.Position;
        double r = hasRadius ? Length(radius, s) : Math.Sqrt(from.X * from.X + from.Y * from.Y);
        double a = hasAngle ? angle.Value * Math.PI / 180 : Math.Atan2(from.Y, from.X);
        PutPoint(words, new Vec3(r * Math.Cos(a), r * Math.Sin(a), from.Z), s);
    }

    /// <summary>The point that is this much farther from X0 Y0 and turned by this angle from where the tool is, as X and Y words.</summary>
    private static void PutPolar(Dictionary<char, Word> words, double farther, double degrees, State s)
    {
        var from = s.Position;
        double r = Math.Sqrt(from.X * from.X + from.Y * from.Y) + farther, a = Math.Atan2(from.Y, from.X) + degrees * Math.PI / 180;
        PutPoint(words, new Vec3(r * Math.Cos(a), r * Math.Sin(a), from.Z), s);
    }

    /// <summary>Writes a point (mm) as the block's X and Y words.</summary>
    private static void PutPoint(Dictionary<char, Word> words, Vec3 at, State s)
    {
        double unit = s.Inch ? 25.4 : 1;
        var from = s.Absolute ? Vec3.Zero : s.Position;
        words['X'] = new Word('X', (at.X - from.X) / unit, true, 0);
        words['Y'] = new Word('Y', (at.Y - from.Y) / unit, true, 0);
    }

    /// <summary>G10, G28.1, G30.1, G52 and G92 to G92.3: offsets and stored positions.</summary>
    private void LinuxCncOffsets(int code, Dictionary<char, Word> words, int line, State s)
    {
        var p = s.LinuxCnc!;
        double Axis(char letter, double other) => words.TryGetValue(letter, out var w) ? Length(w, s) : other;
        bool axes = words.ContainsKey('X') || words.ContainsKey('Y') || words.ContainsKey('Z');
        switch (code)
        {
            case 100:
                LinuxCncTables(words, line, s);
                break;
            case 281 or 301:
                p.Store(code - 1, s.Transform.Apply(s.Position) + s.Shift);
                break;
            case 520:
                // G52 and G92 use the same offsets, and #5210 is 1 after both, also when they are 0 (2.9.4, convert_axis_offsets).
                p.Set(5210, 1);
                s.Reframe(() => p.StoredG92 = s.G92Shift = new Vec3(Axis('X', s.G92Shift.X), Axis('Y', s.G92Shift.Y), Axis('Z', s.G92Shift.Z)));
                break;
            case 920:
            {
                if (!axes)
                {
                    s.Error(line, "G92 needs at least one axis: LinuxCNC stops with an error.");
                    break;
                }
                p.Set(5210, 1);
                // The tool gets the coordinates of the block; an axis that is not given keeps its offset (2.9.4, convert_axis_offsets).
                var at = s.Position;
                s.Reframe(() => p.StoredG92 = s.G92Shift += new Vec3(at.X - Axis('X', at.X), at.Y - Axis('Y', at.Y), at.Z - Axis('Z', at.Z)));
                break;
            }
            case 921 or 922:
                p.Set(5210, 0);
                s.Reframe(() => s.G92Shift = Vec3.Zero);
                if (code == 921)
                    p.StoredG92 = Vec3.Zero;
                break;
            case 923:
                p.Set(5210, 1);
                s.Reframe(() => s.G92Shift = p.StoredG92);
                break;
        }
    }

    /// <summary>G10 L1 / L10 / L11 (tool table), L2 (a coordinate system's offsets and rotation) and L20 (offsets so that the tool is at the coordinates given).</summary>
    private void LinuxCncTables(Dictionary<char, Word> words, int line, State s)
    {
        var p = s.LinuxCnc!;
        if (words.TryGetValue('L', out var l) && l.Value == 0)
        {
            s.InfoOnce("lcnc-g10-l0", line, "G10 L0 reads the tool table of the machine again, which is not known here: nothing changes.");
            return;
        }
        if (l.Letter == 0 || !words.TryGetValue('P', out var number))
        {
            s.Error(line, "G10 needs L and P.");
            return;
        }
        int kind = (int)Math.Round(l.Value), n = (int)Math.Round(number.Value);
        // Its page asks for whole numbers. The interpreter of 2.9.4 lets a P from .5 up pass and cuts it off: P1.5 changes G54.
        if (!IsWhole(l.Value) || !IsWhole(number.Value))
        {
            s.Error(line, "G10: L and P must be whole numbers; the block is left out.");
            return;
        }
        if (kind is 2 or 20 && (words.ContainsKey('I') || words.ContainsKey('J')))
        {
            s.Error(line, $"G10 L{kind} with I or J: LinuxCNC stops with an error; the block is left out.");
            return;
        }
        if (kind is 1 or 10 or 11)
        {
            if (n < 1)
                s.Error(line, $"G10 L{kind} P{n}: there is no such tool.");
            else if (words.TryGetValue('R', out var radius))
                s.DGeometry[n] = Length(radius, s);
            return;
        }
        if (kind is not (2 or 20) || n is < 0 or > 9)
        {
            s.Error(line, kind is 2 or 20 ? (LocalText)$"G10 L{kind} P{n}: P must be 0 to 9." : $"G10 L{kind} does not exist in LinuxCNC.");
            return;
        }
        if (kind == 20 && words.ContainsKey('R'))
        {
            s.Error(line, "G10 L20 with R: LinuxCNC stops with an error; the block is left out. L2 sets the rotation.");
            return;
        }
        int code = n == 0 ? s.WorkCode : LinuxCncState.CoordinateSystem(n);
        if (s.Compensation != CutterCompensation.Off && code == s.WorkCode)
            LinuxCncNotCompensated(100, line, s);
        double activeRotation = p.Rotations.GetValueOrDefault(s.WorkCode); // before a new R of this block
        s.Reframe(() =>
        {
            if (words.TryGetValue('R', out var turn))
            {
                p.Rotations[code] = turn.Value;
            }
            var old = s.WorkTable.GetValueOrDefault(code);
            var value = new Vec3(Offset('X', old.X), Offset('Y', old.Y), Offset('Z', old.Z));
            if (kind == 20)
            {
                // Where the tool is in that coordinate system; an axis that is not given stays there, and in a turned one
                // both parts of the origin change for it (2.9.4, convert_setup).
                double turned = p.Rotations.GetValueOrDefault(code);
                var onMachine = Turn(s.Position + s.G92Shift, activeRotation) + s.WorkTable.GetValueOrDefault(s.WorkCode);
                var now = Turn(onMachine - old, -turned) - s.G92Shift;
                value = old + Turn(now - new Vec3(Offset('X', now.X), Offset('Y', now.Y), Offset('Z', now.Z)), turned);
            }
            if (words.ContainsKey('X') || words.ContainsKey('Y') || words.ContainsKey('Z'))
                s.SetWork(code, value, line, added: kind == 20);
        });

        double Offset(char letter, double other) => words.TryGetValue(letter, out var w) ? Length(w, s) : other;

        static Vec3 Turn(Vec3 v, double degrees)
        {
            var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
            return new Vec3(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos, v.Z);
        }
    }

    /// <summary>G28 / G30: through the block's point, to the position kept with G28.1 / G30.1, or up to the head's home.</summary>
    private void LinuxCncHome(int code, Dictionary<char, Word> words, int line, State s)
    {
        if (s.Compensation != CutterCompensation.Off)
            LinuxCncNotCompensated(code, line, s);
        bool x = words.ContainsKey('X'), y = words.ContainsKey('Y'), z = words.ContainsKey('Z');
        if (x || y || z)
            AddLinear(MoveKind.Rapid, Target(words, s), line, s);
        else
            x = y = z = true;
        if (s.LinuxCnc!.StoredPlace(code, line) is { } stored)
        {
            var home = s.ToProgram(stored - s.Shift);
            AddLinear(MoveKind.Rapid, new Vec3(x ? home.X : s.Position.X, y ? home.Y : s.Position.Y, z ? home.Z : s.Position.Z), line, s);
            return;
        }
        if (z)
            GoHomeZ(line, s);
        if (x || y)
            s.InfoOnce("g28", line, $"{FormatG(code)} in X / Y: the machine's stored position is not known, so only the way up in Z is shown.");
    }

    /// <summary>
    /// A drilling cycle's R and Z, kept from block to block; with G91 R counts from the tool and Z from R. False when
    /// nothing can be drilled. The hole itself is the common <see cref="ExecuteCycle"/>.
    /// </summary>
    private bool LinuxCncCycle(int code, int? before, bool compensated, bool inverseTime, Dictionary<char, Word> words, int line, State s)
    {
        var p = s.LinuxCnc!;
        if (before != code)
            (p.Cycle, s.CycleDwell) = ((null, null), 0);
        if (words.Remove('P', out var pause))
        {
            s.CycleDwell = Math.Max(0, pause.Value);
            if (pause.Value < 0 && code is 820 or 860 or 890)
                s.Error(line, $"{FormatG(code)} with a negative P: LinuxCNC stops with an error; there is no pause.");
        }
        foreach (char letter in "IJK")
            words.Remove(letter);
        if (!"XYZ".Any(words.ContainsKey))
        {
            s.Error(line, $"{FormatG(code)} without X, Y or Z: LinuxCNC stops with an error; the hole is left out.");
            return false;
        }
        if (compensated)
            LinuxCncNotCompensated(code, line, s);
        if (inverseTime)
            s.Error(line, $"{FormatG(code)} in inverse time (G93): LinuxCNC stops with an error.");
        if (code == 860 && s.Turn == SpindleTurn.Stopped)
            s.Error(line, "G86 with the spindle stopped (no M3 or M4): LinuxCNC stops with an error.");
        if (words.TryGetValue('L', out var times) && (times.Value < 1 || Math.Abs(times.Value - Math.Round(times.Value)) > 1e-6))
        {
            s.Error(line, $"{FormatG(code)}: L (the repeats) must be a whole number above 0; the hole is left out.");
            return false;
        }
        p.Cycle = (words.Remove('R', out var r) ? Length(r, s) : p.Cycle.R, words.Remove('Z', out var z) ? Length(z, s) : p.Cycle.Z);
        if (p.Cycle is not (double level, double depth))
        {
            s.Error(line, $"{FormatG(code)} needs {(p.Cycle.R is null ? "R" : "Z")}: LinuxCNC stops with an error; the hole is left out.");
            return false;
        }
        if (s.Cycle == 0)
            s.CycleInitialZ = s.Position.Z;
        if (!s.Absolute)
        {
            level += s.CycleInitialZ; // not from R, where G99 leaves the tool between the holes
            depth += level;
        }
        (s.Cycle, s.CycleR, s.CycleBottom) = (code, level, depth);
        if (s.Position.Z < level - 1e-9)
            AddLinear(MoveKind.Rapid, s.Position with { Z = level }, line, s); // below R: up first
        if (!words.ContainsKey('X') && !words.ContainsKey('Y'))
            PutPoint(words, s.Position, s);
        return true;
    }

    /// <summary>G33, G33.1, G38.2–G38.5, G5, G5.1 and G5.2 / G5.3.</summary>
    private void LinuxCncMotion(int code, Dictionary<char, Word> words, int line, State s)
    {
        var p = s.LinuxCnc!;
        var start = s.Position;
        var end = Target(words, s);
        double Offset(char letter) => words.TryGetValue(letter, out var w) ? Length(w, s) : 0;
        if (code is LinuxCncThread or LinuxCncTap)
        {
            string name = FormatG(code);
            if (s.Spindle <= 0)
                s.Error(line, $"{name} with the spindle stopped (no S): LinuxCNC stops with an error.");
            double pitch = Math.Abs(Offset('K'));
            if (pitch <= 0)
                s.Error(line, $"{name} needs K, the distance per turn of the spindle.");
            // The spindle sets the feed: the pitch times the speed.
            var (feed, mode) = (s.Feed, s.FeedMode);
            if (pitch > 0 && s.Spindle > 0)
                (s.Feed, s.FeedMode) = (pitch * s.Spindle, FeedPerMinute);
            AddLinear(MoveKind.Linear, end, line, s);
            if (code == LinuxCncTap)
            {
                if (words.TryGetValue('I', out var faster) && faster.Value > 0)
                    s.Feed *= faster.Value;
                AddLinear(MoveKind.Linear, start, line, s);
            }
            (s.Feed, s.FeedMode) = (feed, mode);
            return;
        }
        if (IsLinuxCncProbe(code))
        {
            if (s.FeedMode == FeedPerRevolution)
            {
                s.Error(line, $"{FormatG(code)} with feed per turn (G95): LinuxCNC stops with an error; the move is left out.");
                return;
            }
            if (s.Compensation != CutterCompensation.Off)
                LinuxCncNotCompensated(code, line, s);
            if (code is 382 or 384 && end.ApproximatelyEquals(start)) // not for the other two (2.9.4, convert_probe)
                s.Error(line, $"{FormatG(code)} to the point where the tool is: LinuxCNC stops with an error.");
            RequireFeed(line, s);
            s.InfoOnce("lcnc-probe", line, "Probing (G38): where the probe touches is not known; the move is drawn to its programmed end, without cutting, and #5061 to #5063 get that point.");
            if (!end.ApproximatelyEquals(s.Position))
                s.AddProbing(end, line, away: code is 384 or 385);
            s.Position = end;
            p.Set(5061, end.X / p.Unit);
            p.Set(5062, end.Y / p.Unit);
            p.Set(5063, end.Z / p.Unit);
            p.Set(5070, 1);
            p.Probed = code;
            return;
        }

        RequireFeed(line, s);
        if (code != LinuxCncNurbsEnd && s.Plane != Plane.XY)
        {
            s.Error(line, $"{FormatG(code)} works in the XY plane (G17) only: LinuxCNC stops with an error; the curve is left out.");
            return;
        }
        if (code != LinuxCncNurbsEnd && words.ContainsKey('Z'))
            s.Error(line, $"{FormatG(code)} with Z: LinuxCNC stops with an error; Z is left out.");
        end = end with { Z = start.Z };
        switch (code)
        {
            case LinuxCncSpline:
            {
                if (!words.ContainsKey('P') || !words.ContainsKey('Q'))
                {
                    s.Error(line, "G5 needs P and Q (from the end to its second control point); the curve is left out.");
                    break;
                }
                bool i = words.ContainsKey('I'), j = words.ContainsKey('J');
                double fromX = Offset('I'), fromY = Offset('J');
                if (i != j || (!i && p.SplineEnd is null))
                {
                    s.Error(line, "G5 needs I and J (from the start to its first control point), both or, after another G5, neither; the curve is left out.");
                    break;
                }
                if (!i)
                    (fromX, fromY) = (-p.SplineEnd!.Value.P, -p.SplineEnd.Value.Q); // goes on in the same direction
                p.SplineEnd = (Offset('P'), Offset('Q'));
                Curve([(start, 1), (start + new Vec3(fromX, fromY, 0), 1), (end + new Vec3(Offset('P'), Offset('Q'), 0), 1), (end, 1)], 4);
                return;
            }
            case LinuxCncQuadratic:
                if (Offset('I') == 0 && Offset('J') == 0)
                {
                    s.Error(line, "G5.1 needs I or J (from the start to its control point); the curve is left out.");
                    break;
                }
                Curve([(start, 1), (start + new Vec3(Offset('I'), Offset('J'), 0), 1), (end, 1)], 3);
                return;
            case LinuxCncNurbs:
            {
                bool axes = words.ContainsKey('X') || words.ContainsKey('Y');
                double weight = words.TryGetValue('P', out var w) ? w.Value : 1;
                if (weight <= 0)
                {
                    s.Error(line, "G5.2 P (the weight of the point) must be above 0; 1 is used.");
                    weight = 1;
                }
                if (p.Nurbs is not { } nurbs)
                {
                    int order = words.TryGetValue('L', out var l) ? (int)Math.Clamp(Math.Round(l.Value), 2, 20) : 3;
                    p.Nurbs = nurbs = ([(start, axes ? 1 : weight)], order, line);
                }
                if (axes)
                {
                    nurbs.Points.Add((end, weight));
                    s.Position = end; // G91 counts from the last point; the curve itself is drawn at G5.3
                }
                return;
            }
            default:
                if (p.Nurbs is not { } closed)
                {
                    s.Error(line, "G5.3 without G5.2 before it.");
                    return;
                }
                p.Nurbs = null;
                s.Position = closed.Points[0].Point;
                if (closed.Points.Count < closed.Order)
                    s.Error(line, $"G5.2 / G5.3: a curve of order {closed.Order} needs at least {closed.Order} points; the curve is left out.");
                else
                    Curve(closed.Points, closed.Order);
                s.Position = closed.Points[^1].Point;
                return;
        }
        s.Position = end;
        p.SplineEnd = null;

        void Curve(List<(Vec3 Point, double Weight)> points, int order)
        {
            foreach (var at in RationalCurve.Flatten(points, order, 0.002))
                AddLinear(MoveKind.Linear, at, line, s);
            s.Position = points[^1].Point;
        }
    }
}
