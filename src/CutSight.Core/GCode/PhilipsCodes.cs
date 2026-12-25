using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// MAHO / Philips 432: its own codes, positions and parameters. Written after the Philips Programming
/// Manual CNC 3460/700 (432 M700), 891025; the sections are named where a rule comes from.
/// </summary>
public sealed partial class Interpreter
{
    private static readonly char B1 = PhilipsWords.Indexed('B', 1), L1 = PhilipsWords.Indexed('L', 1),
        B2 = PhilipsWords.Indexed('B', 2), L2 = PhilipsWords.Indexed('L', 2),
        B3 = PhilipsWords.Indexed('B', 3), L3 = PhilipsWords.Indexed('L', 3),
        B4 = PhilipsWords.Indexed('B', 4), B5 = PhilipsWords.Indexed('B', 5), A4 = PhilipsWords.Indexed('A', 4),
        X1 = PhilipsWords.Indexed('X', 1), Y1 = PhilipsWords.Indexed('Y', 1), Z1 = PhilipsWords.Indexed('Z', 1),
        K1 = PhilipsWords.Indexed('K', 1), R1 = PhilipsWords.Indexed('R', 1),
        N1 = PhilipsWords.Indexed('N', 1), N2 = PhilipsWords.Indexed('N', 2), JumpTo = PhilipsWords.Indexed('N', 0);

    /// <summary>
    /// The E parameters a block sets (before its other words are read), and a block with several points
    /// (G1 P1 P2 P3), which runs as one block for each. True when the block is dealt with.
    /// </summary>
    private bool PhilipsParametersAndPoints(Block block, int line, State s)
    {
        if (block.Parameters is { } parameters)
        {
            try
            {
                foreach (var (number, expression) in parameters)
                {
                    double value = expression.Eval(s) ?? 0;
                    if (!double.IsFinite(value))
                        throw new MacroException($"E{number} is not a finite number.");
                    s.E[number] = value;
                }
            }
            catch (MacroException ex)
            {
                s.Error(line, $"E parameters: {ex.Reason()} The block is left out.");
                return true;
            }
        }
        var points = block.Words.Where(w => w.Letter == 'P').ToList();
        if (points.Count < 2)
            return false;
        const int mostPoints = 10;
        if (points.Count > mostPoints)
            s.Warning(line, $"{points.Count} points in a block: the control takes up to {mostPoints}.");
        for (int k = 0; k < points.Count; k++)
        {
            bool first = k == 0, last = k == points.Count - 1;
            var one = new Block(line) { Comment = first ? block.Comment : null };
            foreach (var w in block.Words)
            {
                // The feed, the tool… once, with the first point; a stop or the end after the last one.
                bool ends = w.Letter == 'M' && w.Value is 0 or 1 or 2 or 5 or 9 or 30;
                if (w.Letter == 'G' || (w.Letter != 'P' && (ends ? last : first)))
                    one.Words.Add(w);
            }
            one.Words.Add(points[k]);
            Execute(one, s);
        }
        return true;
    }

    /// <summary>A step of a given length in the direction of an angle: from +X in XY and XZ, from −Z in YZ (3.3.2).</summary>
    private static Vec3 PhilipsPolar(Plane plane, double degrees, double length)
    {
        double a = degrees * Math.PI / 180, along = length * Math.Cos(a), across = length * Math.Sin(a);
        return plane switch
        {
            Plane.XY => new Vec3(along, across, 0),
            Plane.ZX => new Vec3(along, 0, -across),
            _ => new Vec3(0, across, -along),
        };
    }

