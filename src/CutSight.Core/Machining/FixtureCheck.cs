using CutSight.Core.Geometry;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>A move where the tool or holder runs into the fixture.</summary>
/// <param name="IfEachAxis">Not on the straight line, only if the axes of the machine run each at its own rapid speed (<see cref="RapidShape.NotKnown"/>).</param>
/// <param name="Tailstock">On a lathe: the tailstock, not the chuck.</param>
/// <param name="SecondChuck">On a lathe: the chuck of the second spindle.</param>
/// <param name="Chuck">On a mill: the chuck of the rotary table, not a vise or a clamp.</param>
/// <param name="Table">On a mill with five axes: the disc of the table C.</param>
/// <param name="Assumed">
/// Only with a size that is not given: on a lathe the shank (<see cref="TurnedStock.AssumedPartsOf"/>), on a mill the nose of the spindle (<see cref="ToolDefinition.Nose"/>).
/// </param>
public sealed record FixtureHit(int MoveIndex, int Line, int Tool, double Depth, ToolPart Part, bool IfEachAxis = false, bool Tailstock = false, bool Chuck = false, bool SecondChuck = false, bool Assumed = false, bool Table = false);

/// <summary>What <see cref="FixtureCheck.Run"/> found.</summary>
/// <param name="Contacts">Where along the path the tool stands in the fixture.</param>
/// <param name="Struck">The triangles of the fixture that belong to a piece the tool runs into (a clamp, a jaw), by index.</param>
public sealed record FixtureRun(IReadOnlyList<FixtureHit> Hits, IReadOnlyList<Contact> Contacts, IReadOnlySet<int> Struck);

/// <summary>
/// The fixture (vise, clamps, plate) from an STL, seen from above as a height per cell, against
/// the tool and holder revolved profile along every move. The fixture is taken as solid from its
/// lowest point up to its top over each cell, which suits jaws and clamps.
/// </summary>
public static class FixtureCheck
{
    /// <summary>Lines with a contact, past which nobody reads on.</summary>
    private const int MostHits = 200;

    public static IReadOnlyList<FixtureHit> Check(Toolpath toolpath, StlMesh fixture, CancellationToken cancel = default) =>
        Run(toolpath, fixture, cancel).Hits;

    /// <summary>All that holds the part on a mill. A chuck is round and turns with the part, so it is not seen from above but as it is.</summary>
    /// <param name="more">The shape of an STL, or what CAM wrote.</param>
    /// <returns>The pieces that are hit are those of <see cref="SimpleFixture.Mesh"/>, with the table as <see cref="SimpleFixture.OnDisc"/> puts it.</returns>
    public static FixtureRun Run(Toolpath toolpath, SimpleFixture fixture, StockBox? stock, StlMesh? more = null, CancellationToken cancel = default)
    {
        var flat = fixture.OnTable.Mesh(stock, more);
        var run = flat is null ? new FixtureRun([], [], new HashSet<int>()) : Run(toolpath, flat, cancel);
        int before = flat?.Triangles.Count ?? 0;
        if (fixture.Chuck is { AlongX: true } chuck)
        {
            run = With(run, TableChuck.Run(toolpath, chuck, stock, cancel), before);
            before = fixture.Mesh(stock, more, toolpath.TurnedTable)?.Triangles.Count ?? before;
        }
        // The table by itself: what stands on it reaches down to it, but it does not reach up to that.
        if (SimpleFixture.DiscMesh(toolpath.TableDisc) is { } disc && Run(toolpath, disc, cancel) is var under)
            run = With(run, under with { Hits = [.. under.Hits.Select(h => h with { Table = true })] }, before);
        return run;

        static FixtureRun With(FixtureRun run, FixtureRun more, int before) =>
            new([.. run.Hits.Concat(more.Hits).OrderBy(h => h.MoveIndex)], [.. run.Contacts.Concat(more.Contacts).OrderBy(c => c.MoveIndex)],
                run.Struck.Concat(more.Struck.Select(t => t + before)).ToHashSet());
    }

