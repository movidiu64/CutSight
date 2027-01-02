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
/// <param name="IfProbeGoesOn">On a probing move, where the probe may have touched the stock before, and stopped.</param>
public sealed record FixtureHit(int MoveIndex, int Line, int Tool, double Depth, ToolPart Part, bool IfEachAxis = false, bool Tailstock = false, bool Chuck = false, bool SecondChuck = false, bool Assumed = false, bool Table = false, bool IfProbeGoesOn = false)
{
    /// <summary>It happens with what is known; otherwise it is only possible.</summary>
    public bool IsCertain => !IfEachAxis && !Assumed && !IfProbeGoesOn;
}

/// <summary>What <see cref="FixtureCheck.Run"/> found.</summary>
/// <param name="Contacts">Where along the path the tool stands in the fixture.</param>
/// <param name="Struck">The triangles of the fixture that belong to a piece the tool runs into (a clamp, a jaw), by index.</param>
public sealed record FixtureRun(IReadOnlyList<FixtureHit> Hits, IReadOnlyList<Contact> Contacts, IReadOnlySet<int> Struck);

/// <summary>
/// The fixture (vise, clamps, plate), from sizes or an STL, against the revolved profile of tool and holder along every move. For a tool
/// the fixture is taken as solid from its lowest point up to its top, which suits jaws and clamps; a wire is held against its real
/// shape, at the height where it passes it.
/// </summary>
public static class FixtureCheck
{
    /// <summary>How far a tool goes on along something it stands in, mm: only how deep it is changes there.</summary>
    private const double Inside = 0.25;

    /// <summary>The same beside something it touches: a corner that it cuts off within less than this is not seen.</summary>
    private const double Beside = 0.05;

    public static IReadOnlyList<FixtureHit> Check(Toolpath toolpath, StlMesh fixture, CancellationToken cancel = default) =>
        Run(toolpath, fixture, cancel).Hits;

    /// <summary>All that holds the part on a mill. A chuck is round and turns with the part, so it is not seen from above but as it is.</summary>
    /// <param name="more">The shape of an STL, or what CAM wrote.</param>
    /// <returns>The pieces that are hit are those of <see cref="SimpleFixture.Mesh"/>, with the table as <see cref="SimpleFixture.OnDisc"/> puts it.</returns>
    public static FixtureRun Run(Toolpath toolpath, SimpleFixture fixture, StockBox? stock, StlMesh? more = null, CancellationToken cancel = default)
    {
        var flat = fixture.OnTable.Mesh(stock, more);
        var run = flat is null ? new FixtureRun([], [], new HashSet<int>()) : Run(toolpath, flat, cancel, stock);
        int before = flat?.Triangles.Count ?? 0;
        if (fixture.Chuck is { AlongX: true } chuck)
        {
            run = With(run, TableChuck.Run(toolpath, chuck, stock, cancel), before);
            before = fixture.Mesh(stock, more, toolpath.TurnedTable)?.Triangles.Count ?? before;
        }
        // The table by itself: what stands on it reaches down to it, but it does not reach up to that.
        if (SimpleFixture.DiscMesh(toolpath.TableDisc) is { } disc && Run(toolpath, disc, cancel, stock) is var under)
            run = With(run, under with { Hits = [.. under.Hits.Select(h => h with { Table = true })] }, before);
        return run;

        static FixtureRun With(FixtureRun run, FixtureRun more, int before) =>
            new([.. run.Hits.Concat(more.Hits).OrderBy(h => h.MoveIndex)], [.. run.Contacts.Concat(more.Contacts).OrderBy(c => c.MoveIndex)],
                run.Struck.Concat(more.Struck.Select(t => t + before)).ToHashSet());
    }

