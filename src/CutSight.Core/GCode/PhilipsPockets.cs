using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// The milling cycles of MAHO / Philips 432 (manual 8.2): G87 rectangular pocket, G88 groove, G89 circular
/// pocket, run by G79 or G77 and turned by B1=.
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>I left out: a machine constant, not known here (% of the tool diameter).</summary>
    private const double PhilipsStepPercent = 75;

    private void MillPhilipsPocket(PhilipsCycle c, Vec3 at, double angle, int line, State s)
    {
        var pocket = c.Pocket!;
        string name = FormatG(c.Code);
        double surface = s.PhilipsSurface ?? s.Position.Z;
        double depth = Math.Abs(c.Depth);
        double scale = CornerScale(s); // G73 makes the pocket bigger, not the tool
        double tool = scale > 1e-9 ? s.ApproachRadius(line) / scale : 0;
        if (depth < 1e-9)
        {
            s.Error(line, $"{name}: no depth (Z); nothing is milled.");
            return;
        }
        if (tool <= 0)
        {
            s.Error(line, $"{name} needs the tool radius; nothing is milled.");
            return;
        }
        double infeed = c.FirstPeck is > 1e-9 and double k ? k : depth;
        double percent = Math.Abs(pocket.Step ?? 0) is > 0 and <= 100 and double part ? part : PhilipsStepPercent;
        double step = percent / 100 * 2 * tool;

        // The tool centre's area (half sizes), and whether the tool fits.
        double halfX = 0, halfY = 0;
        bool alongX = Math.Abs(pocket.X) >= Math.Abs(pocket.Y);
        switch (c.Code)
        {
            case 870:
                (halfX, halfY) = (Math.Abs(pocket.X) / 2 - tool, Math.Abs(pocket.Y) / 2 - tool);
                break;
            case 880:
                halfX = halfY = Math.Min(Math.Abs(pocket.X), Math.Abs(pocket.Y)) / 2 - tool; // the groove's width
                break;
            default:
                halfX = halfY = (pocket.Radius ?? 0) - tool;
                break;
        }
        if (Math.Min(halfX, halfY) < -1e-6)
        {
            s.Error(line, $"{name}: the tool (radius {tool:0.###} mm) does not fit in the {(c.Code == 880 ? (LocalText)"groove" : "pocket")}; nothing is milled.");
            return;
        }
        (halfX, halfY) = (Math.Max(0, halfX), Math.Max(0, halfY));
        if ((Math.Min(halfX, halfY) / step + 2) * Math.Ceiling(depth / infeed) * 8 > MaxCycleMoves)
        {
            s.Error(line, $"{name}: K or I gives too many passes; nothing is milled.");
            return;
        }
        s.InfoOnce("ph-pocket", line, $"G87 / G88 / G89: the pocket or groove is cleared layer by layer (K), from the middle out by I % of the tool diameter"
            + $"{(pocket.Step is null ? (LocalText)$" (left out: {PhilipsStepPercent:0} %, the machine's constant is not known)" : "")}, "
            + $"without a finishing cut, as the control does.");
        if (c.Code == 880 && halfY > 2 * tool + 1e-6)
            s.Warning(line, $"G88: the groove is wider than three tool diameters. The control goes through its middle and then round its sides, so a ridge is left between them (8.2.2).");
        RequireFeed(line, s);
        double feed = s.Feed, bottom = surface - depth, clear = surface + c.Clearance;
        double turn = angle * Math.PI / 180, cos = Math.Cos(turn), sin = Math.Sin(turn);
        double hand = pocket.Clockwise ? -1 : 1; // J-1: the same path seen in a mirror
        var turning = pocket.Clockwise ? MoveKind.ArcClockwise : MoveKind.ArcCounterClockwise;
        // The path is written for a pocket along X, milled counter-clockwise.
        bool turnedQuarter = c.Code == 880 && !alongX;
        double length = c.Code != 880 ? 0 : (alongX ? pocket.X : pocket.Y);

        Vec3 Map(double x, double y)
        {
            if (c.Code == 880)
            {
                y *= hand;
                if (length < 0)
                    (x, y) = (-x, -y);
                if (turnedQuarter)
                    (x, y) = (-y, x);
            }
            else
            {
                x *= hand;
            }
            return new Vec3(at.X + x * cos - y * sin, at.Y + x * sin + y * cos, s.Position.Z);
        }
        void Line(double x, double y) => AddLinear(MoveKind.Linear, Map(x, y), line, s);
        void Arc(double x, double y, double cx, double cy)
        {
            var end = Map(x, y);
            s.Add(turning, s.Position, end, Map(cx, cy), line);
            s.Position = end;
        }
        void Plunge(double z)
        {
            s.Feed = feed / 2;
            AddLinear(MoveKind.Linear, s.Position with { Z = z }, line, s);
            s.Feed = feed;
        }

        if (s.Position.Z < clear - 1e-9)
            AddLinear(MoveKind.Rapid, s.Position with { Z = clear }, line, s);
        AddLinear(MoveKind.Rapid, new Vec3(at.X, at.Y, s.Position.Z), line, s);
        AddLinear(MoveKind.Rapid, s.Position with { Z = clear }, line, s);
        if (c.Code == 880)
        {
            // To and fro through the middle, deeper each time; then once round the sides.
            double far = Math.Abs(length) - 2 * (halfY + tool);
            bool atEnd = false;
            for (double z = surface; z > bottom + 1e-9;)
            {
                z = Math.Max(bottom, z - infeed);
                Plunge(z);
                if (far > 1e-9)
                {
                    atEnd = !atEnd;
                    Line(atEnd ? far : 0, 0);
                }
            }
            if (halfY > 1e-6)
            {
                if (atEnd)
                    Line(0, 0);
                Line(0, halfY);
                Arc(0, -halfY, 0, 0);
                Line(far, -halfY);
                Arc(far, halfY, far, 0);
                Line(0, halfY);
                Line(0, 0);
            }
        }
        else
        {
            for (double z = surface; z > bottom + 1e-9;)
            {
                if (z < surface - 1e-9)
                {
                    s.Feed = 3 * feed;
                    Line(0, 0);
                    s.Feed = feed;
                }
                z = Math.Max(bottom, z - infeed);
                Plunge(z);
                if (c.Code == 890)
                    Rounds();
                else
                    Rectangles();
            }
        }
        AddLinear(MoveKind.Rapid, s.Position with { Z = clear }, line, s);
        s.Feed = feed;

        void Rounds()
        {
            for (double r = Math.Min(step, halfX); halfX > 1e-6; r = Math.Min(halfX, r + step))
            {
                Line(r, 0);
                s.Add(turning, s.Position, s.Position, Map(0, 0), line);
                if (r >= halfX - 1e-9)
                    return;
            }
        }

        // From the lower right corner round, each one a step further out; the last one is the contour.
        void Rectangles()
        {
            double least = Math.Min(halfX, halfY);
            int rings = least > tool ? (int)Math.Ceiling((least - tool) / step - 1e-9) + 1 : 1;
            double inner = least - (rings - 1) * step, apart = step;
            if (rings > 1 && inner < 0.1 * tool)
            {
                inner = Math.Min(tool, least / rings);
                apart = (least - inner) / (rings - 1);
            }
            double r = Math.Clamp((pocket.Radius ?? 0) - tool, 0, least);
            // A ring has the corners of the contour, less what it is further in: a square one could go over a large radius.
            for (int k = rings - 1; k > 0; k--)
                Ring(halfX - k * apart, halfY - k * apart, Math.Max(0, r - k * apart));
            if (least < 1e-9)
            {
                // As wide as the tool: to and fro.
                Line(halfX, -halfY);
                Line(-halfX, halfY);
                Line(halfX, -halfY);
                return;
            }
            Ring(halfX, halfY, r);
            Line(halfX - r, -halfY + r); // off the wall, to the centre of the corner

            void Ring(double x, double y, double radius)
            {
                double r = radius > 1e-9 ? radius : 0;
                Line(x, -y + r);
                Line(x, y - r);
                Round(x - r, y, x - r, y - r);
                Line(-x + r, y);
                Round(-x, y - r, -x + r, y - r);
                Line(-x, -y + r);
                Round(-x + r, -y, -x + r, -y + r);
                Line(x - r, -y);
                Round(x, -y + r, x - r, -y + r);

                void Round(double toX, double toY, double cx, double cy)
                {
                    if (r > 0)
                        Arc(toX, toY, cx, cy);
                }
            }
        }
    }
}
