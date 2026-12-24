using System.Globalization;
using CutSight.Core.Geometry;

namespace CutSight.Core.Tests;

/// <summary>A point or a direction in the plane.</summary>
internal readonly record struct P2(double X, double Y)
{
    public static P2 operator +(P2 a, P2 b) => new(a.X + b.X, a.Y + b.Y);
    public static P2 operator -(P2 a, P2 b) => new(a.X - b.X, a.Y - b.Y);
    public static P2 operator *(P2 a, double s) => new(a.X * s, a.Y * s);
    public double Length => Math.Sqrt(X * X + Y * Y);
    public P2 Normalized => this * (1 / Length);
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"({X:0.####}, {Y:0.####})");
}

/// <summary>What the tool does in a random part, as it is meant and not in the words of any control. Lengths in mm.</summary>
internal abstract record Step
{
    public sealed record RapidZ(double Z) : Step;
    public sealed record RapidXY(P2 To) : Step;
    public sealed record Line(P2 To, double? Z, double Feed) : Step;

    /// <summary>A line written with its two steps instead of its end.</summary>
    public sealed record Increment(P2 By, P2 To, double Feed) : Step;

    /// <summary>An arc about <paramref name="Center"/>, a helix with <paramref name="Z"/>. With <paramref name="Radius"/> it is written with R, below zero for more than half a turn.</summary>
    public sealed record Arc(P2 From, P2 To, double FromZ, double? Z, P2 Center, bool Ccw, double? Radius, double Feed) : Step;

    /// <summary>A line with a corner round or a chamfer (as long as <paramref name="Size"/> on both sides) to the line after it.</summary>
    public sealed record Corner(P2 To, bool Round, double Size, double Feed) : Step;

    /// <summary>The coordinates after it are mirrored, scaled, turned and shifted, in this order; <see cref="Placement.None"/> ends it.</summary>
    public sealed record Frame(Placement At) : Step;

    /// <summary>The working plane is tilted; null ends it. A second one in a row stands in the first.</summary>
    public sealed record Tilt(RandomParts.ProgrammedPlane? Plane) : Step;

    /// <summary>A closed contour cut with G41 / G42 from the middle of its first side, with a way in and out.</summary>
    public sealed record Contour(RandomParts.Outline Shape, double Z, double Feed) : Step;

    /// <summary>Holes from the surface Z0, clearance 2; between them at 50 or at the clearance.</summary>
    public sealed record Holes(IReadOnlyList<P2> At, double Depth, bool HighBetween, double? Peck, double Feed) : Step;

    /// <summary>A subprogram of small steps, called several times.</summary>
    public sealed record Repeat(IReadOnlyList<P2> By, int Times, double Feed) : Step;

    /// <summary>A shape cleared by a cycle of the control, from Z0 down to <paramref name="Depth"/> below it.</summary>
    /// <param name="Infeed">The deepest cut at once.</param>
    /// <param name="Beside">From one path to the next, in tool radii.</param>
    /// <param name="Finish">What the finishing cut leaves for itself at the walls, where the cycle has one.</param>
    /// <param name="Hold">Where the cycle takes the shape: 0 its middle, 1 to 4 its corners or, for a slot, its ends and round centres.</param>
    /// <param name="Plunge">How the cycle goes down, where it can choose: 0 straight, 1 on a helix, 2 to and fro.</param>
    public sealed record Pocket(Box Shape, double Depth, double Infeed, double Beside, double Finish, bool Climb, int Hold, int Plunge, double Feed) : Step;

    /// <summary>An outline of lines and arcs cleared by a cycle, round an island or without one.</summary>
    public sealed record Region(RandomParts.Outline Shape, P2 Inside, double? Island, double Depth, double Infeed, double Beside, double Finish, bool Climb, bool AlongX, double Feed) : Step;

    /// <summary>Points on a circle worked out in a loop of the program.</summary>
    public sealed record Loop(int Count, double Radius, double Angle, P2 Center, double Feed) : Step;
}

