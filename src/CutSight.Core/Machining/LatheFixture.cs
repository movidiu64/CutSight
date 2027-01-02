using System.Text.Json.Serialization;
using CutSight.Core.Geometry;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>A chuck that holds the bar from outside, as it is seen by the tool: that of a lathe, or that of the rotary table of a mill. Sizes in mm.</summary>
/// <param name="Diameter">Outside diameter, over everything that turns with it.</param>
/// <param name="Face">Z of its foremost point: the end of the jaws, in program coordinates. X where it lies along X.</param>
/// <param name="JawLength">How far the jaws stand out of the body; null: the chuck counts as one round piece.</param>
/// <param name="JawDiameter">Diameter over the jaws where they are smaller than the body.</param>
public sealed record Chuck(double Diameter, double Face, double? JawLength = null, double? JawDiameter = null)
{
    /// <summary>On a mill: it lies along X, on the rotary table.</summary>
    public bool AlongX { get; init; }

    /// <summary>One along X holds the end of the bar at the right, towards +X; otherwise the one at the left.</summary>
    public bool AtRight { get; init; }

    /// <summary>How thick the body behind the jaws is; null: it is drawn and checked as <see cref="UsualBody"/>.</summary>
    public double? Body { get; init; }

    /// <summary>The second spindle of a lathe: the diameter between its jaws, found from the program; null while that is not known.</summary>
    [JsonIgnore]
    public double? Holds { get; init; }

    /// <summary>A body that nobody measured, mm.</summary>
    public const double UsualBody = 60;

    public bool IsValid => double.IsFinite(Face) && Diameter > 0 && Body is not <= 0 && JawLength is not <= 0 && JawDiameter is not <= 0 && (JawDiameter is null || JawLength is not null);
}

/// <summary>A tailstock whose centre stands in the face of the part. Sizes in mm.</summary>
/// <param name="Rest">Z of the face that the centre stands in, in program coordinates.</param>
/// <param name="Diameter">Diameter of the centre's body, or of the quill.</param>
/// <param name="Length">From the face to where that body begins: up to there it is a point of 60°.</param>
public sealed record Tailstock(double Rest, double Diameter, double Length)
{
    public bool IsValid => double.IsFinite(Rest) && Diameter > 0 && Length > 0;
}

/// <summary>What holds the part on a lathe, as round pieces about the spindle: a convex outline each, drawn all round or in three jaws.</summary>
internal static class LatheFixture
{
    /// <summary>How much of a tailstock is drawn behind what matters.</summary>
    private const double Behind = 60;

    /// <summary>How deep the point stands in its centre hole: assumed, and only for its drawing and the narrow end of the point.</summary>
    private const double InCentreHole = 4;

    private const int Sides = 72;

    /// <summary>What a piece belongs to.</summary>
    public enum Part { Chuck, Tailstock, SecondChuck }

    /// <summary>One round piece: its outline over the axis, and whether it is there only at the jaws.</summary>
    public sealed record Piece(IReadOnlyList<TurnPoint> Outline, bool Jaws, Part Of);

    /// <summary>
    /// Whether a piece is there, with a second spindle; without one all of them are. The second chuck is left out until it has come to the part, for its
    /// place is not told before.
    /// </summary>
    public static bool IsThere(Part part, SpindleStage? stage) => part switch
    {
        Part.Chuck => stage is not { NoMain: true },
        Part.SecondChuck => stage is { Second: true } or { Taken: true },
        _ => stage is null or { Second: false, Main: true },
    };

