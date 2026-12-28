using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>Where the shank of a tool has next to no room beside the stock.</summary>
/// <param name="Distance">Between the two, mm; 0 when they touch.</param>
/// <param name="Diameter">Of the shank at that place.</param>
public sealed record TightShank(int Tool, int MoveIndex, int Line, double Distance, double Diameter);

/// <summary>
/// Shanks and necks that go along a wall without running into it: a neck of 12 in a slot of 12. The columns of the stock cannot tell that
/// from a little room, so they only say where to look; how near the wall is comes from the paths of the tools (<see cref="StockProbe"/>).
/// </summary>
internal static class ShankClearance
{
    /// <summary>With less room than this (mm) on one side a tool that bends or runs out a little rubs.</summary>
    public const double Tight = 0.1;

    /// <summary>Nearer than this it touches.</summary>
    public const double Touching = MaterialSimulation.CollisionTolerance;

    private const double AlongShank = 0.5; // between the heights that are looked at, mm

    /// <summary>The tightest place of each operation, when it is too tight. None for one whose shank runs into the material: that is told already.</summary>
    public static IReadOnlyList<TightShank> Find(StockRun run, CancellationToken cancel = default)
    {
        var path = run.Toolpath;
        var found = new List<TightShank>();
        if (path.IsWireEdm || path.IsTurning)
            return found;
        Heightmap? map = null;
        int at = 0;
        foreach (var operation in path.Operations)
        {
            if (operation.FirstMove < 0 || operation.LastMove < operation.FirstMove)
                continue;
            var tool = path.ToolFor(path.Moves[operation.FirstMove]);
            var shank = ShankOf(tool);
            double lowest = shank.Count == 0 ? 0 : shank[0].Bottom;
            if (shank.Count == 0 || run.AllCollisions.Any(c => c.Kind == CollisionKind.Shank && !c.IfEachAxis && c.MoveIndex >= operation.FirstMove && c.MoveIndex <= operation.LastMove)
                || !Enumerable.Range(operation.FirstMove, operation.LastMove - operation.FirstMove + 1).Any(i => IsInReach(path.Moves[i], lowest, run.Stock)))
                continue;

            // The stock as the operation leaves it: what stands then beside the shank stood there all along.
            int end = operation.LastMove + 1;
            var (saved, state) = run.Saved.LastOrDefault(s => s.Key <= end);
            if (map is null || saved > at)
                (map, at) = state.State is null ? (new Heightmap(run.Stock, run.Cells), 0) : (run.At(state.State), saved);
            for (; at < end; at++)
            {
                if ((at & 63) == 0)
                    cancel.ThrowIfCancellationRequested();
                if (!path.Moves[at].NotCutting)
                    WireTaperCut.Cut(map, path, at, run.Operations[at]);
            }
            if (new Look(path, map, end, shank).Along(operation, cancel) is { } tight)
                found.Add(tight);
        }
        return found;
    }

    /// <summary>
    /// The shank without what is as wide as the cutter: that runs along the walls the tool has cut itself, as on every end mill.
    /// </summary>
    private static IReadOnlyList<FormSlab> ShankOf(ToolDefinition tool)
    {
        double flutes = tool.EffectiveFluteLength, stickOut = tool.EffectiveStickOut, cutter = tool.CuttingRadius;
        if (tool.Shape == ToolShape.Wire || tool.Turning is not null || flutes >= stickOut - 1e-9)
            return [];
        IReadOnlyList<FormSlab> all = tool.Form is { } form ? form.Between(flutes, stickOut)
            : [new FormSlab(flutes, stickOut, tool.EffectiveShankDiameter / 2, tool.EffectiveShankDiameter / 2)];
        return [.. all.Where(s => s.Top - s.Bottom > 1e-6 && !(IsAsWide(s.RadiusBottom) && IsAsWide(s.RadiusTop)))];

        bool IsAsWide(double radius) => Math.Abs(radius - cutter) <= Tight;
    }

    private static bool IsInReach(Move move, double lowest, StockBox stock) => !move.NotCutting
        && (move.Frame is not null || Math.Min(move.End.Z, move.IsArc ? ArcMath.Bounds(move).Min.Z : move.Start.Z) + lowest < stock.Max.Z);

    /// <summary>A height on the shank, and how thick it is there.</summary>
    private readonly record struct Ring(double Height, double Radius);

    private sealed class Look(Toolpath path, Heightmap map, int moves, IReadOnlyList<FormSlab> shank)
    {
        private readonly StockProbe _probe = new(path, map, moves);
        private readonly List<List<Ring>> _slabs = [.. shank.Select(Rings)];
        private readonly double _lowest = shank[0].Bottom, _widest = shank.Max(s => Math.Max(s.RadiusBottom, s.RadiusTop));
        private readonly double _step = Math.Max(map.Cell, 0.2);
        private TightShank? _tightest;

