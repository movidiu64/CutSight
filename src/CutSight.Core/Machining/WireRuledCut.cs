using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>
/// A leaning wire in the stock, with a taper angle or in 4 axes: it runs along one shape on the program plane (TP)
/// and another on the other face (TN, <see cref="Toolpath.TaperPath"/>), so the wall between them is a ruled surface.
/// </summary>
internal static class WireRuledCut
{
    /// <summary>A piece is no longer than this many cells, so that the cells round it are few.</summary>
    private const int CellsPerPiece = 48;

    /// <summary>Whether a move cuts with the wire leaning.</summary>
    public static bool Applies(Toolpath toolpath, int index)
    {
        var move = toolpath.Moves[index];
        return !move.NotCutting && (!move.IsRapid || move.Other is not null) && toolpath.Wire is { Thickness: not null } && toolpath.WireLeans(index);
    }

    /// <summary>A move (or its first part) in pieces that are straight on both faces; when it is done, the swing after it too, or its first part.</summary>
    public static IEnumerable<RuledPiece> Pieces(Toolpath toolpath, int index, double fraction, double cell, double tolerance = 0.002, double swing = 1)
    {
        var move = toolpath.Moves[index];
        // Corners on the other face only: the wire swings round them when this end has arrived.
        var swings = toolpath.Swings(index);
        var others = toolpath.OtherMoves(index).Except(swings).ToList();
        double total = others.Sum(o => o.Length);
        double from = 0, done = 0;
        var a = move.Start;
        var c = toolpath.OtherEnd(index, 0) ?? move.Start;
        // One stretch for each piece on the other face (its move, and corners that are only there).
        int stretches = Math.Max(1, others.Count);
        for (int k = 0; k < stretches && from < fraction; k++)
        {
            double length = k < others.Count ? others[k].Length : 0;
            done += length;
            double to = k == stretches - 1 || total <= 0 ? 1 : done / total;
            if (to <= from)
                continue;
            double share = to - from;
            int parts = (int)Math.Ceiling(Math.Max(length, move.Length * share) / (CellsPerPiece * cell));
            if (move.IsArc)
                parts = Math.Max(parts, (int)Math.Ceiling(ArcMath.SegmentCount(move, tolerance) * share));
            if (k < others.Count && others[k].IsArc)
                parts = Math.Max(parts, ArcMath.SegmentCount(others[k], tolerance));
            parts = Math.Max(1, parts);
            for (int n = 1; n <= parts; n++)
            {
                double at = from + share * n / parts;
                bool last = at >= fraction;
                if (last)
                    at = fraction;
                var b = ToolpathTimeline.PointAt(move, at);
                var d = at >= 1 && others.Count > 0 ? others[^1].End : toolpath.OtherEnd(index, at) ?? b;
                yield return new RuledPiece(a.X, a.Y, b.X, b.Y, c.X, c.Y, d.X, d.Y);
                (a, c) = (b, d);
                if (last)
                    break;
            }
            from = to;
        }
        if (fraction < 1)
            yield break;
        a = move.End;
        double left = swing * swings.Sum(s => s.Length);
        foreach (var corner in swings)
        {
            if (left <= 0)
                yield break;
            double share = corner.Length > left ? left / corner.Length : 1;
            left -= corner.Length;
            int parts = corner.IsArc ? Math.Max(1, (int)Math.Ceiling(ArcMath.SegmentCount(corner, tolerance) * share)) : 1;
            for (int n = 1; n <= parts; n++)
            {
                var start = ToolpathTimeline.PointAt(corner, share * (n - 1) / parts);
                var end = ToolpathTimeline.PointAt(corner, share * n / parts);
                yield return new RuledPiece(a.X, a.Y, a.X, a.Y, start.X, start.Y, end.X, end.Y);
            }
        }
    }

    /// <summary>A move with no part on either side.</summary>
    private const int Fell = 2;

    /// <summary>One wall's kerf in one column.</summary>
    private readonly record struct ColumnSpan(int Cell, int Contour, int Part, byte Operation, KerfSpan Span);

