using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>
/// Wire cuts in the stock, upright or leaning. While a piece is in, a leaning wire leaves a slanted kerf through the
/// columns. Which side of it is the part shows only after the slug (or the frame) is taken out, so the walls are
/// worked out then: each column keeps the heights where it is on the part's side of the wire.
/// </summary>
public static class WireTaperCut
{
    /// <summary>Cuts a move of a wire (or its first part, or all of it and a part of the swing after it) into the stock.</summary>
    /// <param name="from">The part of the move before this one is cut already.</param>
    internal static CutResult Cut(Heightmap map, Toolpath toolpath, int index, byte operation, double fraction = 1, double swing = 1, double from = 0)
    {
        var move = toolpath.Moves[index];
        var tool = toolpath.ToolFor(move);
        if (WireRuledCut.Applies(toolpath, index) && toolpath.Wire is { TableToProgram: double tp, TableToNext: double tn })
            return map.CutRuled(WireRuledCut.Pieces(toolpath, index, Math.Min(fraction, 1), map.Cell, swing: swing), tool.CuttingRadius, tp, tn, operation);
        return map.Cut(move, tool, operation, fraction, from);
    }

    /// <summary>How much material stands in the way of a wire that moves without power, mm along it.</summary>
    /// <param name="map">A copy of the stock: what the wire goes through is taken out of it, so that the way back is not told again.</param>
    internal static double InTheWay(Heightmap map, Toolpath toolpath, int index)
    {
        var (move, tool) = (toolpath.Moves[index], toolpath.ToolFor(toolpath.Moves[index]));
        return (toolpath.WireLeans(index) && toolpath.Wire is { TableToProgram: double tp, TableToNext: double tn }
            ? map.CutRuled(WireRuledCut.Pieces(toolpath, index, 1, map.Cell), tool.CuttingRadius, tp, tn, 0) : map.Cut(move, tool, 0)).Deepest;
    }

    /// <summary>Puts the leaning walls into the stock after a piece was taken out; false when there are none.</summary>
    public static bool Apply(Heightmap map, Toolpath toolpath) => WireRuledCut.ApplyWalls(map, toolpath);

    internal static bool Out(Heightmap map, double x, double y, double programPlane)
    {
        if (map.CellAt(x, y) is not (int i, int j) || map.IsOutside(i, j))
            return true;
        double z = Math.Clamp(programPlane, map.Bottom, map.Top);
        if (map[i, j] - map.Floor(i, j) < 1e-3)
            return true; // nothing is left, with the program plane on a face of the stock
        foreach (var layer in map.Solid(i, j, stackalloc Layer[2]))
        {
            if (z >= layer.Low - 1e-3 && z <= layer.High + 1e-3)
                return false;
        }
        return true; // also in a leaning kerf
    }
}
