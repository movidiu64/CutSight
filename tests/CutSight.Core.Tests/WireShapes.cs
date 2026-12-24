using CutSight.Core.Toolpaths;
using static CutSight.Core.Tests.RandomParts;

namespace CutSight.Core.Tests;

/// <summary>A contour for the wire with a shape of its own on each face of the part, in the ways the three wire controls have.</summary>
/// <param name="Passes">One pass, or a second one back round the same shapes. Each has as many sides on the other face.</param>
/// <param name="Twist">Charmilles G32: how the other shape comes from the first one.</param>
internal sealed record WireShapes(IReadOnlyList<WireShapes.Pass> Passes, P2 Hole, double Height, WireShapes.Way Written, Placement? Twist)
{
    /// <summary>Sodick `XY : XY`, Sodick G74 with U / V, Fanuc U / V and K / L, Charmilles U / V and G32.</summary>
    public enum Way { SodickBoth, SodickUV, Fanuc, CharmillesUV, CharmillesTwist }

    internal sealed record Pass(IReadOnlyList<Side> Sides, IReadOnlyList<Side> Other, bool Left, double Offset);

    public static WireShapes Random(int number, Way way)
    {
        var random = new RandomParts(number);
        var shape = random.Shape(1.5, default);
        bool straight = way is Way.SodickUV or Way.CharmillesUV; // U / V during an arc are not for these
        var sides = shape.Sides.Select(s => straight ? s with { Center = null, Ccw = false } : s).ToList();
        Placement? twist = way == Way.CharmillesTwist
            ? new Placement(new P2(random.Pick(-3, 3), random.Pick(-3, 3)), random.Pick(-20, 20), Scale: random.Pick(0.8, 1.2))
            : null;
        List<Side> other;
        if (twist is not null)
        {
            other = [.. sides.Select(s => s.Placed(twist))];
        }
        else
        {
            var points = sides.Select(s => new P2(Math.Round(s.From.X + random.Pick(-4, 4), 3), Math.Round(s.From.Y + random.Pick(-4, 4), 3))).ToList();
            other = [.. sides.Select((s, i) =>
            {
                var (a, b) = (points[i], points[(i + 1) % points.Count]);
                bool arc = way == Way.SodickBoth ? i > 0 && i < sides.Count - 1 && random.Toss(0.4) : s.Center is not null;
                bool ccw = way == Way.SodickBoth ? random.Toss(0.5) : s.Ccw;
                var along = b - a;
                return arc ? new Side(a, b, (a + b) * 0.5 + new P2(-along.Y, along.X) * (ccw ? 0.9 : -0.9), ccw) : new Side(a, b, null, false);
            })];
        }
        bool machineOffset = way is Way.CharmillesUV or Way.CharmillesTwist;
        var passes = new List<Pass> { new(sides, other, shape.Left, machineOffset ? 0.125 : random.Pick(0.15, 0.4)) };
        if (random.Toss(0.5))
            passes.Add(new(Back(sides), Back(other), !shape.Left, machineOffset ? 0.125 : random.Pick(0.05, 0.14)));
        return new WireShapes(passes, new P2(Math.Round(shape.Before.X, 3), Math.Round(shape.Before.Y, 3)), Math.Round(random.Pick(10, 50), 1), way, twist);

        static List<Side> Back(IEnumerable<Side> sides) => [.. sides.Reverse().Select(s => s.Reversed)];
    }

    public string Program => string.Join("\n", Written switch
    {
        Way.SodickBoth or Way.SodickUV => Sodick(),
        Way.Fanuc => Fanuc(),
        _ => Charmilles().Select(l => l.Replace(" ", "")),
    });

    private IEnumerable<string> Sodick()
    {
        bool both = Written == Way.SodickBoth;
        foreach (var (p, i) in Passes.Select((p, i) => (p, i)))
            yield return $"H00{i + 1} = {N(p.Offset)};";
        yield return "TP 0.;";
        yield return $"TN {N(Height)};";
        yield return $"G92 {To(Hole)};";
        yield return "T91;";
        foreach (var (p, i) in Passes.Select((p, i) => (p, i)))
        {
            if (!both)
                yield return "G74;";
            yield return $"{(both ? p.Left ? "G141" : "G142" : p.Left ? "G41" : "G42")} H00{i + 1};";
            yield return both ? $"G01 {To(p.Sides[0].From)} : G01 {To(p.Other[0].From)};" : $"G01 {To(p.Sides[0].From)} {UV(p.Other[0].From - p.Sides[0].From)};";
            foreach (var (a, b) in p.Sides.Zip(p.Other))
                yield return both ? $"{Move(a)} : {Move(b)};" : $"{Move(a)} {UV(b.To - a.To)};";
            if (both)
                yield return "G140;";
            yield return both ? $"G01 {To(Hole)};" : $"G40 G01 {To(Hole)} U0. V0.;";
            if (!both)
                yield return "G75;";
        }
        yield return "T90;";
        yield return "M02;";
    }