    /// <summary>
    /// The walls, once a piece is out: a column the wire went through keeps the heights on the part's side of it.
    /// Which side that is shows in the program plane, where the piece taken out leaves nothing.
    /// </summary>
    public static bool ApplyWalls(Heightmap map, Toolpath toolpath)
    {
        if (toolpath.Wire is not { TableToProgram: double tp, TableToNext: double tn } || Math.Abs(tn - tp) < 1e-9 || !map.PiecesOut
            || toolpath.TaperPath is null)
            return false;
        double tBottom = (map.Bottom - tp) / (tn - tp), tTop = (map.Top - tp) / (tn - tp);
        double low = Math.Min(tBottom, tTop), high = Math.Max(tBottom, tTop);

        var found = new List<ColumnSpan>();
        var fell = new HashSet<int>();
        int contour = 0;
        var operations = MaterialSimulation.OperationOfMoves(toolpath);
        var moves = toolpath.Moves;
        for (int first = 0; first < moves.Count;)
        {
            int end = first;
            while (end < moves.Count && !moves[end].NotCutting && !moves[end].IsRapid)
                end++;
            if (end == first)
            {
                first++;
                continue;
            }
            if (Enumerable.Range(first, end - first).Any(toolpath.WireLeans))
            {
                var sides = PartSides(map, toolpath, first, end, tp);
                for (int i = first; i < end; i++)
                {
                    if (sides[i - first] == Fell)
                    {
                        KerfCells(map, toolpath, i, fell);
                        contour++; // the way back of one pass and the way in of the next
                    }
                    else if (sides[i - first] != 0)
                        Collect(map, toolpath, i, contour, sides[i - first], operations[i], low, high, found);
                }
            }
            contour++;
            first = end;
        }
        // What stands over or under the wire's way through a piece that is out has gone with it.
        fell.ExceptWith(found.Select(f => f.Cell));
        foreach (int cell in fell)
            map.SetColumn(cell % map.Nx, cell / map.Nx, [], 0);
        if (found.Count == 0)
        {
            if (fell.Count > 0)
                map.MarkAllDirty();
            return fell.Count > 0;
        }

        found.Sort((x, y) => x.Cell != y.Cell ? x.Cell.CompareTo(y.Cell) : x.Contour != y.Contour ? x.Contour.CompareTo(y.Contour) : x.Span.From.CompareTo(y.Span.From));
        var material = new List<(double From, double To)>();
        for (int k = 0; k < found.Count;)
        {
            int cell = found[k].Cell;
            material.Clear();
            material.Add((low, high));
            // Every pass along the part, and every other cut, leaves only what is on its part's side.
            while (k < found.Count && found[k].Cell == cell)
            {
                int next = k;
                while (next < found.Count && found[next].Cell == cell && found[next].Contour == found[k].Contour)
                    next++;
                Keep(material, found, k, next, low, high);
                k = next;
            }
            map.SetColumn(cell % map.Nx, cell / map.Nx, material.Select(m => Heights(m.From, m.To)).Order().ToList(), found[k - 1].Operation);
        }
        map.MarkAllDirty();
        return true;

        (float Low, float High) Heights(double t1, double t2)
        {
            double a = tp + t1 * (tn - tp), b = tp + t2 * (tn - tp);
            return ((float)Math.Max(Math.Min(a, b), map.Bottom), (float)Math.Min(Math.Max(a, b), map.Top));
        }
    }

    /// <summary>Leaves in a column what one cut leaves: the heights outside its kerf on the part's side.</summary>
    private static void Keep(List<(double From, double To)> material, List<ColumnSpan> found, int first, int end, double low, double high)
    {
        var part = new List<(double From, double To)>();
        double from = low;
        int side = 0;           // the side of the wire the column is on from there
        double weight = -1;
        for (int k = first; k < end;)
        {
            // The kerfs of neighbouring pieces run into one; its lower and upper end say the sides.
            var span = found[k].Span;
            int ours = found[k].Part;
            var (start, to) = (span.From, span.To);
            var (below, belowWeight) = (span.SideBelow * ours, span.WeightBelow);
            var (above, aboveWeight) = (span.SideAbove * ours, span.WeightAbove);
            for (k++; k < end && found[k].Span.From <= to + 1e-6; k++)
            {
                var other = found[k].Span;
                ours = found[k].Part;
                if (other.From <= start + 1e-4 && other.WeightBelow > belowWeight)
                    (below, belowWeight) = (other.SideBelow * ours, other.WeightBelow);
                if (other.To > to + 1e-4 || (other.To > to - 1e-4 && other.WeightAbove > aboveWeight))
                    (above, aboveWeight) = (other.SideAbove * ours, other.WeightAbove);
                to = Math.Max(to, other.To);
            }
            if (start > from && (belowWeight >= weight ? below : side) > 0)
                part.Add((from, start));
            (from, side, weight) = (to, above, aboveWeight);
        }
        if (from < high && side > 0)
            part.Add((from, high));

        var both = new List<(double From, double To)>();
        foreach (var (a0, a1) in material)
        {
            foreach (var (b0, b1) in part)
            {
                double x = Math.Max(a0, b0), y = Math.Min(a1, b1);
                if (y > x + 1e-6)
                    both.Add((x, y));
            }
        }
        material.Clear();
        material.AddRange(both);
    }