    public static IReadOnlyList<Piece> Pieces(SimpleFixture fixture, StockBox? bar)
    {
        var pieces = new List<Piece>();
        if (fixture.Chuck is { IsValid: true } chuck)
        {
            // The hole through it is not known: as wide as the bar, so that a drill through the part is not in the chuck.
            double hole = (bar?.Diameter ?? 0) / 2, body = chuck.Diameter / 2, jaws = (chuck.JawDiameter ?? chuck.Diameter) / 2, from = chuck.Face - (chuck.JawLength ?? 0);
            if (chuck.JawLength is not null && jaws > hole)
                pieces.Add(new(Ring(from, chuck.Face, hole, jaws), true, Part.Chuck));
            if (body > hole)
                pieces.Add(new(Ring(from - (chuck.Body ?? Chuck.UsualBody), from, hole, body), false, Part.Chuck));
        }
        if (fixture.Tailstock is { IsValid: true } tail)
        {
            double tip = tail.Rest - InCentreHole, end = tail.Rest + tail.Length, wide = Math.Min(tail.Diameter / 2, (end - tip) * Math.Tan(Math.PI / 6));
            double full = tip + wide / Math.Tan(Math.PI / 6);
            pieces.Add(new(full < end - 1e-6 ? [new(tip, 0), new(end, 0), new(end, wide), new(full, wide)] : [new(tip, 0), new(end, 0), new(end, wide)], false, Part.Tailstock));
            pieces.Add(new(Ring(end, end + Behind, 0, tail.Diameter / 2), false, Part.Tailstock));
        }
        if (fixture.SecondChuck is { IsValid: true } second)
        {
            double body = second.Diameter / 2, jaws = (second.JawDiameter ?? second.Diameter) / 2, from = second.Face + (second.JawLength ?? 0);
            double hole = Math.Min((bar?.Diameter ?? 0) / 2, 0.6 * Math.Min(jaws, body)), between = second.Holds / 2 ?? hole;
            if (second.JawLength is not null && jaws > between)
                pieces.Add(new(Ring(second.Face, from, between, jaws), true, Part.SecondChuck));
            if (body > hole)
                pieces.Add(new(Ring(from, from + (second.Body ?? Chuck.UsualBody), hole, body), false, Part.SecondChuck));
        }
        return pieces;
    }

    private static IReadOnlyList<TurnPoint> Ring(double from, double to, double inner, double outer) => [new(from, inner), new(to, inner), new(to, outer), new(from, outer)];

    /// <summary>The same pieces, lying along X about the axis of a rotary table.</summary>
    /// <param name="way">1 when the chuck is at the left and its bar goes towards +X, −1 the other way.</param>
    public static StlMesh? LyingMesh(IReadOnlyList<Piece> pieces, double y, double z, int way) =>
        Mesh(pieces, p => way > 0 ? new Vec3(p.Z, y + p.X, z + p.Y) : new Vec3(-p.Z, y + p.Y, z + p.X));

    /// <summary>The pieces for the drawing. The quarter towards the viewer, which a section takes out of the part, holds no jaw.</summary>
    /// <param name="place">Where a point about the Z axis goes; null: it stays.</param>
    public static StlMesh? Mesh(IReadOnlyList<Piece> pieces, Func<Vec3, Vec3>? place = null)
    {
        var triangles = new List<(Vec3, Vec3, Vec3)>();
        var owner = new List<int>();
        for (int k = 0; k < pieces.Count; k++)
        {
            foreach (var (from, to) in pieces[k].Jaws ? new[] { (91, 119), (211, 239), (331, 359) } : [(0, 360)])
                Turn(pieces[k].Outline, from * Math.PI / 180, to * Math.PI / 180, triangles);
            while (owner.Count < triangles.Count)
                owner.Add(k);
        }
        if (place is not null)
            triangles = [.. triangles.Select(t => (place(t.Item1), place(t.Item2), place(t.Item3)))];
        return triangles.Count == 0 ? null : new StlMesh(triangles, [.. owner]);
    }

    /// <summary>The pieces of one spindle, at their first places, with what a tool runs into in them.</summary>
    /// <param name="struck">The triangles that it runs into in the shape of all pieces.</param>
    public static (StlMesh? Mesh, IReadOnlySet<int> Struck) MeshOf(IReadOnlyList<Piece> pieces, bool second, bool tailstock, IReadOnlySet<int>? struck)
    {
        var triangles = new List<(Vec3, Vec3, Vec3)>();
        var (owner, hit) = (new List<int>(), new HashSet<int>());
        int before = 0;
        for (int k = 0; k < pieces.Count; k++)
        {
            var own = Mesh([pieces[k]])?.Triangles ?? [];
            if (pieces[k].Of switch { Part.SecondChuck => second, Part.Tailstock => !second && tailstock, _ => !second })
            {
                hit.UnionWith(Enumerable.Range(0, own.Count).Where(i => struck?.Contains(before + i) == true).Select(i => triangles.Count + i));
                triangles.AddRange(own);
                owner.AddRange(Enumerable.Repeat(k, own.Count));
            }
            before += own.Count;
        }
        return (triangles.Count == 0 ? null : new StlMesh(triangles, [.. owner]), hit);
    }