        public TightShank? Along(Operation operation, CancellationToken cancel)
        {
            (double X, double Y)? before = null; // the way it came
            double skip = 0;
            for (int i = operation.FirstMove; i <= operation.LastMove && _tightest is not { Distance: 0 }; i++)
            {
                if ((i & 63) == 0)
                    cancel.ThrowIfCancellationRequested();
                var move = path.Moves[i];
                if (!IsInReach(move, _lowest, map.Stock))
                {
                    before = null;
                    continue;
                }
                var from = InPlane(move, move.Start);
                foreach (var point in Heightmap.Polyline(move, 1))
                {
                    var to = InPlane(move, point);
                    double dx = to.X - from.X, dy = to.Y - from.Y, length = Math.Sqrt(dx * dx + dy * dy);
                    if (length < 1e-6)
                    {
                        // Up or down: all round, at the lower end.
                        Round(i, from.Z < to.Z ? from : to);
                        before = null;
                    }
                    else
                    {
                        var way = (X: dx / length, Y: dy / length);
                        if (before is not { } last || last.X * way.X + last.Y * way.Y < 0.995)
                        {
                            Round(i, from);
                            skip = 0;
                        }
                        // Between the ends only what is square to the way can be nearest.
                        for (; skip <= length; skip += _step)
                        {
                            var place = Vec3.Lerp(from, to, skip / length);
                            At(i, place, -way.Y, way.X);
                            At(i, place, way.Y, -way.X);
                        }
                        skip -= length;
                        before = way;
                    }
                    from = to;
                }
                // Where the next move does not go on the same way it is looked at all round from there; the last one ends here.
                if (i == operation.LastMove || !IsInReach(path.Moves[i + 1], _lowest, map.Stock))
                    Round(i, from);
            }
            return _tightest;
        }

        private static Vec3 InPlane(Move move, Vec3 p) => move.Frame is { } frame ? frame.ToPlane(p) : p;

        private void Round(int move, Vec3 place)
        {
            // So many that between two of them the wall is no more than a few microns nearer.
            int count = (int)Math.Clamp(Math.Ceiling(Math.PI / Math.Acos(1 - Math.Min(0.005 / _widest, 0.5))), 8, 360) / 4 * 4 + 4;
            for (int k = 0; k < count; k++)
            {
                var (sin, cos) = Math.SinCos(2 * Math.PI * k / count);
                At(move, place, cos, sin);
            }
        }

        /// <summary>Looks out from the axis in one direction, at every height of the shank.</summary>
        private void At(int index, Vec3 place, double x, double y)
        {
            var frame = path.Moves[index].Frame;
            foreach (var slab in _slabs)
            {
                // The columns say at which heights there is a wall; of those next to each other the ends and the middle are looked at closely.
                for (int k = 0; k < slab.Count; k++)
                {
                    if (!IsNear(slab[k]))
                        continue;
                    int first = k;
                    while (k + 1 < slab.Count && IsNear(slab[k + 1]))
                        k++;
                    Closely(slab[first]);
                    if (k > first) Closely(slab[k]);
                    if (k > first + 1) Closely(slab[(first + k) / 2]);
                }
            }

            Vec3 Point(in Ring ring, double beside)
            {
                double r = ring.Radius + beside;
                var p = new Vec3(place.X + x * r, place.Y + y * r, place.Z + ring.Height);
                return frame is null ? p : frame.ToPart(p);
            }

            bool IsNear(in Ring ring) => (frame is not null || place.Z + ring.Height < map.Top) && (IsSolid(Point(ring, Tight)) || IsSolid(Point(ring, Tight + map.Cell)));

            bool IsSolid(Vec3 p) => map.CellAt(p.X, p.Y) is (int i, int j) && map.SolidAt(i, j, p.Z);

            void Closely(in Ring ring)
            {
                if (_tightest is { Distance: 0 } touching)
                {
                    // Told with the widest place that touches: a cone has others just under it.
                    if (2 * ring.Radius > touching.Diameter + 1e-6 && _probe.IsMaterial(Point(ring, Touching)))
                        _tightest = touching with { Diameter = 2 * ring.Radius };
                    return;
                }
                double most = _tightest?.Distance ?? Tight;
                if (!_probe.IsMaterial(Point(ring, most - 1e-3)))
                    return;
                double free = 0, solid = most;
                if (_probe.IsMaterial(Point(ring, Touching)))
                {
                    solid = 0;
                }
                else
                {
                    free = Touching;
                    while (solid - free > 1e-3)
                    {
                        double middle = (free + solid) / 2;
                        if (_probe.IsMaterial(Point(ring, middle))) solid = middle;
                        else free = middle;
                    }
                }
                var move = path.Moves[index];
                _tightest = new TightShank(move.Tool, index, move.Line, solid, 2 * ring.Radius);
            }
        }

        private static List<Ring> Rings(FormSlab slab)
        {
            // A little inside its ends: there the next step begins, or the cutter.
            double inside = Math.Min(0.01, (slab.Top - slab.Bottom) / 4), low = slab.Bottom + inside, high = slab.Top - inside;
            int count = Math.Max(1, (int)Math.Ceiling((high - low) / AlongShank));
            return [.. Enumerable.Range(0, count + 1).Select(k => low + (high - low) * k / count).Select(h =>
                new Ring(h, slab.RadiusBottom + (slab.RadiusTop - slab.RadiusBottom) * (h - slab.Bottom) / (slab.Top - slab.Bottom)))];
        }
    }
}
