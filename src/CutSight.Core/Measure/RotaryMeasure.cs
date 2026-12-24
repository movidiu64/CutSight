using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Measure;

/// <summary>
/// Measures what a mill cut with its rotary table turned away from A0. Each side is measured as the program has it, with X, Y and Z of the
/// machine at that angle; between two sides only the distance on the part says something.
/// </summary>
internal static class RotaryMeasure
{
    /// <summary>The table stands turned. While it turns, or at A0, the path is measured as it is on the part.</summary>
    public static bool Is(Move move) => move is { Rotary.Turns: false, Frame: not null };

    /// <summary>Both stand at the same angle about the same axis.</summary>
    public static bool SameSide(Move a, Move b) => Is(a) && Is(b) && a.Rotary!.Table == b.Rotary!.Table && a.Frame == b.Frame;

    public static PathMeasureResult Of(PathPick pick)
    {
        var result = PathMeasure.Of(Flat(pick));
        return result with { Values = [.. result.Values, new("At A", pick.Move.Rotary!.EndA, true)], Dimensions = OnPart(result.Dimensions, pick.Move) };
    }

    /// <summary>One of the two at least was cut with the table turned.</summary>
    public static PathMeasureResult Between(PathPick a, PathPick b)
    {
        if (SameSide(a.Move, b.Move))
        {
            var flat = PathMeasure.Between(Flat(a), Flat(b));
            return flat with { Dimensions = OnPart(flat.Dimensions, a.Move) };
        }
        var (p, q) = (a.Position, b.Position);
        double distance = Vec3.Distance(p, q);
        return new("Between points", [new("Distance", distance), new("ΔX", q.X - p.X), new("ΔY", q.Y - p.Y), new("ΔZ", q.Z - p.Z)],
            [new(DimensionKind.Linear, p, q, q, distance)]);
    }

    /// <summary>A place as the program has it at the angle of a move, on the part.</summary>
    public static Vec3 OnPart(Vec3 p, Move at) => at.Rotary!.Table.OnPart(p, at.Rotary.EndA);

    /// <summary>A place on the part as the program has it at the angle of a move.</summary>
    public static Vec3 Back(Vec3 p, Move at) => at.Rotary!.Table.OnMachine(p, at.Rotary.EndA);

    /// <summary>A move as the program has it.</summary>
    public static Move Flat(Move move) => move with
    {
        Start = Back(move.Start, move),
        End = Back(move.End, move),
        Center = move.IsArc ? Back(move.Center, move) : move.Center,
        Frame = null,
        Rotary = null,
    };

    private static PathPick Flat(PathPick pick) => pick with { Position = Back(pick.Position, pick.Move), Move = Flat(pick.Move) };

    private static List<Dimension> OnPart(IReadOnlyList<Dimension> dimensions, Move at) =>
        [.. dimensions.Select(d => d with { A = OnPart(d.A, at), B = OnPart(d.B, at), C = OnPart(d.C, at) })];
}