    /// <summary>
    /// Turns points (P), polar coordinates (B2= L2=, B1= L1=), a coordinate with an angle, polar arc centres
    /// (B3= L3=) and arcs by their angle (B5=) into plain X Y Z I J K words. False when the block cannot be read.
    /// </summary>
    private bool PhilipsPosition(List<int> gCodes, Dictionary<char, Word> words, bool absolute, int line, State s)
    {
        double unit = s.Inch ? 25.4 : 1;
        bool shift = gCodes.Contains(920) || gCodes.Contains(930);
        var plane = gCodes.Contains(170) ? Plane.XY : gCodes.Contains(180) ? Plane.ZX : gCodes.Contains(190) ? Plane.YZ : s.Plane;
        void Put(char letter, double at, double from) =>
            words[letter] = new Word(letter, (absolute || shift ? at : at - from) / unit, true, 0);
        void PutPoint(Vec3 p)
        {
            if (plane != Plane.YZ) Put('X', p.X, s.Position.X);
            if (plane != Plane.ZX) Put('Y', p.Y, s.Position.Y);
            if (plane != Plane.XY) Put('Z', p.Z, s.Position.Z);
        }

        if (words.Remove('P', out var pw))
        {
            int number = (int)Math.Round(pw.Value);
            if (!s.PhilipsPoints.TryGetValue(number, out var point))
            {
                s.Error(line, $"P{number}: this point is not defined (G78) before it; the block is left out.");
                return false;
            }
            if (point.X is double px) Put('X', px, s.Position.X);
            if (point.Y is double py) Put('Y', py, s.Position.Y);
            if (point.Z is double pz) Put('Z', pz, s.Position.Z);
        }

        // From where the last block was programmed to end (G43 / G44 stop the tool beside it).
        var from = s.PhilipsAxisMode != 0 && s.PhilipsProgrammed is Vec3 programmed ? programmed with { Z = s.Position.Z } : s.Position;
        bool hasB2 = words.Remove(B2, out var b2), hasL2 = words.Remove(L2, out var l2);
        if (hasB2 != hasL2)
        {
            s.Error(line, "B2= and L2= (angle and distance from the datum) belong together; the block is left out.");
            return false;
        }
        if (hasB2)
            PutPoint(PhilipsPolar(plane, b2.Value, Length(l2, s)));
        else if (words.Remove(L1, out var l1))
        {
            if (!words.Remove(B1, out var b1))
            {
                s.Error(line, "L1= (distance) without B1= (its angle); the block is left out.");
                return false;
            }
            PutPoint(from + PhilipsPolar(plane, b1.Value, Length(l1, s)));
        }
        else if (words.TryGetValue(B1, out var angle) && !((gCodes.Contains(770) || gCodes.Contains(790)) && s.PhilipsCycle?.Pocket is not null))
        {
            // One coordinate and the angle of the line from the start point to the end point (3.3.3).
            words.Remove(B1);
            var axes = (plane switch { Plane.XY => "XY", Plane.ZX => "XZ", _ => "YZ" }).Where(words.ContainsKey).ToList();
            if (axes.Count != 1)
            {
                s.Error(line, "B1= (an angle) needs L1= or one coordinate of the plane with it; the block is left out.");
                return false;
            }
            double Of(Vec3 v) => axes[0] == 'X' ? v.X : axes[0] == 'Y' ? v.Y : v.Z;
            var direction = PhilipsPolar(plane, angle.Value, 1);
            double given = Length(words[axes[0]], s), at = absolute ? given : Of(s.Position) + given;
            if (Math.Abs(Of(direction)) < 1e-9)
            {
                s.Error(line, $"B1={angle.Value:0.###}: a line at this angle does not reach the {axes[0]} of the block; the block is left out.");
                return false;
            }
            PutPoint(from + direction * ((at - Of(from)) / Of(direction)));
        }

        bool hasB3 = words.Remove(B3, out var b3), hasL3 = words.Remove(L3, out var l3);
        if (hasB3 && hasL3)
        {
            var centre = PhilipsPolar(plane, b3.Value, Length(l3, s));
            if (plane != Plane.YZ) Put('I', centre.X, s.Position.X);
            if (plane != Plane.ZX) Put('J', centre.Y, s.Position.Y);
            if (plane != Plane.XY) Put('K', centre.Z, s.Position.Z);
        }

        s.HhArcDegrees = null;
        bool arc = gCodes.Contains(20) || gCodes.Contains(30) || (!gCodes.Contains(0) && !gCodes.Contains(10) && s.Motion is MotionCw or MotionCcw);
        if (arc && !shift && !gCodes.Contains(770) && !gCodes.Contains(790) && !words.ContainsKey('R'))
            PhilipsHelix(gCodes.Contains(20) || (!gCodes.Contains(30) && s.Motion == MotionCw), plane);
        return true;

        // An arc by its angle (B5=) and a helix by its pitch (K, J or I: the third centre word) (5.3.2, 5.5).
        void PhilipsHelix(bool clockwise, Plane plane)
        {
            char pitchLetter = plane switch { Plane.XY => 'K', Plane.ZX => 'J', _ => 'I' };
            char depthLetter = plane switch { Plane.XY => 'Z', Plane.ZX => 'Y', _ => 'X' };
            bool hasAngle = words.Remove(B5, out var b5);
            double pitch = words.Remove(pitchLetter, out var kw) ? Length(kw, s) : 0;
            if (!hasAngle && pitch == 0)
                return;
            double Centre(char letter, double from) =>
                words.TryGetValue(letter, out var w) ? (absolute ? Length(w, s) : from + Length(w, s)) : from;
            var (u, v, w) = PlaneMap.ToUvw(s.Position, plane);
            var (cu, cv, _) = PlaneMap.ToUvw(new Vec3(Centre('I', s.Position.X), Centre('J', s.Position.Y), Centre('K', s.Position.Z)), plane);
            double radius = Math.Sqrt((u - cu) * (u - cu) + (v - cv) * (v - cv)), begin = Math.Atan2(v - cv, u - cu);
            const double most = 360.0 * MaxHelixTurns;
            if (hasAngle)
            {
                double degrees = Math.Min(Math.Abs(b5.Value), most);
                if (degrees < 1e-9)
                    return;
                double end = begin + (clockwise ? -1 : 1) * degrees * Math.PI / 180;
                bool full = Math.Abs(degrees / 360 - Math.Round(degrees / 360)) < 1e-9;
                var at = PlaneMap.FromUvw(full ? u : cu + radius * Math.Cos(end), full ? v : cv + radius * Math.Sin(end), w - pitch * degrees / 360, plane);
                Put('X', at.X, s.Position.X);
                Put('Y', at.Y, s.Position.Y);
                Put('Z', at.Z, s.Position.Z);
                if (degrees > 360 + 1e-9)
                    s.HhArcDegrees = degrees;
                if (pitch != 0)
                    s.InfoOnce("ph-helix", line, "Helix with B5=: a positive pitch goes into the part, as in the manual's example (5.5).");
            }
            else if (words.TryGetValue(depthLetter, out var dw))
            {
                // The end point and the pitch: as many turns as the depth takes.
                double depth = Math.Abs((absolute ? Length(dw, s) : w + Length(dw, s)) - w);
                var (eu, ev, _) = PlaneMap.ToUvw(Target(words, s), plane);
                double part = (Math.Atan2(ev - cv, eu - cu) - begin) * 180 / Math.PI * (clockwise ? -1 : 1);
                part -= 360 * Math.Floor(part / 360);
                if (part < 1e-6)
                    part = 360;
                double turns = Math.Round((depth / Math.Abs(pitch) * 360 - part) / 360);
                if (turns >= 1)
                    s.HhArcDegrees = part + 360 * Math.Min(turns, MaxHelixTurns);
            }
        }
    }