    /// <summary>The moves that run into the fixture, where along them, and the pieces of the fixture they hit.</summary>
    /// <param name="stock">The stock at the start: where a probe may touch it. Without one a contact on a probing move is only a possible one.</param>
    public static FixtureRun Run(Toolpath toolpath, StlMesh fixture, CancellationToken cancel = default, StockBox? stock = null)
    {
        var hits = new List<FixtureHit>();
        var contacts = new List<Contact>();
        if (fixture.Triangles.Count == 0 || fixture.Bounds.IsEmpty)
            return new FixtureRun(hits, contacts, new HashSet<int>());

        var solid = new FixtureSolid(fixture);
        var bounds = fixture.Bounds;
        double fixtureTop = bounds.Max.Z;
        var profiles = new Dictionary<(ToolDefinition, bool), ToolReach>();
        var met = new HashSet<int>(); // the triangles that a tool stands in
        var places = new List<(double At, ToolPart? Part)>();
        var known = new Dictionary<(int Line, int Tool, bool IfEachAxis, bool Assumed, bool IfProbeGoesOn), int>();
        LeaningCheck? leaning = null;
        // How far the tool can still go before it could be nearer to the fixture than touching it.
        double free = 0;
        (ToolReach? Reach, Vec3 At) before = default;

        foreach (var move in toolpath.Moves)
        {
            cancel.ThrowIfCancellationRequested();
            if (move is { NotCutting: true, WithoutPower: false, Probes: false })
                continue;
            if (toolpath.IsWireEdm)
            {
                Wire(move);
                continue;
            }
            var tool = toolpath.ToolFor(move);
            if (move.Frame is { } frame && !IsUpright(frame))
            {
                places.Clear();
                leaning ??= new LeaningCheck(fixture, solid);
                if (leaning.Along(move, frame, tool, met, places) is var (deep, part))
                {
                    bool goesOn = move.Probes && places.Find(p => p.Part is not null).At >= ProbeCheck.MayStop(move, stock, tool.Diameter / 2);
                    Report(new FixtureHit(move.Index, move.Line, tool.Number, deep, part, Assumed: part == ToolPart.Spindle, IfProbeGoesOn: goesOn));
                    contacts.AddRange(Contact.Along(move.Index, places).Select(c => c with { IfProbeGoesOn = goesOn }));
                }
                before = default;
                continue;
            }

            // The wide nose of the spindle is only looked at where it comes down that far.
            bool nose = tool.Nose is var (_, bottom) && ArcMath.Bounds(move).Min.Z + bottom < fixtureTop;
            if (!profiles.TryGetValue((tool, nose), out var reach))
                profiles[(tool, nose)] = reach = new ToolReach(tool, nose);
            if (move.Probes)
            {
                Probe(move, tool, reach, nose);
                before = default;
                continue;
            }
            if (!ReferenceEquals(before.Reach, reach) || !before.At.ApproximatelyEquals(move.Start))
                free = 0;
            before = (reach, move.End);

            places.Clear();
            var worst = Worst(move, reach, met, ref free);
            if (worst is not null)
                contacts.AddRange(Contact.Along(move.Index, places));
            // Clear on the straight line: the other way the rapid may take.
            if (worst is null && toolpath.OtherRapid(move.Index) is { } pieces)
            {
                foreach (var piece in pieces)
                {
                    places.Clear();
                    double none = 0;
                    if (Worst(piece, reach, null, ref none) is not { } other)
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
        return new FixtureRun(hits, contacts, Struck());

        // A cycle has many moves on its line: the deepest one stands for them.
        void Report(FixtureHit hit)
        {
            var key = (hit.Line, hit.Tool, hit.IfEachAxis, hit.Assumed, hit.IfProbeGoesOn);
            if (known.TryAdd(key, hits.Count))
                hits.Add(hit);
            else if (known[key] is var same && hit.Depth > hits[same].Depth)
                hits[same] = hit;
        }

        // A probing move: what is above the tip, until the tip touches the fixture. From where it may have touched the stock on, a contact is only possible.
        void Probe(Move move, ToolDefinition tool, ToolReach whole, bool nose)
        {
            var moveBounds = ArcMath.Bounds(move);
            if (moveBounds.Min.Z >= fixtureTop)
                return;
            ToolReach tip = new(tool, nose: false, tip: true), above = new(tool, nose, tip: false);
            double length = move.Length, mayStop = ProbeCheck.MayStop(move, stock, tool.Diameter / 2) * length;
            FixtureHit? certain = null, possible = null;
            places.Clear();
            for (double at = 0; ;)
            {
                var place = ToolpathTimeline.PointAt(move, at / length);
                double away = solid.Away(whole, place).Distance - FixtureSolid.Fine;
                if (away <= 0 && solid.Deepest(tip, place, null) is not null)
                    break;
                bool goesOn = at >= mayStop;
                (double Depth, ToolPart Part)? deepest = away > 0 ? null : solid.Deepest(above, place, goesOn ? null : met);
                if (deepest is var (depth, part) && (goesOn ? possible : certain) is var worst && (worst is null || depth > worst.Depth))
                {
                    var hit = new FixtureHit(move.Index, move.Line, move.Tool, depth, part, Assumed: part == ToolPart.Spindle, IfProbeGoesOn: goesOn);
                    (certain, possible) = goesOn ? (certain, hit) : (hit, possible);
                }
                places.Add((at / length, deepest?.Part));
                if (at >= length)
                    break;
                at = Math.Min(length, at + Math.Max(away, Beside));
            }
            if ((certain ?? possible) is not { } told)
                return;
            Report(told);
            contacts.AddRange(Contact.Along(move.Index, places).Select(c => c with { IfProbeGoesOn = told.IfProbeGoesOn }));
        }

        // All triangles of the pieces that were met.
        HashSet<int> Struck()
        {
            var pieces = met.Select(t => fixture.Pieces[t]).ToHashSet();
            return pieces.Count == 0 ? [] : Enumerable.Range(0, fixture.Triangles.Count).Where(t => pieces.Contains(fixture.Pieces[t])).ToHashSet();
        }

        void Wire(Move move)
        {
            var wire = new WireLine(toolpath, move.Index, bounds);
            double radius = Math.Max(wire.Radius - Math.Min(MaterialSimulation.CollisionTolerance, wire.Radius / 4), 1e-3);
            var through = new HashSet<int>();
            places.Clear();
            bool swung = false;
            foreach (var (swing, at, away) in wire.Places(Beside, Inside, (from, to) => solid.AwayFromLine(from, to, radius, through) - radius))
            {
                if (swing)
                    swung |= away < 0;
                else
                    places.Add((at, away < 0 ? ToolPart.Cutter : null));
            }
            if (swung)
                places.Add((1, ToolPart.Cutter));
            if (through.Count == 0)
                return;
            met.UnionWith(through);
            contacts.AddRange(Contact.Along(move.Index, places));
            double height = through.Max(t => Math.Max(fixture.Triangles[t].A.Z, Math.Max(fixture.Triangles[t].B.Z, fixture.Triangles[t].C.Z))) - bounds.Min.Z;
            Report(new FixtureHit(move.Index, move.Line, move.Tool, Math.Max(height, 0.01), ToolPart.Cutter));
        }

        FixtureHit? Worst(Move move, ToolReach reach, HashSet<int>? struck, ref double free)
        {
            double length = move.Length;
            if (free > length)
            {
                free -= length;
                return null;
            }
            // Moves wholly above the fixture or away from it in XY cannot touch it.
            var moveBounds = ArcMath.Bounds(move);
            if (moveBounds.Min.Z >= fixtureTop
                || moveBounds.Max.X < bounds.Min.X - reach.MaxRadius || moveBounds.Min.X > bounds.Max.X + reach.MaxRadius
                || moveBounds.Max.Y < bounds.Min.Y - reach.MaxRadius || moveBounds.Min.Y > bounds.Max.Y + reach.MaxRadius)
            {
                free = 0;
                return null;
            }

            FixtureHit? worst = null;
            double at = 0;
            while (true)
            {
                var tip = length > 0 ? ToolpathTimeline.PointAt(move, at / length) : move.End;
                double away = solid.Away(reach, tip).Distance - FixtureSolid.Fine, next = Math.Max(away, Beside);
                var deepest = away > 0 ? null : solid.Deepest(reach, tip, struck);
                if (deepest is var (depth, part))
                {
                    next = Inside;
                    if (worst is null || depth > worst.Depth)
                        worst = new FixtureHit(move.Index, move.Line, move.Tool, depth, part, Assumed: part == ToolPart.Spindle);
                }
                places.Add((length > 0 ? at / length : 1, deepest?.Part));
                if (at >= length)
                {
                    free = Math.Max(0, away);
                    return worst;
                }
                at = Math.Min(length, at + next);
            }
        }
    }

    /// <summary>The tool stands upright on the part, though the program has turned its axes or its plane.</summary>
    internal static bool IsUpright(PlaneFrame frame) => frame.Z.Z > 0 && Math.Abs(frame.Z.X) < 1e-9 && Math.Abs(frame.Z.Y) < 1e-9;
}
