using CutSight.Core.Geometry;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>
/// The chuck of a rotary table: it lies along X, holds an end of the bar and turns with it. For the check it is two round pieces, the body and
/// the ring that the jaws are in, whole all round: at which angle the jaws stand is not known. The tool stands square to X at any angle of the table.
/// </summary>
public static class TableChuck
{
    /// <summary>A round piece along X.</summary>
    /// <param name="Mesh">Its piece in <see cref="LatheFixture"/>.</param>
    private readonly record struct Round(double From, double To, double Radius, int Mesh);

    /// <summary>A stretch of the outline of a tool: its radius at two heights.</summary>
    private readonly record struct Stretch(double R0, double Z0, double R1, double Z1, ToolPart Part);

    /// <summary>The tool as it stands over the chuck: X, how far its axis passes beside that of the chuck, and the height of its tip over it.</summary>
    private readonly record struct Place(double X, double Side, double Height);

    /// <summary>The axis of the chuck: that of the table, otherwise the middle of the stock.</summary>
    public static (double Y, double Z) Axis(StockBox? stock, RotaryTable? table) => table is not null ? (table.Y, table.Z)
        : stock is null ? (0, 0) : stock.Shape == StockShape.Bar ? (stock.CentreY, stock.CentreZ) : ((stock.Min.Y + stock.Max.Y) / 2, (stock.Min.Z + stock.Max.Z) / 2);

    /// <summary>How much of the stock is in the jaws, mm; negative when they do not reach it.</summary>
    public static double Hold(Chuck chuck, StockBox stock) =>
        Math.Min(chuck.AtRight ? stock.Max.X - chuck.Face : chuck.Face - stock.Min.X, chuck.JawLength ?? double.PositiveInfinity);

    /// <summary>How far the stock stands out of the jaws.</summary>
    public static double StandsOut(Chuck chuck, StockBox stock) => chuck.AtRight ? chuck.Face - stock.Min.X : stock.Max.X - chuck.Face;

    /// <summary>The tool is tilted towards X on some moves: against those the chuck is not checked.</summary>
    public static bool LeavesOut(Toolpath toolpath) => toolpath.Moves.Any(LeavesOut);

    internal static bool LeavesOut(Move move) => !move.NotCutting && !Stands(move);

    internal static StlMesh? Mesh(Chuck chuck, StockBox? stock, RotaryTable? table)
    {
        var (y, z) = Axis(stock, table);
        return LatheFixture.LyingMesh(Pieces(chuck, stock), y, z, chuck.AtRight ? -1 : 1);
    }

    /// <summary>As for a lathe, with −X in the place of Z for a chuck at the right. The hole is as wide as what it holds.</summary>
    private static IReadOnlyList<LatheFixture.Piece> Pieces(Chuck chuck, StockBox? stock)
    {
        double hole = stock is null ? 0 : stock.Shape == StockShape.Bar ? stock.Diameter : Math.Min(stock.Size.Y, stock.Size.Z);
        return LatheFixture.Pieces(SimpleFixture.None with { Chuck = chuck.AtRight ? chuck with { Face = -chuck.Face } : chuck }, hole > 0 ? StockBox.Cylinder(0, 0, hole, 0, 1) : null);
    }

    private static List<Round> Rounds(Chuck chuck, StockBox? stock) => [.. Pieces(chuck, stock).Select((p, k) =>
    {
        var (from, to) = (p.Outline.Min(q => q.Z), p.Outline.Max(q => q.Z));
        return new Round(chuck.AtRight ? -to : from, chuck.AtRight ? -from : to, p.Outline.Max(q => q.R), k);
    })];