    private static void Turn(IReadOnlyList<TurnPoint> outline, double from, double to, List<(Vec3, Vec3, Vec3)> triangles)
    {
        bool whole = to - from > 6.28;
        int steps = Math.Max(2, (int)Math.Ceiling((to - from) / Math.Tau * Sides));
        var middle = new TurnPoint(outline.Average(p => p.Z), outline.Average(p => p.R));
        Vec3 At(TurnPoint p, double angle) => new(p.R * Math.Cos(angle), p.R * Math.Sin(angle), p.Z);
        for (int i = 0; i < steps; i++)
        {
            double a = from + (to - from) * i / steps, b = from + (to - from) * (i + 1) / steps;
            var inside = At(middle, (a + b) / 2);
            for (int k = 0; k < outline.Count; k++)
            {
                var (p, q) = (outline[k], outline[(k + 1) % outline.Count]);
                Add(At(p, a), At(q, a), At(q, b), inside);
                Add(At(p, a), At(q, b), At(p, b), inside);
            }
        }
        for (int k = 1; k + 1 < outline.Count && !whole; k++)
        {
            Add(At(outline[0], from), At(outline[k], from), At(outline[k + 1], from), At(middle, (from + to) / 2));
            Add(At(outline[0], to), At(outline[k], to), At(outline[k + 1], to), At(middle, (from + to) / 2));
        }

        // Turned so that it looks away from the inside; without those that have no area, at the axis.
        void Add(Vec3 p, Vec3 q, Vec3 r, Vec3 inside)
        {
            var (u, v, away) = (q - p, r - p, p - inside);
            var normal = new Vec3(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
            if (normal.Length < 1e-9)
                return;
            triangles.Add(normal.X * away.X + normal.Y * away.Y + normal.Z * away.Z >= 0 ? (p, q, r) : (p, r, q));
        }
    }
}

/// <summary>The tools of a lathe against its chuck and tailstock, in the plane of the moves.</summary>
public static class LatheFixtureCheck
{
    /// <param name="fixture">With a chuck or a tailstock.</param>
    /// <param name="bar">What the chuck holds.</param>
    public static FixtureRun Run(Toolpath toolpath, SimpleFixture fixture, StockBox? bar, CancellationToken cancel = default)
    {
        var pieces = LatheFixture.Pieces(fixture.On(toolpath, bar), bar);
        var hits = new List<FixtureHit>();
        var contacts = new List<Contact>();
        var met = new HashSet<int>();
        var known = new Dictionary<(int, int, bool, bool, bool, bool, bool), int>();
        // Below the axis too: a drill and the bar of a boring tool reach over it.
        var solids = pieces.SelectMany((p, k) => new[] { (Outline: p.Outline, k, p.Of), (p.Outline.Select(q => q with { R = -q.R }).Reverse().ToList(), k, p.Of) }).ToList();
        SpindleStage? stage = null;
        (double Main, double Second) before = default, after = default;
        for (int i = 0; i < toolpath.Moves.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var move = toolpath.Moves[i];
            stage = toolpath.StageAt(i);
            // Once the part is in the second spindle, the tools of the main one still have to get past both chucks.
            if (move.Carried || (move.NotCutting && !move.Probes && move.Slides <= 0 && !(stage is { Taken: true } && move.Second is null)))
                continue;
            (before, after) = (toolpath.PlacesAt(i, 0), toolpath.PlacesAt(i, 1));
            bool noTail = toolpath.ModeOf(move) is { TailstockBack: true };
            var tool = toolpath.ToolFor(move);
            var parts = TurnedStock.PartsOf(tool);
            // A driven tool across the axis reaches outwards, not along Z.
            if (move.Driven is { Radial: true })
                parts = [.. parts.Select(p => ((IReadOnlyList<TurnPoint>)[.. p.Shape.Select(q => new TurnPoint(q.R, q.Z)).Reverse()], p.Part))];
            // What is only assumed of the tool counts where all that is known of it is clear.
            if (!Look(i, move, parts, noTail, assumed: false) && TurnedStock.AssumedPartsOf(tool) is { Count: > 0 } drawn)
                Look(i, move, drawn, noTail, assumed: true);
        }
        var mesh = LatheFixture.Mesh(pieces);
        return new FixtureRun(hits, contacts, mesh is null ? new HashSet<int>() : Enumerable.Range(0, mesh.Triangles.Count).Where(t => met.Contains(mesh.Pieces[t])).ToHashSet());

        bool Look(int i, Move move, IReadOnlyList<(IReadOnlyList<TurnPoint> Shape, ToolPart Part)> parts, bool noTail, bool assumed)
        {
            if (move.Probes)
                return Probe(i, move, parts, noTail, assumed);
            var (depth, part, struck) = Deepest(move, parts, 0, 1, noTail, met, assumed);
            if (depth > 0)
            {
                Report(new FixtureHit(i, move.Line, move.Tool, depth, part, Tailstock: struck == LatheFixture.Part.Tailstock, SecondChuck: struck == LatheFixture.Part.SecondChuck, Assumed: assumed));
                int stretches = (int)Math.Clamp(Math.Ceiling(move.Paced / 0.5), 1, 64);
                contacts.AddRange(Contact.Along(i, [.. Enumerable.Range(0, stretches).Select(k =>
                    ((k + 0.5) / stretches, Deepest(move, parts, (double)k / stretches, (k + 1.0) / stretches, noTail, null, assumed) is { Depth: > 0 } at ? (ToolPart?)at.Part : null))]));
                return true;
            }
            bool any = false;
            if (toolpath.OtherRapid(i) is { } other)
            {
                foreach (var piece in other)
                {
                    if (Deepest(piece, parts, 0, 1, noTail, null, assumed) is not { Depth: > 0 } at)
                        continue;
                    Report(new FixtureHit(i, move.Line, move.Tool, at.Depth, at.Part, IfEachAxis: true, at.Of == LatheFixture.Part.Tailstock, SecondChuck: at.Of == LatheFixture.Part.SecondChuck, Assumed: assumed));
                    any = true;
                    contacts.Add(new Contact(i, 0, 1, at.Part, [piece.Start, piece.End]));
                }
            }
            return any;
        }

        // What is above the tip of a probe, until the tip touches the chuck or the tailstock.
        bool Probe(int i, Move move, IReadOnlyList<(IReadOnlyList<TurnPoint> Shape, ToolPart Part)> parts, bool noTail, bool assumed)
        {
            var tip = TurnedStock.PartsOf(toolpath.ToolFor(move)).Where(p => p.Part == ToolPart.Cutter).ToList();
            var above = parts.Where(p => p.Part != ToolPart.Cutter).ToList();
            int count = ProbeCheck.PiecesOf(move);
            double mayStop = ProbeCheck.MayStop(move, bar, 0);
            var places = new List<(double At, ToolPart? Part)>();
            FixtureHit? worst = null;
            for (int k = 0; k < count; k++)
            {
                double from = (double)k / count, to = (k + 1.0) / count;
                if (Deepest(move, tip, from, to, noTail, null, false).Depth > 0)
                    break;
                bool goesOn = from >= mayStop;
                var (depth, part, struck) = Deepest(move, above, from, to, noTail, goesOn ? null : met, assumed);
                places.Add(((from + to) / 2, depth > 0 ? part : null));
                if (depth > 0 && (worst is null || (goesOn == worst.IfProbeGoesOn && depth > worst.Depth)))
                    worst = new FixtureHit(i, move.Line, move.Tool, depth, part, Tailstock: struck == LatheFixture.Part.Tailstock, SecondChuck: struck == LatheFixture.Part.SecondChuck, Assumed: assumed, IfProbeGoesOn: goesOn);
            }
            if (worst is null)
                return false;
            Report(worst);
            contacts.AddRange(Contact.Along(i, places).Select(c => c with { IfProbeGoesOn = worst.IfProbeGoesOn }));
            return true;
        }

        // A cycle has many moves on its line: the deepest one stands for them.
        void Report(FixtureHit hit)
        {
            var key = (hit.Line, hit.Tool, hit.Tailstock, hit.SecondChuck, hit.IfEachAxis, hit.Assumed, hit.IfProbeGoesOn);
            if (known.TryAdd(key, hits.Count))
                hits.Add(hit);
            else if (known[key] is var same && hit.Depth > hits[same].Depth)
                hits[same] = hit;
        }

        (double Depth, ToolPart Part, LatheFixture.Part Of) Deepest(Move move, IReadOnlyList<(IReadOnlyList<TurnPoint> Shape, ToolPart Part)> parts, double from, double to, bool noTail, HashSet<int>? met, bool assumed)
        {
            (double Depth, ToolPart Part, LatheFixture.Part Of) deepest = default;
            foreach (var solid in solids.GroupBy(s => s.Of == LatheFixture.Part.SecondChuck))
            foreach (var (shape, part) in parts)
            {
                // The chuck as it stands by then, or as it goes past the tool.
                var seen = solid.Key ? SecondSidePath.SeenFrom(move, before.Second, after.Second) : SecondSidePath.SeenFrom(move, before.Main, after.Main);
                foreach (var swept in seen.Driven is null ? TurnedSimulation.Sweeps(seen, shape, from, to) : Round(seen, shape, from, to))
                {
                    foreach (var (outline, k, of) in solid)
                    {
                        if (of == LatheFixture.Part.Tailstock && noTail || !LatheFixture.IsThere(of, stage))
                            continue;
                        double depth = Overlap(swept, outline);
                        if (depth <= (assumed ? TurnedStock.AssumedTolerance : MaterialSimulation.CollisionTolerance))
                            continue;
                        met?.Add(k);
                        if (depth > deepest.Depth)
                            deepest = (depth, part, of);
                    }
                }
            }
            return deepest;
        }
    }

