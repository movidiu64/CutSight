using CutSight.Core.Geometry;

namespace CutSight.Core.Machining;

/// <summary>
/// The edges between smooth surfaces: where a slope, a round groove or the wall of a leaning tool or wire comes out of the stock or
/// meets a floor. The surface gets corners of its own there, between the columns, so that the edge is a line and not teeth.
/// </summary>
public sealed partial class StockSurface
{
    /// <summary>Columns that are looked at beside a tile: from an edge along its surfaces, and for their slopes.</summary>
    private const int CreaseReach = 5;

    private readonly float[] _edgeX, _edgeY; // from each face towards +X and +Y: 0 not looked at, 1 no edge, 2 to 3 where it is

    private float Z(int column, int face) => _z[_first[column] + face];

    /// <summary>The neighbour on a side (0 to 3: +X, +Y, −X, −Y) and the face joined there; a negative face where the surface ends.</summary>
    private (int Column, int Face) Beside(int column, int face, int side)
    {
        if (column < 0 || face < 0)
            return (-1, -1);
        int at = _first[column] + face, u = column % _width;
        return side switch
        {
            0 => u == _width - 1 ? (-1, -1) : (column + 1, _right[at]),
            1 => column + _width >= _columns ? (-1, -1) : (column + _width, _back[at]),
            2 => u == 0 ? (-1, -1) : (column - 1, _left[at]),
            _ => column < _width ? (-1, -1) : (column - _width, _front[at]),
        };
    }

    private float Height((int Column, int Face) place) => place.Column < 0 || place.Face < 0 ? float.NaN : Z(place.Column, place.Face);

    /// <summary>The edge between a face and the one joined to it on a side: how far it is from this column in cells, or null.</summary>
    private float? EdgeTo(int column, int face, int side)
    {
        var next = Beside(column, face, side);
        if (next.Column < 0 || next.Face < 0)
            return null;
        if (side >= 2)
            return 1 - EdgeAhead(next.Column, next.Face, side - 2);
        return EdgeAhead(column, face, side);
    }

    private float? EdgeAhead(int column, int face, int axis)
    {
        ref float at = ref (axis == 0 ? _edgeX : _edgeY)[_first[column] + face];
        if (at == 0)
            at = FindEdge(column, face, axis, out float found, out _) ? 2 + found : 1;
        return at > 1.5f ? at - 2 : null;
    }

    private bool FindEdge(int column, int face, int axis, out float at, out float z)
    {
        var next = Beside(column, face, axis);
        if (IsOnBottom(column, face) && IsOnBottom(next.Column, next.Face))
        {
            (at, z) = (0, 0);
            return false; // level, whatever is cut from below beside them
        }
        var before = Beside(column, face, axis + 2);
        var after = Beside(next.Column, next.Face, axis);
        // The columns at an upright wall are on its contour, with its edges.
        if (Math.Max(Math.Abs(Z(column, face) - Height(before)), Math.Abs(Height(after) - Height(next))) > _step && (IsAtWall(column) || IsAtWall(next.Column)))
        {
            (at, z) = (0, 0);
            return false;
        }
        return StockCrease.Between(Height(Beside(before.Column, before.Face, axis + 2)), Height(before), Z(column, face), Height(next),
            Height(after), Height(Beside(after.Column, after.Face, axis)), (float)_map.Cell, out at, out z);
    }

    /// <summary>A lower face on the bottom of the block, which is drawn on its own.</summary>
    private bool IsOnBottom(int column, int face) => (face & 1) == 0 && Z(column, face) == (float)_map.Bottom;

    private bool IsAtWall(int column) => Place(column) is { IsWall: true, IsFixed: false };

    /// <summary>Where a layer or a gap that a face is a side of ends in a tip on a side: how far, in cells, and at which height.</summary>
    private (float At, float Z)? TipTo(int column, int face, int side)
    {
        int at = _first[column] + face, joined = side switch { 0 => _right[at], 1 => _back[at], 2 => _left[at], _ => _front[at] };
        if (joined >= 0)
            return null;
        int other = Wall(joined), back = (side + 2) % 4;
        var (mine, others) = (Beside(column, face, back), Beside(column, other, back));
        if (mine.Column < 0 || mine.Face < 0 || others.Face < 0)
            return null;
        var (mine2, others2) = (Beside(mine.Column, mine.Face, back), Beside(others.Column, others.Face, back));
        float z = Z(column, face), before = Height(mine), before2 = Height(mine2);
        if (StockCrease.Tip(Math.Abs(Z(column, other) - z), Math.Abs(Height(others) - before), Math.Abs(Height(others2) - before2)) is not { } tip)
            return null;
        // On the flatter one of its two faces: that one is carried on better.
        float o = Z(column, other), slope = z - before, slopeOther = o - Height(others);
        return (tip, Math.Abs(slope) < Math.Abs(slopeOther) || (Math.Abs(slope) == Math.Abs(slopeOther) && face < other) ? z + slope * tip : o + slopeOther * tip);
    }

    /// <summary>A corner of a piece of the surface: a face of a column, or a point on an edge between two of them.</summary>
    /// <param name="Point">Its number in <see cref="Points"/>; negative on an edge, where each side has a corner of its own.</param>
    /// <param name="Before">On an edge: the corner of the surface before it. A column has the same one on both sides.</param>
    /// <param name="Turn">On an edge: the angle that the surface turns by.</param>
    /// <param name="WallAfter">An upright wall follows, not more of the surface.</param>
    private readonly record struct Node(int Point, SurfacePoint Before, SurfacePoint After, float Turn = 0, bool WallAfter = false)
    {
        public bool IsEdge => Point < 0;
    }

