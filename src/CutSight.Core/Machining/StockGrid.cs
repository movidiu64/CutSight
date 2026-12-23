using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>How fine the grid of the stock is: cells along its longer side.</summary>
public static class StockGrid
{
    public const int Draft = 400, Normal = Heightmap.DefaultMaxCellsPerSide, Fine = 1200, VeryFine = 2000;

    /// <summary>The finest grid chosen on its own; more costs memory and time that are not always there.</summary>
    public const int FinestAutomatic = 1600;

    /// <summary>
    /// A grid as fine as the program needs: the thinnest tool that cuts is eight cells wide, the kerf of a wire four.
    /// Never coarser than <see cref="Normal"/>.
    /// </summary>
    public static int Automatic(Toolpath toolpath, StockBox stock)
    {
        double cell = double.PositiveInfinity;
        foreach (var tool in toolpath.Moves.Where(m => !m.IsRapid && !m.NotCutting).DistinctBy(m => (m.Tool, m.CompensationRadius)).Select(toolpath.ToolFor))
            cell = Math.Min(cell, 2 * tool.CuttingRadius / (tool.Shape == ToolShape.Wire ? 4 : 8));
        double side = Math.Max(stock.Size.X, stock.Size.Y);
        return cell > 0 ? (int)Math.Clamp(Math.Ceiling(side / cell / 100) * 100, Normal, FinestAutomatic) : Normal;
    }

    /// <summary>The size of a cell, mm.</summary>
    public static double CellSize(StockBox stock, int cells) => Math.Max(Math.Max(stock.Size.X, stock.Size.Y) / Math.Max(cells, 2), 0.005);
}
