using CutSight.Core.Geometry;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>Where a tool passes nearest to the fixture.</summary>
/// <param name="Distance">Between the fixture and the tool with its holder, mm, to within a cell of the fixture's grid; 0 when they meet.</param>
/// <param name="Part">What of the tool is nearest.</param>
/// <param name="IfEachAxis">On the way a rapid takes only if the axes run each at its own speed (<see cref="RapidShape.NotKnown"/>).</param>
public sealed record FixturePass(int Tool, double Distance, int MoveIndex, int Line, ToolPart Part, bool IfEachAxis = false);

/// <summary>
/// The closest pass of each tool to the fixture, seen as in <see cref="FixtureCheck"/>: solid up to its top over each cell.
/// The distance changes no faster than the tool moves, so from a place that is 30 mm away the next 30 mm need no look.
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

    /// <summary>The closest pass of every tool that moves, by tool number. Empty for wire EDM and with a tilted working plane.</summary>
    public static IReadOnlyList<FixturePass> Find(Toolpath toolpath, StlMesh fixture, CancellationToken cancel = default)
    {
        if (toolpath.IsWireEdm || fixture.Triangles.Count == 0 || fixture.Bounds.IsEmpty || toolpath.Moves.Any(m => m.Frame is not null))
            return [];
        var (grid, top) = FixtureCheck.Lay(fixture);
        var blocks = Blocks(grid, top);
        var closest = new SortedDictionary<int, FixturePass>();
        var profiles = new Dictionary<ToolDefinition, List<ProfilePoint>>();
        double ahead = 0; // how far the tool can still go before it could be nearer than it has been
        int toolBefore = -1;
        foreach (var move in toolpath.Moves)
        {
            cancel.ThrowIfCancellationRequested();
            if (move.NotCutting)
            {
                ahead = 0;
                continue;
            }
            var tool = toolpath.ToolFor(move);
            if (!profiles.TryGetValue(tool, out var profile))
                profiles[tool] = profile = [.. tool.Profile().OrderBy(p => p.Z)];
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
                    var (distance, nearest) = Distance(place, profile, blocks);
                    double best = closest.TryGetValue(move.Tool, out var known) ? known.Distance : double.PositiveInfinity;
                    if (distance < best - 1e-6)
                    {
                        closest[move.Tool] = new FixturePass(move.Tool, distance, move.Index, move.Line, nearest, ifEachAxis);
                        best = distance;
                    }
                    if (best <= 0)
                        return double.PositiveInfinity;
                    at += Math.Max(distance - best, grid.Cell / 4);
                }
                return at - length;
            }
        }
        return [.. closest.Values];
    }

    /// <summary>A block of the fixture, from its bottom to a height.</summary>
    private readonly record struct Block(double X0, double Y0, double X1, double Y1, double Top);

    /// <summary>The cells of the fixture put together where they are equally high: few blocks for a vise and clamps.</summary>
    private static List<Block> Blocks(Heightmap grid, PartTop top)
    {
        var blocks = new List<Block>();
        var open = new Dictionary<(int I0, int I1, float Top), int>(); // the runs of the row before, by the block they are in
        for (int j = 0; j < grid.Ny; j++)
        {
            var row = new Dictionary<(int, int, float), int>();
            for (int i = 0; i < grid.Nx; i++)
            {
                float h = Height(i, j);
                if (float.IsNaN(h))
                    continue;
                int i0 = i;
                while (i + 1 < grid.Nx && Height(i + 1, j) == h)
                    i++;
                var key = (i0, i, h);
                if (open.TryGetValue(key, out int at))
                {
                    blocks[at] = blocks[at] with { Y1 = grid.Stock.Min.Y + (j + 1) * grid.Cell };
                }
                else
                {
                    at = blocks.Count;
                    blocks.Add(new Block(grid.Stock.Min.X + i0 * grid.Cell, grid.Stock.Min.Y + j * grid.Cell,
                        grid.Stock.Min.X + (i + 1) * grid.Cell, grid.Stock.Min.Y + (j + 1) * grid.Cell, h));
                }
                row[key] = at;
            }
            open = row;
        }
        return blocks;

        // To a hundredth, so that rounding does not split a flat top.
        float Height(int i, int j) => MathF.Round(top.Heights[j * grid.Nx + i], 2);
    }

    private static (double Distance, ToolPart Part) Distance(Vec3 tip, List<ProfilePoint> profile, List<Block> blocks)
    {
        double nearest = double.PositiveInfinity;
        var part = ToolPart.Cutter;
        double widest = 0;
        foreach (var p in profile)
            widest = Math.Max(widest, p.Radius);
        foreach (var block in blocks)
        {
            double dx = Math.Max(0, Math.Max(block.X0 - tip.X, tip.X - block.X1)), dy = Math.Max(0, Math.Max(block.Y0 - tip.Y, tip.Y - block.Y1));
            double away = Math.Sqrt(dx * dx + dy * dy), high = block.Top - tip.Z;
            if (away - widest >= nearest)
                continue;
            for (int k = 0; k < profile.Count; k++)
            {
                Take(profile[k].Radius, profile[k].Z, profile[k].Part);
                if (k == 0)
                    continue;
                // Between two points of the profile: where it passes the height of the block, and nearest to its edge.
                var (a, b) = (profile[k - 1], profile[k]);
                double r = b.Radius - a.Radius, z = b.Z - a.Z, squared = r * r + z * z;
                if (squared < 1e-18)
                    continue;
                At(z != 0 ? (high - a.Z) / z : 0);
                At(((away - a.Radius) * r + (high - a.Z) * z) / squared);

                void At(double t)
                {
                    if (t > 0 && t < 1)
                        Take(a.Radius + t * r, a.Z + t * z, b.Part);
                }
            }

            void Take(double radius, double z, ToolPart of)
            {
                double side = Math.Max(0, away - radius), over = Math.Max(0, z - high), d = Math.Sqrt(side * side + over * over);
                if (d < nearest)
                    (nearest, part) = (d, of);
            }
        }
        return (nearest, part);
    }
}