    private IEnumerable<string> Fanuc()
    {
        yield return "%\nO0001\nG21";
        foreach (var (p, i) in Passes.Select((p, i) => (p, i)))
            yield return $"G10 P{i + 1} R{N(p.Offset)}";
        yield return $"G90 G92 {To(Hole)} U0. V0. I{N(Height)} J0.";
        yield return "M60";
        foreach (var (p, i) in Passes.Select((p, i) => (p, i)))
        {
            yield return $"S{i + 1} D{i + 1} {(p.Left ? "G41" : "G42")} G01 {To(p.Sides[0].From)} {UV(p.Other[0].From - p.Sides[0].From)} F5.";
            foreach (var (a, b) in p.Sides.Zip(p.Other))
            {
                string centers = a.Center is { } c && b.Center is { } d ? $" K{N(d.X - c.X)} L{N(d.Y - c.Y)}" : "";
                yield return $"{Move(a)} {UV(b.To - a.To)}{centers}";
            }
            yield return $"G40 G01 {To(Hole)} U0. V0.";
        }
        yield return "M50\nM02\n%";
    }

    private IEnumerable<string> Charmilles()
    {
        // With U / V the secondary plane may be above the part.
        double secondary = Twist is null ? Math.Round(Height * 1.5, 1) : Height, more = secondary / Height;
        yield return $"G92{To(Hole)}W0.H{N(Height)}R{N(secondary)}";
        foreach (var p in Passes)
        {
            yield return Twist is { } t ? $"G32 K{N(t.Scale)} C{N(t.Turn)} {To(t.Shift)} R{N(Height)}" : "G27";
            yield return p.Left ? "G41D1" : "G42D1";
            yield return $"G01 {To(p.Sides[0].From)}{Lean(p.Other[0].From - p.Sides[0].From)}";
            foreach (var (a, b) in p.Sides.Zip(p.Other))
                yield return $"{Move(a, absoluteCenter: true)}{Lean(b.To - a.To)}";
            yield return "G40G27";
            yield return $"G01 {To(Hole)}{Lean(default)}";
        }
        yield return "M02";

        string Lean(P2 by) => Twist is null ? " " + UV(by * more) : "";
    }

    private static string To(P2 p) => $"X{N(p.X)} Y{N(p.Y)}";
    private static string UV(P2 by) => $"U{N(by.X)} V{N(by.Y)}";

    private static string Move(Side side, bool absoluteCenter = false)
    {
        if (side.Center is not { } c)
            return $"G01 {To(side.To)}";
        var center = absoluteCenter ? c : c - side.From;
        return $"{(side.Ccw ? "G03" : "G02")} {To(side.To)} I{N(center.X)} J{N(center.Y)}";
    }

    /// <summary>What is wrong with the two paths of the wire, or null: beside each shape by the offset, on its own face.</summary>
    public string? Wrong(Toolpath path)
    {
        var runs = RandomProgramTests.Compensated(path.Moves);
        if (runs.Count != Passes.Count)
            return $"{runs.Count} passes, not {Passes.Count}";
        if (path.TaperPath is not { } taper)
            return "no path on the other face";
        var origin = Hole; // the path is drawn from the start hole
        for (int i = 0; i < Passes.Count; i++)
        {
            var (pass, run) = (Passes[i], runs[i]);
            double offset = pass.Left ? pass.Offset : -pass.Offset;
            List<Side> Drawn(IReadOnlyList<Side> sides) => [.. sides.Select(s => new Side(s.From - origin, s.To - origin, s.Center - origin, s.Ccw))];
            if (RandomProgramTests.Beside(run, Drawn(pass.Sides), offset, 0.003) is { } wrong)
                return $"pass {i + 1}: {wrong}";
            var other = taper.Where(m => m.Line >= run[0].Line && m.Line <= run[^1].Line).ToList();
            if (RandomProgramTests.Beside(other, Drawn(pass.Other), offset, 0.003) is { } leaning)
                return $"pass {i + 1}, other face: {leaning}";
        }
        return null;
    }
}
