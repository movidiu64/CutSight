using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// Heidenhain ISO cycles that mill: G251 rectangular and G252 circular pocket, G253 slot, G208 bore milling; and
/// the patterns G220 / G221 that repeat the last cycle. Written after the iTNC 530 ISO manual
/// (340 49x-01, chapter 8) and the TNC 640 Cycle Programming manual (3/2014, chapter 5).
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>Moves one cycle may give; an overlap or a depth of a hair would fill the memory.</summary>
    private const int MaxCycleMoves = 200_000;

    private const int MaxPatternPoints = 10_000;

    private const int MaxPatternMoves = 1_000_000;

    /// <summary>A cycle's Q parameter that is a length, in mm (0 when it is not given).</summary>
    private static double CycleLength(State s, int number) =>
        s.Q.TryGetValue(number, out double value) && double.IsFinite(value) ? value * (s.Inch ? 25.4 : 1) : 0;

    /// <summary>The millimetres per minute of an F: in inch programs the control counts it in tenths of an inch per minute (TNC 640 ISO manual 9/2016).</summary>
    private static double HeidenhainFeed(double value, State s) => s.Inch ? value * 2.54 : value;

    /// <summary>A feed of a cycle, mm/min: in inch programs taken as the F of the blocks.</summary>
    private static double CycleFeed(State s, int number) => s.Q.TryGetValue(number, out double value) && double.IsFinite(value) ? HeidenhainFeed(value, s) : 0;

    private static double CycleValue(State s, int number, double missing) =>
        s.Q.TryGetValue(number, out double value) && double.IsFinite(value) ? value : missing;

    /// <summary>G220 points on a circle, G221 on lines: the cycle defined before runs at each one, at once.</summary>
    private void HeidenhainPattern(int pattern, int line, State s)
    {
        if (s.HeidenhainCycle is null)
        {
            s.Error(line, $"G{pattern} (pattern) without a cycle defined before it; nothing is machined.");
            return;
        }
        var points = new List<(double X, double Y)>();
        if (pattern == 220)
        {
            double cx = CycleLength(s, 216), cy = CycleLength(s, 217), radius = Math.Abs(CycleLength(s, 244)) / 2;
            double first = CycleValue(s, 245, 0), last = CycleValue(s, 246, 360), step = CycleValue(s, 247, 0);
            double count = Math.Round(CycleValue(s, 241, 0));
            if (count is < 1 or > MaxPatternPoints)
            {
                s.Error(line, $"G220: Q241 (number of repetitions) must be from 1 to {MaxPatternPoints}; nothing is machined.");
                return;
            }
            if (step == 0 && count > 1)
            {
                // On a full circle the last position would be the first again.
                bool full = Math.Abs(Math.Abs(last - first) - 360) < 1e-9;
                step = (last - first) / (full ? count : count - 1);
            }
            for (int i = 0; i < count; i++)
            {
                double a = (first + i * step) * Math.PI / 180;
                points.Add((cx + radius * Math.Cos(a), cy + radius * Math.Sin(a)));
            }
        }
        else
        {
            if (s.HeidenhainCycle == 254 && (int)Math.Round(CycleValue(s, 367, 0)) == 0)
            {
                s.Error(line, "G221 with G254: the slot's position Q367 = 0 is not allowed here; nothing is machined.");
                return;
            }
            double x0 = CycleLength(s, 225), y0 = CycleLength(s, 226), dx = CycleLength(s, 237), dy = CycleLength(s, 238);
            double columns = Math.Round(CycleValue(s, 242, 0)), rows = Math.Round(CycleValue(s, 243, 0));
            if (columns < 1 || rows < 1 || columns * rows > MaxPatternPoints)
            {
                s.Error(line, $"G221: Q242 (columns) times Q243 (lines) must be from 1 to {MaxPatternPoints}; nothing is machined.");
                return;
            }
            double a = CycleValue(s, 224, 0) * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a);
            for (int row = 0; row < rows; row++)
            {
                for (int i = 0; i < columns; i++)
                {
                    // Every second line is machined backwards.
                    double u = (row % 2 == 0 ? i : columns - 1 - i) * dx, v = row * dy;
                    points.Add((x0 + u * cos - v * sin, y0 + u * sin + v * cos));
                }
            }
        }

        // The pattern's own Q200, Q203 and Q204 are in force for the cycle now, as on the control.
        double high = CycleLength(s, 203) + Math.Max(Math.Abs(CycleLength(s, 200)), Math.Abs(CycleLength(s, 204)));
        if (s.Position.Z < high - 1e-9)
            AddLinear(MoveKind.Rapid, new Vec3(s.Position.X, s.Position.Y, high), line, s);
        int before = s.Moves.Count;
        foreach (var (x, y) in points)
        {
            if (s.Moves.Count - before > MaxPatternMoves)
            {
                s.Error(line, $"G{pattern}: more than {MaxPatternMoves:N0} moves; the rest of the pattern is left out.");
                return;
            }
            AddLinear(MoveKind.Rapid, new Vec3(x, y, s.Position.Z), line, s);
            HeidenhainDrill(line, s);
        }
    }

    /// <summary>Cycles that mill: bores (G208), pockets, slots and studs (G251–G258), threads (G262–G267).</summary>
    private static bool IsHeidenhainMilling(int cycle) => cycle is 208 or (>= 251 and <= 254) or (>= 256 and <= 258) or (>= 262 and <= 265) or 267;

    /// <summary>A milling cycle where the tool is in X / Y. False when the cycle is another one.</summary>
    private bool HeidenhainMill(int cycle, int line, State s)
    {
        if (!IsHeidenhainMilling(cycle))
            return false;
        double depth = CycleLength(s, 201), surface = CycleLength(s, 203), clearance = Math.Abs(CycleLength(s, 200));
        if (depth > 0)
        {
            s.Error(line, $"G{cycle}: Q201 (depth) is positive: the control stops (or works upwards from below the surface); nothing is milled.");
            return true;
        }
        if (Math.Abs(depth) < 1e-12)
        {
            s.WarnOnce($"hh-zero-{line}", line, $"Cycle G{cycle}: depth 0, nothing is milled.");
            return true;
        }
        if (s.Compensation != CutterCompensation.Off)
            s.Warning(line, $"G{cycle} is called with G41 / G42 on: the start point needs G40.");

        // The tool centre's path is worked out here. Scaling makes the pocket bigger, not the tool.
        double scale = CornerScale(s);
        double tool = scale > 1e-9 ? s.ApproachRadius(line) / scale : 0;
        if (tool <= 0)
        {
            s.Error(line, $"G{cycle} needs the tool radius; nothing is milled.");
            return true;
        }
        var saved = (s.Compensation, s.Feed);
        s.Compensation = CutterCompensation.Off;
        var start = s.Position;
        double high = surface + Math.Max(clearance, Math.Abs(CycleLength(s, 204)));
        AddLinear(MoveKind.Rapid, start with { Z = surface + clearance }, line, s);
        (double X, double Y)? end = (start.X, start.Y);
        switch (cycle)
        {
            case 208:
                MillBore(surface, depth, tool, line, s);
                break;
            case 254:
                end = MillRoundSlots(surface, depth, clearance, high, tool, line, s);
                break;
            case >= 256 and <= 258:
                MillStud(cycle, surface, depth, clearance, tool, line, s);
                end = null; // the tool stays where it left the stud
                break;
            case >= 262:
                MillThread(cycle, surface, depth, clearance, tool, line, s);
                break;
            default:
                MillHeidenhainPocket(cycle, surface, depth, clearance, tool, line, s);
                break;
        }
        AddLinear(MoveKind.Rapid, s.Position with { Z = high }, line, s);
        if (end is var (x, y))
            AddLinear(MoveKind.Rapid, new Vec3(x, y, high), line, s);
        (s.Compensation, s.Feed) = saved;
        return true;
    }

    /// <summary>G208: a helix down the wall of a hole, a full circle at its bottom, and back to the centre.</summary>
    private static void MillBore(double surface, double depth, double tool, int line, State s)
    {
        double radius = Math.Abs(CycleLength(s, 335)) / 2 - tool, turn = Math.Abs(CycleLength(s, 334));
        if (CycleFeed(s, 206) > 0)
            s.Feed = CycleFeed(s, 206);
        RequireFeed(line, s);
        var centre = s.Position;
        double bottom = surface + depth;
        if (radius < -1e-6)
        {
            s.Error(line, "G208: the tool is larger than the hole (Q335); nothing is milled.");
            return;
        }
        if (radius < 1e-6)
        {
            AddLinear(MoveKind.Linear, centre with { Z = bottom }, line, s); // the tool's own size: straight down
            return;
        }
        double height = centre.Z - bottom, turns = turn > 1e-9 ? Math.Ceiling(height / turn - 1e-9) : 1;
        if (turns > MaxCycleMoves)
        {
            s.Error(line, "G208: Q334 (infeed per helix) gives too many turns; nothing is milled.");
            return;
        }
        var kind = CycleValue(s, 351, 1) < 0 ? MoveKind.ArcClockwise : MoveKind.ArcCounterClockwise;
        HalfCircle(kind, centre, 0, radius, line, s);
        for (int i = 1; i <= turns; i++)
        {
            double z = i == (int)turns ? bottom : centre.Z - i * turn;
            var end = s.Position with { Z = z };
            s.Add(kind, s.Position, end, centre with { Z = z }, line);
            s.Position = end;
        }
        s.Add(kind, s.Position, s.Position, centre with { Z = bottom }, line);
        HalfCircle(kind, centre with { Z = bottom }, radius, 0, line, s);
    }

    /// <summary>A half circle on the X line through the centre, between two distances from it.</summary>
    private static void HalfCircle(MoveKind kind, Vec3 centre, double from, double to, int line, State s)
    {
        var end = new Vec3(centre.X + to, centre.Y, s.Position.Z);
        s.Add(kind, s.Position, end, new Vec3(centre.X + (from + to) / 2, centre.Y, s.Position.Z), line);
        s.Position = end;
    }

    /// <summary>
    /// A cycle's shape in axes of its own: about a centre, turned, and mirrored in its X axis for up-cut milling,
    /// so that every shape is written once, for climb milling.
    /// </summary>
    private sealed class CycleFrame(State s, int line, double centreX, double centreY, double angle, bool mirrored)
    {
        private readonly double _cos = Math.Cos(angle), _sin = Math.Sin(angle);

        public Vec3 At(double x, double y, double z)
        {
            y = mirrored ? -y : y;
            return new(centreX + x * _cos - y * _sin, centreY + x * _sin + y * _cos, z);
        }

        public void Rapid(double x, double y, double z) => AddLinear(MoveKind.Rapid, At(x, y, z), line, s);

        public void Line(double x, double y) => Line(x, y, s.Position.Z);

        public void Line(double x, double y, double z) => AddLinear(MoveKind.Linear, At(x, y, z), line, s);

        /// <summary>An arc about (cx, cy), a full circle when it ends where it starts; with z a helix.</summary>
        public void Arc(bool counterClockwise, double x, double y, double cx, double cy, double? z = null)
        {
            var end = At(x, y, z ?? s.Position.Z);
            var kind = counterClockwise != mirrored ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise;
            s.Add(kind, s.Position, end, At(cx, cy, end.Z), line);
            s.Position = end;
        }
    }

    /// <summary>Plunging angle for Q366 = 1 / 2: on the control it is ANGLE in the tool table, which the program does not tell.</summary>
    private const double AssumedPlungeAngle = 3 * Math.PI / 180;

    /// <summary>
    /// G251 / G252 / G253: at each depth Q202 rings from the inside out, Q370 tool radii apart, that leave the
    /// allowances Q368 / Q369; then the walls and the floor are finished.
    /// </summary>
    private void MillHeidenhainPocket(int cycle, double surface, double depth, double clearance, double tool, int line, State s)
    {
        string name = $"G{cycle}";
        double halfX, halfY, corner, angle = 0;
        double centreX = s.Position.X, centreY = s.Position.Y;
        if (cycle == 252)
        {
            halfX = halfY = corner = Math.Abs(CycleLength(s, 223)) / 2;
        }
        else
        {
            halfX = Math.Abs(CycleLength(s, 218)) / 2;
            halfY = Math.Abs(CycleLength(s, 219)) / 2;
            // The slot's rotation is Q374 on the TNC 640, Q224 in older programs.
            angle = CycleValue(s, cycle == 253 && s.HhCycleGiven.Contains(374) ? 374 : 224, 0) * Math.PI / 180;
            int position = (int)Math.Round(CycleValue(s, 367, 0));
            double ox, oy;
            if (cycle == 253)
            {
                // A slot is a rectangle with round ends. Q367: its middle, its ends or the centres of its rounds.
                if (halfX < halfY - 1e-9)
                {
                    s.Error(line, "G253: the slot's length Q218 is smaller than its width Q219; nothing is milled.");
                    return;
                }
                corner = halfY;
                (ox, oy) = (position switch { 1 => halfX, 2 => halfX - halfY, 3 => halfY - halfX, 4 => -halfX, _ => 0 }, 0);
            }
            else
            {
                corner = Math.Min(Math.Max(CycleLength(s, 220), tool), Math.Min(halfX, halfY));
                (ox, oy) = CornerOffset(position, halfX, halfY);
            }
            centreX += ox * Math.Cos(angle) - oy * Math.Sin(angle);
            centreY += ox * Math.Sin(angle) + oy * Math.Cos(angle);
        }
        var frame = new CycleFrame(s, line, centreX, centreY, angle, CycleValue(s, 351, 1) < 0); // up-cut: clockwise round the inside with M3

        // Once round, inset from the finished wall's path; starts and ends in the middle of the right side.
        void Ring(double inset)
        {
            double x = Math.Max(0, halfX - tool - inset), y = Math.Max(0, halfY - tool - inset);
            double r = Math.Clamp(corner - tool - inset, 0, Math.Min(x, y));
            frame.Line(x, 0);
            if (cycle == 252)
            {
                if (x > 1e-6)
                    frame.Arc(true, x, 0, 0, 0);
                return;
            }
            if (y < 1e-6 || x < 1e-6)
            {
                // A pocket that narrows to a line in the middle.
                frame.Line(x, y);
                frame.Line(-x, -y);
                frame.Line(x, 0);
                return;
            }
            void Corner(double toX, double toY, double cx, double cy)
            {
                if (r > 1e-6)
                    frame.Arc(true, toX, toY, cx, cy);
            }
            frame.Line(x, y - r);
            Corner(x - r, y, x - r, y - r);
            frame.Line(-x + r, y);
            Corner(-x, y - r, -x + r, y - r);
            frame.Line(-x, -y + r);
            Corner(-x + r, -y, -x + r, -y + r);
            frame.Line(x - r, -y);
            Corner(x, -y + r, x - r, -y + r);
            frame.Line(x, 0);
        }

        double room = Math.Min(halfX, halfY) - tool;
        int strategy = (int)Math.Round(CycleValue(s, 366, 0));
        Action<double, double>? plunge = null;
        if (cycle == 253 && strategy != 0)
            plunge = ToAndFro(2 * (halfX - halfY), (x, z) => frame.Line(x, 0, z), s);
        else if (strategy == 2 && cycle == 251)
            plunge = ToAndFro(Math.Min(4 * tool, 2 * (halfX - tool)), (x, z) => frame.Line(x, 0, z), s);
        else if (strategy != 0)
            plunge = Helix(Math.Min(0.8 * tool, room), frame);
        ClearAndFinish(name, frame, 0, halfX, room, Ring, plunge, surface, depth, clearance, tool, line, s);
    }

    /// <summary>Q367 of G251 / G256: from the corner the tool is at to the middle.</summary>
    private static (double X, double Y) CornerOffset(int position, double halfX, double halfY) => position switch
    {
        1 => (halfX, halfY), // lower left corner
        2 => (-halfX, halfY), // lower right
        3 => (-halfX, -halfY), // upper right
        4 => (halfX, -halfY), // upper left
        _ => (0, 0),
    };

    /// <summary>Q366 = 1: down on a helix about the middle; null when there is no room for one.</summary>
    private static Action<double, double>? Helix(double radius, CycleFrame frame)
    {
        double pitch = 2 * Math.PI * radius * Math.Tan(AssumedPlungeAngle);
        return radius < 0.05 ? null : (from, to) =>
        {
            int turns = (int)Math.Clamp(Math.Ceiling((from - to) / pitch - 1e-9), 1, 1000);
            frame.Line(radius, 0);
            for (int i = 1; i <= turns; i++)
                frame.Arc(true, radius, 0, 0, 0, from + (to - from) * i / turns);
            frame.Line(0, 0);
        };
    }

    /// <summary>Q366 = 2 (and 1 in slots): down to and fro along a line or arc of this length; null when it is too short.</summary>
    private static Action<double, double>? ToAndFro(double length, Action<double, double> to, State s)
    {
        double perStroke = length * Math.Tan(AssumedPlungeAngle);
        return length < 0.05 ? null : (from, down) =>
        {
            // Half a stroke, whole strokes, half a stroke: out from the middle and back to it.
            int strokes = (int)Math.Clamp(Math.Ceiling((from - down) / perStroke - 1e-9), 1, 1000);
            double side = length / 2;
            to(side, from + (down - from) * 0.5 / strokes);
            for (int i = 1; i < strokes; i++)
            {
                side = -side;
                to(side, from + (down - from) * (i + 0.5) / strokes);
            }
            to(0, down);
        };
    }

    /// <summary>
    /// Pockets and slots: roughing at each depth Q202 with rings from the inside out, then the walls and the floor
    /// (Q215 tells which). The shape's middle is at (middle, 0), its right wall <paramref name="reach"/> further;
    /// a ring starts and ends there, inset from the finished wall's path. <paramref name="room"/> is half the width
    /// the tool centre has; the plunge goes between two heights in the middle, straight down when it is null.
    /// False after an error.
    /// </summary>
    private bool ClearAndFinish(string name, CycleFrame frame, double middle, double reach, double room, Action<double> ring,
        Action<double, double>? plunge, double surface, double depth, double clearance, double tool, int line, State s)
    {
        double side = Math.Max(0, CycleLength(s, 368)), floor = Math.Max(0, CycleLength(s, 369));
        double overlap = CycleValue(s, 370, 1);
        if (name is "G253" or "G254")
        {
            overlap = 1; // slots have no Q370
            if (room < 1e-6)
                side = 0; // as wide as the tool: cut in one go
        }
        double step = (overlap > 0 ? overlap : 1) * tool;
        double infeed = CycleLength(s, 202);
        int operation = (int)Math.Round(CycleValue(s, 215, 0));
        if (room - side < -1e-6)
        {
            s.Error(line, $"{name}: the tool (radius {tool:0.###} mm{(side > 0 ? (LocalText)" with the allowance Q368" : "")}) does not fit in the pocket; nothing is milled.");
            return false;
        }
        bool roughing = operation is 0 or 1, finishing = operation is 0 or 2;
        if (roughing && infeed <= 0)
        {
            s.Error(line, $"{name}: Q202 (plunging depth) must be greater than 0; nothing is milled.");
            return false;
        }
        if (operation == 2 && side <= 0 && floor <= 0)
        {
            s.Warning(line, $"{name}: Q215=2 (finishing only) without the allowances Q368 / Q369: the control has nothing to finish.");
            return false;
        }
        double finishInfeed = Math.Abs(CycleLength(s, 338));
        double rings = Math.Ceiling(room / step) + 2;
        double passes = (roughing ? Math.Ceiling(-depth / infeed) : 0) + (finishInfeed > 0 ? Math.Ceiling(-depth / finishInfeed) : 1);
        if (rings * passes * 10 > MaxCycleMoves)
        {
            s.Error(line, $"{name}: Q202, Q338 or Q370 gives too many passes; nothing is milled.");
            return false;
        }
        s.InfoOnce("hh-pocket", line, "G251–G254: at each depth the pocket or slot is milled from the inside out, then the walls and the floor are finished with Q368 / Q369. "
            + "The size and the depth are as programmed.");
        if (plunge is not null)
        {
            s.InfoOnce("hh-plunge", line, "Q366: the tool goes down on a helix or to and fro. The angle (ANGLE in the control's tool table) is not in the program; 3° is drawn.");
        }

        double millFeed = CycleFeed(s, 207), plungeFeed = CycleFeed(s, 206), finishFeed = CycleFeed(s, 385);
        if (millFeed <= 0)
            millFeed = s.Feed;
        if (plungeFeed <= 0)
            plungeFeed = millFeed;
        if (finishFeed <= 0)
            finishFeed = millFeed;
        s.Feed = millFeed;
        RequireFeed(line, s);

        // From the inside out: the middle, then rings one step apart up to the inset.
        void Clear(double inset)
        {
            double width = room - inset;
            if (width > 1e-6)
            {
                for (int k = (int)Math.Ceiling(width / step - 1e-9); k >= 1; k--)
                    ring(inset + Math.Min(width, k * step));
            }
            ring(inset);
        }
        void Down(double z)
        {
            s.Feed = plungeFeed;
            AddLinear(MoveKind.Linear, s.Position with { Z = z }, line, s);
            s.Feed = millFeed;
        }

        frame.Rapid(middle, 0, surface + clearance);
        double bottom = surface + depth;
        if (roughing)
        {
            double roughBottom = Math.Min(surface, bottom + floor), z = surface;
            while (z > roughBottom + 1e-9)
            {
                double next = Math.Max(roughBottom, z - infeed);
                frame.Rapid(middle, 0, Math.Min(surface + clearance, z + clearance));
                Down(plunge is null ? next : z);
                if (plunge is not null)
                {
                    s.Feed = plungeFeed;
                    plunge(z, next);
                    s.Feed = millFeed;
                }
                Clear(side);
                // Off the wall and up by the clearance, back to the middle.
                frame.Line(middle + Math.Max(0, reach - tool - side - Math.Min(tool, room) / 2), 0);
                AddLinear(MoveKind.Rapid, s.Position with { Z = Math.Min(surface + clearance, next + clearance) }, line, s);
                z = next;
            }
        }
        if (finishing && side > 0)
        {
            s.Feed = millFeed = finishFeed;
            double approach = Math.Min(tool, Math.Max(room, 0)) / 2; // the arcs onto and off the wall
            double x = middle + reach - tool, z = surface;
            frame.Rapid(x - 2 * approach, 0, s.Position.Z);
            while (z > bottom + 1e-9)
            {
                z = finishInfeed > 0 ? Math.Max(bottom, z - finishInfeed) : bottom;
                Down(z);
                if (approach > 1e-6)
                    frame.Arc(true, x, 0, x - approach, 0);
                ring(0);
                if (approach > 1e-6)
                    frame.Arc(true, x - 2 * approach, 0, x - approach, 0);
            }
        }
        if (finishing && floor > 0)
        {
            s.Feed = millFeed = finishFeed;
            AddLinear(MoveKind.Rapid, s.Position with { Z = Math.Min(surface + clearance, bottom + floor + clearance) }, line, s);
            frame.Rapid(middle, 0, s.Position.Z);
            Down(bottom);
            Clear(0);
        }
        return true;
    }
}
