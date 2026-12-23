using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// Heidenhain thread milling: G262, G263 (with countersinking), G264 (with drilling), G265 (helical, from the full)
/// and G267 (outside). Written after the TNC 640 Cycle Programming manual (3/2014, sections 4.6–4.10).
/// </summary>
public sealed partial class Interpreter
{
    private void MillThread(int cycle, double surface, double depth, double clearance, double tool, int line, State s)
    {
        string name = $"G{cycle}";
        bool outside = cycle == 267;
        double nominal = Math.Abs(CycleLength(s, 335)) / 2, pitch = Math.Abs(CycleLength(s, 239));
        double path = outside ? nominal + tool : nominal - tool; // the tool centre's radius on the thread
        if (nominal < 1e-6 || pitch < 1e-6)
        {
            s.Error(line, $"{name} needs Q335 (nominal diameter) and Q239 (pitch); nothing is milled.");
            return;
        }
        if (path < 1e-3)
        {
            s.Error(line, $"{name}: the tool (radius {tool:0.###} mm) is not smaller than the thread (Q335); nothing is milled.");
            return;
        }
        // Q355: 0 = one turn, 1 = one helix over the whole length, n = single turns n pitches apart.
        double perStep = cycle is 262 or 267 ? Math.Round(Math.Abs(CycleValue(s, 355, 0))) : cycle == 265 ? 1 : 0;
        double turns = perStep == 1 ? Math.Ceiling(-depth / pitch - 1e-9) : 1;
        double helices = perStep > 1 ? Math.Ceiling(-depth / (perStep * pitch) - 1e-9) : 1;
        if (turns * helices > MaxCycleMoves / 4)
        {
            s.Error(line, $"{name}: Q239 (pitch) gives too many turns; nothing is milled.");
            return;
        }

        double millFeed = CycleLength(s, 207), moveFeed = CycleLength(s, 253), sinkFeed = CycleLength(s, 254);
        double approachFeed = s.HhCycleGiven.Contains(512) ? CycleLength(s, 512) : 0;
        if (millFeed <= 0)
            millFeed = s.Feed;
        if (moveFeed <= 0)
            moveFeed = millFeed;
        if (sinkFeed <= 0)
            sinkFeed = millFeed;
        if (approachFeed <= 0)
            approachFeed = millFeed;
        s.Feed = millFeed;
        RequireFeed(line, s);
        s.InfoOnce("hh-thread", line, "Thread milling: the wall is drawn at the nominal diameter Q335 (the profile between the turns is not shown). "
            + "The half circles onto and off the thread rise or fall by a third of the pitch; the control takes at most half.");

        // A right-hand thread rises counter-clockwise. G265 always goes down; the others turn as Q351 says.
        bool rightHand = CycleValue(s, 239, 1) > 0, climb = CycleValue(s, 351, 1) >= 0;
        bool counterClockwise = cycle == 265 ? !rightHand : climb != outside;
        bool rises = counterClockwise == rightHand;
        var frame = new CycleFrame(s, line, s.Position.X, s.Position.Y, 0, mirrored: !counterClockwise);
        double bottom = surface + depth, above = surface + clearance;

        void Feed(double feed, double x, double z)
        {
            s.Feed = feed;
            AddLinear(feed >= HeidenhainIsoReader.MaxFeed ? MoveKind.Rapid : MoveKind.Linear, frame.At(x, 0, z), line, s);
        }
        // The tool goes onto the thread on a half circle this wide, from the hole's middle or from beside it.
        double lead = outside ? 2 * pitch : Math.Min(path, 2 * pitch);
        double from = outside ? path + lead : path - lead;

        if (cycle == 264)
        {
            double hole = CycleLength(s, 356), peck = CycleLength(s, 202);
            if (hole >= 0)
            {
                s.Error(line, "G264: Q356 (total hole depth) must be negative; nothing is milled.");
                return;
            }
            if (hole > depth - pitch / 3 + 1e-6)
                s.Warning(line, "G264: the thread depth Q201 must be at least a third of the pitch less than the hole depth Q356.");
            HeidenhainHole(peck > 0 && peck < -hole - 1e-9 ? 830 : 810, surface, hole, peck, CycleLength(s, 206), line, s);
            AddLinear(MoveKind.Rapid, s.Position with { Z = above }, line, s);
        }
        else if (cycle == 263 && CycleLength(s, 356) is double sink && sink != 0)
        {
            if (sink > 0)
            {
                s.Error(line, "G263: Q356 (countersinking depth) is positive; nothing is milled.");
                return;
            }
            if (sink > depth - pitch / 3 + 1e-6)
                s.Warning(line, "G263: the thread depth Q201 must be at least a third of the pitch less than the countersinking depth Q356.");
            Feed(moveFeed, 0, Math.Min(above, surface + sink + clearance));
            Feed(sinkFeed, 0, surface + sink);
            s.InfoOnce("hh-263", line, "G263: the countersinking with the tool's shoulder is drawn as a plunge to Q356; the shoulder's shape is not in the program.");
        }

        // Countersinking at the front: the tool Q359 off the middle, once round at the depth Q358.
        double front = cycle == 262 ? 0 : CycleLength(s, 358), offset = Math.Abs(CycleLength(s, 359));
        if (outside && front < 0 && offset < 1e-6)
        {
            s.Warning(line, "G267: Q358 (depth at front) without Q359 (the tool's distance from the stud's middle); the countersinking is left out.");
            front = 0;
        }
        bool sinksAfter = cycle == 265 && (int)Math.Round(CycleValue(s, 360, 0)) == 1;
        void SinkFront()
        {
            double start = outside ? from : 0;
            Feed(moveFeed, start, s.Position.Z);
            Feed(sinksAfter ? moveFeed : sinkFeed, start, surface + front);
            s.Feed = sinkFeed;
            if (Math.Abs(offset - start) < 1e-6)
                return;
            bool way = offset > start; // out from the middle turns as the circle does, in from beside the stud the other way
            frame.Arc(way, offset, 0, (start + offset) / 2, 0);
            if (offset > 1e-6)
                frame.Arc(true, offset, 0, 0, 0);
            frame.Arc(way, start, 0, (start + offset) / 2, 0);
        }
        if (outside)
            frame.Rapid(from, 0, s.Position.Z);
        if (front < 0 && !sinksAfter)
            SinkFront();
        else if (front > 0)
            s.Warning(line, $"{name}: Q358 (depth at front) is positive; the countersinking is left out.");

        double rise = rises ? pitch : -pitch, run = rise / 3;
        for (int i = 0; i < (int)helices; i++)
        {
            // From the bottom up, or from the top down.
            double low = bottom + (rises ? i : (int)helices - 1 - i) * perStep * pitch;
            double z = rises ? low : low + turns * pitch;
            Feed(moveFeed, from, s.Position.Z);
            Feed(moveFeed, from, z - run);
            s.Feed = approachFeed;
            frame.Arc(!outside, path, 0, (from + path) / 2, 0, z);
            s.Feed = millFeed;
            for (int n = 1; n <= (int)turns; n++)
                frame.Arc(true, path, 0, 0, 0, z + n * rise);
            frame.Arc(!outside, from, 0, (from + path) / 2, 0, s.Position.Z + run);
        }
        if (!outside)
            Feed(moveFeed, 0, s.Position.Z);
        if (front < 0 && sinksAfter)
        {
            Feed(moveFeed, 0, Math.Max(s.Position.Z, above));
            SinkFront();
        }
    }
}
