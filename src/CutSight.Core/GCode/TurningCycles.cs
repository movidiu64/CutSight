using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>One move of a turning cycle.</summary>
internal readonly record struct CycleStep(MoveKind Kind, Vec3 End, Vec3 Center, bool Thread = false)
{
    public static CycleStep Rapid(Vec3 end) => new(MoveKind.Rapid, end, Vec3.Zero);
    public static CycleStep Feed(Vec3 end) => new(MoveKind.Linear, end, Vec3.Zero);
}

/// <summary>What the control checks in the figure of G71 / G72.</summary>
[Flags]
internal enum FigureFault
{
    None = 0,

    /// <summary>The figure turns back along the direction of the cuts (PS0064).</summary>
    BackAlongCut = 1,

    /// <summary>The figure has a pocket, but its first block asks for type I (PS0329).</summary>
    Pocket = 2,

    /// <summary>The figure goes over the start point of the cycle.</summary>
    AboveStart = 4,
}

/// <summary>
/// The paths of the multiple repetitive cycles G71–G76 (Fanuc B-64604EN-1 §4.2). The figure of G71 and G72 is turned so that
/// the cuts run towards smaller C and each one is deeper by a smaller D; both cycles, outside, inside and in
/// both directions are then the same work.
/// </summary>
internal static class TurningCycles
{
    private const double Eps = 1e-6;

    private readonly record struct Point2(double C, double D);

    /// <summary>A piece of the figure; <c>Turn</c> is +1 for a counter-clockwise arc, −1 for a clockwise one, 0 for a line.</summary>
    private readonly record struct Piece(Point2 From, Point2 To, Point2 Centre, int Turn)
    {
        private double Radius => Math.Sqrt((From.C - Centre.C) * (From.C - Centre.C) + (From.D - Centre.D) * (From.D - Centre.D));

        private double Start => Math.Atan2(From.D - Centre.D, From.C - Centre.C);

        private double Sweep
        {
            get
            {
                double sweep = Math.Atan2(To.D - Centre.D, To.C - Centre.C) - Start;
                while (Turn > 0 && sweep <= 1e-12) sweep += 2 * Math.PI;
                while (Turn < 0 && sweep >= -1e-12) sweep -= 2 * Math.PI;
                return sweep;
            }
        }

        public double Length => Turn == 0 ? Math.Sqrt((To.C - From.C) * (To.C - From.C) + (To.D - From.D) * (To.D - From.D)) : Math.Abs(Sweep) * Radius;

        public Point2 At(double t)
        {
            if (t <= 0)
                return From;
            if (t >= 1)
                return To;
            if (Turn == 0)
                return new Point2(From.C + (To.C - From.C) * t, From.D + (To.D - From.D) * t);
            double a = Start + Sweep * t;
            return new Point2(Centre.C + Radius * Math.Cos(a), Centre.D + Radius * Math.Sin(a));
        }

        /// <summary>Where along the piece D is at a level, in order.</summary>
        public IEnumerable<double> AtLevel(double d)
        {
            if (Turn == 0)
            {
                if ((From.D - d) * (To.D - d) < 0)
                    yield return (d - From.D) / (To.D - From.D);
                yield break;
            }
            double s = (d - Centre.D) / Radius;
            if (Math.Abs(s) >= 1)
                yield break;
            double a = Math.Asin(s);
            foreach (double t in new[] { Along(a), Along(Math.PI - a) }.Order())
            {
                if (t is > 0 and < 1)
                    yield return t;
            }
        }

        /// <summary>The place of a direction from the centre, 0 to 1 when the arc goes through it.</summary>
        private double Along(double angle)
        {
            double way = (angle - Start) * Turn % (2 * Math.PI);
            return (way < 0 ? way + 2 * Math.PI : way) / Math.Abs(Sweep);
        }

        /// <summary>The ends, and between them where an arc turns back in C or D.</summary>
        public IEnumerable<double> Turns()
        {
            yield return 0;
            if (Turn != 0)
            {
                foreach (double t in new[] { Along(0), Along(Math.PI / 2), Along(Math.PI), Along(-Math.PI / 2) }.Order())
                {
                    if (t is > 1e-9 and < 1 - 1e-9)
                        yield return t;
                }
            }
            yield return 1;
        }
    }

    /// <summary>Turns Z / X (radius) into C / D and back.</summary>
    private readonly record struct Frame(bool Facing, int SignC, int SignD)
    {
        public Point2 To(Vec3 p) => Facing ? new(p.X * SignC, p.Z * SignD) : new(p.Z * SignC, p.X * SignD);

        public Vec3 Back(Point2 p) => Facing ? Lathe.Point(p.D * SignD, p.C * SignC) : Lathe.Point(p.C * SignC, p.D * SignD);

        /// <summary>Whether arcs turn the other way in C / D.</summary>
        public bool Flips => SignC * SignD < 0 != Facing;
    }

