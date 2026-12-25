using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>The Heidenhain face milling cycles G232 and G233, after the TNC 640 Cycle Programming manual (10/2017, 11.9 and 5.9).</summary>
public sealed partial class Interpreter
{
    /// <summary>The sides of the surface, in the axes of the passes: U along them, V across.</summary>
    [Flags]
    private enum FaceSides
    {
        None = 0,
        LowU = 1,
        HighU = 2,
        LowV = 4,
        HighV = 8,
    }

    /// <summary>The surface of a facing cycle: U along the passes from 0 to Length, V across from 0 to Width.</summary>
    private sealed record Face(double Length, double Width, Func<double, double, double, Vec3> At, FaceSides Walls, double Corner, double Tool, double Aside);

    private void HeidenhainFace(int cycle, int line, State s)
    {
        double from = CycleLength(s, 227), to = CycleLength(s, 386), first = CycleLength(s, 218), second = CycleLength(s, 219);
        double infeed = CycleLength(s, 202), overlap = CycleValue(s, 370, 1);
        int strategy = (int)Math.Round(CycleValue(s, 389, 0));
        int operation = cycle == 233 ? (int)Math.Round(CycleValue(s, 215, 0)) : 0;
        if (Math.Abs(from - to) < 1e-9)
        {
            s.WarnOnce($"hh-zero-{line}", line, $"G{cycle}: Q227 and Q386 are equal, so the control does not mill anything.");
            return;
        }
        if (to > from)
        {
            s.Error(line, $"G{cycle}: the end Q386 is above the start Q227: the control stops; nothing is milled.");
            return;
        }
        if (Math.Abs(first) < 1e-9 || Math.Abs(second) < 1e-9 || (infeed <= 0 && operation != 2))
        {
            s.Error(line, $"G{cycle} needs both side lengths (Q218, Q219) and a plunging depth Q202 greater than 0; nothing is milled.");
            return;
        }
        if (strategy < 0 || strategy > (cycle == 233 ? 4 : 2))
        {
            s.Error(line, $"G{cycle}: there is no strategy Q389={strategy}; nothing is milled.");
            return;
        }
        double scale = CornerScale(s);
        double tool = scale > 1e-9 ? s.ApproachRadius(line) / scale : 0;
        if (tool <= 0)
        {
            s.Error(line, $"G{cycle} needs the tool radius; nothing is milled.");
            return;
        }
        if (s.Compensation != CutterCompensation.Off)
            s.Warning(line, $"G{cycle} is called with G41 / G42 on: the start point needs G40.");

        // G233: Q350 = 2 mills along Y. The surface begins where the tool is, that of G232 at Q225 / Q226.
        bool alongY = cycle == 233 && (int)Math.Round(CycleValue(s, 350, 1)) == 2;
        double x0 = cycle == 232 ? CycleLength(s, 225) : s.Position.X, y0 = cycle == 232 ? CycleLength(s, 226) : s.Position.Y;
        double signX = Math.Sign(first), signY = Math.Sign(second);
        Vec3 At(double u, double v, double z) => alongY ? new(x0 + signX * v, y0 + signY * u, z) : new(x0 + signX * u, y0 + signY * v, z);
        var walls = cycle == 233 ? Walls(alongY, signX, signY, s) : FaceSides.None;
        if (strategy == 4 && walls != FaceSides.None)
        {
            s.Error(line, "G233: a side wall (Q347 – Q349) is not possible with the strategy Q389=4; nothing is milled.");
            return;
        }
        double side = cycle == 233 ? Math.Max(0, CycleLength(s, 368)) : 0;
        var face = new Face(Math.Abs(alongY ? second : first), Math.Abs(alongY ? first : second), At, walls, Math.Abs(CycleLength(s, 220)), tool, Math.Abs(CycleLength(s, 357)));
        double room = (walls.HasFlag(FaceSides.LowU) && walls.HasFlag(FaceSides.HighU) ? face.Length : double.PositiveInfinity) - 2 * (tool + side);
        double roomAcross = (walls.HasFlag(FaceSides.LowV) && walls.HasFlag(FaceSides.HighV) ? face.Width : double.PositiveInfinity) - 2 * (tool + side);
        if (room < -1e-6 || roomAcross < -1e-6)
        {
            s.Error(line, $"G{cycle}: the tool (radius {tool:0.###} mm) does not fit between the side walls; nothing is milled.");
            return;
        }

        double step = Math.Clamp(overlap > 0 ? overlap : 1, 0.1, strategy == 4 ? 1.4 : 1.9999) * tool;
        double floor = operation == 1 ? 0 : Math.Max(0, CycleLength(s, 369)), left = operation == 1 ? Math.Max(0, CycleLength(s, 369)) : 0;
        double rough = Math.Max(0, from - to - floor - left);
        double layers = operation == 2 ? 0 : Math.Ceiling(rough / infeed - 1e-9);
        if ((face.Width / step + 2) * (layers + 1) * 5 > MaxCycleMoves)
        {
            s.Error(line, $"G{cycle}: Q202 or Q370 gives too many passes; nothing is milled.");
            return;
        }
        s.InfoOnce("hh-face", line, "G232 / G233 (face milling): the surface, the depths and how far the tool goes over the edges are as programmed. That the passes are spread evenly and the first one cuts as wide as the others is assumed: the manual does not say where they are.");

        double millFeed = CycleLength(s, 207) > 0 ? CycleLength(s, 207) : s.Feed;
        double finishFeed = CycleLength(s, 385) > 0 ? CycleLength(s, 385) : millFeed;
        var saved = (s.Compensation, s.Feed);
        s.Compensation = CutterCompensation.Off;
        s.Feed = millFeed;
        RequireFeed(line, s);
        double clearance = Math.Abs(CycleLength(s, 200)), high = from + Math.Max(clearance, Math.Abs(CycleLength(s, 204)));

        var depths = new List<(double Z, double Feed)>();
        for (int i = 1; i <= layers; i++)
            depths.Add((from - rough * i / layers, millFeed));
        if (operation == 2 || floor > 1e-9)
            depths.Add((to, finishFeed));

        var passes = strategy == 4 ? Spiral(face, step) : Passes(face, step, strategy, side, cycle);
        // First over the start, then down; from below the second clearance up to it before.
        if (s.Position.Z < high - 1e-9)
            AddLinear(MoveKind.Rapid, s.Position with { Z = high }, line, s);
        var begin = passes[0][0];
        AddLinear(MoveKind.Rapid, At(begin.U, begin.V, s.Position.Z), line, s);
        if (cycle == 233)
            AddLinear(MoveKind.Rapid, At(begin.U, begin.V, from + clearance), line, s);

        bool backwards = false;
        foreach (var (z, feed) in depths)
        {
            // G232 goes on from where it is, the other way round; G233 begins at the start again (11.9, 5.9).
            var way = backwards ? passes.AsEnumerable().Reverse().Select(p => p.Reverse().ToArray()).ToList() : passes;
            for (int i = 0; i < way.Count; i++)
            {
                var start = way[i][0];
                if (i > 0 && strategy is (2 or 3))
                {
                    // Line by line: up, back over the part and down again.
                    double over = z + clearance;
                    AddLinear(MoveKind.Rapid, s.Position with { Z = over }, line, s);
                    if (cycle == 233)
                        AddLinear(MoveKind.Rapid, At(start.U, start.V, over), line, s);
                    else
                        CycleMove(At(start.U, start.V, over), 253, millFeed, line, s);
                }
                else if (i > 0)
                {
                    // To and fro: across beside the part at the positioning feed, on its edge at the milling feed.
                    s.Feed = feed;
                    if (strategy == 0)
                        CycleMove(At(start.U, start.V, z), 253, millFeed, line, s);
                    else
                        AddLinear(MoveKind.Linear, At(start.U, start.V, z), line, s);
                }
                if (s.Position.Z > z + 1e-9)
                {
                    if (cycle == 233 && i == 0)
                    {
                        s.Feed = millFeed;
                        AddLinear(MoveKind.Linear, At(start.U, start.V, z), line, s);
                    }
                    else
                    {
                        CycleMove(At(start.U, start.V, z), 253, millFeed, line, s);
                    }
                }
                s.Feed = feed;
                foreach (var point in way[i].Skip(1))
                {
                    var end = At(point.U, point.V, z);
                    if (point.Centre is not { } c)
                    {
                        AddLinear(MoveKind.Linear, end, line, s);
                        continue;
                    }
                    bool ccw = (signX * signY > 0) != alongY;
                    s.Add(ccw ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise, s.Position, end, At(c.U, c.V, z), line);
                    s.Position = end;
                }
            }
            if (cycle == 232)
            {
                backwards = !backwards;
            }
            else
            {
                AddLinear(MoveKind.Rapid, s.Position with { Z = from + clearance }, line, s);
                AddLinear(MoveKind.Rapid, At(begin.U, begin.V, from + clearance), line, s);
            }
        }
        if (operation != 1 && side > 1e-9 && walls != FaceSides.None)
            FinishFaceWalls(face, from, to, clearance, finishFeed, (signX * signY > 0) != alongY, line, s);
        AddLinear(MoveKind.Rapid, s.Position with { Z = high }, line, s);
        (s.Compensation, s.Feed) = saved;
    }