    /// <summary>The moves that run into it, where along them, and the triangles of its drawing that are hit.</summary>
    public static FixtureRun Run(Toolpath toolpath, Chuck chuck, StockBox? stock, CancellationToken cancel = default)
    {
        var hits = new List<FixtureHit>();
        var contacts = new List<Contact>();
        var met = new HashSet<int>();
        var known = new Dictionary<(int, int, bool, bool, bool), int>();
        var rounds = Rounds(chuck, stock);
        var axis = Axis(stock, toolpath.TurnedTable);
        var tools = new Dictionary<ToolDefinition, Outline>();
        var places = new List<(double At, ToolPart? Part)>();
        if (toolpath.IsWireEdm || toolpath.IsTurning || rounds.Count == 0)
            return new FixtureRun(hits, contacts, new HashSet<int>());
        for (int i = 0; i < toolpath.Moves.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var move = toolpath.Moves[i];
            if ((move.NotCutting && !move.Probes) || !Stands(move))
                continue;
            var tool = Of(tools, toolpath.ToolFor(move), nose: true);
            if (Deepest(move, tool, met) is var (depth, part))
            {
                bool goesOn = move.Probes && places.Find(p => p.Part is not null).At >= ProbeCheck.MayStop(move, stock, toolpath.ToolFor(move).Diameter / 2);
                Report(new FixtureHit(i, move.Line, move.Tool, depth, part, Chuck: true, Assumed: part == ToolPart.Spindle, IfProbeGoesOn: goesOn));
                contacts.AddRange(Contact.Along(i, places).Select(c => c with { IfProbeGoesOn = goesOn }));
            }
            else if (toolpath.OtherRapid(i) is { } other)
            {
                foreach (var piece in other)
                {
                    if (Deepest(piece, tool, null) is not var (deep, of))
                        continue;
                    Report(new FixtureHit(i, move.Line, move.Tool, deep, of, IfEachAxis: true, Chuck: true, Assumed: of == ToolPart.Spindle));
                    contacts.AddRange(Contact.Along(i, places).Select(c =>
                        c with { From = 0, To = 1, Way = [Vec3.Lerp(piece.Start, piece.End, c.From), Vec3.Lerp(piece.Start, piece.End, c.To)] }));
                }
            }
        }
        var mesh = Mesh(chuck, stock, toolpath.TurnedTable);
        return new FixtureRun(hits, contacts, mesh is null ? new HashSet<int>() : Enumerable.Range(0, mesh.Triangles.Count).Where(t => met.Contains(mesh.Pieces[t])).ToHashSet());

        // A move that turns the table is many short ones, and a cycle has many on its line: the deepest one stands for them.
        void Report(FixtureHit hit)
        {
            var key = (hit.Line, hit.Tool, hit.IfEachAxis, hit.Assumed, hit.IfProbeGoesOn);
            if (known.TryAdd(key, hits.Count))
                hits.Add(hit);
            else if (known[key] is var same && hit.Depth > hits[same].Depth)
                hits[same] = hit;
        }

        (double Depth, ToolPart Part)? Deepest(Move move, Outline tool, HashSet<int>? met)
        {
            places.Clear();
            var bounds = ArcMath.Bounds(move);
            if (rounds.TrueForAll(r => bounds.Min.X - tool.Widest >= r.To || bounds.Max.X + tool.Widest <= r.From))
                return null;
            (double Depth, ToolPart Part)? worst = null;
            int steps = Math.Max(1, (int)Math.Min(Math.Ceiling(move.Length / 0.5), 4000));
            for (int s = 0; s <= steps; s++)
            {
                double at = (double)s / steps;
                var place = PlaceOf(move, at, axis);
                // The tip of a probe stops at the chuck.
                if (move.Probes && rounds.Exists(r => tool.Stretches.Any(t => t.Part == ToolPart.Cutter && Depth(place, t, r) > MaterialSimulation.CollisionTolerance)))
                    return worst;
                ToolPart? here = null;
                double most = MaterialSimulation.CollisionTolerance;
                foreach (var round in rounds)
                {
                    foreach (var stretch in tool.Stretches)
                    {
                        double depth = Depth(place, stretch, round);
                        if (depth <= MaterialSimulation.CollisionTolerance)
                            continue;
                        met?.Add(round.Mesh);
                        if (depth > most)
                            (most, here) = (depth, stretch.Part);
                    }
                }
                places.Add((at, here));
                if (here is { } part && (worst is null || most > worst.Value.Depth))
                    worst = (most, part);
            }
            return worst;
        }
    }