    /// <summary>
    /// Stock removal: G71 along Z, G72 (<paramref name="facing"/>) along X. The figure's first move goes from the start point A to A',
    /// the last one ends in B. The figure is cut with the allowances left on; one with pockets (type II) pocket by pocket,
    /// the nearest to the start first.
    /// </summary>
    public static (List<CycleStep> Steps, FigureFault Faults) Remove(IReadOnlyList<Move> figure, bool facing, bool typeTwo, double depth, double escape, double allowanceX, double allowanceZ,
        bool departs = false)
    {
        var a = figure[0].Start;
        var a1 = figure[0].End;
        var b = figure[^1].End;
        int Sign(double from, double to) => from >= to ? 1 : -1;
        var frame = facing
            ? new Frame(true, Sign(a1.X, b.X), Math.Abs(a.Z - a1.Z) > Eps ? Sign(a.Z, a1.Z) : -Sign(a1.Z, b.Z))
            : new Frame(false, Sign(a1.Z, b.Z), Math.Abs(a.X - a1.X) > Eps ? Sign(a.X, a1.X) : -Sign(a1.X, b.X));
        var allowance = Lathe.Point(allowanceZ, allowanceX);
        var pieces = new List<Piece>(figure.Count);
        foreach (var m in figure)
        {
            int turn = m.Kind switch { MoveKind.ArcCounterClockwise => 1, MoveKind.ArcClockwise => -1, _ => 0 };
            pieces.Add(new Piece(frame.To(m.Start + allowance), frame.To(m.End + allowance), frame.To(m.Center + allowance), frame.Flips ? -turn : turn));
        }
        var start = pieces[0].From;
        var faults = Check(pieces, start, typeTwo, departs);
        if ((faults & FigureFault.Pocket) != 0)
            typeTwo = true; // the control stops there; drawn as it could be cut

        var steps = new List<CycleStep> { CycleStep.Rapid(a + allowance) };
        var at = start;
        double bottom = pieces.SelectMany(p => p.Turns().Select(t => p.At(t).D)).Min();
        double Level(int k) => start.D - k * depth;
        double count = pieces.Count;
        Point2 PointAt(double s) => s >= count ? pieces[^1].To : pieces[(int)s].At(s - (int)s);

        void Go(MoveKind kind, Point2 to)
        {
            if (Math.Abs(to.C - at.C) < 1e-9 && Math.Abs(to.D - at.D) < 1e-9)
                return;
            steps.Add(new CycleStep(kind, frame.Back(to), Vec3.Zero));
            at = to;
        }

        // Along the figure between two places of it; its first move is a rapid when the program has G00 there.
        void Follow(double from, double to, double? level = null)
        {
            for (int i = (int)from; i < pieces.Count && i < to; i++)
            {
                double t0 = i == (int)from ? from - i : 0, t1 = Math.Min(1, to - i);
                if (t1 - t0 < 1e-12)
                    continue;
                var piece = pieces[i];
                var end = piece.At(t1);
                if (level is double exact && i + 1 >= to)
                    end = end with { D = exact };
                // A bit of an arc shorter than the rounding would turn into nearly a full circle.
                if (piece.Turn == 0 || ((end.C - at.C) * (end.C - at.C) + (end.D - at.D) * (end.D - at.D) < 1e-6 && (t1 - t0) * piece.Length < 1))
                {
                    Go(i == 0 && figure[0].IsRapid ? MoveKind.Rapid : MoveKind.Linear, end);
                    continue;
                }
                bool ccw = piece.Turn > 0 != frame.Flips;
                steps.Add(new CycleStep(ccw ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise, frame.Back(end), frame.Back(piece.Centre)));
                at = end;
            }
        }

        // The stretches of the figure between two of its places that lie under a level.
        List<(double Entry, double Exit)> Under(double level, double from, double to)
        {
            level -= Eps; // a figure at the level itself has nothing left to cut, and no corner of it lies there
            var found = new List<(double, double)>();
            double? entry = PointAt(from).D < level ? from : null;
            for (int i = (int)from; i < pieces.Count && i < to; i++)
            {
                foreach (double t in pieces[i].AtLevel(level))
                {
                    double s = i + t;
                    if (s <= from || s >= to)
                        continue;
                    if (entry is double e)
                    {
                        found.Add((e, s));
                        entry = null;
                    }
                    else
                    {
                        entry = s;
                    }
                }
            }
            if (entry is double open)
                found.Add((open, to));
            return found;
        }

        // Where the figure stops rising after a place of it, not further than another.
        double RisesUntil(double from, double to)
        {
            double s = from;
            for (int i = (int)from; i < pieces.Count && i < to; i++)
            {
                foreach (double t in pieces[i].Turns())
                {
                    double next = Math.Min(i + t, to);
                    if (next <= s)
                        continue;
                    if (PointAt(next).D < PointAt(s).D - Eps)
                        return s;
                    s = next;
                }
            }
            return s;
        }

        void Escape(double limit)
        {
            // Not past the line where the cuts start.
            double e = Math.Min(escape, Math.Max(0, limit - at.C));
            Go(typeTwo ? MoveKind.Rapid : MoveKind.Linear, new Point2(at.C + e, at.D + e));
        }

        void CutPocket(double from, double to, int k)
        {
            if (Level(k) <= bottom + Eps)
                return;
            double reached = from;
            bool first = true;
            foreach (var (entry, exit) in Under(Level(k), from, to))
            {
                if (!first)
                {
                    // Over the peak into the next pocket, then down along its wall.
                    double over = Math.Min(start.D, Level(k - 1) + escape);
                    Go(MoveKind.Rapid, at with { D = Math.Max(at.D, over) });
                    Go(MoveKind.Rapid, new Point2(PointAt(reached).C, at.D));
                    Go(MoveKind.Linear, PointAt(reached));
                }
                first = false;
                Follow(reached, entry, Level(k));
                Go(MoveKind.Linear, PointAt(exit) with { D = Level(k) });
                double wall = RisesUntil(exit, to);
                if (exit < count)
                    Follow(exit, wall);
                Escape(PointAt(entry).C);
                Go(MoveKind.Rapid, new Point2(PointAt(entry).C, at.D));
                Go(MoveKind.Rapid, new Point2(at.C, Level(k)));
                CutPocket(entry, exit, k + 1);
                reached = wall;
            }
        }

        if (typeTwo)
        {
            CutPocket(0, count, 1);
            Go(MoveKind.Rapid, at with { D = Math.Max(at.D, start.D) });
            Go(MoveKind.Rapid, start);
        }
        else
        {
            for (int k = 1; Level(k) > bottom + Eps; k++)
            {
                double exit = Under(Level(k), 0, count) is [var cut, ..] ? cut.Exit : 0;
                Go(figure[0].IsRapid ? MoveKind.Rapid : MoveKind.Linear, new Point2(start.C, Level(k)));
                Go(MoveKind.Linear, new Point2(PointAt(exit).C, Level(k)));
                Escape(start.C);
                Go(MoveKind.Rapid, at with { C = start.C });
            }
        }
        Follow(0, count); // along the figure, with the allowance left on
        steps.Add(CycleStep.Rapid(a));
        return (steps, faults);
    }