    /// <summary>
    /// The codes of this control, taken out before the Fanuc meaning of the same numbers applies: cycle
    /// definitions and calls (G81–G89, G79, G77), G43 / G44, datum shifts, points, mirror image and scaling,
    /// repeats and jumps. <paramref name="skip"/>: the block's X / Y / Z are no plain move. Returns what is left
    /// to do once the block's other words (F, S, T, M6…) are read.
    /// </summary>
    private Action? PhilipsCodes(List<int> gCodes, Dictionary<char, Word> words, int line, State s, out bool skip)
    {
        skip = false;
        bool absolute = gCodes.Contains(910) ? false : gCodes.Contains(900) || s.Absolute;
        double Value(char letter, double missing = 0) => words.TryGetValue(letter, out var w) ? w.Value : missing;
        double Mm(char letter) => words.TryGetValue(letter, out var w) ? Length(w, s) : 0;
        double? Size(char letter) => words.ContainsKey(letter) ? Math.Abs(Mm(letter)) : null;

        // G197 / G198 … G196 draw the part on the control's screen, and G199 chooses what is seen of it: nothing in them is cut.
        bool drawing = gCodes.Remove(1970) | gCodes.Remove(1980) | gCodes.Remove(1990);
        if (drawing && s.PhilipsDrawing is null)
        {
            s.InfoOnce("ph-drawing", line, "G197 – G199 (a drawing for the control's screen) are left out: nothing is cut up to G196.");
            s.PhilipsDrawing = s.Motion;
        }
        if (s.PhilipsDrawing is int motion)
        {
            if (gCodes.Remove(1960))
            {
                s.Motion = motion;
                s.PhilipsDrawing = null;
            }
            gCodes.RemoveAll(g => g is not (900 or 910));
            skip = true;
            return null;
        }
        gCodes.Remove(1960);
        gCodes.Remove(1800); // machine coordinates again, not those of a cylinder

        if (gCodes.Remove(630))
        {
            FinishGeometry(s);
            s.Geometry = null;
        }
        if (gCodes.Contains(640))
            s.Geometry ??= [];
        var geometry = s.Geometry is null ? null : PhilipsGeometry(gCodes, words, absolute, line, s);
        gCodes.Remove(640);

        if (gCodes.Remove(780))
        {
            DefinePhilipsPoint(words, line, s);
            skip = true;
            return null;
        }
        bool cycleDefined = false;
        foreach (int g in gCodes.Where(g => g is >= 810 and <= 890 && g % 10 == 0).ToList())
        {
            cycleDefined = true;
            gCodes.Remove(g);
            if (g >= 870)
            {
                s.PhilipsCycle = new PhilipsCycle(g, Math.Abs(Mm('B')), Mm('Z'), Size('K'), null)
                {
                    Pocket = new PhilipsPocket(Mm('X'), Mm('Y'), Size('R'), words.ContainsKey('I') ? Value('I') : null, Value('J') < 0),
                };
                words.Remove('R');
            }
            else
            {
                s.PhilipsCycle = new PhilipsCycle(g, Math.Abs(Mm('Y')), Mm('Z'), Size('K'), Size('I'))
                {
                    ExtraRetract = Math.Abs(Mm('B')),
                    Pitch = Size('J'),
                };
                if (g == 830)
                    s.InfoOnce("ph-g83", line, "G83 (deep hole): first peck K, each next one smaller by I down to I, back to the set-up clearance after each.");
            }
            foreach (char letter in "XYZIJKB")
                words.Remove(letter);
        }

        foreach (int g in new[] { 140, 220, 230, 290 })
        {
            if (!gCodes.Remove(g))
                continue;
            s.PhilipsJump = PhilipsJumpOf(g / 10, words, line, s);
            skip = true;
            return null; // no other G code goes with it
        }

        if (gCodes.Remove(980))
        {
            s.InfoOnce("ph-g98", line, "G98 (graphics window) is left out.");
            skip = true;
        }
        if (gCodes.Remove(990))
        {
            // G99: the blank, a corner X Y Z and the sizes I J K.
            var corner = new Vec3(Mm('X'), Mm('Y'), Mm('Z'));
            s.SetBlank(line, "G99", corner, corner + new Vec3(Mm('I'), Mm('J'), Mm('K')));
            skip = true;
        }
        if (gCodes.Remove(720))
        {
            (s.MirrorX, s.MirrorY, s.MirrorZ, s.ScaleFactors) = (false, false, false, new Vec3(1, 1, 1));
            s.UpdateTransform();
        }
        if (gCodes.Remove(730))
        {
            PhilipsMirrorAndScale(words, line, s);
            skip = true;
        }
        if (gCodes.Remove(740))
        {
            // Like machine coordinates elsewhere: the head goes up and clear, where the table is then is not known.
            bool head = s.Plane == Plane.XY && words.ContainsKey('Z');
            if (head)
                GoHomeZ(line, s);
            s.WarnOnce(head ? "ph-740-z" : "ph-740", line, head
                ? "G74 (rapid to a position related to the reference point): the reference point of the machine is not known. The tool is drawn going up clear of the part; X and Y are left out."
                : (LocalText)"G74 (rapid to a position related to the reference point) is not simulated, the machine's reference point is not known: the block is left out.");
            skip = true;
        }
        if (gCodes.Remove(110))
        {
            var own = new Dictionary<char, Word>(words);
            foreach (char letter in new[] { 'X', 'Y', 'Z', 'B', 'L', 'K', 'R', X1, Y1, Z1, B1, L1, K1, R1 })
                words.Remove(letter);
            skip = true;
            return () => PhilipsCornerBlock(own, absolute, line, s);
        }
        if (geometry is not null)
            skip = true;
        if (!skip && !PhilipsPosition(gCodes, words, absolute, line, s))
        {
            skip = true;
            return null;
        }
        bool pattern = gCodes.Remove(770), called = pattern || gCodes.Remove(790);

        bool movesXY = words.ContainsKey('X') || words.ContainsKey('Y');
        if (gCodes.Contains(430) || gCodes.Contains(440))
        {
            // G43 TO / G44 PAST (manual 6.2.1): modal, group D with G40–G42; each programmed axis
            // ends the radius before / past its coordinate, the other axis stays where it is.
            if (s.PhilipsAxisMode == 0)
                s.PhilipsProgrammed = s.Position;
            s.PhilipsApproachSide = s.PhilipsAxisMode = gCodes.Contains(430) ? -1 : 1;
            gCodes.Remove(430);
            gCodes.Remove(440);
            s.PhilipsApproachPending = movesXY && !skip;
        }
        else if (s.PhilipsAxisMode != 0)
        {
            if (gCodes.Contains(400) || gCodes.Contains(410) || gCodes.Contains(420) || cycleDefined)
            {
                // G40, G41 / G42 or a cycle (which brings G40) ends it; after G40 the tool tip goes
                // to the programmed point, in an axis the block does not program too.
                s.PhilipsCancelPending = gCodes.Contains(400) || cycleDefined;
                s.PhilipsAxisMode = 0;
            }
            else if (movesXY && !called && !skip)
            {
                bool arc = gCodes.Contains(20) || gCodes.Contains(30)
                    || (!gCodes.Contains(0) && !gCodes.Contains(10) && s.Motion is MotionCw or MotionCcw);
                if (arc)
                    s.WarnOnce("ph-g43-arc", line, "An arc with G43 / G44 in force: drawn on the programmed path, without the radius before / past.");
                else
                    s.PhilipsApproachPending = true;
            }
        }
        // G51 / G52 (manual 4.3): ignore / activate the PRESET AXIS datum point of the mounting
        // (C). Like G53–G59 they cancel a G92 / G93 shift (4.4).
        if (gCodes.Remove(520))
        {
            s.InfoOnce("ph-g52", line, "G52 activates the PRESET AXIS datum point (set on the machine, not known here): the program stays where it is drawn.");
            CancelPhilipsShift(s);
        }
        if (gCodes.Remove(510))
        {
            s.InfoOnce("ph-g51", line, "G51 ignores the PRESET AXIS datum point (set on the machine, not known here): the program stays where it is drawn. It is not scaling here.");
            CancelPhilipsShift(s);
        }
        if (gCodes.Remove(530))
        {
            s.InfoOnce("ph-g53", line, "G53 cancels the stored zero offsets (the machine zero becomes the datum; not known here): the program stays where it is drawn.");
            CancelPhilipsShift(s);
        }
        if (gCodes.Any(g => g is 540 or 550 or 560 or 570 or 580 or 590))
            CancelPhilipsShift(s); // the work offset itself is selected below, as on any control
        if (gCodes.Contains(920) || gCodes.Contains(930))
        {
            PhilipsDatumShift(gCodes.Contains(920), words, line, s);
            gCodes.Remove(920);
            gCodes.Remove(930);
            skip = true;
        }
        // Codes whose numbers mean something else on Fanuc / Haas (G66 a modal macro call, G74 a
        // tapping cycle, G77 back boring…): taken out here so that meaning does not apply.
        gCodes.Remove(250); // feed override on
        gCodes.Remove(260); // feed override fixed at 100 %
        if (gCodes.Remove(660) | gCodes.Remove(670))
            s.InfoOnce("ph-g66", line, "G66 / G67 (tool length in the − / + direction of the tool axis) are not simulated: the tool points down (−).");
        // A cycle definition, G79 and G77 switch the radius compensation off (manual 6.2.4, 8.1.3).
        if ((cycleDefined || called) && s.Compensation != CutterCompensation.Off)
            s.Compensation = CutterCompensation.Off;
        gCodes.Remove(270); // INPOSITION and positioning logic back to their defaults
        if (gCodes.Remove(280))
            s.InfoOnce("ph-g28", line, "G28 (INPOSITION, positioning logic I5=) is accepted; G0 is always drawn with the positioning logic (plane first towards the part, tool axis first away from it).");

        // After a G79 / G77 a move in the plane alone also goes to its Z (the tool stands on the surface).
        if (s.PhilipsAfterCycleZ is double standZ && !called)
        {
            if (movesXY && !words.ContainsKey('Z') && !skip && !cycleDefined)
            {
                double value = absolute ? standZ : standZ - s.Position.Z;
                words['Z'] = new Word('Z', s.Inch ? value / 25.4 : value, true, 0);
                s.InfoOnce("ph-g79-surface", line, "After G79 a move in the plane alone also goes to the Z of the G79 block: the tool stands on the surface (Philips).");
            }
            if (movesXY || words.ContainsKey('Z') || cycleDefined)
                s.PhilipsAfterCycleZ = null;
        }

        // The surface for the next cycle: the last programmed Z.
        if (words.TryGetValue('Z', out var z) && !skip)
            s.PhilipsSurface = absolute ? Length(z, s) : s.Position.Z + Length(z, s);
        if (!called)
            return geometry;

        words.Remove('Z');
        double At(char letter, double current) =>
            words.TryGetValue(letter, out var w) ? (absolute ? Length(w, s) : current + Length(w, s)) : current;
        var hole = s.Position with { X = At('X', s.Position.X), Y = At('Y', s.Position.Y) };
        double? turned = words.Remove(B1, out var bw) ? bw.Value : null;
        var holes = pattern ? PhilipsCircle(hole, words, turned, line, s) : [(hole, turned ?? 0)];
        foreach (char letter in "XYRIJK")
            words.Remove(letter);
        skip = true;
        return () =>
        {
            foreach (var (at, angle) in holes)
                PhilipsCycleAt(at, angle, line, s);
            // The Z of the block is the programmed tool axis position: a next move in the plane alone
            // takes the tool there, onto the surface (manual 8.1.3, remark 1).
            s.PhilipsAfterCycleZ = s.PhilipsSurface;
        };
    }