    /// <summary>The closest pass of every tool that moves, by tool number.</summary>
    internal static IReadOnlyList<FixturePass> Passes(Toolpath toolpath, Chuck chuck, StockBox? stock, CancellationToken cancel = default)
    {
        var rounds = Rounds(chuck, stock);
        if (toolpath.IsWireEdm || toolpath.IsTurning || rounds.Count == 0)
            return [];
        var axis = Axis(stock, toolpath.TurnedTable);
        var tools = new Dictionary<ToolDefinition, Outline>();
        var closest = new SortedDictionary<int, FixturePass>();
        (int Tool, Place Place, double Distance) looked = (-1, default, 0);
        foreach (var move in toolpath.Moves)
        {
            cancel.ThrowIfCancellationRequested();
            if (move.NotCutting || !Stands(move))
                continue;
            var tool = Of(tools, toolpath.ToolFor(move), nose: false);
            // Where the first move comes from is not known: only where it goes.
            Along(move, move.Index == 0 ? 1 : 0, false);
            foreach (var piece in toolpath.OtherRapid(move.Index) ?? [])
                Along(piece, 0, true);

            void Along(Move part, double from, bool ifEachAxis)
            {
                double length = part.Length, at = from * length;
                while (true)
                {
                    double best = closest.TryGetValue(move.Tool, out var known) ? known.Distance : double.PositiveInfinity;
                    if (best <= 0)
                        return;
                    // The chuck is round: a tool that stands the same over it is as far from it, however the table has turned.
                    var place = PlaceOf(part, length > 0 ? at / length : 1, axis);
                    double since = Math.Sqrt(Math.Pow(place.X - looked.Place.X, 2) + Math.Pow(place.Side - looked.Place.Side, 2) + Math.Pow(place.Height - looked.Place.Height, 2));
                    if (looked.Tool == move.Tool && looked.Distance - since > best - Fine)
                    {
                        if (at >= length)
                            return;
                        at = Math.Min(length, at + Math.Max(move.Rotary is { Turns: true } ? 0 : looked.Distance - since - best, Step));
                        continue;
                    }
                    var (distance, nearest) = Distance(place, tool, rounds, best);
                    looked = (move.Tool, place, distance);
                    if (distance < best - 1e-6)
                    {
                        closest[move.Tool] = new FixturePass(move.Tool, distance, move.Index, move.Line, nearest, ifEachAxis);
                        best = distance;
                    }
                    if (at >= length)
                        return;
                    // The tool comes no nearer than it moves; while the table turns, what is far from the axis goes further than the tip.
                    double free = move.Rotary is { Turns: true } ? 0 : distance - best;
                    at = Math.Min(length, at + Math.Max(free, Step));
                }
            }
        }
        return [.. closest.Values];
    }

    /// <summary>How far apart along a move the closest pass is looked for at least, mm.</summary>
    private const double Step = 0.1;

    /// <summary>What a pass can be nearer than told, mm: a tool that goes along the chuck is not measured anew at every step.</summary>
    private const double Fine = 0.005;

    private sealed record Outline(List<Stretch> Stretches, double Widest);

    private static Outline Of(Dictionary<ToolDefinition, Outline> known, ToolDefinition tool, bool nose)
    {
        if (known.TryGetValue(tool, out var outline))
            return outline;
        var profile = tool.Profile().ToList();
        var stretches = new List<Stretch>();
        for (int k = 1; k < profile.Count; k++)
            stretches.Add(new(profile[k - 1].Radius, profile[k - 1].Z, profile[k].Radius, profile[k].Z, profile[k].Part));
        double widest = profile.Max(p => p.Radius);
        if (nose && tool.Nose is var (radius, bottom))
        {
            stretches.Add(new(radius, bottom, radius, bottom + 100, ToolPart.Spindle));
            widest = Math.Max(widest, radius);
        }
        return known[tool] = new Outline(stretches, widest);
    }

    /// <summary>The axis of the tool is square to X.</summary>
    private static bool Stands(Move move) => move.Frame is not { } frame || Math.Abs(frame.Z.X) < 1e-9;

    private static Place PlaceOf(Move move, double at, (double Y, double Z) axis)
    {
        var p = ToolpathTimeline.PointAt(move, at);
        double y = p.Y - axis.Y, z = p.Z - axis.Z;
        // On a move that turns the table the tool stands as the table does there.
        var frame = move.Rotary is { Turns: true } turn ? turn.Table.Frame(turn.StartA + (turn.EndA - turn.StartA) * at) : move.Frame;
        return frame is null ? new(p.X, y, z) : new(p.X, y * frame.Z.Z - z * frame.Z.Y, y * frame.Z.Y + z * frame.Z.Z);
    }

    private const int Slices = 8;

    /// <summary>The slices of a stretch that can matter: evenly along it, and where it passes the axis of the chuck, which is widest there.</summary>
    private static IEnumerable<(double Height, double Radius)> SlicesOf(Place place, Stretch s, double radius)
    {
        double low = place.Height + Math.Min(s.Z0, s.Z1), high = place.Height + Math.Max(s.Z0, s.Z1), long_ = s.Z1 - s.Z0;
        if (low >= radius || high <= -radius)
            yield break;
        double RadiusAt(double height) => Math.Abs(long_) < 1e-9 ? Math.Max(s.R0, s.R1) : s.R0 + (s.R1 - s.R0) * (height - place.Height - s.Z0) / long_;
        double from = Math.Max(low, -radius), to = Math.Min(high, radius), middle = Math.Clamp(0, from, to);
        yield return (middle, RadiusAt(middle));
        int count = to - from < 1e-9 ? 0 : Slices;
        for (int k = 0; k <= count && count > 0; k++)
            yield return (from + (to - from) * k / count, RadiusAt(from + (to - from) * k / count));
    }