/// <summary>A rectangle with round corners; a slot and a circle are ones too. A stud has the box of its blank round it.</summary>
internal sealed record Box(P2 Center, double Length, double Width, double Corner, double Angle, P2? Blank = null)
{
    public bool IsRound => Length == Width && Corner == Width / 2;
    public bool IsSlot => !IsRound && Corner == Width / 2;

    /// <summary>A point of the shape's own axes, from its middle.</summary>
    public P2 At(double along, double across)
    {
        var (sin, cos) = Math.SinCos(Angle * Math.PI / 180);
        return Center + new P2(along * cos - across * sin, along * sin + across * cos);
    }

    /// <summary>How far a point is outside the shape, below zero inside.</summary>
    public double Outside(P2 p)
    {
        var (sin, cos) = Math.SinCos(Angle * Math.PI / 180);
        var v = p - Center;
        double x = Math.Abs(v.X * cos + v.Y * sin) - Length / 2 + Corner, y = Math.Abs(v.Y * cos - v.X * sin) - Width / 2 + Corner;
        return new P2(Math.Max(x, 0), Math.Max(y, 0)).Length + Math.Min(Math.Max(x, y), 0) - Corner;
    }

    public Box Placed(Placement at)
    {
        var (middle, along) = (at.Of(Center), at.Of(At(1, 0)));
        double scale = at.Scale;
        return new Box(middle, Length * scale, Width * scale, Corner * scale, Math.Atan2(along.Y - middle.Y, along.X - middle.X) * 180 / Math.PI,
            Blank is { } b ? b * scale : null);
    }
}

/// <summary>Where a frame puts a point of the program.</summary>
internal sealed record Placement(P2 Shift = default, double Turn = 0, bool MirrorX = false, bool MirrorY = false, double Scale = 1)
{
    public static readonly Placement None = new();

    /// <summary>
    /// D the shift of the datum, T the turn, S the scale, M the mirror: each one stands in the coordinates of those before it,
    /// so the last one works on a point first.
    /// </summary>
    public string Order { get; init; } = "DTSM";

    /// <summary>What each one goes about, as it is written. The scale moves the centre of the turn too (Fanuc B-64604EN-2 §6.12), and the mirror both.</summary>
    public P2 TurnAbout { get; init; }
    public P2 ScaleAbout { get; init; }
    public P2 MirrorAbout { get; init; }

    public bool SwapsSides => MirrorX != MirrorY;

    public P2 Of(P2 p) => Order.Reverse().Aggregate(p, Step);

    /// <summary>What the scale makes of a point.</summary>
    public P2 Scaled(P2 p) => ScaleAbout + (p - ScaleAbout) * Scale;

    private P2 Step(P2 p, char part)
    {
        switch (part)
        {
            case 'D':
                return p + Shift;
            case 'M':
                return new P2(MirrorX ? 2 * MirrorAbout.X - p.X : p.X, MirrorY ? 2 * MirrorAbout.Y - p.Y : p.Y);
            case 'S':
                return Scaled(p);
            default:
                var (sin, cos) = Math.SinCos(Turn * Math.PI / 180);
                var center = Scaled(TurnAbout);
                var arm = p - center;
                return center + new P2(arm.X * cos - arm.Y * sin, arm.X * sin + arm.Y * cos);
        }
    }
}

/// <summary>Parts made up at random, always the same ones for a number.</summary>
internal sealed class RandomParts(int seed)
{
    /// <summary>The cutter radius of every contour.</summary>
    public double Radius { get; } = Math.Round(1 + seed * 0.37 % 2, 3);

    private readonly Random _random = new(seed);

