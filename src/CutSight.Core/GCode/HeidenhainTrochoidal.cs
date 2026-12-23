using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// Heidenhain cycle 275 (G275): a slot along the contour of cycle 14, which is its centre line, roughed out in circles
/// that move on by Q436 each turn, then its floor and walls finished. Written after the TNC 640 Cycle Programming
/// manual (3/2014, section 7.10).
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>The trochoidal slot, mm; the centre line is in the coordinates of the drawing.</summary>
    private sealed record Trochoid
    {
        public required List<PlaneCurve> Line { get; init; }
        public required double Length { get; init; }

        /// <summary>Radius of the circles the tool's centre goes in; 0 when the slot is as wide as the tool.</summary>
        public required double Radius { get; init; }

        /// <summary>From one circle to the next.</summary>
        public required double Pitch { get; init; }
        public required bool Climb { get; init; }
        public required double PlungeFeed { get; init; }

        /// <summary>Down to and fro along the slot; otherwise straight down.</summary>
        public required bool Ramps { get; init; }

        /// <summary>Clearance above what has been cut already.</summary>
        public required double Clearance { get; init; }
    }

    private void TrochoidalSlot(ContourCycle cycle, State s)
    {
        int line = cycle.Line;
        void Refuse(LocalText why) => s.Error(line, $"G275: {why}; nothing is machined.");
        double depth = CycleLength(s, 201), surface = CycleLength(s, 203), infeed = CycleLength(s, 202);
        if (Math.Abs(depth) < 1e-12)
        {
            s.WarnOnce($"hh-zero-{line}", line, "G275: Q201 (depth) is 0: the control does not run the cycle.");
            return;
        }
        if (depth > 0)
        {
            Refuse("Q201 (depth) is positive: the control stops (or works upwards from below the surface)");
            return;
        }
        double tool = s.ApproachRadius(line);
        if (tool <= 0)
        {
            Refuse("needs the tool radius");
            return;
        }
        double scale = CornerScale(s); // cycle 11 makes the slot wider, not the tool
        double wall = Math.Abs(CycleLength(s, 219)) / 2 * scale - tool; // from the centre line to the tool's centre at the wall
        double side = Math.Max(0, CycleLength(s, 368)) * scale, floor = Math.Min(-depth, Math.Max(0, CycleLength(s, 369)));
        double pitch = Math.Abs(CycleLength(s, 436)) * scale;
        int operation = (int)Math.Round(CycleValue(s, 215, 0));
        bool roughing = operation is 0 or 1, finishing = operation is 0 or 2;
        if (Math.Abs(wall) < 1e-6)
            (wall, side) = (0, 0); // as wide as the tool: one cut along the middle
        if (wall - side < -1e-6)
        {
            Refuse(wall >= 0
                ? (LocalText)$"the tool (radius {tool:0.###} mm with the allowance Q368) does not fit in the slot Q219"
                : $"the tool (radius {tool:0.###} mm) does not fit in the slot Q219");
            return;
        }
        double radius = wall - side < 1e-6 ? 0 : wall - side;
        if (roughing && infeed <= 0)
        {
            Refuse("Q202 (plunging depth) must be greater than 0");
            return;
        }
        if (radius > 0 && pitch < 1e-6)
        {
            Refuse("Q436 (infeed per revolution) must not be 0");
            return;
        }
        if (operation == 2 && side <= 0 && floor <= 0)
        {
            s.Warning(line, "G275: Q215=2 (finishing only) without the allowances Q368 / Q369: the control has nothing to finish.");
            return;
        }
        if (roughing && radius > tool + 1e-6)
            s.Warning(line, "G275: the slot is wider than twice the tool's diameter (without the allowance Q368); the control limits the roughing width to that.");

        double feed = CycleLength(s, 207), plungeFeed = CycleLength(s, 206), finishFeed = CycleLength(s, 385);
        if (feed <= 0)
            feed = s.MinuteFeed(line);
        if (feed <= 0)
            RequireFeed(line, s);
        if (plungeFeed <= 0)
            plungeFeed = feed;
        if (finishFeed <= 0)
            finishFeed = feed;

        var centreLine = cycle.Contours[0].Curves;
        if (cycle.Contours[0].Side != CutterCompensation.Off)
            s.Warning(line, "G275: the contour is the slot's centre line; its radius compensation RL / RR (G41 / G42) is left out.");
        double length = centreLine.Sum(e => e.Length), clearance = Math.Abs(CycleLength(s, 200));
        int strategy = (int)Math.Round(CycleValue(s, 366, 0));
        var slot = new Trochoid
        {
            Line = centreLine,
            Length = length,
            Radius = radius,
            Pitch = pitch,
            Climb = CycleValue(s, 351, 1) >= 0,
            PlungeFeed = plungeFeed,
            Ramps = strategy == 2 && !cycle.HasApproach && length > 0.05,
            Clearance = clearance,
        };
        double bottom = surface + depth, turns = radius > 0 ? Math.Ceiling(length / pitch) + 1 : centreLine.Count;
        double finishInfeed = CycleLength(s, 338) > 0 ? CycleLength(s, 338) : -depth;
        if (turns * 3 * ((roughing ? Math.Ceiling(-depth / infeed) : 0) + 1) + (centreLine.Count * 2 + 10.0) * Math.Ceiling(-depth / finishInfeed) > MaxCycleMoves)
        {
            Refuse("Q436, Q202 or Q338 gives too many moves");
            return;
        }

        var path = new ContourPath(s, line);
        path.RapidTo(Math.Max(path.Height, surface + clearance));
        double above = surface;
        if (roughing)
        {
            if (slot.Ramps)
                s.InfoOnce("hh-275-plunge", line, "Q366=2: the tool goes down to and fro along the slot. The angle (ANGLE in the control's tool table) is not in the program; 3° is drawn.");
            while (above > bottom + floor + 1e-9)
            {
                double z = Math.Max(bottom + floor, above - infeed);
                Pass(slot, above, z, feed, surface, path);
                above = z;
            }
        }
        if (finishing && floor > 0)
            Pass(slot, bottom + floor, bottom, finishFeed, surface, path);
        if (finishing && side > 0)
        {
            path.RapidTo(surface + clearance);
            FinishSlot(slot, wall, surface, bottom, finishInfeed, finishFeed, path, line, s);
        }
        path.RapidTo(surface + Math.Max(clearance, Math.Abs(CycleLength(s, 204))));
        path.Finish();
    }

    /// <summary>Once along the slot at one depth, from the start of its centre line.</summary>
    private static void Pass(Trochoid slot, double above, double z, double feed, double surface, ContourPath path)
    {
        path.RapidTo(Math.Max(path.Height, surface + slot.Clearance));
        path.Rapid(slot.Line[0].Start);
        path.RapidTo(above + slot.Clearance);
        path.LineTo(above, slot.PlungeFeed);
        if (slot.Ramps)
        {
            // Out and back until it is deep enough, on no more than the tool needs.
            double stroke = Math.Min(slot.Length, Math.Max(4 * slot.Radius, 5));
            int pairs = (int)Math.Clamp(Math.Ceiling((above - z) / (2 * stroke * Math.Tan(AssumedPlungeAngle)) - 1e-9), 1, 500);
            var there = Beginning(slot.Line, stroke);
            var back = Backwards(there);
            double gone = 0;
            for (int i = 0; i < pairs; i++)
            {
                foreach (var curve in there.Concat(back))
                {
                    gone += curve.Length;
                    path.Follow(curve, slot.PlungeFeed, above + (z - above) * Math.Min(1, gone / (2 * stroke * pairs)));
                }
            }
        }
        path.LineTo(z, slot.PlungeFeed);
        if (slot.Radius <= 0)
        {
            foreach (var curve in slot.Line)
                path.Follow(curve, feed);
            return;
        }
        // Climb milling with M3 goes counter-clockwise. Each circle begins at the side where the tool goes forwards,
        // so that the way to the next one follows the wall.
        double toSide = slot.Climb ? -slot.Radius : slot.Radius;
        int circles = (int)Math.Ceiling(slot.Length / slot.Pitch - 1e-9), at = 0;
        double before = 0;
        for (int i = 0; i <= circles; i++)
        {
            double along = slot.Length * i / Math.Max(1, circles);
            while (at < slot.Line.Count - 1 && before + slot.Line[at].Length < along - 1e-9)
                before += slot.Line[at++].Length;
            double t = Math.Clamp((along - before) / slot.Line[at].Length, 0, 1);
            Point2 centre = slot.Line[at].At(t), across = slot.Line[at].Direction(t).Left() * toSide;
            path.Line(centre + across, feed);
            path.Follow(PlaneCurve.Arc(centre + across, centre - across, centre, slot.Climb), feed);
            path.Follow(PlaneCurve.Arc(centre - across, centre + across, centre, slot.Climb), feed);
        }
        path.Line(path.At + (slot.Line[^1].End - path.At) * 0.5, feed); // off the wall before it goes up
    }

    /// <summary>The first part of a path, of a length.</summary>
    private static List<PlaneCurve> Beginning(List<PlaneCurve> path, double length)
    {
        var result = new List<PlaneCurve>();
        foreach (var curve in path)
        {
            if (curve.Length >= length - 1e-9)
            {
                result.Add(length < curve.Length - 1e-9 ? curve.Part(0, length / curve.Length) : curve);
                break;
            }
            result.Add(curve);
            length -= curve.Length;
        }
        return result;
    }

    /// <summary>The walls of the slot, all round from the start of the centre line, onto them and off them on an arc.</summary>
    private void FinishSlot(Trochoid slot, double wall, double surface, double bottom, double infeed, double feed, ContourPath path, int line, State s)
    {
        Point2 start = slot.Line[0].Start, end = slot.Line[^1].End;
        var left = ContourArea.PathsBeside(slot.Line, wall, _options.CancellationToken);
        var right = ContourArea.PathsBeside(Backwards(slot.Line), wall, _options.CancellationToken);
        Point2 atStart = slot.Line[0].Direction(0).Left() * wall, atEnd = slot.Line[^1].Direction(1).Left() * wall;
        // Counter-clockwise round the slot: the right wall forwards, the left one back.
        var walls = new List<List<PlaneCurve>>();
        static bool Runs(List<List<PlaneCurve>> pieces, Point2 from, Point2 to) =>
            pieces.Count == 1 && Point2.Distance(pieces[0][0].Start, from) < 0.01 && Point2.Distance(pieces[0][^1].End, to) < 0.01;
        bool isWhole = Runs(left, start + atStart, end + atEnd) && Runs(right, end - atEnd, start - atStart);
        if (isWhole && Point2.Distance(start, end) < 0.01)
        {
            walls.Add(Backwards(right[0]));
            walls.Add(Backwards(left[0]));
        }
        else if (isWhole)
        {
            walls.Add([.. Backwards(right[0]), PlaneCurve.Arc(right[0][0].Start, left[0][^1].End, end, true),
                .. Backwards(left[0]), PlaneCurve.Arc(left[0][0].Start, right[0][^1].End, start, true)]);
        }
        else
        {
            s.Warning(line, "G275: the centre line is curved more tightly than the slot is wide somewhere; the walls are finished only where the tool has room.");
            walls.AddRange(right.Concat(left).Select(Backwards));
        }
        foreach (var ring in walls)
        {
            var way = slot.Climb ? ring : Backwards(ring);
            Point2 on = way[0].Start, off = way[^1].End;
            var centre = (start + on) * 0.5;
            double above = surface;
            while (above > bottom + 1e-9)
            {
                double z = Math.Max(bottom, above - infeed);
                path.RapidTo(surface + slot.Clearance);
                path.Rapid(isWhole ? start : on);
                path.RapidTo(above + slot.Clearance);
                path.LineTo(z, slot.PlungeFeed);
                if (isWhole)
                    path.Follow(PlaneCurve.Arc(start, on, centre, slot.Climb), feed);
                foreach (var curve in way)
                    path.Follow(curve, feed);
                if (isWhole)
                    path.Follow(PlaneCurve.Arc(off, start, centre, slot.Climb), feed);
                above = z;
            }
            path.RapidTo(surface + slot.Clearance);
        }
    }
}
