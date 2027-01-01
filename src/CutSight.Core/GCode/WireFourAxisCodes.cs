using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// Sodick 4-axis cutting: the wire's two ends each follow a shape of their own, one on the program plane (TP),
/// one on the other face of the part (TN). With G74 U / V are the other end's distance from X / Y; with
/// G141 / G142 the block has two parts, "XY : XY", the second for the other face.
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>
    /// What a line gives the control beside its codes, when it is run: FLAG7D for the H registers, TP and TN. So one that is
    /// written after M02, or for a later contour, changes nothing that was cut before it.
    /// </summary>
    private static void WireHeaderLine(WireSetup header, int line, State s)
    {
        if (header.OffsetChanges.TryGetValue(line, out double change) && change != 0)
        {
            if (s.OffsetsChanged)
                s.InfoOnce("flag7d-again", line, "FLAG7D is given more than once: the values are assumed to add up. The manual does not say whether they do, or only the last one counts.");
            s.OffsetsChanged = true;
            s.Wire = header.WithOffsetsChanged(change);
            foreach (int register in s.RegisterOverrides.Keys.ToList())
                s.RegisterOverrides[register] += change; // also those that G83 has set
        }
        if (header is { TableToProgram: double tp, TableToNext: double tn } && header.PlanesByLine.TryGetValue(line, out var given))
        {
            var (program, next) = s.WirePlanes.Count > 0 ? (s.WirePlanes[^1].Program, s.WirePlanes[^1].Next) : (tp, tn);
            var now = (s.Moves.Count, given.Program ?? program, given.Next ?? next);
            if (now.Item2 == program && now.Item3 == next)
                return;
            s.WirePlanes.RemoveAll(p => p.FirstMove == s.Moves.Count);
            s.WirePlanes.Add(now);
        }
    }

    /// <summary>A contour that is cut with other heights than the first one: what is checked with them, and what is not.</summary>
    private static void SayOtherPlanes(Toolpath toolpath, State s)
    {
        if (toolpath.WirePlanes.Count == 0 || toolpath.Wire is not { TableToProgram: double tp, TableToNext: double tn })
            return;
        double unit = toolpath.InchUnits ? 1 / 25.4 : 1;
        int at = -1;
        for (int i = 0; i < s.Moves.Count; i++)
        {
            while (at + 1 < toolpath.WirePlanes.Count && toolpath.WirePlanes[at + 1].FirstMove <= i)
                at++;
            if (at < 0 || s.Moves[i].IsRapid || s.Moves[i].NotCutting)
                continue;
            var (_, program, next) = toolpath.WirePlanes[at];
            if (Math.Abs(program - tp) < 1e-9 && Math.Abs(next - tn) < 1e-9)
                continue;
            s.Warning(s.Moves[i].Line, $"TP / TN are {program * unit:0.###} / {next * unit:0.###} for this cut, and {tp * unit:0.###} / {tn * unit:0.###} for the first one. The angle of the wire and the travel of U / V are checked with its own heights, but the part is drawn, cut and measured between the first ones only: that is not simulated. Whether the control takes other heights within a program is not in the manual.");
            return;
        }
    }

    private sealed partial class State
    {
        /// <summary>FLAG7D was given already.</summary>
        public bool OffsetsChanged { get; set; }

        /// <summary>Sodick: TP and TN as the program gives them on its way, each from a move on.</summary>
        public List<(int FirstMove, double Program, double Next)> WirePlanes { get; } = [];
    }

    /// <summary>G74 / G75 and G140 / G141 / G142, taken out of the block.</summary>
    private static void FourAxisCodes(List<int> gCodes, int line, State s)
    {
        if (gCodes.Remove(750))
            s.OffsetMode = false;
        if (gCodes.Remove(740) && BothPlanes("G74 (4-axis cutting)"))
        {
            s.OffsetMode = true;
            s.ContourMode = s.SameWords = false;
        }
        if (gCodes.Remove(1400))
        {
            s.ContourMode = false; // the wire comes back upright with the next moves: both ends take the same words
            if (!gCodes.Contains(410) && !gCodes.Contains(420))
                s.Compensation = CutterCompensation.Off;
        }
        foreach (int code in new[] { 1410, 1420 })
        {
            if (!gCodes.Remove(code))
                continue;
            s.Compensation = code == 1410 ? CutterCompensation.Left : CutterCompensation.Right;
            if (!BothPlanes($"{FormatG(code)}"))
                continue;
            s.ContourMode = s.SameWords = true;
            s.OffsetMode = false;
        }
        if ((s.OffsetMode || s.ContourMode) && s.TaperAngle != 0)
            s.WarnOnce("four-axis-taper", line, "A taper angle (G51 / G52 with A) in 4-axis cutting (G74, G141 / G142): the two shapes give the lean, the angle is left out.");

        bool BothPlanes(LocalText code)
        {
            if (s.Wire is { Thickness: not null })
                return true;
            s.WarnOnce("four-axis-planes", line, $"{code} without TP and TN (two different heights) in the program: the other face is not known, so only the program plane is shown.");
            return false;
        }
    }

    /// <summary>
    /// The block's words for the other face: U / V with G74, the part after ':' with G141 / G142. True when
    /// there are any, so that the block moves the wire even without X / Y.
    /// </summary>
    private static bool OtherFaceWords(Block? second, Dictionary<char, Word> words, int line, State s)
    {
        s.OtherWords = null;
        s.OtherOffset = null;
        s.PlannedFace = null;
        s.PlannedLean = null;
        if (s.OffsetMode || s.Lean != Vec3.Zero)
        {
            // Without G74 U0 / V0 still bring the wire back upright; other values are not the program's plane.
            bool u = Offset('U'), v = Offset('V');
            if (u || v)
                s.OtherOffset = (u ? words['U'] : null, v ? words['V'] : null);
            if (u) words.Remove('U');
            if (v) words.Remove('V');
        }
        if (second is null || !s.ContourMode || second.Unsupported || second.Statement is not null)
            return s.OtherOffset is not null;

        var other = new Dictionary<char, Word>();
        int? motion = null;
        try
        {
            foreach (var w in second.Words)
            {
                var word = w;
                if (w.Expression is { } expression)
                {
                    if (expression.Eval(s) is not double value)
                        continue;
                    word = new Word(w.Letter, value, true, w.Column);
                }
                if (word.Letter != 'G')
                    other[word.Letter] = word;
                else if (Math.Round(word.Value * 10) is 0 or 10 or 20 or 30)
                    motion = (int)Math.Round(word.Value * 10);
                else
                    s.Warning(line, $"{FormatG((int)Math.Round(word.Value * 10))} after ':' is left out: there only G00–G03 and the coordinates of the other face are read.");
            }
        }
        catch (MacroException ex)
        {
            s.Error(line, $"Macro: {ex.Reason()}");
            return true;
        }
        s.OtherWords = (other, motion);
        return other.Keys.Any(k => k is 'X' or 'Y' or 'I' or 'J');

        bool Offset(char letter) => words.TryGetValue(letter, out var w) && (s.OffsetMode || w.Value == 0);
    }

    /// <summary>Works out where the block takes the wire's other end, before the move on the program plane is added.</summary>
    private void PlanOtherFace(Dictionary<char, Word> words, int line, State s)
    {
        if (s.OtherOffset is var (u, v))
        {
            // Modal: an offset left out keeps its value.
            s.OtherOffset = null;
            s.PlannedLean = new Vec3(u is { } uw ? Length(uw, s) : s.Lean.X, v is { } vw ? Length(vw, s) : s.Lean.Y, 0);
            return;
        }
        // Two shapes; without ':' both ends take the same words, also after G140 until they are together again.
        if (!s.ContourMode && (!s.SameWords || s.Lean == Vec3.Zero))
            return;
        var (own, motion) = s.OtherWords ?? (words, null);
        var start = s.Position + s.Lean;
        double Axis(char letter, double current) =>
            own.TryGetValue(letter, out var w) ? (s.Absolute ? Length(w, s) : current + Length(w, s)) : current;
        var end = new Vec3(Axis('X', start.X), Axis('Y', start.Y), start.Z);
        var kind = (motion ?? s.Motion) switch
        {
            MotionRapid => MoveKind.Rapid,
            MotionCw => MoveKind.ArcClockwise,
            MotionCcw => MoveKind.ArcCounterClockwise,
            _ => MoveKind.Linear,
        };
        var centre = Vec3.Zero;
        if (kind is MoveKind.ArcClockwise or MoveKind.ArcCounterClockwise)
        {
            if (OtherCentre() is { } found)
                centre = found;
            else
                kind = MoveKind.Linear;
        }
        s.PlannedFace = new MoveFace(kind, start, end, centre);

        Vec3? OtherCentre()
        {
            if (own.TryGetValue('R', out var radius))
            {
                if (Distance(start, end) > ArcMath.FullCircleTolerance && RadiusCentre(start.X, start.Y, end.X, end.Y, Length(radius, s), kind) is var (x, y))
                    return new Vec3(x, y, start.Z);
                s.Error(line, "The arc for the other face (after ':'): its radius R does not reach the end point; drawn straight.");
                return null;
            }
            bool i = own.TryGetValue('I', out var iw), j = own.TryGetValue('J', out var jw);
            var at = new Vec3(start.X + (i ? Length(iw, s) : 0), start.Y + (j ? Length(jw, s) : 0), start.Z);
            double from = Distance(at, start), to = Distance(at, end);
            if (from < 1e-9)
            {
                s.Error(line, "The arc for the other face (after ':') needs its centre (I / J, from its own start) or a radius (R); drawn straight.");
                return null;
            }
            if (Math.Abs(from - to) > _dialect.ArcRadiusTolerance)
            {
                s.Warning(line, $"The arc for the other face (after ':'): the radius at its start ({from:0.####}) and at its end ({to:0.####}) differ.");
            }
            return at;
        }
    }

    /// <summary>R of a corner on the other face: its own after ':', otherwise the same as on the program plane.</summary>
    private double OtherFaceCorner(double corner, State s)
    {
        if (s.OtherWords is not var (own, motion))
            return corner;
        return (motion ?? s.Motion) == MotionLinear && own.TryGetValue('R', out var r) ? Math.Max(0, Length(r, s)) : 0;
    }

    /// <summary>
    /// A corner with R in 4-axis cutting: rounded on each face with its radius. Where only one face has a corner
    /// to round, the wire's other end waits in its own while this one goes round.
    /// </summary>
    private static Move? FourAxisCorner(State s, int index, CornerCut corner)
    {
        var a = s.Moves[index];
        var b = s.Moves[index + 1];
        if (a.IsRapid || b.IsRapid)
            return null;
        var otherA = a.Other ?? MoveFace.Of(a);
        var otherB = b.Other ?? MoveFace.Of(b);
        var here = Round(a, b, corner.Size, "program plane");
        var there = Round(otherA.On(a), otherB.On(b), corner.OtherSize, "other face");
        if (here is null && there is null)
            return null;
        var arc = here ?? new MoveFace(MoveKind.Linear, a.End, a.End, Vec3.Zero);
        var otherArc = there ?? new MoveFace(MoveKind.Linear, otherA.End, otherA.End, Vec3.Zero);
        s.Moves[index] = a with { End = arc.Start, Other = otherA with { End = otherArc.Start } };
        s.Moves[index + 1] = b with { Start = arc.End, Other = otherB with { Start = otherArc.End } };
        return a with { Kind = arc.Kind, Start = arc.Start, End = arc.End, Center = arc.Center, Feed = b.Feed, Other = otherArc };

        MoveFace? Round(Move first, Move second, double radius, LocalText face)
        {
            if (radius <= 0 || PlanarLength(first) < 1e-9 || PlanarLength(second) < 1e-9)
                return null;
            var (ux, uy) = Direction(first, atEnd: true);
            var (vx, vy) = Direction(second, atEnd: false);
            double cross = ux * vy - uy * vx;
            if (Math.Abs(cross) < 1e-6)
                return null;
            if (OffsetMeeting(first, second, Math.Sign(cross) * radius, first.End) is { } c && Foot(first, c) is { } from && Foot(second, c) is { } to)
                return new MoveFace(cross > 0 ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise, from, to, c);
            s.Warning(a.Line, $"Corner radius R{radius:0.###} does not fit between these moves on the {face}; the corner stays sharp there.");
            return null;
        }
    }

    private static double Distance(Vec3 a, Vec3 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private sealed partial class State
    {
        /// <summary>G74: U / V are the other end's distance from X / Y.</summary>
        public bool OffsetMode { get; set; }

        /// <summary>G141 / G142: the other face has its own coordinates, after ':'.</summary>
        public bool ContourMode { get; set; }

        /// <summary>The last 4-axis mode was G141 / G142: without ':' both ends take the same words.</summary>
        public bool SameWords { get; set; }

        /// <summary>Where the wire's other end stands from <see cref="Position"/>, in program coordinates (Z is not used).</summary>
        public Vec3 Lean { get; set; }

        /// <summary>U and V of the block being run.</summary>
        public (Word? U, Word? V)? OtherOffset { get; set; }

        /// <summary>The words after ':' of the block being run, and its own G00–G03.</summary>
        public (Dictionary<char, Word> Words, int? Motion)? OtherWords { get; set; }

        /// <summary>The other end's distance from the program plane's end point after this block (G74).</summary>
        public Vec3? PlannedLean { get; set; }

        /// <summary>The other end's own move in this block (G141 / G142).</summary>
        public MoveFace? PlannedFace { get; set; }

        /// <summary>Whether the other end moves although this one stays at <paramref name="target"/>.</summary>
        public bool OtherFaceGoes(Vec3 target) =>
            IsWire && ((SecondaryPlane is not null && !OnOtherFace(target).ApproximatelyEquals(target + Lean))
                || (PlannedLean is { } lean && !lean.ApproximatelyEquals(Lean))
                || (PlannedFace is { } face && (face.Kind is MoveKind.ArcClockwise or MoveKind.ArcCounterClockwise || !face.End.ApproximatelyEquals(target + Lean))));

        /// <summary>The move on the other face that goes with one on the program plane, as shown; null when the wire stands upright all along.</summary>
        private MoveFace? OtherFace(MoveKind kind, Vec3 start, Vec3 end, Vec3 centre, int line)
        {
            var (planned, lean) = (PlannedFace ?? PlaneFace(kind, start, end, centre, line), PlannedLean);
            PlannedFace = null;
            PlannedLean = null;
            if (planned is null && lean is null && Lean == Vec3.Zero && !OffsetMode && !ContourMode)
                return null;
            var from = start + Lean;
            var face = planned ?? new MoveFace(kind, from, end + (lean ?? Lean), centre + Lean);
            if (planned is null && lean is { } changed && !changed.ApproximatelyEquals(Lean) && kind is MoveKind.ArcClockwise or MoveKind.ArcCounterClockwise)
            {
                WarnOnce("four-axis-arc", line, "U / V change during an arc (G02 / G03): on the other face the wire is drawn straight between the two points.");
                face = face with { Kind = MoveKind.Linear };
            }
            face = face with { Start = from };
            var left = face.End - end;
            Lean = Math.Abs(left.X) < 1e-9 && Math.Abs(left.Y) < 1e-9 ? Vec3.Zero : new Vec3(left.X, left.Y, 0);
            bool arc = face.Kind is MoveKind.ArcClockwise or MoveKind.ArcCounterClockwise;
            if (!arc)
                face = face with { Center = Vec3.Zero };
            if (Transform.IsIdentity)
                return face;
            var shownKind = arc && Transform.PlaneDeterminant(Plane) < 0
                ? face.Kind == MoveKind.ArcClockwise ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise : face.Kind;
            return new MoveFace(shownKind, Transform.Apply(face.Start), Transform.Apply(face.End), arc ? Transform.Apply(face.Center) : Vec3.Zero);
        }
    }
}
