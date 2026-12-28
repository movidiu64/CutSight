namespace CutSight.Core.Machining;

/// <summary>
/// Where two smooth surfaces of the stock meet between two columns. Every column is exact, so each surface can be carried on
/// from its own columns to where it meets the other one: the edge is there, not at a step of the grid.
/// </summary>
internal static class StockCrease
{
    /// <summary>A bend smaller than this many cells of height in one cell is none.</summary>
    private const float SmallestBend = 0.04f;

    /// <summary>So much more than the surfaces beside it an edge turns.</summary>
    private const float SharperThanRound = 1.6f, SharperThanEnd = 13;

    /// <summary>So many cells of height in one cell.</summary>
    private const float NearlyUpright = 8;

    /// <summary>
    /// The edge between two neighbouring columns, from the heights of six in a row (not a number where the surface ends).
    /// False where the surface goes on smoothly, and where it jumps: that is an upright wall.
    /// </summary>
    /// <param name="at">How far the edge is from the third column to the fourth, 0 to 1.</param>
    /// <param name="z">The height of the edge.</param>
    public static bool Between(float a2, float a1, float a, float b, float b1, float b2, float cell, out float at, out float z)
    {
        (at, z) = (0, 0);
        float step = b - a, first = a - a1, second = b1 - b;
        if (!(Math.Abs(second - first) > SmallestBend * cell))
            return false; // straight on, or nothing to carry on from
        float bendA = first - (a1 - a2), bendB = b2 - b1 - second;
        float sharp = Math.Abs(second - first);
        if (Math.Max(Math.Abs(bendA + step - first), Math.Abs(second - step + bendB)) > 1.1f * sharp)
            return false; // more of an edge is beside these two, and one of them stands beyond it
        if (IsLone(first, a1 - a2) || IsLone(second, b2 - b1) || TurnsUpright(first, bendA, cell) || TurnsUpright(second, bendB, cell))
            return false;
        // A round surface turns as much in the columns beside these; an edge turns here alone.
        float angleA = MathF.Atan(first / cell), angleB = MathF.Atan(second / cell), turn = angleB - angleA;
        float round = Along(angleA - MathF.Atan((a1 - a2) / cell)) + Along(MathF.Atan((b2 - b1) / cell) - angleB);
        bool isShort = float.IsNaN(bendA) || float.IsNaN(bendB); // one that ends here may be about to turn upright
        if (Math.Abs(turn) < (isShort ? SharperThanEnd : SharperThanRound) * round || (float.IsNaN(bendA) && float.IsNaN(bendB) && sharp < cell / 2))
            return false;
        if (float.IsNaN(bendA)) bendA = 0;
        if (float.IsNaN(bendB)) bendB = 0;
        return Meet(bendA, bendB, out at, out z) || ((bendA != 0 || bendB != 0) && Meet(0, 0, out at, out z));

        // One column alone between a floor and a top: how steep the wall it is on is, cannot be told from it.
        bool IsLone(float slope, float before) => Math.Abs(slope) > StockContour.WallStep * cell && Math.Abs(before) < 0.15f * Math.Abs(slope);

        float Along(float beside) => beside * turn > 0 ? Math.Abs(beside) : 0;

        bool Meet(float bendA, float bendB, out float at, out float z)
        {
            (at, z) = (0, 0);
            // How much higher the first surface is than the second one, at both columns.
            float here = a - From(b, -second, bendB, 1), there = From(a, first, bendA, 1) - b;
            float bend = Math.Abs(here - there);
            // As good as on one of the two; at a wall that is nearly upright that is not to be told.
            if (here * there >= 0 && Math.Min(Math.Abs(here), Math.Abs(there)) < 0.1f * Math.Min(bend, cell) && bend < NearlyUpright * cell)
                (here, there) = Math.Abs(here) < Math.Abs(there) ? (0f, there) : (here, 0f);
            else if (here * there >= 0)
                return false;
            if (bend < SmallestBend * cell || Math.Abs(bendA) + Math.Abs(bendB) > bend)
                return false;
            float low = 0, high = 1;
            for (int k = 0; k < 4; k++)
            {
                at = low + (high - low) * here / (here - there);
                float middle = From(a, first, bendA, at) - From(b, -second, bendB, 1 - at);
                if (middle * here > 0) (low, here) = (at, middle);
                else (high, there) = (at, middle);
                if (here == there)
                    break;
            }
            z = Math.Abs(first) < Math.Abs(second) ? From(a, first, bendA, at) : From(b, -second, bendB, 1 - at); // the flatter one is surer
            return true;
        }
    }

    /// <summary>Whether a steep surface gets steeper so fast that it is upright soon, as at the rim of a groove as deep as the radius of its ball nose.</summary>
    private static bool TurnsUpright(float slope, float bend, float cell) =>
        Math.Abs(slope) > StockContour.WallStep * cell && Math.Abs(bend) > 0.28f * Math.Abs(slope);

    /// <summary>Whether the step between two columns is a part of a smooth surface, on one side of it at least.</summary>
    public static bool GoesOn(float a2, float a1, float a, float b, float b1, float b2, float cell)
    {
        float step = Math.Abs(b - a);
        return Fits(a2, a1, a, b) || Fits(b2, b1, b, a);

        bool Fits(float c2, float c1, float c, float next)
        {
            float slope = c - c1, bend = slope - (c1 - c2);
            return !TurnsUpright(slope, bend, cell) && Math.Abs(From(c, slope, float.IsNaN(bend) ? 0 : bend, 1) - next) < 0.25f * step;
        }
    }

    /// <summary>
    /// How far beyond a column a layer (or a gap) that gets thinner ends, from its thickness there and in the two columns
    /// before it; null where it does not end like that within a cell: its end is an upright wall.
    /// </summary>
    public static float? Tip(float thickness, float before, float before2)
    {
        float slope = thickness - before, bend = slope - (before - before2);
        if (!(slope < 0) || -slope * 1.25f < thickness)
            return null;
        float at = -thickness / slope;
        if (Math.Abs(bend) < 0.5f * -slope)
        {
            for (int k = 0; k < 2; k++)
            {
                float turn = slope + bend * (at + 0.5f);
                if (turn >= 0)
                    return Math.Min(-thickness / slope, 1);
                at -= From(thickness, slope, bend, at) / turn;
            }
        }
        return Math.Clamp(at, 0, 1);
    }

    /// <summary>A height carried on past its column.</summary>
    /// <param name="slope">The step to the column from the one before it.</param>
    /// <param name="bend">How much larger that step is than the one before.</param>
    public static float From(float height, float slope, float bend, float at) => height + at * (slope + bend * (at + 1) / 2);
}
