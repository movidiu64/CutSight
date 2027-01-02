using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>
/// What is above the tip of a probe on a probing move (<see cref="Move.Probes"/>). The move is drawn to its programmed end, but the machine stops it
/// where the tip touches: only what comes before that is a contact. The stock is known while it is cut, so there the end of the way is found. The
/// fixture is checked without it: once the tip is where the stock was at the start, the probe may have stopped.
/// </summary>
internal static class ProbeCheck
{
    /// <summary>The way is looked at in pieces of this length, mm, or in this many.</summary>
    private const double Piece = 0.5;
    private const int MostPieces = 400;

    public static int PiecesOf(Move move) => (int)Math.Clamp(Math.Ceiling(move.Length / Piece), 1, MostPieces);

    /// <summary>How deep the shank and the holder go into the stock before the tip meets it.</summary>
    /// <param name="places">Gets what is in the stock along the move.</param>
    public static (double Shank, double Holder) InStock(Heightmap map, CutHistory history, Toolpath toolpath, int index, List<(double At, ToolPart? Part)>? places)
    {
        const double least = MaterialSimulation.CollisionTolerance;
        var move = toolpath.Moves[index];
        var tool = toolpath.ToolFor(move);
        var whole = history.Complete(map.Probe([move], tool), map, move, index, deeper: false);
        if (whole.Shank < least && whole.Holder < least)
            return default;
        double shank = 0, holder = 0;
        int count = PiecesOf(move);
        for (int k = 0; k < count; k++)
        {
            var piece = move with { Start = Vec3.Lerp(move.Start, move.End, (double)k / count), End = Vec3.Lerp(move.Start, move.End, (k + 1.0) / count) };
            var here = map.Probe([piece], tool);
            if (here.Deepest >= least)
                break;
            here = history.Complete(here, map, piece, index, deeper: false);
            (shank, holder) = (Math.Max(shank, here.Shank), Math.Max(holder, here.Holder));
            places?.Add(((k + 0.5) / count, here.Holder >= least ? ToolPart.Holder : here.Shank >= least ? ToolPart.Shank : null));
        }
        return (shank, holder);
    }

    /// <summary>From where on along a straight move the tip may have touched the stock, as it was at the start; 1 or more when it does not come to it.</summary>
    /// <param name="radius">Of the tip, mm.</param>
    public static double MayStop(Move move, StockBox? stock, double radius)
    {
        if (stock is null)
            return 0;
        double from = 0, to = 1;
        var way = move.End - move.Start;
        return Within(move.Start.X, way.X, stock.Min.X - radius, stock.Max.X + radius) && Within(move.Start.Y, way.Y, stock.Min.Y - radius, stock.Max.Y + radius)
            && Within(move.Start.Z, way.Z, stock.Min.Z, stock.Max.Z) ? from : double.PositiveInfinity;

        bool Within(double at, double along, double min, double max)
        {
            if (Math.Abs(along) < 1e-12)
                return at > min && at < max;
            double a = (min - at) / along, b = (max - at) / along;
            (from, to) = (Math.Max(from, Math.Min(a, b)), Math.Min(to, Math.Max(a, b)));
            return from < to;
        }
    }
}
