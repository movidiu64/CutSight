using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>The move that made a place on the cut stock what it is.</summary>
/// <param name="MoveIndex">Index in <see cref="Toolpath.Moves"/>.</param>
/// <param name="Fraction">How far along the move the tool was when it got there, 0 to 1.</param>
public sealed record SurfaceOrigin(int MoveIndex, double Fraction)
{
    private const int Parts = 64; // of a move, to find where along it

    /// <summary>
    /// The move that cut the surface at a hit of <see cref="Heightmap.Raycast"/>: the one that took away the material
    /// just in front of it. Null for a surface of the blank.
    /// </summary>
    /// <param name="run">The whole program cut in the same stock.</param>
    /// <param name="shown">The stock that was hit: finished, or part of the way, or with pieces taken out.</param>
    /// <param name="direction">Of the ray, away from the viewer.</param>
    public static SurfaceOrigin? Find(StockRun run, Heightmap shown, StockHit hit, Vec3 direction, CancellationToken cancel = default)
    {
        if (shown.Nx != run.Result.Nx || shown.Ny != run.Result.Ny || InFront(run, shown, hit, direction) is not var (i, j, z))
            return null;

        // Material only goes away, so the saved states tell between which two of them it went: halved each time.
        var states = run.Saved;
        Heightmap? map = null;
        int at = 0;
        for (int first = 0, last = states.Count - 1; first <= last;)
        {
            cancel.ThrowIfCancellationRequested();
            int middle = (first + last) / 2;
            var state = run.At(states.Values[middle].State);
            if (state.SolidAt(i, j, z))
                (map, at, first) = (state, states.Keys[middle], middle + 1);
            else
                last = middle - 1;
        }
        map ??= new Heightmap(run.Stock, run.Cells);
        if (!map.SolidAt(i, j, z))
            return null; // there was never material: the outside of the blank

        var moves = run.Toolpath.Moves;
        for (; at < moves.Count; at++)
        {
            if ((at & 63) == 0)
                cancel.ThrowIfCancellationRequested();
            if (moves[at].NotCutting)
                continue;
            // The state before the move, to look closer at it, only where the move can be the one.
            bool near = run.Toolpath.IsWireEdm || Reaches(moves[at], run.Toolpath.ToolFor(moves[at]), map, i, j);
            var before = near ? map.Clone() : null;
            WireTaperCut.Cut(map, run.Toolpath, at, run.Operations[at]);
            if (map.SolidAt(i, j, z))
                continue;
            for (int part = 1; before is not null && part < Parts; part++)
            {
                double fraction = (double)part / Parts;
                WireTaperCut.Cut(before, run.Toolpath, at, run.Operations[at], fraction, 0);
                if (!before.SolidAt(i, j, z))
                    return new SurfaceOrigin(at, fraction);
            }
            return new SurfaceOrigin(at, 1);
        }
        return null;
    }

    /// <summary>The column in front of the surface, and a height in it where the program took the material away; null when it did not.</summary>
    private static (int I, int J, double Z)? InFront(StockRun run, Heightmap shown, StockHit hit, Vec3 direction)
    {
        var map = run.Result;
        if (!hit.OnSide)
        {
            // On top (or seen from below): a hair outside it.
            double z = hit.Point.Z + (direction.Z > 0 ? -1e-3 : 1e-3);
            return map.SolidAt(hit.I, hit.J, z) ? null : (hit.I, hit.J, z);
        }

        double across = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
        if (across < 1e-12)
            return null;
        double back = shown.Cell * 0.01 / across;
        double height = Math.Clamp(hit.Point.Z, shown.Bottom + 1e-3, shown.Top - 1e-3);
        if (shown.CellAt(hit.Point.X - direction.X * back, hit.Point.Y - direction.Y * back) is not (int i, int j))
            return null; // the side of the blank
        if (!map.SolidAt(i, j, height))
            return (i, j, height);

        // In front of it a piece was taken out: the cut that parted it is close by.
        (int I, int J, double Z)? nearest = null;
        double best = double.PositiveInfinity;
        for (int dj = -3; dj <= 3; dj++)
        {
            for (int di = -3; di <= 3; di++)
            {
                int ci = hit.I + di, cj = hit.J + dj;
                double distance = di * di + dj * dj;
                if (ci >= 0 && cj >= 0 && ci < map.Nx && cj < map.Ny && distance < best && !map.SolidAt(ci, cj, height))
                    (nearest, best) = ((ci, cj, height), distance);
            }
        }
        return nearest;
    }

    private static bool Reaches(Move move, ToolDefinition tool, Heightmap map, int i, int j)
    {
        if (move.Frame is not null)
            return true;
        double r = new ToolProfile(tool).Radius + map.Cell, x = map.CellX(i), y = map.CellY(j);
        var bounds = ArcMath.Bounds(move);
        return x >= bounds.Min.X - r && x <= bounds.Max.X + r && y >= bounds.Min.Y - r && y <= bounds.Max.Y + r;
    }
}