    /// <summary>How deep a stretch of the tool stands in a round piece: the shorter way out, along the tool or away along X; 0 when it is clear.</summary>
    private static double Depth(Place place, Stretch stretch, Round round)
    {
        if (place.X + Math.Max(stretch.R0, stretch.R1) <= round.From || place.X - Math.Max(stretch.R0, stretch.R1) >= round.To)
            return 0;
        double left = 0, right = 0, up = 0;
        foreach (var (height, r) in SlicesOf(place, stretch, round.Radius))
        {
            double half = Math.Sqrt(Math.Max(0, round.Radius * round.Radius - height * height));
            double side = Math.Max(0, Math.Abs(place.Side) - half), beside = Math.Max(0, Math.Max(round.From - place.X, place.X - round.To));
            if (side * side + beside * beside >= r * r)
                continue;
            double along = Math.Sqrt(r * r - side * side), across = Math.Sqrt(r * r - beside * beside), inner = Math.Max(0, Math.Abs(place.Side) - across);
            left = Math.Max(left, place.X + along - round.From);
            right = Math.Max(right, round.To - (place.X - along));
            up = Math.Max(up, Math.Sqrt(Math.Max(0, round.Radius * round.Radius - inner * inner)) - height);
        }
        return Math.Min(up, Math.Min(left, right));
    }

    /// <summary>The distance to the nearest piece, as far as it is less than <paramref name="best"/>; otherwise something not less than that.</summary>
    private static (double Distance, ToolPart Part) Distance(Place place, Outline tool, List<Round> rounds, double best)
    {
        var (nearest, part, sure) = (best, ToolPart.Cutter, double.PositiveInfinity);
        foreach (var round in rounds)
        {
            double beside = Math.Max(0, Math.Max(round.From - place.X, place.X - round.To));
            foreach (var s in tool.Stretches)
            {
                double widest = Math.Max(s.R0, s.R1), low = place.Height + Math.Min(s.Z0, s.Z1), high = place.Height + Math.Max(s.Z0, s.Z1);
                double flat = Math.Max(0, Math.Sqrt(beside * beside + Math.Pow(Math.Max(0, Math.Abs(place.Side) - round.Radius), 2)) - widest);
                double least = Math.Sqrt(flat * flat + Math.Pow(Math.Max(0, Math.Max(low - round.Radius, -round.Radius - high)), 2));
                if (least >= nearest - Fine)
                {
                    sure = Math.Min(sure, Math.Max(least, nearest));
                    continue;
                }
                double d = Gap(place, s, round, beside);
                sure = Math.Min(sure, d);
                if (d < nearest)
                    (nearest, part) = (d, s.Part);
            }
        }
        return (Math.Min(sure, double.MaxValue), part);
    }

    /// <summary>
    /// Between a stretch of the tool and a round piece. Both are convex, so the distance between a slice of each has one least value,
    /// and halving finds it.
    /// </summary>
    private static double Gap(Place place, Stretch s, Round round, double beside)
    {
        return Least(0, 1, t =>
        {
            double height = place.Height + s.Z0 + (s.Z1 - s.Z0) * t, r = s.R0 + (s.R1 - s.R0) * t, near = Math.Clamp(height, -round.Radius, round.Radius);
            return Least(Math.Min(near, 0), Math.Max(near, 0), slice =>
            {
                double side = Math.Max(0, Math.Abs(place.Side) - Math.Sqrt(Math.Max(0, round.Radius * round.Radius - slice * slice)));
                double flat = Math.Max(0, Math.Sqrt(side * side + beside * beside) - r);
                return Math.Sqrt(flat * flat + (height - slice) * (height - slice));
            });
        });

        static double Least(double from, double to, Func<double, double> of)
        {
            double least = Math.Min(of(from), of(to));
            for (int k = 0; k < 24 && to - from > 1e-6; k++)
            {
                double a = from + (to - from) / 3, b = to - (to - from) / 3, at = of(a), bt = of(b);
                least = Math.Min(least, Math.Min(at, bt));
                (from, to) = at < bt ? (from, b) : (a, to);
            }
            return least;
        }
    }
}
