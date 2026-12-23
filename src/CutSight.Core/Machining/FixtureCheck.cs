using CutSight.Core.Geometry;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>A move where the tool or holder runs into the fixture.</summary>
/// <param name="IfEachAxis">Not on the straight line, only if the axes of the machine run each at its own rapid speed (<see cref="RapidShape.NotKnown"/>).</param>
public sealed record FixtureHit(int MoveIndex, int Line, int Tool, double Depth, ToolPart Part, bool IfEachAxis = false);

/// <summary>
/// The fixture (vise, clamps, plate) from an STL, seen from above as a height per cell, against
/// the tool and holder revolved profile along every move. The fixture is taken as solid from its
/// lowest point up to its top over each cell, which suits jaws and clamps.
/// </summary>
public static class FixtureCheck
{
    public static IReadOnlyList<FixtureHit> Check(Toolpath toolpath, StlMesh fixture, CancellationToken cancel = default)
    {
        var hits = new List<FixtureHit>();
        if (toolpath.IsWireEdm || fixture.Triangles.Count == 0 || fixture.Bounds.IsEmpty)
            return hits;

        var bounds = fixture.Bounds;
        var (grid, top) = Lay(fixture);
        double cell = grid.Cell;
        double fixtureTop = bounds.Max.Z;
        var profiles = new Dictionary<ToolDefinition, Reach>();

        foreach (var move in toolpath.Moves)
        {
            cancel.ThrowIfCancellationRequested();
            if (move.NotCutting)
                continue;
            var tool = toolpath.ToolFor(move);
            if (!profiles.TryGetValue(tool, out var reach))
                profiles[tool] = reach = new Reach(tool);

            if (move.Frame is { } frame)
            {
                if (Tilted(grid, top, move, frame, tool) is var (deep, met))
                {
                    hits.Add(new FixtureHit(move.Index, move.Line, tool.Number, deep, met));
                    if (hits.Count >= 200)
                        break;
                }
                continue;
            }

            var worst = Worst([move], reach);
            // Clear on the straight line: the other way the rapid may take.
            if (worst is null && toolpath.OtherRapid(move.Index) is { } pieces && Worst(pieces, reach) is { } other)
                worst = other with { IfEachAxis = true };
            if (worst is not null)
            {
                hits.Add(worst);
                if (hits.Count >= 200)
                    break;
            }
        }
        return hits;

        FixtureHit? Worst(IReadOnlyList<Move> moves, Reach reach)
        {
            FixtureHit? worst = null;
            foreach (var move in moves)
            {
                // Moves wholly above the fixture or away from it in XY cannot touch it.
                var moveBounds = ArcMath.Bounds(move);
                if (moveBounds.Min.Z >= fixtureTop
                    || moveBounds.Max.X < bounds.Min.X - reach.MaxRadius || moveBounds.Min.X > bounds.Max.X + reach.MaxRadius
                    || moveBounds.Max.Y < bounds.Min.Y - reach.MaxRadius || moveBounds.Min.Y > bounds.Max.Y + reach.MaxRadius)
                    continue;

                var points = ArcMath.Tessellate(move, Math.Max(cell / 4, 0.01));
                for (int k = 1; k < points.Count; k++)
                {
                    var a = points[k - 1];
                    var b = points[k];
                    int steps = Math.Max(1, (int)Math.Ceiling(Distance(a, b) / cell));
                    for (int s = k == 1 ? 0 : 1; s <= steps; s++)
                    {
                        var p = a + (b - a) * ((double)s / steps);
                        if (p.Z >= fixtureTop)
                            continue;
                        if (Deepest(grid, top, reach, p) is (double depth, ToolPart part) && (worst is null || depth > worst.Depth))
                            worst = new FixtureHit(move.Index, move.Line, move.Tool, depth, part);
                    }
                }
            }
            return worst;
        }
    }

    /// <summary>The fixture from above: a grid over it, and its height in each cell.</summary>
    internal static (Heightmap Grid, PartTop Top) Lay(StlMesh fixture)
    {
        var bounds = fixture.Bounds;
        double longest = Math.Max(bounds.Max.X - bounds.Min.X, bounds.Max.Y - bounds.Min.Y);
        int cells = (int)Math.Clamp(longest / 0.5, 50, 1200); // about 0.5 mm, at most 1200 along the long side
        var grid = new Heightmap(new StockBox(bounds.Min, bounds.Max with { Z = Math.Max(bounds.Max.Z, bounds.Min.Z + 1e-3) }), cells);
        return (grid, PartTop.Build(fixture, grid));
    }