    /// <summary>The moves that run into the fixture, where along them, and the pieces of the fixture they hit.</summary>
    public static FixtureRun Run(Toolpath toolpath, StlMesh fixture, CancellationToken cancel = default)
    {
        var hits = new List<FixtureHit>();
        var contacts = new List<Contact>();
        if (fixture.Triangles.Count == 0 || fixture.Bounds.IsEmpty)
            return new FixtureRun(hits, contacts, new HashSet<int>());

        var bounds = fixture.Bounds;
        var (grid, top) = Lay(fixture);
        double cell = grid.Cell;
        double fixtureTop = bounds.Max.Z;
        var profiles = new Dictionary<(ToolDefinition, bool), Reach>();
        var met = new bool[top.Heights.Length]; // the cells the tool stands in
        var places = new List<(double At, ToolPart? Part)>();

        foreach (var move in toolpath.Moves)
        {
            cancel.ThrowIfCancellationRequested();
            if (move.NotCutting)
                continue;
            if (hits.Count >= MostHits)
                break;
            if (toolpath.IsWireEdm)
            {
                Wire(move);
                continue;
            }
            var tool = toolpath.ToolFor(move).AtLeast(0.71 * cell);
            // The wide nose of the spindle is only looked at where it comes down that far.
            bool nose = tool.Nose is var (_, bottom) && ArcMath.Bounds(move).Min.Z + bottom < fixtureTop;
            if (!profiles.TryGetValue((tool, nose), out var reach))
                profiles[(tool, nose)] = reach = new Reach(tool, nose);

            if (move.Frame is { } frame)
            {
                places.Clear();
                if (Tilted(grid, top, move, frame, tool, met, places) is var (deep, part))
                {
                    Report(new FixtureHit(move.Index, move.Line, tool.Number, deep, part, Assumed: part == ToolPart.Spindle));
                    contacts.AddRange(Contact.Along(move.Index, places));
                }
                continue;
            }

            places.Clear();
            var worst = Worst(move, reach, met);
            if (worst is not null)
                contacts.AddRange(Contact.Along(move.Index, places));
            // Clear on the straight line: the other way the rapid may take.
            if (worst is null && toolpath.OtherRapid(move.Index) is { } pieces)
            {
                foreach (var piece in pieces)
                {
                    places.Clear();
                    if (Worst(piece, reach, null) is not { } other)
                        continue;
                    if (worst is null || other.Depth > worst.Depth)
                        worst = other with { IfEachAxis = true };
                    contacts.AddRange(Contact.Along(move.Index, places).Select(c =>
                        c with { From = 0, To = 1, Way = [Vec3.Lerp(piece.Start, piece.End, c.From), Vec3.Lerp(piece.Start, piece.End, c.To)] }));
                }
            }
            if (worst is not null)
                Report(worst);
        }
        return new FixtureRun(hits, contacts, Struck(fixture, grid, top, met));

        // A cycle has many moves on its line: the deepest one stands for them.
        void Report(FixtureHit hit)
        {
            int same = hits.FindLastIndex(h => h.Line == hit.Line && h.Tool == hit.Tool && h.IfEachAxis == hit.IfEachAxis && h.Assumed == hit.Assumed);
            if (same < 0)
                hits.Add(hit);
            else if (hit.Depth > hits[same].Depth)
                hits[same] = hit;
        }

        // A wire stands in all that is over or under its way, at any height: seen from above the fixture must stay clear of it.
        void Wire(Move move)
        {
            double radius = Math.Max(toolpath.ToolFor(move).Diameter / 2, 0.71 * cell);
            double most = 0;
            foreach (var way in toolpath.TaperPath is null ? [move] : toolpath.OtherMoves(move.Index).Where(m => m.Length > 1e-9).Prepend(move))
            {
                places.Clear();
                int steps = Math.Max(1, (int)Math.Ceiling(way.Length / (cell / 2)));
                for (int s = 0; s <= steps; s++)
                {
                    var p = ToolpathTimeline.PointAt(way, (double)s / steps);
                    double height = Over(p, radius);
                    places.Add(((double)s / steps, height > 0 ? ToolPart.Cutter : null));
                    most = Math.Max(most, height);
                }
                if (ReferenceEquals(way, move) || places.Exists(p => p.Part is not null) && !contacts.Exists(c => c.MoveIndex == move.Index))
                    contacts.AddRange(Contact.Along(move.Index, places));
            }
            if (most > 0)
                Report(new FixtureHit(move.Index, move.Line, move.Tool, most, ToolPart.Cutter));
        }

        // How high the fixture stands where the wire goes through it.
        double Over(Vec3 at, double radius)
        {
            double most = 0;
            for (int j = Math.Max(0, (int)Math.Floor((at.Y - radius - grid.Stock.Min.Y) / cell)); j <= Math.Min(grid.Ny - 1, (int)((at.Y + radius - grid.Stock.Min.Y) / cell)); j++)
            {
                for (int i = Math.Max(0, (int)Math.Floor((at.X - radius - grid.Stock.Min.X) / cell)); i <= Math.Min(grid.Nx - 1, (int)((at.X + radius - grid.Stock.Min.X) / cell)); i++)
                {
                    double dx = grid.CellX(i) - at.X, dy = grid.CellY(j) - at.Y;
                    if (float.IsNaN(top.Heights[j * grid.Nx + i]) || dx * dx + dy * dy > radius * radius)
                        continue;
                    met[j * grid.Nx + i] = true;
                    most = Math.Max(most, Math.Max(top.Heights[j * grid.Nx + i] - bounds.Min.Z, 0.01));
                }
            }
            return most;
        }

        FixtureHit? Worst(Move move, Reach reach, bool[]? cells)
        {
            // Moves wholly above the fixture or away from it in XY cannot touch it.
            var moveBounds = ArcMath.Bounds(move);
            if (moveBounds.Min.Z >= fixtureTop
                || moveBounds.Max.X < bounds.Min.X - reach.MaxRadius || moveBounds.Min.X > bounds.Max.X + reach.MaxRadius
                || moveBounds.Max.Y < bounds.Min.Y - reach.MaxRadius || moveBounds.Min.Y > bounds.Max.Y + reach.MaxRadius)
                return null;

            FixtureHit? worst = null;
            var points = ArcMath.Tessellate(move, Math.Max(cell / 4, 0.01));
            for (int k = 1; k < points.Count; k++)
            {
                var a = points[k - 1];
                var b = points[k];
                int steps = Math.Max(1, (int)Math.Ceiling(Distance(a, b) / cell));
                for (int s = k == 1 ? 0 : 1; s <= steps; s++)
                {
                    double along = (double)s / steps;
                    var p = a + (b - a) * along;
                    var deepest = p.Z >= fixtureTop ? null : Deepest(grid, top, reach, p, cells);
                    places.Add(((k - 1 + along) / (points.Count - 1), deepest?.Part));
                    if (deepest is (double depth, ToolPart part) && (worst is null || depth > worst.Depth))
                        worst = new FixtureHit(move.Index, move.Line, move.Tool, depth, part, Assumed: part == ToolPart.Spindle);
                }
            }
            return worst;
        }
    }

