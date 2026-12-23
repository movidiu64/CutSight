using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// Heidenhain cycles G254 (slot on a circle) and the studs G256 (rectangle), G257 (circle) and G258 (polygon).
/// Written after the TNC 640 Cycle Programming manual (3/2014, sections 5.5–5.7); G258 came with later software.
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>
    /// G254: Q377 slots of width Q219 along the circle Q375, Q248 degrees long, Q378 degrees apart. Gives where the
    /// tool ends in X / Y: the circle's centre when the slot was given by it (Q367 = 0), else where it is (null).
    /// </summary>
    private (double X, double Y)? MillRoundSlots(double surface, double depth, double clearance, double high, double tool, int line, State s)
    {
        double radius = Math.Abs(CycleLength(s, 375)) / 2, half = Math.Abs(CycleLength(s, 219)) / 2;
        double length = Math.Abs(CycleValue(s, 248, 0)), start = CycleValue(s, 376, 0);
        double count = s.HhCycleGiven.Contains(377) ? Math.Round(CycleValue(s, 377, 1)) : 1;
        int position = (int)Math.Round(CycleValue(s, 367, 0));
        if (radius < 1e-6 || half >= radius)
        {
            s.Error(line, "G254: the circle's diameter Q375 must be larger than the slot's width Q219; nothing is milled.");
            return null;
        }
        if (length < 1e-9 || length > 360 + 1e-9)
        {
            s.Error(line, "G254: Q248 (angular length) must be greater than 0 and at most 360 degrees; nothing is milled.");
            return null;
        }
        if (count is < 1 or > MaxPatternPoints)
        {
            s.Error(line, $"G254: Q377 (number of repetitions) must be from 1 to {MaxPatternPoints}; nothing is milled.");
            return null;
        }
        // Q376 is the angle of the point Q367 names: the slot's first end, its middle or its last end.
        double first = position switch { 2 => start - length / 2, 3 => start - length, _ => start };
        double cx = CycleLength(s, 216), cy = CycleLength(s, 217);
        if (position != 0)
        {
            double a = start * Math.PI / 180;
            (cx, cy) = (s.Position.X - radius * Math.Cos(a), s.Position.Y - radius * Math.Sin(a));
            if (position is 1 or 3)
            {
                s.InfoOnce("hh-254-end", line, "G254 with Q367 = 1 / 3: the slot is drawn counter-clockwise from its first arc (1) to its last (3); "
                    + "check on the control which end it takes.");
            }
        }
        double turn = length / 2 * Math.PI / 180;
        bool ring = length > 360 - 1e-6, up = CycleValue(s, 351, 1) < 0;
        double room = half - tool;
        int before = s.Moves.Count;
        for (int i = 0; i < count; i++)
        {
            if (s.Moves.Count - before > MaxPatternMoves)
            {
                s.Error(line, $"G254: more than {MaxPatternMoves:N0} moves; the other slots are left out.");
                break;
            }
            double middle = (first + length / 2 + i * CycleValue(s, 378, 0)) * Math.PI / 180;
            var frame = new CycleFrame(s, line, cx, cy, middle, up);
            (double X, double Y) On(double r, double angle) => (r * Math.Cos(angle), r * Math.Sin(angle));
            void Along(bool forward, double r, double angle, double? z = null)
            {
                var (x, y) = On(r, angle);
                frame.Arc(forward, x, y, 0, 0, z);
            }
            // Once round the slot, from the middle of its outer wall and back.
            void Ring(double inset)
            {
                double w = Math.Max(0, room - inset);
                frame.Line(radius + w, 0);
                if (ring)
                {
                    frame.Arc(true, radius + w, 0, 0, 0);
                    if (w > 1e-6)
                    {
                        frame.Line(radius - w, 0);
                        frame.Arc(false, radius - w, 0, 0, 0);
                        frame.Line(radius + w, 0);
                    }
                    return;
                }
                Along(true, radius + w, turn);
                void End(double from, double angle)
                {
                    if (w > 1e-6)
                    {
                        var (x, y) = On(from, angle);
                        var (ex, ey) = On(radius, angle);
                        frame.Arc(true, x, y, ex, ey);
                    }
                }
                End(radius - w, turn);
                Along(false, radius - w, -turn);
                End(radius + w, -turn);
                Along(true, radius + w, 0);
            }
            double at = 0;
            var plunge = (int)Math.Round(CycleValue(s, 366, 0)) == 0 ? null : ToAndFro(radius * Math.Min(2 * turn, Math.PI), (along, z) =>
            {
                Along(along > at, radius, along / radius, z);
                at = along;
            }, s);
            frame.Rapid(radius, 0, s.Position.Z);
            if (!ClearAndFinish("G254", frame, radius, half, room, Ring, plunge, surface, depth, clearance, tool, line, s))
                break;
            AddLinear(MoveKind.Rapid, s.Position with { Z = high }, line, s);
        }
        return position == 0 ? (cx, cy) : null;
    }

    /// <summary>The outline of a stud, counter-clockwise: straight sides and the corners between them.</summary>
    private abstract class StudShape
    {
        /// <summary>How far the blank stands out at most over a side.</summary>
        public double Extra { get; protected init; }

        /// <summary>Rounds the tool needs so that none of the blank is left between two of them.</summary>
        public virtual double Rounds(double step, double tool) => Extra / step;

        /// <summary>The path's start (X, Y), and the way straight out from the stud there, for a tool centre this far from the stud with <paramref name="extra"/> left on.</summary>
        public abstract (double X, double Y, double Nx, double Ny) Start(double distance, double extra);

        /// <summary>Once round from the start point.</summary>
        public abstract void Round(CycleFrame frame, double distance, double extra);

        /// <summary>From the stud's wall at the start point to the blank's edge.</summary>
        public abstract double BlankAtStart { get; }
    }

    private sealed class RoundStud : StudShape
    {
        private readonly double _radius;

        public RoundStud(double radius, double blank) => (_radius, Extra) = (radius, Math.Max(0, blank - radius));

        public override double BlankAtStart => Extra;

        public override (double X, double Y, double Nx, double Ny) Start(double distance, double extra) => (_radius + distance + extra, 0, 1, 0);

        public override void Round(CycleFrame frame, double distance, double extra) => frame.Arc(true, _radius + distance + extra, 0, 0, 0);
    }

    /// <summary>A stud with straight sides. The corners' roundings grow with the distance.</summary>
    private sealed class PolygonStud : StudShape
    {
        private readonly List<(double X, double Y)> _corners;
        private readonly double _rounding;
        private readonly bool _sharpBlank; // a rectangular blank: its corners are sharp
        private readonly int _first;
        private readonly bool _fromSide;
        private readonly Func<double, double, double> _blankEdge;

        /// <param name="first">The path starts at this corner, or in the middle of the side before it.</param>
        /// <param name="blankEdge">How far the blank reaches in a direction.</param>
        public PolygonStud(List<(double X, double Y)> corners, double rounding, double extra, bool sharpBlank, int first, bool fromSide,
            Func<double, double, double> blankEdge)
        {
            (_corners, _rounding, Extra, _sharpBlank, _first, _fromSide, _blankEdge) = (corners, rounding, extra, sharpBlank, first, fromSide, blankEdge);
        }

        public override double Rounds(double step, double tool) =>
            Math.Max(Extra / step, _sharpBlank ? (Math.Sqrt(2) * Extra + (Math.Sqrt(2) - 1) * _rounding) / (1.9 * tool) : 0);

        private (double X, double Y) Normal(int side)
        {
            var (a, b) = (_corners[side], _corners[(side + 1) % _corners.Count]);
            double dx = b.X - a.X, dy = b.Y - a.Y, length = Math.Sqrt(dx * dx + dy * dy);
            return (dy / length, -dx / length);
        }

        /// <summary>Corner n's rounding: centre, radius of the tool's path, and the directions of the sides before and after.</summary>
        private (double X, double Y, double R, (double X, double Y) In, (double X, double Y) Out) Corner(int n, double distance, double extra)
        {
            int count = _corners.Count;
            n = (n % count + count) % count;
            var (before, after) = (Normal((n + count - 1) % count), Normal(n));
            double rounding = _sharpBlank ? (Extra > 1e-9 ? _rounding * Math.Max(0, 1 - extra / Extra) : _rounding) : _rounding + extra;
            double inwards = (rounding - extra) / (1 + before.X * after.X + before.Y * after.Y);
            var (x, y) = _corners[n];
            return (x - (before.X + after.X) * inwards, y - (before.Y + after.Y) * inwards, rounding + distance, before, after);
        }

        public override (double X, double Y, double Nx, double Ny) Start(double distance, double extra)
        {
            var c = Corner(_first, distance, extra);
            if (_fromSide)
            {
                var b = Corner(_first - 1, distance, extra);
                return ((b.X + c.X) / 2 + c.R * c.In.X, (b.Y + c.Y) / 2 + c.R * c.In.Y, c.In.X, c.In.Y);
            }
            double nx = c.In.X + c.Out.X, ny = c.In.Y + c.Out.Y, length = Math.Sqrt(nx * nx + ny * ny);
            (nx, ny) = (nx / length, ny / length);
            return (c.X + c.R * nx, c.Y + c.R * ny, nx, ny);
        }

        public override void Round(CycleFrame frame, double distance, double extra)
        {
            var (x, y, _, _) = Start(distance, extra);
            int count = _corners.Count;
            for (int i = _fromSide ? 0 : 1; i < count; i++)
                Turn(i);
            var last = Corner(_first, distance, extra);
            if (_fromSide)
            {
                frame.Line(x, y);
            }
            else
            {
                frame.Line(last.X + last.R * last.In.X, last.Y + last.R * last.In.Y);
                frame.Arc(true, x, y, last.X, last.Y);
            }

            void Turn(int i)
            {
                if (i == 1 && !_fromSide)
                {
                    var c0 = Corner(_first, distance, extra);
                    frame.Arc(true, c0.X + c0.R * c0.Out.X, c0.Y + c0.R * c0.Out.Y, c0.X, c0.Y);
                }
                var c = Corner(_first + i, distance, extra);
                frame.Line(c.X + c.R * c.In.X, c.Y + c.R * c.In.Y);
                frame.Arc(true, c.X + c.R * c.Out.X, c.Y + c.R * c.Out.Y, c.X, c.Y);
            }
        }

        public override double BlankAtStart
        {
            get
            {
                var (x, y, nx, ny) = Start(0, 0);
                return Math.Max(0, _blankEdge(nx, ny) - (x * nx + y * ny));
            }
        }
    }

    /// <summary>The shape a stud cycle asks for in its own axes; null after an error.</summary>
    private static StudShape? Stud(int cycle, bool mirrored, int line, State s)
    {
        if (cycle == 257)
        {
            double radius = Math.Abs(CycleLength(s, 223)) / 2, blank = Math.Abs(CycleLength(s, 222)) / 2;
            if (radius < 1e-6)
            {
                s.Error(line, "G257 needs Q223, the finished diameter; nothing is milled.");
                return null;
            }
            if (blank < radius - 1e-9)
                s.Warning(line, "G257: the blank Q222 is smaller than the finished stud Q223; one round is milled.");
            return new RoundStud(radius, blank);
        }
        if (cycle == 256)
        {
            double x = Math.Abs(CycleLength(s, 218)) / 2, y = Math.Abs(CycleLength(s, 219)) / 2;
            double blankX = Math.Abs(CycleLength(s, 424)) / 2, blankY = Math.Abs(CycleLength(s, 425)) / 2;
            if (x < 1e-6 || y < 1e-6)
            {
                s.Error(line, "G256 needs the finished sides Q218 and Q219; nothing is milled.");
                return null;
            }
            if (blankX < x - 1e-9 || blankY < y - 1e-9)
                s.Warning(line, "G256: the blank Q424 / Q425 is smaller than the finished stud Q218 / Q219.");
            (blankX, blankY) = (Math.Max(blankX, x), Math.Max(blankY, y));
            // Q437: 0 = right of the stud, 1–4 = its corners from the lower left one on; seen in the mirror for up-cut.
            int approach = s.HhCycleGiven.Contains(437) ? (int)Math.Round(CycleValue(s, 437, 0)) : 0;
            int corner = approach is >= 1 and <= 4 ? mirrored ? 4 - approach : approach - 1 : 2;
            return new PolygonStud([(-x, -y), (x, -y), (x, y), (-x, y)], Math.Clamp(CycleLength(s, 220), 0, Math.Min(x, y)),
                Math.Max(blankX - x, blankY - y), sharpBlank: true, corner, fromSide: approach is not (>= 1 and <= 4),
                (nx, ny) => Math.Abs(nx) * blankX + Math.Abs(ny) * blankY);
        }

        double sides = Math.Round(CycleValue(s, 572, 0)), reference = Math.Abs(CycleLength(s, 571)) / 2, round = Math.Abs(CycleLength(s, 222)) / 2;
        if (sides is < 3 or > 100 || reference < 1e-6)
        {
            s.Error(line, "G258 needs Q571 (the diameter of the reference circle) and Q572 (3 corners or more); nothing is milled.");
            return null;
        }
        double half = Math.PI / sides;
        bool acrossCorners = (int)Math.Round(CycleValue(s, 573, 0)) == 1;
        double outer = acrossCorners ? reference : reference / Math.Cos(half), inner = outer * Math.Cos(half);
        double corners = CycleLength(s, 220); // > 0 rounding, < 0 chamfer
        var points = new List<(double X, double Y)>();
        double cut = corners < 0 ? Math.Min(-corners / (2 * Math.Cos(half)) / outer, Math.Sin(half) * 0.999) : 0; // chamfer: along the side, on a circle of 1
        for (int i = 0; i < (int)sides; i++)
        {
            double a = 2 * half * i;
            var (x, y) = (outer * Math.Cos(a), outer * Math.Sin(a));
            if (cut <= 0)
            {
                points.Add((x, y));
                continue;
            }
            foreach (int way in new[] { -1, 1 })
            {
                double b = a + way * 2 * half;
                double ex = outer * Math.Cos(b) - x, ey = outer * Math.Sin(b) - y, side = Math.Sqrt(ex * ex + ey * ey);
                points.Add((x + ex / side * cut * outer, y + ey / side * cut * outer));
            }
        }
        if (round < outer - 1e-6 && round > 1e-9)
            s.InfoOnce("hh-258-blank", line, "G258: the blank Q222 is smaller than the polygon across its corners.");
        return new PolygonStud(points, Math.Clamp(corners, 0, inner), Math.Max(0, round - inner), sharpBlank: false, cut > 0 ? 1 : 0, fromSide: cut > 0,
            (_, _) => Math.Max(round, outer));
    }

    /// <summary>
    /// G256 / G257 / G258: at each depth from the blank's edge inwards, on and off the stud on half circles.
    /// Without Q215 (software up to 34059x-04) the allowance Q368 stays on; with it the stud is finished too.
    /// </summary>
    private void MillStud(int cycle, double surface, double depth, double clearance, double tool, int line, State s)
    {
        string name = $"G{cycle}";
        bool up = CycleValue(s, 351, 1) < 0; // climb milling goes clockwise round the outside with M3
        var shape = Stud(cycle, mirrored: !up, line, s);
        if (shape is null)
            return;
        double angle = CycleValue(s, cycle == 257 ? 376 : 224, 0) * Math.PI / 180;
        double centreX = s.Position.X, centreY = s.Position.Y;
        if (cycle == 256)
        {
            var (ox, oy) = CornerOffset((int)Math.Round(CycleValue(s, 367, 0)), Math.Abs(CycleLength(s, 218)) / 2, Math.Abs(CycleLength(s, 219)) / 2);
            centreX += ox * Math.Cos(angle) - oy * Math.Sin(angle);
            centreY += ox * Math.Sin(angle) + oy * Math.Cos(angle);
        }
        var frame = new CycleFrame(s, line, centreX, centreY, angle, mirrored: !up);

        bool finishes = s.HhCycleGiven.Contains(215);
        int operation = finishes ? (int)Math.Round(CycleValue(s, 215, 0)) : 1;
        double side = Math.Max(0, CycleLength(s, 368)), floor = finishes && s.HhCycleGiven.Contains(369) ? Math.Max(0, CycleLength(s, 369)) : 0;
        double finishInfeed = s.HhCycleGiven.Contains(338) ? Math.Abs(CycleLength(s, 338)) : 0;
        double infeed = CycleLength(s, 202), overlap = CycleValue(s, 370, 1);
        double step = (overlap > 0 ? overlap : 1) * tool;
        bool roughing = operation is 0 or 1, finishing = operation is 0 or 2;
        if (roughing && infeed <= 0)
        {
            s.Error(line, $"{name}: Q202 (plunging depth) must be greater than 0; nothing is milled.");
            return;
        }
        if (operation == 2 && side <= 0 && floor <= 0)
        {
            s.Warning(line, $"{name}: Q215=2 (finishing only) without the allowances Q368 / Q369: the control has nothing to finish.");
            return;
        }
        double rounds = Math.Max(1, Math.Ceiling(shape.Rounds(step, tool) - 1e-9));
        double passes = (roughing ? Math.Ceiling(-depth / infeed) : 0) + (finishInfeed > 0 ? Math.Ceiling(-depth / finishInfeed) : 1);
        if (rounds * passes * 20 > MaxCycleMoves)
        {
            s.Error(line, $"{name}: Q202, Q338, Q370 or the size of the blank gives too many passes; nothing is milled.");
            return;
        }
        s.InfoOnce("hh-stud", line, $"G256 / G257 / G258: at each depth the stud is milled round from the blank's edge inwards, from a start point 2 mm beside the blank; "
            + $"the way between the rounds is an assumption. {(finishes ? "" : (LocalText)"The allowance Q368 stays on the stud.")}");

        double millFeed = CycleLength(s, 207), plungeFeed = CycleLength(s, 206);
        double finishFeed = s.HhCycleGiven.Contains(385) ? CycleLength(s, 385) : 0;
        if (millFeed <= 0)
            millFeed = s.Feed;
        if (plungeFeed <= 0)
            plungeFeed = millFeed;
        if (finishFeed <= 0)
            finishFeed = millFeed;
        s.Feed = millFeed;
        RequireFeed(line, s);

        double outside = tool + shape.BlankAtStart + 2; // the start point beside the blank
        var start = shape.Start(outside, 0);
        frame.Rapid(start.X, start.Y, surface + clearance);
        void Down(double z)
        {
            double feed = s.Feed;
            s.Feed = plungeFeed;
            AddLinear(plungeFeed >= HeidenhainIsoReader.MaxFeed ? MoveKind.Rapid : MoveKind.Linear, s.Position with { Z = z }, line, s);
            s.Feed = feed;
        }
        // On with a half circle, the rounds from the outside in, off with a half circle.
        void Mill(double distance, int count)
        {
            for (int i = 1; i <= count; i++)
            {
                double extra = shape.Extra * (count - i) / count;
                var at = shape.Start(distance, extra);
                if (i == 1)
                    frame.Arc(false, at.X, at.Y, (at.X + start.X) / 2, (at.Y + start.Y) / 2);
                else
                    frame.Line(at.X, at.Y);
                shape.Round(frame, distance, extra);
            }
            var end = shape.Start(distance, 0);
            frame.Arc(false, start.X, start.Y, (end.X + start.X) / 2, (end.Y + start.Y) / 2);
        }

        double bottom = surface + depth;
        if (roughing)
        {
            double roughBottom = Math.Min(surface, bottom + floor);
            for (double z = surface; z > roughBottom + 1e-9;)
            {
                z = Math.Max(roughBottom, z - infeed);
                Down(z);
                Mill(tool + side, (int)rounds);
            }
        }
        if (!finishing)
            return;
        s.Feed = finishFeed;
        if (side > 0)
        {
            if (roughing)
                AddLinear(MoveKind.Rapid, s.Position with { Z = surface + clearance }, line, s);
            for (double z = surface; z > bottom + 1e-9;)
            {
                z = finishInfeed > 0 ? Math.Max(bottom, z - finishInfeed) : bottom;
                Down(z);
                Mill(tool, 1);
            }
        }
        if (floor > 0)
        {
            Down(bottom);
            Mill(tool, (int)rounds);
        }
    }
}
