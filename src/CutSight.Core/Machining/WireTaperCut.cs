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

    /// <summary>Puts the leaning walls into the stock after a piece was taken out; false when there are none.</summary>
    public static bool Apply(Heightmap map, Toolpath toolpath) => WireRuledCut.ApplyWalls(map, toolpath);

    internal static bool Out(Heightmap map, double x, double y, double programPlane)
    {
        if (map.CellAt(x, y) is not (int i, int j) || map.IsOutside(i, j))
            return true;
        double z = Math.Clamp(programPlane, map.Bottom, map.Top);
        if (z < map.Floor(i, j) - 1e-3 || z > map[i, j] + 1e-3 || map[i, j] - map.Floor(i, j) < 1e-3)
            return true; // also where nothing is left, with the program plane on a face of the stock
        return map.Gap(i, j) is { } gap && z > gap.Low + 1e-3 && z < gap.High - 1e-3; // in a leaning kerf
    }
}