    /// <summary>The same for a tilted tool: how deep the fixture stands in it along its axis.</summary>
    private static (double Depth, ToolPart Part)? Tilted(Heightmap grid, PartTop top, Move move, PlaneFrame frame, ToolDefinition tool)
    {
        var profile = new ToolProfile(tool);
        double bottom = grid.Bottom;
        (double Depth, ToolPart Part)? worst = null;
        var previous = move.Start;
        foreach (var point in Heightmap.Polyline(move, 1))
        {
            int steps = TiltedSweep.Steps(previous, point, frame, grid.Cell);
            var from = previous;
            for (int s = 1; s <= steps; s++)
            {
                var to = Vec3.Lerp(previous, point, (double)s / steps);
                Check(TiltedSweep.Cutter(from, to, frame, profile), ToolPart.Cutter);
                foreach (var (radius, height) in profile.Holder)
                    Check(TiltedSweep.Cylinder(from, to, frame, radius, height), ToolPart.Holder);
                from = to;
            }
            previous = point;
        }
        return worst;

        void Check(in TiltedSweep sweep, ToolPart part)
        {
            if (grid.CellsUnder(sweep) is not var (row, ranges, _))
                return;
            for (int k = 0; k < ranges.Length; k++)
            {
                double y = grid.CellY(row + k);
                for (int i = ranges[k].I0; i <= ranges[k].I1; i++)
                {
                    double h = top.Heights[(row + k) * grid.Nx + i], x = grid.CellX(i);
                    if (double.IsNaN(h) || !sweep.Reach(x, y, bottom, h, out double low, out double high) || high - low < 0.01)
                        continue;
                    double depth = Math.Max(sweep.Above(x, y, low), sweep.Above(x, y, high));
                    if (depth > 0.01 && (worst is null || depth > worst.Value.Depth))
                        worst = (depth, part);
                }
            }
        }
    }

    private static double Distance(Vec3 a, Vec3 b)
    {
        var d = b - a;
        return Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
    }

    /// <summary>How far the fixture stands into the tool at a tip position, and which part it meets.</summary>
    private static (double Depth, ToolPart Part)? Deepest(Heightmap grid, PartTop top, Reach reach, Vec3 tip)
    {
        double r = reach.MaxRadius, cell = grid.Cell;
        int i0 = Math.Max(0, (int)Math.Floor((tip.X - r - grid.Stock.Min.X) / cell));
        int i1 = Math.Min(grid.Nx - 1, (int)Math.Ceiling((tip.X + r - grid.Stock.Min.X) / cell));
        int j0 = Math.Max(0, (int)Math.Floor((tip.Y - r - grid.Stock.Min.Y) / cell));
        int j1 = Math.Min(grid.Ny - 1, (int)Math.Ceiling((tip.Y + r - grid.Stock.Min.Y) / cell));
        (double Depth, ToolPart Part)? best = null;
        for (int j = j0; j <= j1; j++)
        {
            double dy = grid.CellY(j) - tip.Y;
            for (int i = i0; i <= i1; i++)
            {
                float h = top.Heights[j * grid.Nx + i];
                if (float.IsNaN(h) || h <= tip.Z + 0.01)
                    continue;
                double dx = grid.CellX(i) - tip.X;
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (reach.LowestAt(d) is not (double z, ToolPart part))
                    continue;
                double depth = h - (tip.Z + z);
                if (depth > 0.01 && (best is null || depth > best.Value.Depth))
                    best = (depth, part);
            }
        }
        return best;
    }

    /// <summary>The tool and holder from the side: for a distance from the axis, the lowest height above the tip they reach out that far.</summary>
    private sealed class Reach
    {
        private readonly List<ProfilePoint> _profile;

        public Reach(ToolDefinition tool)
        {
            _profile = tool.Profile().OrderBy(p => p.Z).ToList();
            MaxRadius = _profile.Count == 0 ? tool.Diameter / 2 : _profile.Max(p => p.Radius);
        }

        public double MaxRadius { get; }

        public (double Z, ToolPart Part)? LowestAt(double distance)
        {
            for (int k = 0; k < _profile.Count; k++)
            {
                var b = _profile[k];
                if (b.Radius < distance - 1e-9)
                    continue;
                if (k == 0)
                    return (b.Z, b.Part);
                var a = _profile[k - 1];
                double t = b.Radius - a.Radius > 1e-12 ? Math.Clamp((distance - a.Radius) / (b.Radius - a.Radius), 0, 1) : 0;
                return (a.Z + t * (b.Z - a.Z), b.Part);
            }
            return null;
        }
    }
}