    private static FigureFault Check(List<Piece> pieces, Point2 start, bool typeTwo, bool departs)
    {
        const double small = 0.005; // what rounding leaves (parameters 5145 / 5146 allow a little too)
        var faults = FigureFault.None;
        double lowestC = double.MaxValue, highestD = double.MinValue;
        for (int i = 1; i < pieces.Count; i++)
        {
            foreach (double t in pieces[i].Turns())
            {
                var p = pieces[i].At(t);
                if (p.C > lowestC + small && !(departs && i == pieces.Count - 1)) // the tip goes back to the programmed point there
                    faults |= FigureFault.BackAlongCut;
                if (p.D < highestD - small && !typeTwo)
                    faults |= FigureFault.Pocket;
                if (p.D > start.D + small)
                    faults |= FigureFault.AboveStart;
                lowestC = Math.Min(lowestC, p.C);
                highestD = Math.Max(highestD, p.D);
            }
        }
        return faults;
    }

    /// <summary>G73: the figure cut a number of times, each time nearer; the last one leaves the allowances.</summary>
    public static List<CycleStep> Repeat(IReadOnlyList<Move> figure, int times, double escapeX, double escapeZ, double allowanceX, double allowanceZ)
    {
        var a = figure[0].Start;
        var steps = new List<CycleStep>();
        for (int i = 0; i < times; i++)
        {
            double left = times > 1 ? 1 - (double)i / (times - 1) : 0;
            var shift = Lathe.Point(allowanceZ + escapeZ * left, allowanceX + escapeX * left);
            steps.Add(CycleStep.Rapid(a + shift));
            foreach (var m in figure)
                steps.Add(new CycleStep(m.Kind, m.End + shift, m.IsArc ? m.Center + shift : Vec3.Zero));
        }
        steps.Add(CycleStep.Rapid(a));
        return steps;
    }

