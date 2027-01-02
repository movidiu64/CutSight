using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// The Heidenhain drilling cycles with moves of their own: G203 universal drilling, G204 back boring, G205 universal pecking and
/// G241 single-lip deep-hole drilling, after the TNC 640 Cycle Programming manual (10/2017, 3.6 – 3.10).
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>A length of a cycle, or null when the cycle that was defined last does not give it.</summary>
    private static double? GivenLength(State s, int number) => s.HhCycleGiven.Contains(number) ? CycleLength(s, number) : null;

    private ToolDefinition? CurrentTool(State s) => _options.Tools.GetValueOrDefault(s.Tool) ?? s.Tools.GetValueOrDefault(s.Tool);

    /// <summary>Q395 = 1: the depth is that of the full diameter, so the tip goes deeper by the point (p. 82, 93, 101).</summary>
    private double PointBelowDepth(int cycle, int line, State s)
    {
        if (cycle is not (200 or 203 or 205) || (int)Math.Round(CycleValue(s, 395, 0)) != 1 || !s.HhCycleGiven.Contains(395))
            return 0;
        if (CurrentTool(s) is not { Shape: ToolShape.Drill } drill)
        {
            s.WarnOnce($"hh-q395-{s.Tool}", line, $"Q395=1: the depth is that of the full diameter, but T{s.Tool} is not known as a drill, so its point is not known: the hole is drawn less deep than the control drills it.");
            return 0;
        }
        s.InfoOnce("hh-q395", line, $"Q395=1: the depth is that of the full diameter; the tip goes {drill.PointLength:0.###} mm deeper, for a point of {drill.EffectivePointAngle:0.#}°.");
        return drill.PointLength;
    }

    /// <summary>A feed of a cycle: FMAX is a rapid; 0 is the feed <paramref name="missing"/>, as on the control; not given at all, a rapid.</summary>
    private static void CycleMove(Vec3 to, int number, double missing, int line, State s)
    {
        double feed = s.HhCycleGiven.Contains(number) ? CycleFeed(s, number) : HeidenhainIsoReader.MaxFeed;
        if (feed >= HeidenhainIsoReader.MaxFeed)
        {
            AddLinear(MoveKind.Rapid, to, line, s);
            return;
        }
        double saved = s.Feed;
        s.Feed = feed > 0 ? feed : missing;
        AddLinear(MoveKind.Linear, to, line, s);
        s.Feed = saved;
    }

    /// <summary>G203, G205 and G241 where the tool is; the depths are those of the tip.</summary>
    private void HeidenhainDeepHole(int cycle, double surface, double depth, int line, State s)
    {
        double clearance = Math.Abs(CycleLength(s, 200)), bottom = surface + depth;
        double high = surface + Math.Max(clearance, Math.Abs(CycleLength(s, 204)));
        double savedFeed = s.Feed;
        if (CycleFeed(s, 206) > 0)
            s.Feed = CycleFeed(s, 206);
        RequireFeed(line, s);
        double feed = s.Feed;
        Vec3 At(double z) => new(s.Position.X, s.Position.Y, z);

        // The pecks: Q202, each smaller by Q212 down to Q205.
        double start = cycle is 205 or 241 ? Math.Max(0, GivenLength(s, 379) ?? 0) : 0;
        if (start >= -depth)
        {
            s.Error(line, $"G{cycle}: the hole begins deeper (Q379) than it ends (Q201); it is not drilled.");
            s.Feed = savedFeed;
            return;
        }
        var ends = new List<double>();
        double peck = CycleLength(s, 202), less = Math.Max(0, GivenLength(s, 212) ?? 0), least = GivenLength(s, 205) ?? 0;
        for (double z = surface - start; z > bottom + 1e-9;)
        {
            z = peck > 1e-9 ? Math.Max(bottom, z - peck) : bottom;
            ends.Add(z);
            if (ends.Count > MaxCycleMoves)
            {
                s.Error(line, $"G{cycle}: Q202 (plunging depth) gives too many pecks; the hole is not drilled.");
                s.Feed = savedFeed;
                return;
            }
            peck = Math.Max(peck - less, Math.Min(peck, Math.Max(least, 1e-3)));
        }

        double Above(double factor) => Math.Min(factor * start, clearance); // p. 113 – 116
        double begin = start > 0 ? surface - start + Above(0.2) : surface + clearance;
        AddLinear(MoveKind.Rapid, At(surface + clearance), line, s);
        if (start > 0)
            CycleMove(At(begin), 253, feed, line, s);

        double back = Math.Abs(GivenLength(s, 256) ?? 0.2);
        int breaks = cycle == 203 && s.HhCycleGiven.Contains(213) ? (int)Math.Clamp(CycleValue(s, 213, 0), 0, 99999) : 0, broken = 0;
        double chip = cycle == 205 ? Math.Abs(GivenLength(s, 257) ?? 0) : 0;
        double slowBelow = cycle == 241 && GivenLength(s, 435) is > 0 and double dwellDepth ? surface - dwellDepth : double.NegativeInfinity;
        double slow = Math.Clamp(CycleValue(s, 401, 100), 0, 100) / 100;

        void Drill(double to)
        {
            // Below the dwell depth Q435 the feed is Q401 per cent.
            if (s.Position.Z > slowBelow + 1e-9 && to < slowBelow - 1e-9)
                AddLinear(MoveKind.Linear, At(slowBelow), line, s);
            s.Feed = s.Position.Z <= slowBelow + 1e-9 && slow > 0 ? feed * slow : feed;
            AddLinear(MoveKind.Linear, At(to), line, s);
            s.Feed = feed;
        }

        for (int i = 0; i < ends.Count; i++)
        {
            if (chip > 1e-3)
            {
                double from = i == 0 ? surface - start : ends[i - 1];
                for (double z = from - chip; z > ends[i] + 1e-9 && s.Moves.Count < MaxPatternMoves; z -= chip)
                {
                    Drill(z);
                    AddLinear(MoveKind.Rapid, At(z + back), line, s);
                }
            }
            Drill(ends[i]);
            if (i == ends.Count - 1)
                break;
            if (cycle == 241)
            {
                // Chips are broken above the hole, or above the deepened starting point.
                CycleMove(At(start > 0 ? surface - start + Above(0.8) : surface + clearance), 208, feed, line, s);
                CycleMove(At(ends[i]), 253, feed, line, s);
            }
            else if (broken < breaks)
            {
                broken++;
                AddLinear(MoveKind.Rapid, At(ends[i] + back), line, s);
            }
            else
            {
                broken = 0;
                if (cycle == 203)
                {
                    CycleMove(At(surface + clearance), 208, feed, line, s);
                    if (CycleValue(s, 210, 0) > 0)
                        s.Dwell(CycleValue(s, 210, 0), line);
                }
                else
                {
                    AddLinear(MoveKind.Rapid, At(surface + clearance), line, s);
                }
                double stop = cycle == 203 ? breaks > 0 ? back : clearance : AdvancedStop(i);
                AddLinear(MoveKind.Rapid, At(Math.Min(ends[i] + stop, surface + clearance)), line, s);
            }
        }
        if (s.HhCycleGiven.Contains(211) && CycleValue(s, 211, 0) > 0)
            s.Dwell(CycleValue(s, 211, 0), line);
        if (cycle == 205)
            CycleMove(At(surface + clearance), 208, feed, line, s);
        else if (cycle == 241)
            CycleMove(At(start > 0 ? surface - start + Above(0.8) : surface + clearance), 208, feed, line, s);
        AddLinear(MoveKind.Rapid, At(high), line, s);
        s.Feed = savedFeed;

        // G205: Q258 above the first depth to Q259 above the last one.
        double AdvancedStop(int i)
        {
            if (GivenLength(s, 258) is not double first)
                return clearance;
            double last = GivenLength(s, 259) ?? first;
            return Math.Abs(ends.Count > 2 ? first + (last - first) * i / (ends.Count - 2) : first);
        }
    }

    /// <summary>
    /// G204: through the hole beside its middle, back to the middle under the part, up at feed to the depth Q249 above the underside,
    /// and out the same way. Its lengths are those of the underside of the bar; the cutting edge is Q252 above it (p. 94 – 97).
    /// </summary>
    private void HeidenhainBackBore(int line, State s)
    {
        double surface = CycleLength(s, 203), clearance = Math.Abs(CycleLength(s, 200));
        double thick = CycleLength(s, 250), up = CycleLength(s, 249), aside = CycleLength(s, 251), edge = CycleLength(s, 252);
        int direction = (int)Math.Round(CycleValue(s, 214, 0));
        if (direction is < 1 or > 4)
        {
            s.Error(line, "G204: Q214 (disengaging direction) must be 1, 2, 3 or 4: the control stops; nothing is bored.");
            return;
        }
        if (thick <= 0 || up <= 0)
        {
            s.Error(line, "G204 needs the thickness of the part (Q250) and a depth of the counterbore upwards (Q249), both greater than 0; nothing is bored.");
            return;
        }
        s.WarnOnce("hh-204", line, "G204 (back boring): the way of the bar is drawn, also to the side by Q251. The tool is drawn as a round one, so what it cuts on its way through the hole is not true.");
        double savedFeed = s.Feed;
        double feed = CycleFeed(s, 254) > 0 ? CycleFeed(s, 254) : s.Feed;
        s.Feed = feed;
        RequireFeed(line, s);
        var centre = s.Position;
        double x = centre.X + (direction == 1 ? -aside : direction == 3 ? aside : 0), y = centre.Y + (direction == 2 ? -aside : direction == 4 ? aside : 0);
        double above = surface + clearance, under = surface - thick - clearance - edge;
        double high = surface + Math.Max(clearance, Math.Abs(CycleLength(s, 204)));
        AddLinear(MoveKind.Rapid, centre with { Z = above }, line, s);
        AddLinear(MoveKind.Rapid, new Vec3(x, y, above), line, s);
        CycleMove(new Vec3(x, y, under), 253, feed, line, s);
        AddLinear(MoveKind.Rapid, centre with { Z = under }, line, s);
        AddLinear(MoveKind.Linear, centre with { Z = surface - thick + up - edge }, line, s);
        if (CycleValue(s, 255, 0) > 0)
            s.Dwell(CycleValue(s, 255, 0), line);
        CycleMove(centre with { Z = under }, 253, feed, line, s);
        AddLinear(MoveKind.Rapid, new Vec3(x, y, under), line, s);
        CycleMove(new Vec3(x, y, above), 253, feed, line, s);
        AddLinear(MoveKind.Rapid, new Vec3(x, y, high), line, s);
        AddLinear(MoveKind.Rapid, centre with { Z = high }, line, s);
        s.Feed = savedFeed;
    }
}
