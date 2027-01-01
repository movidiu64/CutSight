using CutSight.Core.Geometry;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>Where a tool passes nearest to the fixture.</summary>
/// <param name="Distance">Between the fixture and the tool with its holder, mm; 0 when they meet.</param>
/// <param name="Part">What of the tool is nearest.</param>
/// <param name="IfEachAxis">On the way a rapid takes only if the axes run each at its own speed (<see cref="RapidShape.NotKnown"/>).</param>
public sealed record FixturePass(int Tool, double Distance, int MoveIndex, int Line, ToolPart Part, bool IfEachAxis = false);

/// <summary>
/// The closest pass of each tool to the fixture, seen as in <see cref="FixtureCheck"/>: solid up to its top, and for a wire as it is.
/// The distance changes no faster than the tool moves, so from a place that is 30 mm away the next 30 mm need no look.
/// A tool that leans is not measured, only held against the fixture for contact: <see cref="LeavesOut"/> tells where.
/// </summary>
public static class FixtureClearance
{
    /// <summary>Nearer than this (mm) is a warning also without a contact: a clamp is seldom placed, and a tool seldom measured, better than that.</summary>
    public const double Tight = 1;

    /// <summary>The closest passes of the tools that go by nearer than <see cref="Tight"/> and hit nothing.</summary>
    public static IReadOnlyList<FixturePass> TightPasses(IReadOnlyList<FixturePass> passes, IReadOnlyList<FixtureHit> hits) =>
        [.. passes.Where(p => p.Distance < Tight && hits.All(h => h.Tool != p.Tool))];

    /// <summary>The closest pass of every tool to all that holds the part on a mill (<see cref="FixtureCheck.Run(Toolpath, SimpleFixture, StockBox?, StlMesh?, CancellationToken)"/>).</summary>
    public static IReadOnlyList<FixturePass> Find(Toolpath toolpath, SimpleFixture fixture, StockBox? stock, StlMesh? more = null, CancellationToken cancel = default)
    {
        IReadOnlyList<FixturePass> flat = fixture.OnTable.Mesh(stock, more) is { } mesh ? Find(toolpath, mesh, cancel) : [];
        return fixture.Chuck is not { AlongX: true } chuck ? flat
            : [.. flat.Concat(TableChuck.Passes(toolpath, chuck, stock, cancel)).GroupBy(p => p.Tool).Select(g => g.MinBy(p => p.Distance)!).OrderBy(p => p.Tool)];
    }

    /// <summary>On this move the tool leans: how near it passes is not known.</summary>
    public static bool LeavesOut(Move move) => !move.NotCutting && move.Frame is { } frame && !FixtureCheck.IsUpright(frame);

    /// <summary>Along something at the same distance the tool is looked at again after this way, mm.</summary>
    private const double Step = 0.1;

    /// <summary>The closest pass of every tool that moves, by tool number, on the moves where it stands upright.</summary>
    public static IReadOnlyList<FixturePass> Find(Toolpath toolpath, StlMesh fixture, CancellationToken cancel = default)
    {
        if (fixture.Triangles.Count == 0 || fixture.Bounds.IsEmpty)
            return [];
        var solid = new FixtureSolid(fixture);
        if (toolpath.IsWireEdm)
            return OfWire(toolpath, solid, cancel);
        var closest = new SortedDictionary<int, FixturePass>();
        var profiles = new Dictionary<ToolDefinition, ToolReach>();
        double ahead = 0; // how far the tool can still go before it could be nearer than it has been
        int toolBefore = -1;
        foreach (var move in toolpath.Moves)
        {
            cancel.ThrowIfCancellationRequested();
            if (move.NotCutting || LeavesOut(move))
            {
                ahead = 0; // it can be anywhere after it
                continue;
            }
            var tool = toolpath.ToolFor(move);
            if (!profiles.TryGetValue(tool, out var reach))
                profiles[tool] = reach = new ToolReach(tool, nose: false);
            if (move.Tool != toolBefore)
                ahead = 0;
            toolBefore = move.Tool;
            // Where the first move comes from is not known: only where it goes.
            ahead = move.Index == 0 ? Along(move with { Start = move.End, Kind = MoveKind.Rapid }, 0, false) : Along(move, ahead, false);
            if (toolpath.OtherRapid(move.Index) is { } pieces)
            {
                double other = 0;
                foreach (var piece in pieces)
                    other = Along(piece, other, true);
            }

            double Along(Move part, double skip, bool ifEachAxis)
            {
                double length = part.Length, at = skip;
                while (at <= length)
                {
                    var place = length > 0 ? ToolpathTimeline.PointAt(part, at / length) : part.End;
                    var (distance, nearest) = solid.Away(reach, place);
                    double best = closest.TryGetValue(move.Tool, out var known) ? known.Distance : double.PositiveInfinity;
                    if (distance < best - 1e-6)
                    {
                        closest[move.Tool] = new FixturePass(move.Tool, distance, move.Index, move.Line, nearest, ifEachAxis);
                        best = distance;
                    }
                    if (best <= 0)
                        return double.PositiveInfinity;
                    double next = at + Math.Max(distance - best, Step);
                    // The end of a move is where it comes nearest, as often as not.
                    at = at < length && next > length && distance - best < length - at ? length : next;
                }
                return at - length;
            }
        }
        return [.. closest.Values];
    }

    private static IReadOnlyList<FixturePass> OfWire(Toolpath toolpath, FixtureSolid solid, CancellationToken cancel)
    {
        var closest = new SortedDictionary<int, FixturePass>();
        foreach (var move in toolpath.Moves)
        {
            cancel.ThrowIfCancellationRequested();
            if (move is { NotCutting: true, WithoutPower: false })
                continue;
            var wire = new WireLine(toolpath, move.Index, solid.Bounds);
            double best = closest.TryGetValue(move.Tool, out var known) ? known.Distance : double.PositiveInfinity;
            foreach (var (_, _, away) in wire.Places(Step, Step, (from, to) => solid.AwayFromLine(from, to, 0, null) - wire.Radius))
            {
                if (away >= best - 1e-6)
                    continue;
                best = Math.Max(0, away);
                closest[move.Tool] = new FixturePass(move.Tool, best, move.Index, move.Line, ToolPart.Cutter);
            }
        }
        return [.. closest.Values];
    }
}