    /// <summary>One side of an outline: a line, or an arc when it has a centre.</summary>
    internal readonly record struct Side(P2 From, P2 To, P2? Center, bool Ccw)
    {
        /// <summary>The middle of the side, and the direction to its left there.</summary>
        public (P2 Point, P2 Left) Middle
        {
            get
            {
                var along = (To - From).Normalized;
                if (Center is not { } c)
                    return ((From + To) * 0.5, new P2(-along.Y, along.X));
                var outward = new P2(along.Y, -along.X) * (Ccw ? 1 : -1); // less than half a turn: the middle is beyond the chord
                return (c + outward * (From - c).Length, outward * (Ccw ? -1 : 1));
            }
        }

        public Side Reversed => new(To, From, Center, !Ccw);

        public Side Placed(Placement at) => new(at.Of(From), at.Of(To), Center is { } c ? at.Of(c) : null, Ccw != at.SwapsSides);
    }

    /// <summary>A closed outline from the middle of a side, the side the cutter is on, and the points before and after it.</summary>
    internal sealed record Outline(IReadOnlyList<Side> Sides, bool Left, double Radius, P2 Before, P2 After);

    private double Number(double from, double to) => Math.Round(from + _random.NextDouble() * (to - from), 3);
    private bool Chance(double p) => _random.NextDouble() < p;
    private P2 Point() => new(Number(-80, 80), Number(-80, 80));
    private static P2 Rounded(P2 p) => new(Math.Round(p.X, 4), Math.Round(p.Y, 4));
    private static P2 Polar(double radius, double angle) => new(radius * Math.Cos(angle), radius * Math.Sin(angle));

    /// <summary>The ways to give a tilted plane.</summary>
    public enum TiltKind { Spatial, Euler, Vector, Points, Cycle19, Relative }

    /// <summary>A plane by three angles and its origin. The axes are worked out here from the angles.</summary>
    internal sealed record ProgrammedPlane(TiltKind Kind, double A, double B, double C, Vec3 Origin)
    {
        /// <summary>The plane's X, Y and Z seen in what it stands in.</summary>
        public (Vec3 X, Vec3 Y, Vec3 Z) Axes
        {
            get
            {
                Vec3 x = new(1, 0, 0), y = new(0, 1, 0), z = new(0, 0, 1);
                // Euler: about Z, then about the X and the Z that have turned with it. The others: about the fixed X, Y and Z.
                if (Kind == TiltKind.Euler)
                {
                    foreach (int i in (int[])[0, 1, 2])
                    {
                        var (axis, angle) = (i == 1 ? x : z, i == 0 ? A : i == 1 ? B : C);
                        (x, y, z) = (About(x, axis, angle), About(y, axis, angle), About(z, axis, angle));
                    }
                    return (x, y, z);
                }
                foreach (var (axis, angle) in ((Vec3, double)[])[(new Vec3(1, 0, 0), A), (new Vec3(0, 1, 0), B), (new Vec3(0, 0, 1), C)])
                    (x, y, z) = (About(x, axis, angle), About(y, axis, angle), About(z, axis, angle));
                return (x, y, z);
            }
        }

        public Vec3 ToOuter(Vec3 p)
        {
            var (x, y, z) = Axes;
            return Origin + x * p.X + y * p.Y + z * p.Z;
        }

        public Vec3 ToPlane(Vec3 p)
        {
            var (x, y, z) = Axes;
            var v = p - Origin;
            return new Vec3(Dot(v, x), Dot(v, y), Dot(v, z));
        }

        private static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        /// <summary>A direction turned about an axis, the right hand's way.</summary>
        private static Vec3 About(Vec3 v, Vec3 axis, double degrees)
        {
            var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
            var cross = new Vec3(axis.Y * v.Z - axis.Z * v.Y, axis.Z * v.X - axis.X * v.Z, axis.X * v.Y - axis.Y * v.X);
            return v * cos + cross * sin + axis * (Dot(axis, v) * (1 - cos));
        }
    }