    /// <summary>G78: a point's name and its coordinates, or its polar coordinates (3.4).</summary>
    private void DefinePhilipsPoint(Dictionary<char, Word> words, int line, State s)
    {
        int number = words.Remove('P', out var p) ? (int)Math.Round(p.Value) : 0;
        if (number is < 1 or > 255)
        {
            s.Error(line, "G78 needs the point's name, P1 to P255.");
            return;
        }
        double? Mm(char letter) => words.TryGetValue(letter, out var w) ? Length(w, s) : null;
        double? x = Mm('X'), y = Mm('Y'), z = Mm('Z');
        if (words.TryGetValue(B2, out var angle) && words.TryGetValue(L2, out var length))
        {
            var at = PhilipsPolar(s.Plane, angle.Value, Length(length, s));
            if (s.Plane != Plane.YZ) x = at.X;
            if (s.Plane != Plane.ZX) y = at.Y;
            if (s.Plane != Plane.XY) z = at.Z;
        }
        s.PhilipsPoints[number] = (x, y, z);
    }

    /// <summary>G14 N1= N2= J, G22 / G23 N=, G29 E N= K: the jump to make, or null (9.2, 9.4, 9.5).</summary>
    private static PhilipsJump? PhilipsJumpOf(int code, Dictionary<char, Word> words, int line, State s)
    {
        int? Number(char letter) => words.TryGetValue(letter, out var w) ? (int)Math.Round(w.Value) : null;
        // E2 in the block: the value of parameter 2.
        double? Parameter()
        {
            if (Number('E') is not int e)
                return null;
            if (s.E.TryGetValue(e, out double value))
                return value;
            s.Error(line, $"G{code}: E{e} has no value here (perhaps set on the control); the block is left out.");
            return double.NaN;
        }
        if (code == 14)
        {
            if (Number(N1) is not int first)
            {
                s.Error(line, "G14 needs N1=, the first block to repeat.");
                return null;
            }
            double times = words.TryGetValue('J', out var j) ? j.Value : Parameter() ?? 1;
            return double.IsNaN(times) ? null : new PhilipsJump(14, first, Number(N2) ?? first, (int)Math.Clamp(Math.Round(times), 0, MaxExecutedBlocks));
        }
        if (Number(JumpTo) is not int target)
        {
            s.Error(line, $"G{code} needs N=, {(code == 29 ? (LocalText)"the block to jump to" : "the number of the program to call")}.");
            return null;
        }
        if (code != 29)
            return new PhilipsJump(code, target, 0, 1);
        if (Parameter() is not double condition)
        {
            s.Error(line, "G29 needs its condition, an E parameter.");
            return null;
        }
        if (!(condition > 0))
            return null;
        // At each jump the parameter goes down by K, or by 1.
        s.E[Number('E')!.Value] = condition - (words.TryGetValue('K', out var k) ? k.Value : 1);
        return new PhilipsJump(29, target, 0, 1);
    }

