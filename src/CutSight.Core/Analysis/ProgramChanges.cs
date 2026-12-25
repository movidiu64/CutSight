using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Analysis;

/// <summary>One thing that is not as in the other program.</summary>
/// <param name="Text">What, before → now.</param>
/// <param name="Look">Worth a look before the program runs: deeper, faster or nearer to the fixture than before, or a tool that is new.</param>
/// <param name="Line">Where in the program shown now; null when it is nowhere in it.</param>
public sealed record ProgramChange(LocalText Text, bool Look = false, int? Line = null);

/// <summary>What changed for a tool (wire EDM: for an offset register), or for the program as a whole.</summary>
/// <param name="Tool">Null for the program as a whole.</param>
/// <param name="Name">T1, or H001 on a wire EDM; null for the program as a whole.</param>
/// <param name="Changes">Empty when it does the same as before, move by move.</param>
public sealed record ToolChanges(int? Tool, string? Name, IReadOnlyList<ProgramChange> Changes);

/// <summary>
/// Two versions of a program, tool by tool: what a machinist asks when a program comes back changed. Where the figures
/// are the same, the moves are compared too, so that "the same" is never said of another path.
/// </summary>
public static class ProgramChanges
{
    /// <summary>What is lower or nearer by less than this is rounding, mm.</summary>
    private const double Tolerance = 0.002;

    /// <summary>Distances to the fixture are known to about a cell of its grid, mm.</summary>
    private const double PassTolerance = 0.2;