    /// <summary>The chuck is the same all round: of a driven tool counts how far out it is, wherever it stands about the axis.</summary>
    private static IEnumerable<IReadOnlyList<TurnPoint>> Round(Move move, IReadOnlyList<TurnPoint> shape, double from, double to)
    {
        int pieces = (int)Math.Clamp(Math.Ceiling(move.Length * (to - from) / 2), 1, 64);
        Vec3 At(int i)
        {
            var p = ToolpathTimeline.PointAt(move, from + (to - from) * i / pieces);
            return Lathe.Point(p.Z, Math.Sqrt(p.X * p.X + p.Y * p.Y));
        }
        return Enumerable.Range(0, pieces).Select(i => TurnedStock.Sweep(shape, At(i), At(i + 1)));
    }

    /// <summary>How deep two convex outlines stand in each other: the shortest way out; 0 when they are apart.</summary>
    internal static double Overlap(IReadOnlyList<TurnPoint> a, IReadOnlyList<TurnPoint> b)
    {
        double least = double.PositiveInfinity;
        foreach (var outline in new[] { a, b })
        {
            for (int i = 0; i < outline.Count; i++)
            {
                var (p, q) = (outline[i], outline[(i + 1) % outline.Count]);
                double z = q.R - p.R, r = p.Z - q.Z, length = Math.Sqrt(z * z + r * r);
                if (length < 1e-9)
                    continue;
                var (a0, a1) = Along(a, z / length, r / length);
                var (b0, b1) = Along(b, z / length, r / length);
                double shared = Math.Min(a1 - b0, b1 - a0);
                if (shared <= 0)
                    return 0;
                least = Math.Min(least, shared);
            }
        }
        return double.IsFinite(least) ? least : 0;

        static (double From, double To) Along(IReadOnlyList<TurnPoint> outline, double z, double r)
        {
            var (from, to) = (double.PositiveInfinity, double.NegativeInfinity);
            foreach (var p in outline)
            {
                double at = p.Z * z + p.R * r;
                (from, to) = (Math.Min(from, at), Math.Max(to, at));
            }
            return (from, to);
        }
    }
}