    /// <summary>Q347 – Q349: −1 / +1 the wall on the negative or positive side in X, −2 / +2 in Y; as sides of the surface.</summary>
    private static FaceSides Walls(bool alongY, double signX, double signY, State s)
    {
        var walls = FaceSides.None;
        foreach (int number in new[] { 347, 348, 349 })
        {
            int which = s.HhCycleGiven.Contains(number) ? (int)Math.Round(CycleValue(s, number, 0)) : 0;
            if (Math.Abs(which) is not (1 or 2))
                continue;
            bool x = Math.Abs(which) == 1, low = which < 0 == (x ? signX : signY) > 0;
            walls |= x != alongY ? low ? FaceSides.LowU : FaceSides.HighU : low ? FaceSides.LowV : FaceSides.HighV;
        }
        return walls;
    }

    private readonly record struct FacePoint(double U, double V, (double U, double V)? Centre = null);

    /// <summary>The passes along U, each from its start to its end.</summary>
    private static List<FacePoint[]> Passes(Face face, double step, int strategy, double side, int cycle)
    {
        double tool = face.Tool, wall = tool + side;
        // Across: evenly, so that the first pass cuts one step and the last one reaches the other edge; beside a wall, along it.
        double low = face.Walls.HasFlag(FaceSides.LowV) ? wall : double.NaN, high = face.Walls.HasFlag(FaceSides.HighV) ? face.Width - wall : face.Width - tool;
        int count = (int)Math.Max(1, Math.Ceiling((double.IsNaN(low) ? face.Width : Math.Max(0, high - low)) / step - 1e-9));
        if (!double.IsNaN(low))
            count = high - low < 1e-6 ? 1 : count + 1;
        double Across(int i)
        {
            if (!double.IsNaN(low))
                return count == 1 ? face.Walls.HasFlag(FaceSides.HighV) ? high : low : low + (Math.Max(high, low) - low) * i / (count - 1);
            double first = Math.Min(face.Width / count - tool, high);
            return count == 1 ? face.Walls.HasFlag(FaceSides.HighV) ? high : face.Width / 2 : first + (high - first) * i / (count - 1);
        }

        // Along: over the edges by the radius and Q357 (0, 2); at the edge (1, 3), which G233 puts Q357 beyond it, G232 the radius before it.
        double beyond = strategy is 0 or 2 ? tool + face.Aside : cycle == 233 ? face.Aside : -tool;
        double outside = tool + face.Aside;
        double End(bool high, double v)
        {
            if (!face.Walls.HasFlag(high ? FaceSides.HighU : FaceSides.LowU))
                return high ? face.Length + beyond : -beyond;
            // Beside a rounded corner of two walls the pass is shorter.
            double inset = wall, r = face.Corner - wall;
            foreach (var (wallSide, away) in new[] { (FaceSides.LowV, v), (FaceSides.HighV, face.Width - v) })
            {
                if (r > 1e-9 && face.Walls.HasFlag(wallSide) && away < face.Corner)
                    inset = Math.Max(inset, face.Corner - Math.Sqrt(Math.Max(0, r * r - (face.Corner - away) * (face.Corner - away))));
            }
            return high ? face.Length - inset : inset;
        }
        double Start(double v) => face.Walls.HasFlag(FaceSides.LowU) ? End(false, v) : -outside;

        var passes = new List<FacePoint[]>();
        for (int i = 0; i < count; i++)
        {
            double v = Across(i);
            bool back = strategy is 0 or 1 && i % 2 == 1;
            // Only where the tool comes down does it have to be off the part.
            double near = i == 0 || strategy is 2 or 3 ? Start(v) : End(false, v), far = End(true, v);
            passes.Add(back ? [new(far, v), new(near, v)] : [new(near, v), new(far, v)]);
        }
        return passes;
    }

