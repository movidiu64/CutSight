using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Measure;

/// <summary>One of the dimensions a measurement gives, that can be kept in the view.</summary>
public sealed record DimensionChoice(LocalText Name, Dimension Dimension);

/// <summary>
/// A dimension kept in the view. One taken on the program is measured again when the program changes, as long as
/// the moves it was picked on are still there; otherwise, or taken on the stock, it is marked as from before the change.
/// </summary>
/// <param name="Source">The program it was last measured on.</param>
public sealed record KeptDimension(LocalText Name, Dimension Dimension, Toolpath Source)
{
    /// <summary>What it was picked on, for a dimension of the program.</summary>
    public IReadOnlyList<PathPick> Picks { get; init; } = [];

    public Nominal? Nominal { get; init; }

    /// <summary>The time in the simulation when it was measured on a stock still being cut, as the clock shows it.</summary>
    public string? Moment { get; init; }

    /// <summary>Its name, with the moment when the stock was not finished yet.</summary>
    public LocalText Title => Moment is null ? Name : $"{Name} at {Moment}";

    /// <summary>The program changed since and it could not be measured again.</summary>
    public bool Outdated { get; init; }

    public double Value => Dimension.Value;

    /// <summary>The dimensions worth keeping from a measurement: those drawn, and the sizes along X, Y and Z or across an arc.</summary>
    public static IReadOnlyList<DimensionChoice> Choices(PathMeasureResult result)
    {
        var choices = new List<DimensionChoice>();
        double? Value(LocalText label) => result.Values.FirstOrDefault(v => v.Label == label)?.Value;
        foreach (var d in result.Dimensions)
        {
            LocalText name = result.Values.FirstOrDefault(v => v.IsAngle == d.IsAngle && Math.Abs(v.Value - d.Value) < 1e-9)?.Label ?? "Distance";
            choices.Add(new DimensionChoice(name, d));
        }
        if (result.Dimensions is not [var main, ..])
            return choices;

        var (a, b) = (main.A, main.B);
        if (main.Kind == DimensionKind.Radius)
            choices.Add(new DimensionChoice("Ø", new Dimension(DimensionKind.Diameter, a * 2 - b, b, a, 2 * main.Value)));
        if (main.Kind == DimensionKind.Diameter)
            choices.Add(new DimensionChoice("R", new Dimension(DimensionKind.Radius, (a + b) * 0.5, b, b, main.Value / 2)));
        if (main.Kind == DimensionKind.Linear && Value("R1") is double r1 && Value("R2") is double r2 && Value("Gap between the circles") is double gap
            && main.Value > r1 + r2)
        {
            var along = (b - a) * (1 / main.Value);
            var (from, to) = (a + along * r1, b - along * r2);
            choices.Add(new DimensionChoice("Gap between the circles", new Dimension(DimensionKind.Linear, from, to, to, gap)));
        }
        if (Value("ΔØ") is not null && main.Kind == DimensionKind.Linear)
        {
            // A lathe: along the axis. Across it, a drawing has the diameters.
            double along = Math.Abs(b.Z - a.Z);
            if (along > 1e-6 && Math.Abs(along - main.Value) > 1e-6)
                choices.Add(new DimensionChoice("ΔZ", new Dimension(DimensionKind.Linear, a, a with { Z = b.Z }, b, along)));
            return choices;
        }
        if (Value("ΔX") is null || main.Kind != DimensionKind.Linear)
            return choices;

        // Along the axes, as a drawing has them: first X, then Y, then Z.
        var corner = new Vec3(b.X, a.Y, a.Z);
        var over = new Vec3(b.X, b.Y, a.Z);
        foreach (var (name, p, q) in new (LocalText, Vec3, Vec3)[] { ("ΔX", a, corner), ("ΔY", corner, over), ("ΔZ", over, b) })
        {
            double size = Vec3.Distance(p, q);
            if (size > 1e-6 && Math.Abs(size - main.Value) > 1e-6)
                choices.Add(new DimensionChoice(name, new Dimension(DimensionKind.Linear, p, q, q, size)));
        }
        return choices;
    }

    /// <summary>The dimension in the program as it is now, after a change.</summary>
    public KeptDimension After(Toolpath now)
    {
        // Always from the program it was last measured on: a line half typed does not lose it for good.
        if (Picks.Count == 0)
            return SamePath(Source, now) ? this with { Source = now, Outdated = false } : this with { Outdated = true };
        var picks = new List<PathPick>();
        foreach (var pick in Picks)
        {
            if (Again(pick, Source, now) is not { } found)
                return this with { Outdated = true };
            picks.Add(found);
        }
        var result = picks.Count == 1 ? PathMeasure.Of(picks[0]) : PathMeasure.Between(picks[0], picks[1]);
        return Choices(result).FirstOrDefault(c => c.Name == Name) is { } choice
            ? this with { Dimension = choice.Dimension, Picks = picks, Source = now, Outdated = false }
            : this with { Outdated = true };
    }

    private static bool SamePath(Toolpath a, Toolpath b) =>
        a.Moves.Count == b.Moves.Count && a.Moves.Zip(b.Moves).All(m => SameShape(m.First, m.Second) && m.First.Tool == m.Second.Tool);

    private static bool SameShape(Move a, Move b) => a.Kind == b.Kind && a.Start.ApproximatelyEquals(b.Start, 1e-9)
        && a.End.ApproximatelyEquals(b.End, 1e-9) && a.Center.ApproximatelyEquals(b.Center, 1e-9);

    private static PathPick? Again(PathPick pick, Toolpath before, Toolpath now)
    {
        var old = pick.Move;
        var (was, moves) = (before.ProgrammedMoves, now.ProgrammedMoves);
        if (old.Index < 0 || old.Index >= was.Count || !SameShape(was[old.Index], old))
            return null; // on the other face of a tapered cut, which is worked out anew

        // The same place in the program, counted from its start or from its end; changed only if nothing was added or taken out.
        var move = new[] { old.Index, old.Index + moves.Count - was.Count }
            .Where(i => i >= 0 && i < moves.Count).Select(i => moves[i]).FirstOrDefault(m => SameShape(m, old));
        if (move is not null)
            return pick with { Move = move };
        if (moves.Count != was.Count || moves[old.Index].Kind != old.Kind)
            return null;
        move = moves[old.Index];
        if (pick.Kind != PickKind.Point)
            return pick with { Move = move, Position = PathMeasure.ClosestOnElement(move, pick.Position) };
        Vec3? at = pick.Snap switch
        {
            SnapKind.End => pick.Position.ApproximatelyEquals(old.Start, 1e-6) ? move.Start : move.End,
            SnapKind.Middle => move.IsArc ? ArcMath.PointAt(move, 0.5) : (move.Start + move.End) * 0.5,
            SnapKind.Centre => move.Center,
            SnapKind.Hole => pick.Position + (move.End - old.End),
            _ => null, // where two moves cross: the other one is not known any more
        };
        return at is { } position ? pick with { Move = move, Position = position } : null;
    }
}