    /// <summary>
    /// G73: X-1 Y-1 Z-1 mirror an axis (X1: no longer), A4= scales; both about the datum in force (9.6.1, 9.6.2).
    /// </summary>
    private static void PhilipsMirrorAndScale(Dictionary<char, Word> words, int line, State s)
    {
        bool before = s.MirrorX || s.MirrorY || s.MirrorZ || s.ScaleFactors != new Vec3(1, 1, 1);
        bool Mirror(char axis, bool now) => words.TryGetValue(axis, out var w) ? w.Value < 0 : now;
        (s.MirrorX, s.MirrorY, s.MirrorZ) = (Mirror('X', s.MirrorX), Mirror('Y', s.MirrorY), Mirror('Z', s.MirrorZ));
        (s.MirrorAt, s.ScaleCentre) = (Vec3.Zero, Vec3.Zero);
        if (words.TryGetValue(A4, out var scale))
        {
            // A machine constant says factor (2.6 digits) or percentage (3.4 digits).
            double factor = scale.Value >= 10 ? scale.Value / 100 : scale.Value;
            if (!(factor > 1e-6))
            {
                s.Error(line, "G73: A4= (the scale factor) must be greater than 0; scaling is left as it was.");
            }
            else
            {
                s.ScaleFactors = s.Plane switch
                {
                    Plane.XY => new Vec3(factor, factor, 1),
                    Plane.ZX => new Vec3(factor, 1, factor),
                    _ => new Vec3(1, factor, factor),
                };
                if (Math.Abs(factor - 1) > 1e-12)
                    s.InfoOnce("ph-g73", line, $"G73 A4=: scaled ×{factor:0.######} in the main plane, not along the tool. On the machine a constant chooses factor or percentage (from 10 on read as a percentage) and whether the tool axis is scaled too.");
            }
        }
        if (!before)
            s.PhilipsScaledFrom = s.LocalShift;
        s.UpdateTransform();
    }