    /// <summary>Q389 = 4: in on an arc from the corner, then round and round from the outside in, always one step further.</summary>
    private static List<FacePoint[]> Spiral(Face face, double step)
    {
        double half = Math.Min(face.Length, face.Width) / 2;
        int count = (int)Math.Max(1, Math.Ceiling(half / step - 1e-9));
        step = half / count;
        double Inset(int i) => i * step - face.Tool;
        double a = Inset(1), corner = -(face.Tool + face.Aside);
        var way = new List<FacePoint> { new(corner, corner) };
        way.Add(a - corner > 1e-6 ? new(a, a, (corner, a)) : new(a, a));
        for (int i = 1; i <= count; i++)
        {
            a = Inset(i);
            double next = i < count ? Inset(i + 1) : a;
            way.Add(new(a, face.Width - a));
            way.Add(new(face.Length - a, face.Width - a));
            way.Add(new(face.Length - a, a));
            way.Add(new(next, a));
            if (i < count)
                way.Add(new(next, next));
        }
        return [.. new[] { way.ToArray() }];
    }

    /// <summary>The side walls to size (Q368) at the depths Q338, in the direction that is climb milling with M3.</summary>
    private static void FinishFaceWalls(Face face, double from, double to, double clearance, double feed, bool ccw, int line, State s)
    {
        double tool = face.Tool, r = Math.Max(0, face.Corner - tool), run = tool + face.Aside;
        // Round the surface against the clock, in U and V.
        var sides = new (FaceSides Side, double U, double V, double DU, double DV)[]
        {
            (FaceSides.LowV, 0, tool, 1, 0),
            (FaceSides.HighU, face.Length - tool, 0, 0, 1),
            (FaceSides.HighV, face.Length, face.Width - tool, -1, 0),
            (FaceSides.LowU, tool, face.Width, 0, -1),
        };
        bool Has(int i) => face.Walls.HasFlag(sides[(i + 4) % 4].Side);
        (double U, double V) Meet(int i)
        {
            // Where the paths along this side and the next one cross.
            var (a, b) = (sides[i % 4], sides[(i + 1) % 4]);
            return a.DU != 0 ? (b.U, a.V) : (a.U, b.V);
        }
        double infeed = Math.Abs(CycleLength(s, 338));
        int layers = infeed > 1e-9 ? (int)Math.Clamp(Math.Ceiling((from - to) / infeed - 1e-9), 1, 10_000) : 1;
        for (int i = 0; i < 4; i++)
        {
            if (!Has(i) || Has(i - 1))
                continue;
            var way = new List<FacePoint>();
            var side = sides[i];
            way.Add(new(side.U - side.DU * run, side.V - side.DV * run));
            int k = i;
            for (; Has(k + 1) && k < i + 3; k++)
            {
                var (here, next) = (sides[k % 4], sides[(k + 1) % 4]);
                var (u, v) = Meet(k);
                way.Add(new(u - here.DU * r, v - here.DV * r));
                if (r > 1e-9)
                    way.Add(new(u + next.DU * r, v + next.DV * r, (u - here.DU * r + next.DU * r, v - here.DV * r + next.DV * r)));
            }
            var last = sides[k % 4];
            way.Add(last.DU != 0 ? new(last.DU > 0 ? face.Length + run : -run, last.V) : new(last.U, last.DV > 0 ? face.Width + run : -run));
            if (!ccw)
            {
                // The axes are mirrored: the same way from its other end is climb milling again.
                var turned = new List<FacePoint>();
                for (int p = way.Count - 1; p >= 0; p--)
                    turned.Add(new(way[p].U, way[p].V, p + 1 < way.Count ? way[p + 1].Centre : null));
                way = turned;
            }
            for (int layer = 1; layer <= layers; layer++)
            {
                double z = from + (to - from) * layer / layers;
                AddLinear(MoveKind.Rapid, s.Position with { Z = from + clearance }, line, s);
                AddLinear(MoveKind.Rapid, face.At(way[0].U, way[0].V, from + clearance), line, s);
                s.Feed = feed;
                CycleMove(face.At(way[0].U, way[0].V, z), 253, feed, line, s);
                foreach (var point in way.Skip(1))
                {
                    var end = face.At(point.U, point.V, z);
                    if (point.Centre is { } c)
                    {
                        s.Add(MoveKind.ArcCounterClockwise, s.Position, end, face.At(c.U, c.V, z), line);
                        s.Position = end;
                    }
                    else
                    {
                        AddLinear(MoveKind.Linear, end, line, s);
                    }
                }
            }
        }
    }
}
