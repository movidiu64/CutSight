using System.Globalization;
using CutSight.Core.Toolpaths;
using static CutSight.Core.Tests.RandomParts;

namespace CutSight.Core.Tests;

/// <summary>A contour for the wire: the passes, how the wire leans, and the two planes. Written for the three wire controls.</summary>
/// <param name="Hole">The start hole, where the program begins and ends.</param>
/// <param name="Held">Height of the plane that holds the size.</param>
/// <param name="Other">Height of the other face.</param>
internal sealed record WirePart(IReadOnlyList<WirePart.Pass> Passes, P2 Hole, double Held, double Other)
{
    /// <param name="Offset">Offset of the wire, to the left or the right.</param>
    /// <param name="Lean">Degrees to the left of the travel, below zero to the right.</param>
    internal sealed record Pass(IReadOnlyList<Side> Sides, bool Left, double Offset, double Lean);

    public static WirePart Random(int number, bool machineOffset)
    {
        var random = new RandomParts(number);
        var shape = random.Shape(1.5, default);
        double height = Math.Round(random.Pick(10, 50), 1), lean = random.Toss(0.7) ? Math.Round(random.Pick(-4, 4), 2) : 0;
        // Charmilles has its offsets on the machine: half of the usual wire.
        var passes = new List<Pass> { new(shape.Sides, shape.Left, machineOffset ? 0.125 : random.Pick(0.15, 0.4), lean) };
        if (random.Toss(0.6))
            passes.Add(new([.. shape.Sides.Reverse().Select(s => s.Reversed)], !shape.Left, machineOffset ? 0.125 : random.Pick(0.05, 0.14), -lean));
        var hole = new P2(Math.Round(shape.Before.X, 3), Math.Round(shape.Before.Y, 3));
        return random.Toss(0.4) ? new WirePart(passes, hole, height, 0) : new WirePart(passes, hole, 0, height);
    }

    public string Sodick()
    {
        var lines = new List<string> { "C001 = 012 016 2215 000 251 036 8 0039 0 000 0000 025 160 100 045;" };
        lines.AddRange(Passes.Select((p, i) => string.Create(CultureInfo.InvariantCulture, $"H00{i + 1} = + {p.Offset:00000.00000};")));
        lines.AddRange([$"TP {N(Held)};", $"TN {N(Other)};", "G90;", $"G92 {To(Hole)};", "T84;", "C001;"]);
        for (int i = 0; i < Passes.Count; i++)
        {
            var p = Passes[i];
            lines.Add($"{(p.Left ? "G41" : "G42")} H00{i + 1};");
            if (p.Lean != 0)
                lines.Add($"{(p.Lean > 0 ? "G51" : "G52")} A{N(Math.Abs(p.Lean))};");
            lines.AddRange(Cuts(p, absoluteCenter: false).Select(l => l + ";"));
            if (p.Lean != 0)
                lines.Add("G50 A0;");
            lines.Add($"G40 G01 {To(Hole)};");
        }
        lines.Add("M02;");
        return string.Join("\n", lines);
    }

    public string Fanuc()
    {
        var lines = new List<string> { "%", "O0001", "G21" };
        lines.AddRange(Passes.Select((p, i) => $"G10 P{i + 1} R{N(p.Offset)}"));
        lines.AddRange([$"G90 G92 {To(Hole)} I{N(Other - Held)} J{N(Held)}", "M60"]);
        for (int i = 0; i < Passes.Count; i++)
        {
            var p = Passes[i];
            var cuts = Cuts(p, absoluteCenter: false).ToList();
            string lean = p.Lean == 0 ? "" : $" {(p.Lean > 0 ? "G51" : "G52")} T{N(Math.Abs(p.Lean))}";
            lines.Add($"S{i + 1} D{i + 1} {(p.Left ? "G41" : "G42")}{lean} {cuts[0]} F5.");
            lines.AddRange(cuts.Skip(1));
            lines.Add($"{(p.Lean == 0 ? "" : "G50 T0. ")}G40 G01 {To(Hole)}");
        }
        lines.AddRange(["M50", "M02", "%"]);
        return string.Join("\n", lines);
    }

    public string Charmilles()
    {
        double height = Math.Max(Held, Other);
        var lines = new List<string> { "%(PART)", $"G92{To(Hole)}W{N(Held)}H{N(height)}R{N(height)}" };
        foreach (var p in Passes)
        {
            // A is positive to the right.
            lines.AddRange([p.Left ? "G41" : "G42", "G38D0" + (p.Lean == 0 ? "" : $"G29A{N(-p.Lean)}")]);
            lines.AddRange(Cuts(p, absoluteCenter: true));
            lines.AddRange(["G40G39" + (p.Lean == 0 ? "" : "G27"), $"G01{To(Hole)}"]);
        }
        lines.Add("M02");
        return string.Join("\n", lines).Replace(" ", "");
    }

    private static string To(P2 p) => $"X{N(p.X)} Y{N(p.Y)}";

    private static IEnumerable<string> Cuts(Pass pass, bool absoluteCenter)
    {
        yield return $"G01 {To(pass.Sides[0].From)}";
        foreach (var side in pass.Sides)
        {
            if (side.Center is not { } c)
            {
                yield return $"G01 {To(side.To)}";
                continue;
            }
            var center = absoluteCenter ? c : c - side.From;
            yield return $"{(side.Ccw ? "G03" : "G02")} {To(side.To)} I{N(center.X)} J{N(center.Y)}";
        }
    }

    /// <summary>What is wrong with the path of the wire, or null.</summary>
    public string? Wrong(Toolpath path)
    {
        var runs = RandomProgramTests.Compensated(path.Moves);
        if (runs.Count != Passes.Count)
            return $"{runs.Count} passes, not {Passes.Count}";
        for (int i = 0; i < Passes.Count; i++)
        {
            var (pass, run) = (Passes[i], runs[i]);
            // The path is drawn from the start hole.
            var sides = pass.Sides.Select(s => new Side(s.From - Hole, s.To - Hole, s.Center - Hole, s.Ccw)).ToList();
            double offset = pass.Left ? pass.Offset : -pass.Offset;
            if (RandomProgramTests.Beside(run, sides, offset, 0.003) is { } wrong)
                return $"pass {i + 1}: {wrong}";
            if (pass.Lean == 0)
                continue;
            if (path.TaperPath is not { } taper)
                return "no path on the other face";
            var other = taper.Where(m => m.Line >= run[0].Line && m.Line <= run[^1].Line).ToList();
            offset += (Other - Held) * Math.Tan(pass.Lean * Math.PI / 180);
            if (RandomProgramTests.Beside(other, sides, offset, 0.003) is { } leaning)
                return $"pass {i + 1}, other face: {leaning}";
            int back = path.Moves.ToList().FindIndex(m => m.Line > run[^1].Line);
            if (path.OtherEnd(back, 1) is { } end && Math.Abs(end.X) + Math.Abs(end.Y) > 1e-6)
                return $"pass {i + 1}: the wire does not come back upright to the start hole, but to {end}";
        }
        return null;
    }
}