    /// <summary>One or two tilted planes, each with cuts, a contour and holes in it.</summary>
    /// <param name="kinds">The ways the control has to give a plane.</param>
    /// <param name="shift">The datum can be shifted and turned before the tilt and in it.</param>
    public List<Step> Tilted(bool corners, IReadOnlyList<TiltKind> kinds, bool shift)
    {
        ProgrammedPlane Plane(TiltKind kind, bool origin) => new(kind, Number(-85, 85), Number(5, 85), Number(-180, 180),
            origin ? new Vec3(Number(-30, 30), Number(-30, 30), Number(-30, 30)) : Vec3.Zero);
        var steps = new List<Step>();
        if (shift && Chance(0.5))
            steps.Add(new Step.Frame(new Placement(Rounded(Point() * 0.5), Chance(0.5) ? Number(-180, 180) : 0)));
        steps.Add(new Step.Tilt(Plane(kinds[_random.Next(kinds.Count)], origin: !shift)));
        if (shift && Chance(0.3))
            steps.Add(new Step.Tilt(Plane(TiltKind.Relative, origin: false)));
        steps.Add(new Step.RapidZ(50));
        Cuts(steps, corners);
        if (shift)
            steps.Add(new Step.Frame(new Placement(Rounded(Point() * 0.5), Number(-180, 180), Chance(0.5), Chance(0.5))));
        steps.Add(new Step.Contour(Shape(Radius, Point()), -2, 300));
        steps.Add(new Step.Holes([.. Enumerable.Range(0, 3).Select(_ => Point())], Number(-20, -4), Chance(0.5), Chance(0.5) ? Number(3, 8) : null, 120));
        return steps;
    }

    /// <summary>A part to be milled.</summary>
    /// <param name="frames">What the control can do: 0 only a shift and a turn, 1 also mirror and scale.</param>
    /// <param name="corners">The control has corner rounds and chamfers on a line.</param>
    /// <param name="order">How the control puts shift, turn, scale and mirror together (<see cref="Placement.Order"/>); * as they are programmed, null not at all.</param>
    /// <param name="centers">They go about points given with them, not about the datum.</param>
    public List<Step> Mill(bool frames, bool corners, string? order = null, bool centers = false)
    {
        var steps = new List<Step>();
        Cuts(steps, corners);
        for (int block = 0; block < 4; block++)
        {
            var at = new Placement(Point() * 0.5);
            at = _random.Next(frames ? 5 : 3) switch
            {
                0 => Placement.None,
                1 => at,
                2 => at with { Turn = Number(-180, 180) },
                3 => at with { MirrorX = block != 1, MirrorY = block != 2 },
                _ => at with { Scale = new[] { 0.5, 0.8, 1.5, 2 }[block] },
            };
            steps.Add(new Step.Frame(at with { Shift = Rounded(at.Shift) }));
            Cuts(steps, corners);
            steps.Add(new Step.Contour(Shape(Radius, Point()), -2, 300));
            steps.Add(new Step.Holes([.. Enumerable.Range(0, _random.Next(2, 5)).Select(_ => Point())], Number(-20, -4), Chance(0.5), Chance(0.5) ? Number(3, 8) : null, 120));
            steps.Add(new Step.Frame(Placement.None));
        }
        for (int block = 0; block < 3 && order is not null; block++)
        {
            // All together, with one axis mirrored or both.
            steps.Add(new Step.Frame(new Placement(Rounded(Point() * 0.5), Number(-180, 180), block != 1, block != 0, Number(0.5, 1.8))
            {
                Order = order == "*" ? new string([.. "DTSM".OrderBy(_ => _random.Next())]) : order,
                TurnAbout = centers ? Rounded(Point() * 0.3) : default,
                ScaleAbout = centers ? Rounded(Point() * 0.3) : default,
                MirrorAbout = centers ? Rounded(Point() * 0.3) : default,
            }));
            Cuts(steps, corners);
            steps.Add(new Step.Contour(Shape(Radius, Point()), -2, 300));
            steps.Add(new Step.Frame(Placement.None));
        }
        return steps;
    }