    /// <param name="before">The other version.</param>
    /// <param name="now">The program shown.</param>
    /// <param name="passesBefore">The closest passes of the other one to the fixture, if there is one (<see cref="FixtureClearance"/>).</param>
    /// <param name="passesNow">Those of the program shown, to the same fixture.</param>
    /// <returns>The program as a whole first, if something changed there, then every tool of both by number.</returns>
    public static IReadOnlyList<ToolChanges> Find(Toolpath before, Toolpath now,
        IReadOnlyList<FixturePass>? passesBefore = null, IReadOnlyList<FixturePass>? passesNow = null)
    {
        if (before.IsWireEdm != now.IsWireEdm)
            return [new(null, null, [new(now.IsWireEdm ? "wire EDM here, milling there" : "milling here, wire EDM there", Look: true)])];
        if (before.IsTurning != now.IsTurning)
            return [new(null, null, [new(now.IsTurning ? "turning here, milling there" : "milling here, turning there", Look: true)])];

        var result = new List<ToolChanges>();
        var (old, own) = (Facts(before, passesBefore), Facts(now, passesNow));
        string unit = now.InchUnits ? "in" : "mm";
        double scale = now.InchUnits ? 1 / 25.4 : 1;

        var whole = new List<ProgramChange>();
        string orderBefore = Order(before), orderNow = Order(now);
        if (orderBefore != orderNow)
            whole.Add(new($"order {orderBefore} → {orderNow}", Look: true, now.Operations.Count > 0 ? now.Operations[0].StartLine : null));
        if (before.InchUnits != now.InchUnits)
            whole.Add(new(now.InchUnits ? "inches here, millimetres there" : "millimetres here, inches there", Look: true));
        var (timeBefore, timeNow) = (before.Statistics.EstimatedTime, now.Statistics.EstimatedTime);
        if (Math.Abs((timeBefore - timeNow).TotalSeconds) >= 1)
            whole.Add(new($"time {Time(timeBefore)} → {Time(timeNow)}"));
        if (whole.Count > 0)
            result.Add(new(null, null, whole));

        foreach (int tool in old.Keys.Union(own.Keys).Order())
        {
            if (!own.TryGetValue(tool, out var b))
                result.Add(new(tool, Name(before, tool), [new("only in the other program")]));
            else if (!old.TryGetValue(tool, out var a))
                result.Add(new(tool, Name(now, tool), [new("only in this program", Look: true, b.Moves[0].Line)]));
            else
                result.Add(new(tool, Name(now, tool), Compare(a, b)));
        }
        return result;

        string Name(Toolpath path, int tool) => path.IsWireEdm ? path.WireRegister(tool) : $"T{tool}";

        List<ProgramChange> Compare(ToolFacts a, ToolFacts b)
        {
            var changes = new List<ProgramChange>();
            int first = b.Moves[0].Line;
            if ((a.Tool.Turning ?? b.Tool.Turning) is not null)
            {
                var (old, own) = (SavedTool.Write(a.Tool, now.InchUnits), SavedTool.Write(b.Tool, now.InchUnits));
                if (old != own)
                    changes.Add(new($"tool {old} → {own}", Look: true, first));
            }
            else if (Sizes(a.Tool) != Sizes(b.Tool))
                changes.Add(new($"tool {Describe(a.Tool)} → {Describe(b.Tool)}", Look: true, first));
            else if (!Equals(a.Tool.Form, b.Tool.Form))
                changes.Add(new($"another shape of the tool, Ø{b.Tool.Diameter * scale:0.###} as before", Look: true, first));
            else if (!now.IsWireEdm && (a.Tool.EffectiveFluteLength, a.Tool.EffectiveStickOut) != (b.Tool.EffectiveFluteLength, b.Tool.EffectiveStickOut))
                changes.Add(new($"flute length {a.Tool.EffectiveFluteLength * scale:0.###} → {b.Tool.EffectiveFluteLength * scale:0.###}, stick-out {a.Tool.EffectiveStickOut * scale:0.###} → {b.Tool.EffectiveStickOut * scale:0.###} {unit}", Line: first));
            if (!now.IsWireEdm && (a.Tool.Holder?.Equals(b.Tool.Holder) ?? b.Tool.Holder is null) == false)
                changes.Add(new($"holder {Holder(a.Tool)} → {Holder(b.Tool)}", Line: first));
            if (now.IsWireEdm && a.Tool.WireOffset is double oldOffset && b.Tool.WireOffset is double offset && Math.Abs(oldOffset - offset) > 1e-6)
                changes.Add(new($"offset {oldOffset * scale:0.####} → {offset * scale:0.####} {unit}", Look: true, first));
            if (!now.IsWireEdm && Math.Abs(a.Lowest.Z - b.Lowest.Z) > Tolerance)
                changes.Add(new($"lowest Z {a.Lowest.Z * scale:0.###} → {b.Lowest.Z * scale:0.###}", Look: b.Lowest.Z < a.Lowest.Z, b.Lowest.Line));
            if (now.IsTurning)
            {
                // Of a tool inside the part the largest diameter, of any other the smallest.
                bool inside = b.Tool.Turning is { Inside: true };
                var (old, own) = inside ? (a.Largest, b.Largest) : (a.Smallest, b.Smallest);
                if (Math.Abs(old.Diameter - own.Diameter) > Tolerance)
                    changes.Add(new(inside ? $"largest Ø {old.Diameter * scale:0.###} → {own.Diameter * scale:0.###}" : (LocalText)$"smallest Ø {old.Diameter * scale:0.###} → {own.Diameter * scale:0.###}",
                        Look: inside ? own.Diameter > old.Diameter : own.Diameter < old.Diameter, own.Line));
            }
            if (!a.Feeds.SequenceEqual(b.Feeds))
                changes.Add(new($"F {List(a.Feeds, scale)} → {List(b.Feeds, scale)}", Look: b.Feeds.LastOrDefault() > a.Feeds.LastOrDefault(), LineOf(m => !m.IsRapid && !a.Feeds.Contains(Round(FeedOf(m))))));
            if (!a.Speeds.SequenceEqual(b.Speeds))
                changes.Add(new($"S {List(a.Speeds, 1)} → {List(b.Speeds, 1)}", Look: b.Speeds.LastOrDefault() > a.Speeds.LastOrDefault(), LineOf(m => !m.IsRapid && !a.Speeds.Contains(Round(SpeedOf(m))))));
            if (!a.Surface.SequenceEqual(b.Surface))
                changes.Add(new($"G96 S {List(a.Surface, 1)} → {List(b.Surface, 1)} m/min", Look: b.Surface.LastOrDefault() > a.Surface.LastOrDefault(), LineOf(m => !m.IsRapid && !a.Surface.Contains(Round(m.Turning?.SurfaceSpeed ?? 0)))));
            if (now.IsTurning && a.Numbers != b.Numbers)
                changes.Add(new($"offset number {Or(a.Numbers)} → {Or(b.Numbers)}", Look: true, first));
            foreach (var (old, own, letter) in new[] { (a.Lengths, b.Lengths, "H"), (a.Offsets, b.Offsets, "D"), (a.Works, b.Works, "") })
            {
                if (old != own && !(now.IsWireEdm && letter == "D")) // a wire goes by its register
                    changes.Add(new($"{letter}{Or(old)} → {letter}{Or(own)}", Look: true, first));
            }
            if (a.Pass is { } far && b.Pass is { } near && Math.Abs(far.Distance - near.Distance) > PassTolerance)
                changes.Add(new($"to the fixture {far.Distance * scale:0.0##} → {near.Distance * scale:0.0##} {unit}", Look: near.Distance < far.Distance, near.Line));

            // The figures above can be the same for another path, or for other feeds on the same path.
            int same = a.Moves.Zip(b.Moves).TakeWhile(p => SamePath(p.First, p.Second)).Count();
            if (same < a.Moves.Count || same < b.Moves.Count)
            {
                changes.Add(new($"another path from line {b.Moves[Math.Min(same, b.Moves.Count - 1)].Line + 1}: cut {a.Cut * scale:0.#} → {b.Cut * scale:0.#} {unit}", Line: b.Moves[Math.Min(same, b.Moves.Count - 1)].Line));
            }
            else if (changes.Count == 0)
            {
                same = Enumerable.Range(0, a.Moves.Count).TakeWhile(i => SameValues(a, b, i)).Count();
                if (same < b.Moves.Count)
                    changes.Add(new($"feed, speed or registers changed from line {b.Moves[same].Line + 1}", Line: b.Moves[same].Line));
            }
            if (changes.Count > 0 && Math.Abs(a.Seconds - b.Seconds) >= 1)
                changes.Add(new($"time {Time(TimeSpan.FromSeconds(a.Seconds))} → {Time(TimeSpan.FromSeconds(b.Seconds))}"));
            return changes;

            int? LineOf(Predicate<Move> what) => b.Moves.Find(what)?.Line ?? first;
        }

        string Holder(ToolDefinition tool) => tool.Holder?.Write(now.InchUnits) ?? "-";

        LocalText Describe(ToolDefinition tool)
        {
            string more = tool.Shape == ToolShape.Drill ? FormattableString.Invariant($" {tool.EffectivePointAngle:0.#}°")
                : tool.CornerRadius > 0 ? FormattableString.Invariant($" R{tool.CornerRadius * scale:0.###}") : "";
            return $"Ø{tool.Diameter * scale:0.###} {tool.ShapeName}{more}";
        }
    }

