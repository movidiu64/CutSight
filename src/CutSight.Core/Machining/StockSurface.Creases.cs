using CutSight.Core.Geometry;

namespace CutSight.Core.Machining;

/// <summary>
/// The edges where the wall of a leaning wire comes out of the stock. The grid knows them only to a cell, which shows as
/// teeth; but the wall is known exactly in every column it goes through, so the edge is where it reaches the level face.
/// </summary>
public sealed partial class StockSurface
{
    /// <summary>Columns that are looked at beside a tile: from the edge to the wall, and along it for its slope.</summary>
    private const int CreaseReach = 4;

    /// <summary>How far a corner is moved to an edge at most, in cells.</summary>
    private const double FarthestEdge = 1.5;

    /// <summary>A corner on such an edge.</summary>
    /// <param name="Level">The height of the level face, where the edge is.</param>
    /// <param name="Wall">The direction the wall faces, out of the material.</param>
    /// <param name="IsOnWall">The corner is one of the wall itself (the other face of a layer that ends in a knife edge).</param>
    private readonly record struct Crease(float X, float Y, float Level, Vec3 Wall, byte Operation, bool IsOnWall);

    private readonly bool _hasCreases;
    private readonly int[] _creaseOf = []; // of each face: 0 not looked at, −1 none, else one more than its place in the list
    private readonly List<Crease> _creases = [];
    private readonly Dictionary<int, Crease> _creased = []; // by point

    private Crease? CreaseAt(int column, int face)
    {
        if (!_hasCreases)
            return null;
        ref int at = ref _creaseOf[_first[column] + face];
        if (at == 0)
        {
            var found = Inside(column) ? KnifeEdge(column, face) ?? Edge(column, face) : null;
            if (found is { } crease)
            {
                _creases.Add(crease);
                at = _creases.Count;
            }
            else
            {
                at = -1;
            }
        }
        return at > 0 ? _creases[at - 1] : null;
    }

    /// <summary>Whether what is beside a column's neighbours is known here too.</summary>
    private bool Inside(int column)
    {
        int u = column % _width, v = column / _width;
        return u >= 2 && v >= 2 && u < _width - 2 && v < _columns / _width - 2;
    }

    /// <summary>The neighbour on a side (0 to 3: +X, +Y, −X, −Y) and the face joined there; a negative face where the layer ends.</summary>
    private (int Column, int Face) Beside(int column, int face, int side)
    {
        int at = _first[column] + face;
        return side switch
        {
            0 => (column + 1, _right[at]),
            1 => (column + _width, _back[at]),
            2 => (column - 1, _left[at]),
            _ => (column - _width, _front[at]),
        };
    }

    private float Z(int column, int face) => _z[_first[column] + face];

    /// <summary>How much higher the surface is on a side, or null where it ends.</summary>
    private float? Rise(int column, int face, int side) =>
        Beside(column, face, side) is var (next, joined) && joined >= 0 ? Z(next, joined) - Z(column, face) : null;

    /// <summary>A layer that gets thinner towards its end: both its faces meet where the wall of the wire reaches the level one.</summary>
    private Crease? KnifeEdge(int column, int face)
    {
        int other = face ^ 1;
        bool ends = false;
        for (int side = 0; side < 4 && !ends; side++)
            ends = Beside(column, face, side).Face < 0;
        if (!ends)
            return null;
        bool level = IsLevelFace(column, face);
        if (level == IsLevelFace(column, other))
            return null;
        var (flat, wall) = level ? (face, other) : (other, face);
        var (gx, gy) = (Along(0), Along(1));
        return OnEdge(column, wall, gx, gy, Z(column, flat), column) is { } move
            && Beside(column, face, Math.Abs(move.X) > Math.Abs(move.Y) ? move.X > 0 ? 0 : 2 : move.Y > 0 ? 1 : 3).Face < 0
            ? Make(column, move, Z(column, flat), wall, gx, gy, _cutBy[_first[column] + wall], !level) : null;

        // The slope of the wall along X or Y, for a cell.
        double Along(int axis)
        {
            float? ahead = Rise(column, wall, axis), behind = -Rise(column, wall, axis + 2);
            return ahead is { } a && behind is { } b ? (a + b) / 2 : ahead ?? behind ?? 0;
        }
    }

    /// <summary>A level face beside the wall: its last column goes to where the wall reaches its height.</summary>
    private Crease? Edge(int column, int face)
    {
        if (!IsLevelFace(column, face))
            return null;
        float level = Z(column, face);
        Span<(double X, double Y)> moves = stackalloc (double, double)[4];
        Crease? first = null;
        int count = 0;
        for (int side = 0; side < 4; side++)
        {
            var (next, wall) = Beside(column, face, side);
            if (wall < 0 || Z(next, wall) == level || CreaseLevel(next, wall, side, level) is not { } slope)
                continue;
            var (gx, gy) = slope;
            if (OnEdge(next, wall, gx, gy, level, column) is not { } move)
                continue;
            moves[count++] = move;
            first ??= Make(column, move, level, wall, gx, gy, _cutBy[_first[next] + wall], false);
        }
        if (first is not { } crease)
            return null;
        // Where two walls meet in a corner it is on both edges.
        var (x, y) = moves[0];
        for (int n = 1; n < count; n++)
        {
            var (u, v) = moves[n];
            double cross = x * v - y * u, a = x * x + y * y, b = u * u + v * v;
            if (Math.Abs(cross) < 0.3 * Math.Sqrt(a * b) || Math.Abs(cross) < 1e-6)
                continue;
            double cx = (a * v - b * y) / cross, cy = (b * x - a * u) / cross;
            if (cx * cx + cy * cy <= FarthestEdge * FarthestEdge)
                return At(column, crease, cx, cy);
        }
        return crease;
    }