    /// <summary>
    /// G74 (pecks along Z, <paramref name="alongX"/> false) and G75 (pecks along X): grooves or holes side by side, each with a small
    /// retract after every peck. Without a peck the tool goes to the bottom at once; without a step there is one groove.
    /// </summary>
    public static List<CycleStep> Peck(Vec3 start, Vec3 end, bool alongX, double peck, double step, double retract, double relief)
    {
        double Depth(Vec3 p) => alongX ? p.X : p.Z;
        double Side(Vec3 p) => alongX ? p.Z : p.X;
        Vec3 At(double side, double depth) => alongX ? Lathe.Point(side, depth) : Lathe.Point(depth, side);
        double top = Depth(start), bottom = Depth(end), from = Side(start), to = Side(end);
        int down = bottom < top ? -1 : 1, aside = to < from ? -1 : 1;
        double width = Math.Abs(to - from);
        var sides = new List<double> { from };
        if (width > Eps && step > Eps)
        {
            for (double s = step; s < width - Eps; s += step)
                sides.Add(from + aside * s);
            sides.Add(to);
        }
        else if (width > Eps)
        {
            sides.Add(to);
        }
        var steps = new List<CycleStep>();
        foreach (double side in sides)
        {
            if (side != from)
                steps.Add(CycleStep.Rapid(At(side, top)));
            double whole = Math.Abs(bottom - top);
            if (peck > Eps)
            {
                for (double d = peck; d < whole - Eps; d += peck)
                {
                    steps.Add(CycleStep.Feed(At(side, top + down * d)));
                    steps.Add(CycleStep.Rapid(At(side, top + down * Math.Max(0, d - retract))));
                }
            }
            steps.Add(CycleStep.Feed(At(side, bottom)));
            double at = side;
            if (Math.Abs(relief) > Eps)
            {
                at = width > Eps ? side - aside * relief : side + relief;
                steps.Add(CycleStep.Rapid(At(at, bottom)));
            }
            steps.Add(CycleStep.Rapid(At(at, top)));
        }
        steps.Add(CycleStep.Rapid(start));
        return steps;
    }

    /// <summary>The depths of the cuts of G76 from the crest: Δd √n, at least <paramref name="least"/> deeper each time, then the finishing cuts.</summary>
    /// <param name="evenly">Every cut goes as much deeper as the first one.</param>
    public static List<double> ThreadDepths(double height, double first, double least, double finish, int finishes, bool evenly = false)
    {
        var depths = new List<double>();
        double rough = height - finish, at = 0;
        for (int n = 1; at < rough - Eps && n < 1000; n++)
        {
            at = Math.Min(rough, Math.Max(first * (evenly ? n : Math.Sqrt(n)), at + least));
            depths.Add(at);
        }
        for (int i = 0; i < finishes; i++)
            depths.Add(height);
        return depths;
    }

    /// <summary>
    /// One threading cut of G92 or G76: rapid to the diameter, the thread with its run-out at 45° over <paramref name="chamfer"/>, rapid back.
    /// </summary>
    public static List<CycleStep> ThreadPass(Vec3 start, Vec3 from, Vec3 end, double chamfer)
    {
        var steps = new List<CycleStep>();
        if (Math.Abs(from.Z - start.Z) > Eps)
            steps.Add(CycleStep.Rapid(start with { Z = from.Z }));
        steps.Add(CycleStep.Rapid(from));
        double length = Math.Abs(end.Z - from.Z), depth = Math.Abs(start.X - end.X);
        double run = Math.Min(Math.Min(chamfer, length), depth);
        if (run > Eps && length > Eps)
        {
            double part = 1 - run / length;
            var turn = new Vec3(from.X + (end.X - from.X) * part, 0, from.Z + (end.Z - from.Z) * part);
            steps.Add(new CycleStep(MoveKind.Linear, turn, Vec3.Zero, Thread: true));
            steps.Add(new CycleStep(MoveKind.Linear, new Vec3(end.X + Math.Sign(start.X - end.X) * run, 0, end.Z), Vec3.Zero, Thread: true));
        }
        else
        {
            steps.Add(new CycleStep(MoveKind.Linear, end, Vec3.Zero, Thread: true));
        }
        steps.Add(CycleStep.Rapid(new Vec3(start.X, 0, end.Z)));
        steps.Add(CycleStep.Rapid(start));
        return steps;
    }
}