    /// <summary>What a tool does in a program, all of its operations together.</summary>
    private sealed record ToolFacts(ToolDefinition Tool, List<Move> Moves, List<ModalState?> Modes, (double Z, int Line) Lowest,
        (double Diameter, int Line) Smallest, (double Diameter, int Line) Largest, double[] Feeds, double[] Speeds, double[] Surface, string Numbers,
        string Lengths, string Offsets, string Works, double Cut, double Seconds, FixturePass? Pass);

    private static Dictionary<int, ToolFacts> Facts(Toolpath path, IReadOnlyList<FixturePass>? passes)
    {
        var timeline = new ToolpathTimeline(path, path.RapidFeedRate);
        var seconds = path.Moves.GroupBy(m => m.Tool).ToDictionary(g => g.Key, g => g.Sum(m => timeline.StartOf(m.Index + 1) - timeline.StartOf(m.Index)));
        var facts = new Dictionary<int, ToolFacts>();
        // Moves before the first tool change have no tool to speak of, unless there is no other.
        foreach (var group in path.ProgrammedMoves.GroupBy(m => m.Tool).Where(g => g.Key != 0 || g.Any(m => !m.IsRapid)))
        {
            var moves = group.ToList();
            var modes = moves.Select(path.ModeOf).ToList();
            // An arc in G18 / G19 can go lower than its ends.
            var lowest = moves.Select(m => (m.IsArc ? ArcMath.Bounds(m).Min.Z : m.End.Z, m.Line)).MinBy(p => p.Item1);
            var cuts = moves.Where(m => !m.IsRapid).ToList();
            // The registers it works with: the first rapids after a tool change still have those of the tool before.
            var working = moves.Zip(modes).Where(p => cuts.Count == 0 || !p.First.IsRapid).Select(p => p.Second).ToList();
            var across = cuts.SelectMany(m => new[] { (Across(m.Start), m.Line), (Across(m.End), m.Line) }).DefaultIfEmpty((0, moves[0].Line)).ToList();
            facts[group.Key] = new(path.ToolFor(moves[0]), moves, modes, lowest, across.MinBy(p => p.Item1), across.MaxBy(p => p.Item1),
                Values(cuts.Select(FeedOf).Where(f => f > 0)), Values(cuts.Select(SpeedOf).Where(s => s > 0)),
                Values(cuts.Select(m => m.Turning?.SurfaceSpeed ?? 0).Where(s => s > 0)), Names(cuts.Select(m => m.Turning?.Offset.ToString(CultureInfo.InvariantCulture))),
                Names(working.Select(m => m?.Length?.ToString(CultureInfo.InvariantCulture))),
                Names(working.Select(m => m?.Offset?.ToString(CultureInfo.InvariantCulture))), Names(working.Select(m => m?.WorkName)),
                cuts.Sum(m => m.Length), seconds.GetValueOrDefault(group.Key), passes?.FirstOrDefault(p => p.Tool == group.Key));
        }
        return facts;

        static double Across(Vec3 p) => 2 * Math.Sqrt(p.X * p.X + p.Y * p.Y);
        static double[] Values(IEnumerable<double> values) => [.. values.Select(Round).Distinct().Order()];
        static string Names(IEnumerable<string?> names) => string.Join(", ", names.OfType<string>().Distinct());
    }