    /// <summary>The slope of the wall in a column beside a level face, for a cell; null when no wall goes on there.</summary>
    /// <param name="side">The side of the level face the column is on.</param>
    private (double X, double Y)? CreaseLevel(int column, int wall, int side, float level)
    {
        float height = Z(column, wall), last = level - height;
        // Towards the level face the last step is only a part of one.
        if (-Rise(column, wall, side) is not { } step || step * last <= 0 || Math.Abs(last) > 1.3f * Math.Abs(step))
            return null;
        int across = (side + 1) % 4;
        float sum = 0;
        int count = 0;
        foreach (int way in (ReadOnlySpan<int>)[across, (across + 2) % 4])
        {
            if (Rise(column, wall, way) is not { } rise || height + rise == level)
                continue;
            sum += way < 2 ? rise : -rise;
            count++;
        }
        double along = side < 2 ? -step : step, other = count > 0 ? sum / count : 0;
        return side % 2 == 0 ? (along, other) : (other, along);
    }

    /// <summary>From a column to the nearest place where a wall reaches a height, in cells; null when that is not beside it.</summary>
    /// <param name="wallColumn">The column the height of the wall is known in.</param>
    private (double X, double Y)? OnEdge(int wallColumn, int wall, double gx, double gy, float level, int column)
    {
        double steep = gx * gx + gy * gy, cell = _map.Cell;
        if (steep < 0.25 * cell * cell)
            return null;
        int u = column % _width - wallColumn % _width, v = column / _width - wallColumn / _width;
        double beyond = Z(wallColumn, wall) + gx * u + gy * v - level;
        if (beyond * (Z(wallColumn, wall) - level) > 0 != (column == wallColumn))
            return null; // the wall has not reached it there yet
        var (x, y) = (-beyond * gx / steep, -beyond * gy / steep);
        return x * x + y * y <= FarthestEdge * FarthestEdge ? (x, y) : null;
    }

    private Crease Make(int column, (double X, double Y) move, float level, int wall, double gx, double gy, byte operation, bool isOnWall)
    {
        double up = (wall & 1) == 1 ? 1 : -1, cell = _map.Cell, length = Math.Sqrt(gx * gx + gy * gy + cell * cell);
        var normal = new Vec3(-gx * up / length, -gy * up / length, cell * up / length);
        return At(column, new Crease(0, 0, level, normal, operation, isOnWall), move.X, move.Y);
    }

    private Crease At(int column, Crease crease, double x, double y) => crease with
    {
        X = (float)(_map.CellX(_i0 + column % _width) + x * _map.Cell),
        Y = (float)(_map.CellY(_j0 + column / _width) + y * _map.Cell),
    };

    /// <summary>Whether a face goes on at the same height on one side at least of every pair of opposite ones where it goes on.</summary>
    private bool IsLevelFace(int column, int face)
    {
        for (int axis = 0; axis < 2; axis++)
        {
            float? a = Rise(column, face, axis), b = Rise(column, face, axis + 2);
            if ((a is not null || b is not null) && a != 0 && b != 0)
                return false;
        }
        return Rise(column, face, 0) == 0 || Rise(column, face, 1) == 0 || Rise(column, face, 2) == 0 || Rise(column, face, 3) == 0;
    }

    /// <summary>A triangle of the wall itself up to its edge: with corners of its own, lit and coloured as the wall. False for any other.</summary>
    private bool OnWall(int a, int b, int c)
    {
        Crease? edge = null;
        foreach (int p in (ReadOnlySpan<int>)[a, b, c])
        {
            if (_creased.TryGetValue(p, out var crease))
                edge ??= crease;
        }
        if (edge is not { } wall)
            return false;
        var flat = Flat(Points[a], Points[b], Points[c]);
        double up = wall.Wall.Z > 0 ? 1 : -1, facing = flat.X * wall.Wall.X + flat.Y * wall.Wall.Y + flat.Z * wall.Wall.Z;
        if (facing < 0.5 || facing < flat.Z * up)
            return false;
        int start = Points.Count;
        foreach (int p in (ReadOnlySpan<int>)[a, b, c])
        {
            var point = Points[p];
            Points.Add(_creased.TryGetValue(p, out var crease)
                ? point with { NormalX = (float)crease.Wall.X, NormalY = (float)crease.Wall.Y, NormalZ = (float)crease.Wall.Z, Operation = crease.Operation }
                : point);
        }
        Triangle(start, start + 1, start + 2);
        return true;
    }
}