    /// <summary>
    /// G92: the datum moved by the given amounts, G93: set from the mounting's datum; B4= turns the axes about
    /// it, by more (G92) or to an angle (G93) (4.4, 9.6.3). Mirror image and scaling hold for the amounts too.
    /// </summary>
    private void PhilipsDatumShift(bool add, Dictionary<char, Word> words, int line, State s)
    {
        bool moves = false;
        double Given(char letter, double otherwise)
        {
            if (!words.TryGetValue(letter, out var w))
                return otherwise;
            moves = true;
            return Length(w, s);
        }
        var factors = new Vec3((s.MirrorX ? -1 : 1) * s.ScaleFactors.X, (s.MirrorY ? -1 : 1) * s.ScaleFactors.Y, (s.MirrorZ ? -1 : 1) * s.ScaleFactors.Z);
        Vec3 Scaled(Vec3 v) => new(v.X * factors.X, v.Y * factors.Y, v.Z * factors.Z);
        Vec3 shift;
        if (add)
        {
            shift = s.LocalShift + Scaled(new Vec3(Given('X', 0), Given('Y', 0), Given('Z', 0)));
        }
        else
        {
            var from = factors == new Vec3(1, 1, 1) ? Vec3.Zero : s.PhilipsScaledFrom;
            var now = s.LocalShift - from;
            var programmed = from + new Vec3(now.X / factors.X, now.Y / factors.Y, now.Z / factors.Z); // the shift as it was given
            shift = from + Scaled(new Vec3(Given('X', programmed.X), Given('Y', programmed.Y), Given('Z', programmed.Z)) - from);
        }
        bool turns = words.Remove(B4, out var angle);
        if (moves && Math.Abs(s.RotationDegrees % 360) > 1e-12 && (add || !turns))
            s.WarnOnce("ph-shift-turned", line, "G92 / G93: the control does not allow a datum shift while the axes are turned (B4=). It is drawn along the axes that are not turned.");
        if (moves)
            s.ShiftDatum(shift);
        if (turns)
        {
            s.RotationDegrees = add ? s.RotationDegrees + angle.Value : angle.Value;
            s.RotationPlane = s.Plane;
            s.RotationCentre = Vec3.Zero;
            s.UpdateTransform();
        }
    }