    /// <summary>As the program gives it: on a lathe per turn, as long as it is not per minute.</summary>
    private static double FeedOf(Move move) => move.Turning is { FeedPerTurn: > 0 and var feed } ? feed : move.Feed;

    /// <summary>The speed that is set, not the one that follows the diameter (G96).</summary>
    private static double SpeedOf(Move move) => move.Turning is { SurfaceSpeed: > 0 } ? 0 : move.SpindleSpeed;

    private static double Round(double value) => Math.Round(value, 3);

    private static bool SamePath(Move a, Move b) =>
        a.Kind == b.Kind && a.Compensation == b.Compensation && a.Frame == b.Frame && Near(a.End, b.End)
        && Math.Abs(a.CompensationRadius - b.CompensationRadius) < 1e-6 && Math.Abs(a.Taper - b.Taper) < 1e-6 && a.NotCutting == b.NotCutting
        // Where a rapid comes from depends on the tool before; that is said there.
        && (a.IsRapid || Near(a.Start, b.Start))
        && (!a.IsArc || (a.Plane == b.Plane && Near(ArcMath.PointAt(a, 0.5), ArcMath.PointAt(b, 0.5))))
        && (a.Other is null ? b.Other is null : b.Other is not null && a.Other.Kind == b.Other.Kind && Near(a.Other.End, b.Other.End) && Near(a.Other.Center, b.Other.Center));

    private static bool SameValues(ToolFacts a, ToolFacts b, int i) =>
        Round(a.Moves[i].Feed) == Round(b.Moves[i].Feed) && Round(a.Moves[i].SpindleSpeed) == Round(b.Moves[i].SpindleSpeed)
        && a.Modes[i]?.WorkCode == b.Modes[i]?.WorkCode && a.Modes[i]?.Offset == b.Modes[i]?.Offset && a.Modes[i]?.Length == b.Modes[i]?.Length
        && a.Modes[i]?.Spindle == b.Modes[i]?.Spindle && a.Modes[i]?.Condition == b.Modes[i]?.Condition;

    private static bool Near(Vec3 a, Vec3 b) => Math.Abs(a.X - b.X) <= Tolerance && Math.Abs(a.Y - b.Y) <= Tolerance && Math.Abs(a.Z - b.Z) <= Tolerance;

    private static (ToolShape, double, double, double) Sizes(ToolDefinition tool) => (tool.Shape, tool.Diameter, tool.CornerRadius, tool.EffectivePointAngle);

    /// <summary>T1 T2 T1, or the registers of the wire.</summary>
    private static string Order(Toolpath path)
    {
        var tools = path.Operations.Select(o => o.Tool).Where(t => t != 0 || path.IsWireEdm).ToList();
        var names = tools.Where((t, i) => i == 0 || t != tools[i - 1]).Select(t => path.IsWireEdm ? path.WireRegister(t) : $"T{t}").ToList();
        return names.Count <= 12 ? string.Join(" ", names) : string.Join(" ", names.Take(12)) + $" … ({names.Count})";
    }

    /// <summary>The values themselves when they are few, otherwise the lowest and the highest.</summary>
    private static string List(double[] values, double scale)
    {
        string N(double value) => (value * scale).ToString("0.###", CultureInfo.InvariantCulture);
        return values.Length == 0 ? "–" : values.Length <= 4 ? string.Join(" / ", values.Select(N)) : $"{N(values[0])}…{N(values[^1])}";
    }

    private static string Or(string names) => names.Length > 0 ? names : "–";

    private static string Time(TimeSpan time) => ToolpathTimeline.FormatDuration(time);
}