    /// <summary>The point where two surfaces meet between two neighbouring columns, or null where the surface goes on.</summary>
    private Node? EdgeNode(int from, int fromFace, int to, int toFace)
    {
        bool ahead = to > from;
        var (column, face, next, nextFace) = ahead ? (from, fromFace, to, toFace) : (to, toFace, from, fromFace);
        int axis = next == column + 1 ? 0 : 1;
        if (EdgeAhead(column, face, axis) is not { } at)
            return null;
        FindEdge(column, face, axis, out _, out float z);
        // Where the columns are drawn beside the middles of their cells, so is the edge.
        var (a, b) = (Points[Point(column, face)], Points[Point(next, nextFace)]);
        float aside = (1 - at) * (a.Z - Z(column, face)) + at * (b.Z - Z(next, nextFace));
        var place = a with
        {
            X = a.X + at * (b.X - a.X), Y = a.Y + at * (b.Y - a.Y), Z = Math.Clamp(z + aside, (float)_map.Bottom, (float)_map.Top),
        };
        var other = b with { X = place.X, Y = place.Y, Z = place.Z };
        float cell = (float)_map.Cell, first = Z(column, face) - Height(Beside(column, face, axis + 2)), second = Height(Beside(next, nextFace, axis)) - Z(next, nextFace);
        float turn = Math.Abs(MathF.Atan(second / cell) - MathF.Atan(first / cell));
        return ahead ? new Node(-1, place, other, turn) : new Node(-1, other, place, turn);
    }

    /// <summary>The point where a layer or a gap ends in a tip beside a column, or null where it ends at a wall.</summary>
    private Node? TipNode(int column, int face, int other, int side)
    {
        if (TipTo(column, Math.Min(face, other), side) is not { } tip)
            return null;
        var (a, b) = (Points[Point(column, face)], Points[Point(column, other)]);
        float away = tip.At * (float)_map.Cell * (side < 2 ? 1 : -1);
        var place = a with { X = a.X + (side % 2 == 0 ? away : 0), Y = a.Y + (side % 2 == 1 ? away : 0), Z = Math.Clamp(tip.Z, (float)_map.Bottom, (float)_map.Top) };
        return new Node(-1, place, b with { X = place.X, Y = place.Y, Z = place.Z }, MathF.PI);
    }

    /// <summary>Draws a piece of the surface. Where edges cross it, each of its sides is lit and coloured on its own.</summary>
    private void Piece(ReadOnlySpan<Node> nodes)
    {
        Span<int> edges = stackalloc int[nodes.Length];
        int count = 0;
        for (int n = 0; n < nodes.Length; n++)
        {
            if (nodes[n].IsEdge) edges[count++] = n;
        }
        Span<int> side = stackalloc int[nodes.Length + 2];
        if (count == 0)
        {
            for (int n = 0; n < nodes.Length; n++)
                side[n] = nodes[n].Point;
            Fan(side[..nodes.Length]);
            return;
        }
        if (count == 1)
        {
            // An edge that ends here: round its last point, from one side to the other.
            var end = nodes[edges[0]];
            for (int n = 1; n + 1 < nodes.Length; n++)
            {
                int a = nodes[(edges[0] + n) % nodes.Length].Point, b = nodes[(edges[0] + n + 1) % nodes.Length].Point;
                Face(Add(2 * n < nodes.Length ? end.After : end.Before), a, b);
            }
            return;
        }
        // Two lie on one line. Another one that meets it, as where two chords of a round wall reach its rim, ends there.
        var (first, second) = nodes[edges[0]].Turn >= nodes[edges[1]].Turn ? (edges[0], edges[1]) : (edges[1], edges[0]);
        for (int k = 2; k < count; k++)
        {
            int n = edges[k];
            if (nodes[n].Turn > nodes[first].Turn) (first, second) = (n, first);
            else if (nodes[n].Turn > nodes[second].Turn) second = n;
        }
        Side(nodes, first, second, side);
        Side(nodes, second, first, side);
    }

    /// <summary>The part of a piece from one point on an edge to another.</summary>
    private void Side(ReadOnlySpan<Node> nodes, int from, int to, Span<int> corners)
    {
        int length = 0;
        corners[length++] = Add(nodes[from].After);
        for (int n = (from + 1) % nodes.Length; n != to; n = (n + 1) % nodes.Length)
            corners[length++] = nodes[n].IsEdge ? Add(nodes[n].Before) : nodes[n].Point;
        corners[length++] = Add(nodes[to].Before);
        Fan(corners[..length]);
    }

    private void Fan(ReadOnlySpan<int> corners)
    {
        if (corners.Length == 4)
        {
            Quad(corners[0], corners[1], corners[2], corners[3]);
            return;
        }
        int from = corners.Length / 2;
        for (int n = 1; n + 1 < corners.Length; n++)
            Face(corners[from], corners[(from + n) % corners.Length], corners[(from + n + 1) % corners.Length]);
    }

    private int Add(in SurfacePoint point)
    {
        Points.Add(point);
        return Points.Count - 1;
    }
}