    /// <summary>Philips: G51–G59 cancel a zero shift made with G92 / G93 (manual 4.4).</summary>
    private static void CancelPhilipsShift(State s)
    {
        if (s.LocalShift != Vec3.Zero)
            s.ShiftDatum(Vec3.Zero);
    }

    /// <summary>
    /// G77: the points of a circle about the block's point, counter-clockwise: R the radius, I the first angle,
    /// J how many, K the last angle (left out: all round) (8.1.7). Pockets are turned by B1= from the radius;
    /// without it they stay parallel to the axes (8.2.4).
    /// </summary>
    private List<(Vec3 At, double Angle)> PhilipsCircle(Vec3 centre, Dictionary<char, Word> words, double? turned, int line, State s)
    {
        double Value(char letter) => words.TryGetValue(letter, out var w) ? w.Value : 0;
        var points = new List<(Vec3, double)>();
        double radius = words.TryGetValue('R', out var r) ? Math.Abs(Length(r, s)) : 0;
        double count = words.ContainsKey('J') ? Math.Round(Value('J')) : 1, first = Value('I');
        if (radius <= 0 || count is < 1 or > MaxPatternPoints)
        {
            s.Error(line, $"G77 needs the circle's radius R and the number of points J (1 to {MaxPatternPoints}); nothing is machined.");
            return points;
        }
        double step = 360 / count;
        if (words.ContainsKey('K') && count > 1)
        {
            double sweep = Value('K') - first;
            if (sweep < 0)
                sweep += 360; // always counter-clockwise
            if (Math.Abs(sweep - 360) > 1e-9)
                step = sweep / (count - 1);
        }
        for (int k = 0; k < count; k++)
        {
            double angle = first + k * step;
            points.Add((centre + PhilipsPolar(Plane.XY, angle, radius), turned is double b ? angle + b : 0));
        }
        return points;
    }

    /// <summary>
    /// G11: one point with a chamfer (K) or a rounding (R) to the next block, two points (the second as X1= Y1=
    /// or B1= L1=) or two lines by their angles (X Y the end, B and B1=), with K / R between them and K1= / R1=
    /// after them (9.8).
    /// </summary>
    private void PhilipsCornerBlock(Dictionary<char, Word> words, bool absolute, int line, State s)
    {
        bool Has(char letter) => words.ContainsKey(letter);
        double Mm(char letter) => Length(words[letter], s);
        var plane = s.Plane;
        // A point of the block: X Y (Z) or an angle and a distance, from the datum or from the last point.
        Vec3? Point(Vec3 last, char x, char y, char z, char b, char l)
        {
            if (Has(b) && Has(l))
            {
                var step = PhilipsPolar(plane, words[b].Value, Mm(l));
                if (!absolute)
                    return last + step;
                return plane switch { Plane.XY => step with { Z = last.Z }, Plane.ZX => step with { Y = last.Y }, _ => step with { X = last.X } };
            }
            if (!Has(x) && !Has(y) && !Has(z))
                return null;
            double At(char letter, double from) => Has(letter) ? (absolute ? Mm(letter) : from + Mm(letter)) : from;
            return new Vec3(At(x, last.X), At(y, last.Y), At(z, last.Z));
        }

        var start = s.Position;
        if (Point(start, 'X', 'Y', 'Z', 'B', 'L') is not Vec3 point)
        {
            s.Error(line, "G11 without a point (X Y, or B and L); the block is left out.");
            return;
        }
        Vec3? second = Point(point, X1, Y1, Z1, B1, L1);
        if (second is null && Has('B') && !Has('L') && Has(B1))
        {
            // Two lines: from here at the angle B, and to the end point at the angle B1= (from that point back).
            Vec3 d1 = PhilipsPolar(plane, words['B'].Value, 1), d2 = PhilipsPolar(plane, words[B1].Value, 1);
            var (u1, v1, _) = PlaneMap.ToUvw(d1, plane);
            var (u2, v2, _) = PlaneMap.ToUvw(d2, plane);
            var (du, dv, _) = PlaneMap.ToUvw(point - start, plane);
            double cross = u1 * v2 - v1 * u2;
            if (Math.Abs(cross) < 1e-9)
            {
                s.Error(line, "G11: the two lines (B and B1=) are parallel, they do not meet; the block is left out.");
                return;
            }
            second = point;
            point = start + d1 * ((du * v2 - dv * u2) / cross);
        }
        else if (Has('B') && !Has('L') || Has(B1) && !Has(L1))
        {
            s.WarnOnce("ph-g11-angle", line, "G11: an angle (B, B1=) needs its distance (L, L1=) or the angle of the other line; it is left out.");
        }
        s.Motion = MotionLinear;
        s.EndCycle();
        RequireFeed(line, s);
        Cut(point, 'K', 'R');
        if (second is Vec3 end)
            Cut(end, K1, R1);

        void Cut(Vec3 to, char chamfer, char round)
        {
            int before = s.Moves.Count;
            AddLinear(MoveKind.Linear, to, line, s);
            if (s.Moves.Count == before)
                return;
            if (Has(chamfer) && Math.Abs(Mm(chamfer)) > 1e-9)
                s.Corners[s.Moves.Count - 1] = new CornerCut(Math.Abs(Mm(chamfer)) * CornerScale(s), CornerKind.ChamferLength);
            else if (Has(round) && Math.Abs(Mm(round)) > 1e-9)
                s.Corners[s.Moves.Count - 1] = new CornerCut(Math.Abs(Mm(round)) * CornerScale(s), CornerKind.Round);
        }
    }