    /// <summary>The cells that a move parts at the program plane.</summary>
    private static void KerfCells(Heightmap map, Toolpath toolpath, int index, HashSet<int> cells)
    {
        double height = toolpath.Wire!.TableToNext!.Value - toolpath.Wire.TableToProgram!.Value;
        double tBottom = (map.Bottom - toolpath.Wire.TableToProgram.Value) / height, tTop = (map.Top - toolpath.Wire.TableToProgram.Value) / height;
        double low = Math.Min(tBottom, tTop), high = Math.Max(tBottom, tTop), plane = Math.Clamp(0, low, high);
        double kerf = map.KerfWidth(toolpath.ToolFor(toolpath.Moves[index]).CuttingRadius);
        foreach (var piece in Pieces(toolpath, index, 1, map.Cell))
        {
            var (i0, j0, i1, j1) = map.CellsIn(piece.Bounds(low, high), kerf);
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    if (piece.Distance(map.CellX(i), map.CellY(j), plane) <= kerf)
                        cells.Add(j * map.Nx + i);
                }
            }
        }
    }

    private static void Collect(Heightmap map, Toolpath toolpath, int index, int contour, int part, byte operation, double low, double high, List<ColumnSpan> found)
    {
        double radius = toolpath.ToolFor(toolpath.Moves[index]).CuttingRadius;
        double kerf = map.KerfWidth(radius), plane = Math.Clamp(0, low, high);
        Span<KerfSpan> spans = stackalloc KerfSpan[3];
        foreach (var piece in Pieces(toolpath, index, 1, map.Cell))
        {
            var (i0, j0, i1, j1) = map.CellsIn(piece.Bounds(low, high), kerf);
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    double x = map.CellX(i), y = map.CellY(j);
                    int n = piece.Reach(x, y, radius, low, high, spans);
                    if (n == 0 && piece.Distance(x, y, plane) <= kerf)
                    {
                        // Beside a kerf thinner than the cells, but the pieces part here: all of it is on one side.
                        var (side, weight) = piece.Side(x, y, plane);
                        spans[n++] = new KerfSpan(plane, plane, side, side, weight, weight);
                    }
                    for (int k = 0; k < n; k++)
                        found.Add(new ColumnSpan(j * map.Nx + i, contour, part, operation, spans[k]));
                }
            }
        }
    }

    /// <summary>
    /// For each move of a cut, on which side of its travel the part is: +1 left, −1 right, 0 when neither side
    /// is out, <see cref="Fell"/> when both are (the lead-in through the piece that fell). A first pass has only the narrow kerfs of the
    /// passes after it between itself and the part: beyond them, the material on one side says it.
    /// </summary>
    private static int[] PartSides(Heightmap map, Toolpath toolpath, int first, int end, double programPlane)
    {
        const int samples = 12;
        double widest = Enumerable.Range(first, end - first).Max(i => toolpath.Moves[i].CompensationRadius);
        var sides = new int[end - first];
        var isShort = new bool[end - first];
        for (int i = first; i < end; i++)
        {
            var move = toolpath.Moves[i];
            double probe = toolpath.ToolFor(move).CuttingRadius + 3 * map.Cell, reach = probe + 2 * widest;
            isShort[i - first] = move.Length < 2 * probe;
            if (move.Length < 1e-9)
                continue;
            int left = 0, right = 0, neither = 0, fell = 0;
            for (int k = 0; k < samples; k++)
            {
                var a = ToolpathTimeline.PointAt(move, (double)k / samples);
                var b = ToolpathTimeline.PointAt(move, (k + 1.0) / samples);
                double dx = b.X - a.X, dy = b.Y - a.Y, length = Math.Sqrt(dx * dx + dy * dy);
                if (length < 1e-12)
                    continue;
                double nx = -dy / length, ny = dx / length, x = (a.X + b.X) / 2, y = (a.Y + b.Y) / 2;
                bool leftOut, rightOut;
                double beside = probe;
                do
                {
                    leftOut = WireTaperCut.Out(map, x + nx * beside, y + ny * beside, programPlane);
                    rightOut = WireTaperCut.Out(map, x - nx * beside, y - ny * beside, programPlane);
                    beside += map.Cell;
                }
                while (leftOut && rightOut && beside <= reach);
                if (leftOut && rightOut) fell++;
                if (leftOut == rightOut) neither++;
                else if (rightOut) left++;
                else right++;
            }
            if (left != right && 2 * Math.Max(left, right) > neither)
                sides[i - first] = left > right ? 1 : -1;
            else if (2 * fell > samples)
                sides[i - first] = Fell;
        }
        // A short move (a corner, a point below a round) is on the same side as those beside it.
        for (int k = 0; k < sides.Length; k++)
        {
            if (sides[k] is 1 or -1 || !isShort[k])
                continue;
            int before = k - 1, after = k + 1;
            while (after < sides.Length && sides[after] is 0 or Fell && isShort[after])
                after++;
            if (before >= 0 && after < sides.Length && sides[before] == sides[after] && sides[after] is 1 or -1)
                sides[k] = sides[before];
        }
        return sides;
    }
}
