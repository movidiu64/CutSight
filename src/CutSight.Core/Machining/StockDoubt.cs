using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>
/// What makes the stock less sure than it looks: a cycle or a code before a move that is not simulated, so that the material it takes away
/// on the machine still stands here, and a bar that does not lie where the rotary table turns it.
/// </summary>
public static class StockDoubt
{
    /// <summary>How far the middle of a bar may be from the axis of its table, mm.</summary>
    private const double Off = 0.01;

    /// <summary>The first line that is not simulated and that the program comes to before this move; null when there is none.</summary>
    public static int? NotSimulatedBefore(Toolpath toolpath, int move)
    {
        foreach (int line in toolpath.Diagnostics.Where(d => d.Kind == DiagnosticKind.NotSimulated && d.Severity != DiagnosticSeverity.Info).Select(d => d.Line).Distinct().Order())
        {
            // Subprograms often stand below the main program: when a line is run tells the first move of it, or of the next line with one.
            int next = int.MaxValue, first = -1;
            for (int i = 0; i < toolpath.Moves.Count; i++)
            {
                if (toolpath.Moves[i].Line is var at && at >= line && at < next)
                    (next, first) = (at, i);
            }
            if (first >= 0 && first <= move)
                return line;
        }
        return null;
    }

    /// <summary>The same as words behind a message about material that is hit.</summary>
    public static LocalText After(Toolpath toolpath, Collision hit, LocalText message) => NotSimulatedBefore(toolpath, hit.MoveIndex) is { } line
        ? $"{message} But line {line + 1} is not simulated: what it cuts on the machine still stands here, so this may only follow from that."
        : message;

    /// <summary>A bar on a rotary table that does not lie round its axis: most of what is hit then only follows from that.</summary>
    public static Diagnostic? BarBesideAxis(Toolpath toolpath, StockBox stock)
    {
        if (toolpath.TurnedTable is not { } table || stock.Shape != StockShape.Bar || Math.Abs(stock.CentreY - table.Y) + Math.Abs(stock.CentreZ - table.Z) < Off)
            return null;
        return new Diagnostic(toolpath.Moves.First(m => m.Rotary is not null).Line, DiagnosticSeverity.Error,
            $"The bar does not lie where the rotary table turns it: its middle is at Y{stock.CentreY:0.###} Z{stock.CentreZ:0.###} mm, the axis of the table at Y{table.Y:0.###} Z{table.Z:0.###} mm. Correct this first: other messages about the stock may only follow from it. A bar without Y and Z in its STOCK comment lies round the axis.",
            DiagnosticKind.Check);
    }
}
