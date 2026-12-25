using System.Runtime.CompilerServices;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>
/// What the chuck of the second spindle closes on: the part as it is turned by then. A bar has one diameter, but this end of the part has those of the
/// first side, and the jaws stand on the largest one between them.
/// </summary>
internal static class SecondHold
{
    private sealed record Shape(StockBox Bar, double Step, double[] Radius);

    private static readonly ConditionalWeakTable<Toolpath, Shape> Known = [];

    /// <summary>The diameter between the jaws; null when there is no part there, or no second spindle in the program.</summary>
    public static double? Diameter(Toolpath path, StockBox? bar, Chuck chuck)
    {
        if (bar is not { IsValid: true } || !path.IsTurning || path.Stages.Count == 0)
            return null;
        if (!Known.TryGetValue(path, out var shape) || shape.Bar != bar)
            Known.AddOrUpdate(path, shape = Find(path, bar));
        double to = chuck.Face + (chuck.JawLength ?? double.PositiveInfinity), widest = 0;
        for (int i = 0; i < shape.Radius.Length; i++)
        {
            double z = bar.Min.Z + i * shape.Step;
            if (z >= chuck.Face - 1e-6 && z <= to + 1e-6)
                widest = Math.Max(widest, shape.Radius[i]);
        }
        return widest > 0 ? 2 * widest : null;
    }

    private static Shape Find(Toolpath path, StockBox bar)
    {
        // The last time that it closes. A part that the program begins with in it is the one that it makes after that.
        var stages = path.Stages;
        int closes = Enumerable.Range(0, stages.Count).LastOrDefault(i => stages[i].Second && (i == 0 || !stages[i - 1].Second), -1);
        int at = closes < 0 || stages[closes].FromMove == 0 ? path.Moves.Count : stages[closes].FromMove;
        var simulation = new TurnedSimulation(path, bar);
        simulation.AdvanceTo(at, 0);
        var part = simulation.Current;
        return new(bar, part.Step, [.. Enumerable.Range(0, part.Slices).Select(i => part.RingsOf(i) is { Count: > 0 } rings ? rings[^1].Outer : 0.0)]);
    }
}