    /// <summary>The triangles of the pieces that stand in the cells the tool met.</summary>
    private static HashSet<int> Struck(StlMesh fixture, Heightmap grid, PartTop top, bool[] met)
    {
        var struck = new HashSet<int>();
        if (!met.Contains(true))
            return struck;
        var pieces = Enumerable.Range(0, fixture.Triangles.Count).GroupBy(t => fixture.Pieces[t]).Select(g => g.ToArray()).ToList();
        var bounds = pieces.Select(p => p.Aggregate(Bounds3.Empty, (b, t) =>
            b.Include(fixture.Triangles[t].A).Include(fixture.Triangles[t].B).Include(fixture.Triangles[t].C))).ToList();
        var known = new bool[pieces.Count];
        for (int c = 0; c < met.Length && known.Contains(false); c++)
        {
            if (!met[c])
                continue;
            double x = grid.CellX(c % grid.Nx), y = grid.CellY(c / grid.Nx), z = top.Heights[c], margin = grid.Cell;
            var here = Enumerable.Range(0, pieces.Count).Where(p => bounds[p].Max.Z >= z - margin
                && x >= bounds[p].Min.X - margin && x <= bounds[p].Max.X + margin
                && y >= bounds[p].Min.Y - margin && y <= bounds[p].Max.Y + margin).ToList();
            if (here.Count == 0 || here.All(p => known[p]))
                continue;
            // Where the boxes of several pieces overlap, the one whose surface is the top of this cell.
            int nearest = here.Count == 1 ? here[0] : here.MinBy(p => pieces[p].Min(t => Off(fixture.Triangles[t], x, y, z)));
            if (known[nearest])
                continue;
            known[nearest] = true;
            struck.UnionWith(pieces[nearest]);
        }
        return struck;

        // How far a triangle is from being the top at a place; infinite when it is not over it.
        static double Off((Vec3 A, Vec3 B, Vec3 C) t, double x, double y, double z)
        {
            double area = (t.B.X - t.A.X) * (t.C.Y - t.A.Y) - (t.C.X - t.A.X) * (t.B.Y - t.A.Y);
            if (Math.Abs(area) < 1e-12)
                return double.PositiveInfinity;
            double v = ((x - t.A.X) * (t.C.Y - t.A.Y) - (t.C.X - t.A.X) * (y - t.A.Y)) / area;
            double w = ((t.B.X - t.A.X) * (y - t.A.Y) - (x - t.A.X) * (t.B.Y - t.A.Y)) / area;
            return v < -1e-6 || w < -1e-6 || v + w > 1 + 1e-6 ? double.PositiveInfinity
                : Math.Abs(t.A.Z + v * (t.B.Z - t.A.Z) + w * (t.C.Z - t.A.Z) - z);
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
    private static (double Depth, ToolPart Part)? Tilted(Heightmap grid, PartTop top, Move move, PlaneFrame frame, ToolDefinition tool,
        bool[] met, List<(double At, ToolPart? Part)> places)
    {
        var profile = new ToolProfile(tool);
        double bottom = grid.Bottom;
        (double Depth, ToolPart Part)? worst = null, here = null;
        var previous = move.Start;
        var points = Heightmap.Polyline(move, 1).ToList();
        for (int k = 0; k < points.Count; k++)
        {
            var point = points[k];
            int steps = TiltedSweep.Steps(previous, point, frame, grid.Cell);
            var from = previous;
            for (int s = 1; s <= steps; s++)
            {
                var to = Vec3.Lerp(previous, point, (double)s / steps);
                if (profile.Form is { } form)
                {
                    foreach (var (radius, height) in form.Cutter)
                        Check(TiltedSweep.Cylinder(from, to, frame, radius, height), ToolPart.Cutter);
                }
                else
                {
                    Check(TiltedSweep.Cutter(from, to, frame, profile), ToolPart.Cutter);
                }
                if (profile.ShankRadius > profile.Radius + 1e-6)
                    Check(TiltedSweep.Cylinder(from, to, frame, profile.ShankRadius, profile.FluteLength), ToolPart.Shank);
                foreach (var (radius, height) in profile.Shank)
                    Check(TiltedSweep.Cylinder(from, to, frame, radius, height), ToolPart.Shank);
                foreach (var (radius, height) in profile.Holder)
                    Check(TiltedSweep.Cylinder(from, to, frame, radius, height), ToolPart.Holder);
                if (here is null && tool.Nose is var (nose, above))
                    Check(TiltedSweep.Cylinder(from, to, frame, nose, above), ToolPart.Spindle);
                places.Add(((k + (s - 0.5) / steps) / points.Count, here?.Part));
                if (here is { } now && (worst is null || now.Depth > worst.Value.Depth))
                    worst = now;
                here = null;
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
                    if (depth <= 0.01)
                        continue;
                    met[(row + k) * grid.Nx + i] = true;
                    if (here is null || depth > here.Value.Depth)
                        here = (depth, part);
                }
            }
        }
    }

    private static double Distance(Vec3 a, Vec3 b)
    {
        var d = b - a;
        return Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
    }

    /// <summary>How far the fixture stands into the tool at a tip position, and which part it meets; marks the cells it stands in.</summary>
    private static (double Depth, ToolPart Part)? Deepest(Heightmap grid, PartTop top, Reach reach, Vec3 tip, bool[]? met)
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
                if (depth <= 0.01)
                    continue;
                if (met is not null)
                    met[j * grid.Nx + i] = true;
                if (best is null || depth > best.Value.Depth)
                    best = (depth, part);
            }
        }
        return best;
    }

    /// <summary>The tool and holder from the side: for a distance from the axis, the lowest height above the tip they reach out that far.</summary>
    private sealed class Reach
    {
        private readonly List<ProfilePoint> _profile;

        public Reach(ToolDefinition tool, bool nose)
        {
            _profile = tool.Profile().OrderBy(p => p.Z).ToList();
            if (nose && tool.Nose is var (radius, bottom))
                _profile.AddRange([new(0, bottom, ToolPart.Spindle), new(radius, bottom, ToolPart.Spindle), new(radius, bottom + 100, ToolPart.Spindle)]);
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