    /// <summary>One shape to be cleared: rectangle, slot, circle, or a stud, somewhere near the middle and in a frame.</summary>
    /// <param name="kind">rectangle, slot, circle, stud or round stud.</param>
    /// <param name="order">As for <see cref="Mill"/>.</param>
    /// <param name="widest">The widest one the control clears whole, in tool radii.</param>
    public List<Step> Pocket(string kind, string order, double widest)
    {
        double width = Number(2 * Radius + 1, Math.Max(2 * Radius + 1, Math.Min(36, widest * Radius))), length = Number(width + 1, 60), angle = Number(-180, 180);
        P2 at = new(Number(-8, 8), Number(-8, 8));
        double border = Number(1, 9);
        var shape = kind switch
        {
            "rectangle" => new Box(at, length, width, Math.Round(Radius + _random.NextDouble() * (width / 2 - Radius) * 0.9, 3), angle),
            "slot" => new Box(at, length, width, width / 2, angle),
            "circle" => new Box(at, width, width, width / 2, 0),
            "stud" => new Box(at, length, width, Number(0, width / 2), angle, new P2(length + 2 * border, width + 2 * border)),
            _ => new Box(at, width, width, width / 2, 0, new P2(width + 2 * border, width + 2 * border)),
        };
        double depth = Number(1, 14);
        var frame = _random.Next(3) switch
        {
            0 => Placement.None,
            1 => new Placement(new P2(Number(-5, 5), Number(-5, 5)), Number(-180, 180)),
            _ => new Placement(new P2(Number(-5, 5), Number(-5, 5)), Number(-180, 180), Chance(0.5), Chance(0.5)),
        };
        return
        [
            new Step.Frame(frame with { Order = order == "*" ? new string([.. "DTSM".OrderBy(_ => _random.Next())]) : order }),
            new Step.Pocket(shape, depth, Number(0.8, 6), Number(0.6, 1.35), Chance(0.5) ? 0 : Number(0.1, 0.5), Chance(0.5), _random.Next(5), _random.Next(3), 400),
            new Step.Frame(Placement.None),
        ];
    }

    /// <summary>
    /// One outline of <see cref="Shape"/> to be cleared, in a frame. The paths are at most a tool radius apart: further apart, the
    /// control may leave material in acute corners (Heidenhain, Cycle Programming 3/2014, p. 190).
    /// </summary>
    public List<Step> Region(bool island, string order)
    {
        while (true)
        {
            P2 middle = new(Number(-5, 5), Number(-5, 5));
            var shape = Shape(Radius, middle);
            double room = shape.Sides.Min(s => RandomProgramTests.Distance(middle, s));
            if (room < (island ? 3.5 : 1.5) * Radius + 1)
                continue; // no way round the island, or the start is too near to a wall
            double? round = island ? Number(1, room - 2.5 * Radius) : null;
            var frame = Chance(0.5) ? Placement.None : new Placement(new P2(Number(-5, 5), Number(-5, 5)), Number(-180, 180), Chance(0.5), Chance(0.5));
            return
            [
                new Step.Frame(frame with { Order = order == "*" ? new string([.. "DTSM".OrderBy(_ => _random.Next())]) : order }),
                new Step.Region(shape, middle, round, Number(1, 12), Number(0.8, 6), Number(0.6, 1), Chance(0.5) ? 0 : Number(0.1, 0.5), Chance(0.5), Chance(0.5), 400),
                new Step.Frame(Placement.None),
            ];
        }
    }