    /// <summary>
    /// Philips G43 / G44: the tool centre stops its radius before (G43) or beyond (G44) the
    /// programmed point along the approach. A G41 / G42 after it puts the approach back on the
    /// point and compensates from there.
    /// </summary>
    private static void PhilipsApproachStop(int index, int line, State s)
    {
        double r = s.ApproachRadius(line);
        var move = s.Moves[index];
        double dx = move.End.X - move.Start.X, dy = move.End.Y - move.Start.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (r <= 0 || length < 1e-9)
            return;
        double k = s.PhilipsApproachSide * r / length;
        var shown = move.End;
        var programmed = s.Position;
        s.PhilipsApproachTarget = (shown, programmed);
        s.Moves[index] = move with { End = shown + new Vec3(dx * k, dy * k, 0) };
        // The programmed position moves the same way.
        s.Position = programmed + new Vec3(dx * k, dy * k, 0);
    }

    /// <summary>Runs the defined cycle at a point; pockets and grooves turned by an angle (degrees).</summary>
    private void PhilipsCycleAt(Vec3 hole, double angle, int line, State s)
    {
        if (s.PhilipsCycle is not { } c)
        {
            s.Error(line, "G79 / G77 without a cycle defined before it (G81…G89).");
            return;
        }
        if (s.Plane != Plane.XY)
        {
            s.WarnOnce("ph-cycle-plane", line, "Cycles in G18 / G19 are simulated only in a program that works in G18 all through (vertical head); this one is left out.");
            return;
        }
        if (c.Pocket is not null)
        {
            MillPhilipsPocket(c, hole, angle, line, s);
            return;
        }
        double surface = s.PhilipsSurface ?? s.Position.Z; // the last programmed Z
        double depth = c.Depth > 0 ? -c.Depth : c.Depth;
        if (Math.Abs(depth) < 1e-12)
        {
            s.Error(line, "Drilling cycle with depth 0.");
            return;
        }
        // G83: K the first peck, each next one smaller by I, never below I (K alone: all K; I alone: all I).
        PeckPlan? plan = c.FirstPeck is double first && c.Reduction is double less ? new PeckPlan(first, less, less) : null;
        double? peck = c.FirstPeck ?? c.Reduction;
        // G83 with J: chip breaking, back by J after each peck instead of out to the set-up
        // clearance.
        bool chipBreaking = c.Code == 830 && c.Pitch is > 0 && peck > 0;
        if (chipBreaking)
            s.InfoOnce("ph-g83-j", line, "G83 with J: chip breaking, back by J after each peck (as programs have it; not confirmed by the manual).");
        var saved = (s.Cycle, s.CycleQ, s.CyclePecks, s.ReturnToInitial, s.CycleInitialZ, s.Feed);
        s.Cycle = c.Code switch
        {
            830 => peck > 0 ? (chipBreaking ? 730 : 830) : 810,
            840 or 850 => 840,
            _ => 810,
        };
        s.CycleQ = peck;
        s.CyclePecks = plan;
        // Back to the set-up clearance, or B higher still.
        s.ReturnToInitial = c.ExtraRetract > 0;
        s.CycleInitialZ = surface + c.Clearance + c.ExtraRetract;
        if (c.Code == 840 && c.Pitch is double pitch && s.Spindle > 0)
            s.Feed = pitch * s.Spindle; // tapping: J is the pitch
        DrillHole(hole.X, hole.Y, surface + c.Clearance, surface + depth, line, s,
            peckClearance: chipBreaking ? c.Pitch : c.Code == 830 ? c.Clearance : null, peckStart: surface);
        (s.Cycle, s.CycleQ, s.CyclePecks, s.ReturnToInitial, s.CycleInitialZ, s.Feed) = saved;
    }
}