    private void Cuts(List<Step> steps, bool corners)
    {
        P2 at = Point();
        double z = Number(-5, -1);
        steps.AddRange([new Step.RapidXY(at), new Step.RapidZ(2), new Step.Line(at, z, 150)]);
        for (int i = 0; i < 7; i++)
        {
            double feed = new[] { 100, 250, 480, 1200 }[_random.Next(4)];
            switch (_random.Next(corners ? 8 : 7))
            {
                case 0:
                    steps.Add(new Step.Line(at = Point(), null, feed));
                    break;
                case 1:
                    steps.Add(new Step.Line(at = Point(), z = Number(-9, -1), feed));
                    break;
                case 2:
                    var by = new P2(Number(-20, 20), Number(-20, 20));
                    steps.Add(new Step.Increment(by, at = Rounded(at + by), feed));
                    break;
                case 3 or 4:
                    at = Arc(steps, at, ref z, feed);
                    break;
                case 5:
                    P2[] small = [new(Number(-15, 15), Number(-15, 15)), new(Number(-15, 15), Number(-15, 15))];
                    int times = _random.Next(1, 5);
                    steps.Add(new Step.Repeat(small, times, feed));
                    steps.Add(new Step.Line(at = Point(), null, feed));
                    break;
                case 6:
                    steps.Add(new Step.Loop(_random.Next(2, 7), Number(5, 40), Number(5, 60), new P2(Number(-20, 20), Number(-20, 20)), feed));
                    steps.Add(new Step.Line(at = Point(), null, feed));
                    break;
                default:
                    double way = Number(0, 6);
                    for (int k = 0; k < 3; k++)
                    {
                        way += (Chance(0.5) ? 1 : -1) * Number(0.6, 2.1);
                        at = Rounded(at + Polar(Number(25, 50), way));
                        steps.Add(k < 2 ? new Step.Corner(at, Chance(0.5), Number(1, 5), feed) : new Step.Line(at, null, feed));
                    }
                    break;
            }
        }
        steps.Add(new Step.RapidZ(50));
    }

    private P2 Arc(List<Step> steps, P2 from, ref double z, double feed)
    {
        var center = Rounded(from - Polar(Number(5, 40), Number(0, 6.28)));
        var arm = from - center;
        bool ccw = Chance(0.5), full = Chance(0.15);
        double sweep = Chance(0.6) ? Number(0.4, 2.6) : Number(3.6, 5.8);
        var to = full ? from : Rounded(center + Polar(arm.Length, Math.Atan2(arm.Y, arm.X) + (ccw ? sweep : -sweep)));
        double before = z;
        double? down = !full && Chance(0.25) ? z = Math.Round(z + Number(-1, 1), 3) : null;
        double? radius = !full && down is null && Chance(0.4) ? Math.Round(sweep > Math.PI ? -arm.Length : arm.Length, 4) : null;
        steps.Add(new Step.Arc(from, to, before, down, center, ccw, radius, feed));
        return to;
    }

    /// <summary>A star of 4 to 7 points with no side shorter than the cutter needs, some of its sides arcs.</summary>
    public Outline Shape(double radius, P2 center)
    {
        int n = _random.Next(4, 8);
        double first = Number(0, 6);
        var points = Enumerable.Range(0, n)
            .Select(i => Rounded(center + Polar(Number(24, 55), first + (i + Number(-0.18, 0.18)) * 2 * Math.PI / n))).ToList();
        if (Chance(0.5))
            points.Reverse();
        var start = Rounded((points[^1] + points[0]) * 0.5);
        var sides = new List<Side> { new(start, points[0], null, false) };
        for (int i = 1; i < n; i++)
        {
            var (a, b) = (points[i - 1], points[i]);
            var along = b - a;
            bool ccw = i % 2 == 0;
            var arcCenter = (a + b) * 0.5 + new P2(-along.Y, along.X) * (ccw ? 0.9 : -0.9);
            sides.Add(Chance(0.35) ? new Side(a, b, arcCenter, ccw) : new Side(a, b, null, false));
        }
        sides.Add(new(points[^1], start, null, false));

        bool left = Chance(0.5);
        var (_, side) = sides[0].Middle;
        var ahead = (points[0] - start).Normalized;
        var beside = start + side * (left ? 4 * radius : -4 * radius);
        return new Outline(sides, left, radius, Rounded(beside - ahead * (3 * radius)), Rounded(beside + ahead * (3 * radius)));
    }

    public double Pick(double from, double to) => Number(from, to);
    public bool Toss(double p) => Chance(p);

    /// <summary>A number as programs have it, always with a point.</summary>
    public static string N(double v) => v.ToString("0.0###", CultureInfo.InvariantCulture);
}
