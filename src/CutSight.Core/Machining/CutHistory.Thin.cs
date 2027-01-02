using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>
/// What is thinner than a cell and stands under the tool, not at its edge: the web between two slots, the pin in the middle of a hole that was
/// cut in circles. No middle of a cell may lie on it, so the grid does not know of it.
/// </summary>
/// <remarks>
/// The area under the tool is crossed by lines as close as the cells. Along a line each cut before covers one stretch without a break, so it is
/// followed from the end of one to the next: where no cut goes on, something stands, however thin it is. Only what is shorter than a cell in both
/// directions can still lie between the lines.
/// </remarks>
internal sealed partial class CutHistory
{
    /// <summary>
    /// The cuts are taken so much wider on each side here: what is left between two of them has to be thicker than twice this, mm. Programs are
    /// rounded, and CAM writes curves in short lines.
    /// </summary>
    private const double ThinHair = 0.02;

    /// <summary>More squares than this under one rapid only take time.</summary>
    private const double MostSquares = 200_000;

    /// <summary>What has taken a point away: a move of this program (side -1) or of one before, or nothing, for it was never in the stock.</summary>
    private readonly record struct Taker(int Side, int Move)
    {
        public static readonly Taker Outside = new(-2, 0);
    }

    private Taker? TakerOf(Vec3 p, int before)
    {
        // The search through all moves comes last: most points are beside the stock, or where the one before was.
        if (_last >= 0 && _last < before && Takes(_last, p, ThinHair))
            return new(-1, _last);
        if (!InRaw(p))
            return Taker.Outside;
        if (GoneBy(p, before, ThinHair) is >= 0 and var own)
            return new(-1, own);
        for (int side = 0; side < Earlier.Count; side++)
        {
            var (to, cuts) = Earlier[side];
            if (cuts.GoneBy(to.Apply(p), int.MaxValue, ThinHair) is >= 0 and var other)
                return new(side, other);
        }
        return null;
    }

    private bool Takes(Taker by, Vec3 p) => by.Side switch
    {
        -2 => !InRaw(p),
        -1 => Takes(by.Move, p, ThinHair),
        _ => Earlier[by.Side].Cuts.Takes(by.Move, Earlier[by.Side].To.Apply(p), ThinHair),
    };

    /// <summary>A straight cut has no gap between two of its points. An arc may have one, and so may what is beside the stock.</summary>
    private bool IsStraight(Taker by) => by.Side != -2 && !MoveOf(by).IsArc;

    private Move MoveOf(Taker by) => (by.Side < 0 ? toolpath : Earlier[by.Side].Cuts.Moves).Moves[by.Move];

    private Toolpath Moves => toolpath;

    /// <summary>
    /// The squares between the lines where nothing stands, with the height from which on that is known. Nothing grows back, so they need no look
    /// at the moves again: a holder goes over the same place with each short piece of an arc.
    /// </summary>
    private readonly Dictionary<int, (float[] From, int Across)?> _clear = [];

    /// <summary>Only upright cuts of this program: what is open at some height is open over it too.</summary>
    private bool IsOpenUpwards => _openUpwards ??= Earlier.Count == 0 && toolpath.Moves.All(m => m.NotCutting || m.Frame is not { } frame || FixtureCheck.IsUpright(frame));

    private bool? _openUpwards;

    /// <summary>The raw part: what programs before have cut off it counts only where that is known as a grid.</summary>
    private RawPart Raw => _raw ??= stock.Part?.Raw ?? RawPart.Of(stock);

    private RawPart? _raw;

    /// <summary>A model that programs before have cut: only the columns of its grid tell where there is material.</summary>
    private bool IsColumns => stock.Shape == StockShape.Part && Raw.Mesh is not null;

    /// <summary>From this height up what is beside the raw part is beside it all the way up: a block begins at its bottom, a bar that lies is widest in its middle.</summary>
    private double OpenFrom => _openFrom ??= IsColumns ? HighestFloor() : Raw.Axis is 0 or 1 ? (Raw.Min.Z + Raw.Max.Z + Raw.Bore) / 2 : stock.Min.Z;

    private double? _openFrom;

    private double HighestFloor()
    {
        _blank ??= new Heightmap(stock, maxCellsPerSide);
        double highest = stock.Min.Z;
        for (int j = 0; j < _blank.Ny; j++)
        {
            for (int i = 0; i < _blank.Nx; i++)
            {
                int n = _blank.LayersOf(i, j, out var layer, out var all);
                if (n > 0)
                    highest = Math.Max(highest, all.IsEmpty ? layer.Low : all[^1].Low);
            }
        }
        return highest;
    }

    /// <summary>How far up from a point the raw part begins; 0 when the point is in it, or when nothing is above it.</summary>
    private double Below(Vec3 p, Vec3 up)
    {
        if (p.Z >= stock.Min.Z && InRaw(p))
            return 0;
        double enter = 0, leave = double.PositiveInfinity;
        var (min, max) = (Vec3.Max(stock.Min, Raw.Min), Vec3.Min(stock.Max, Raw.Max));
        if (!Clip(p.X, up.X, min.X, max.X, ref enter, ref leave) || !Clip(p.Y, up.Y, min.Y, max.Y, ref enter, ref leave) || !Clip(p.Z, up.Z, min.Z, max.Z, ref enter, ref leave))
            return 0;
        if (IsColumns)
        {
            _blank ??= new Heightmap(stock, maxCellsPerSide);
            int i = Math.Clamp((int)((p.X - stock.Min.X) / _blank.Cell), 0, _blank.Nx - 1), j = Math.Clamp((int)((p.Y - stock.Min.Y) / _blank.Cell), 0, _blank.Ny - 1);
            int n = _blank.LayersOf(i, j, out var layer, out var all);
            for (int k = 0; k < n && up.Z > 1 - 1e-12; k++)
            {
                if (!all.IsEmpty) layer = all[k];
                if (layer.High > p.Z)
                    return Math.Max(0, layer.Low - p.Z);
            }
            return 0;
        }
        if (Raw.Axis < 0)
            return enter;
        // Across the axis of the bar: into its round side, and out of its hole.
        var q = p - (Raw.Min + Raw.Max) * 0.5;
        var (u, v, du, dv) = Raw.Axis switch { 0 => (q.Y, q.Z, up.Y, up.Z), 1 => (q.X, q.Z, up.X, up.Z), _ => (q.X, q.Y, up.X, up.Y) };
        double a = du * du + dv * dv, b = u * du + v * dv, c = u * u + v * v;
        if (a < 1e-12)
            return c < Raw.Radius * Raw.Radius && c >= Raw.Bore * Raw.Bore / 4 ? enter : 0;
        double outside = b * b - a * (c - Raw.Radius * Raw.Radius), hole = b * b - a * (c - Raw.Bore * Raw.Bore / 4);
        if (outside <= 0)
            return 0;
        enter = Math.Max(enter, (-b - Math.Sqrt(outside)) / a);
        leave = Math.Min(leave, (-b + Math.Sqrt(outside)) / a);
        if (Raw.Bore > 0 && hole > 0 && enter > (-b - Math.Sqrt(hole)) / a - 1e-9)
            enter = Math.Max(enter, (-b + Math.Sqrt(hole)) / a);
        return leave > enter ? enter : 0;
    }

    /// <summary>More of them than this are not kept.</summary>
    private const long MostKept = 5_000_000;

    private (float[] From, int Across)? ClearOf(int level, double step)
    {
        if (_clear.TryGetValue(level, out var known))
            return known;
        long across = (long)Math.Ceiling(stock.Size.X / step) + 1, rows = (long)Math.Ceiling(stock.Size.Y / step) + 1;
        if (across * rows > MostKept)
            return _clear[level] = null;
        var from = new float[across * rows];
        Array.Fill(from, float.PositiveInfinity);
        return _clear[level] = (from, (int)across);
    }

    /// <summary>Whether nothing stands on a straight line.</summary>
    private bool IsClear(Vec3 from, Vec3 to, int before)
    {
        double start = 0;
        for (int k = 0; k < 64; k++)
        {
            if (TakerOf(On(start), before) is not { } by)
                return false;
            double end = HoleBetween(by, from, to, start, 1);
            if (Takes(by, On(end)))
                return true;
            start = Edge(start, end, t => Takes(by, On(t))).Not;
        }
        return false;

        Vec3 On(double t) => Vec3.Lerp(from, to, t);
    }

    /// <summary>The centre of an upright arc, where it may have left something; null for other cuts.</summary>
    private Vec3? CentreOf(Taker by) => by.Side == -2 || MoveOf(by) is not { IsLevel: true, IsArc: true } arc ? null : by.Side < 0 ? arc.Center : Earlier[by.Side].To.Inverse().Apply(arc.Center);

    /// <summary>An arc can have both ends of a line and not what is between them: then the place nearest to its centre; otherwise the end.</summary>
    private double HoleBetween(Taker by, Vec3 from, Vec3 to, double start, double end)
    {
        if (CentreOf(by) is not { } centre)
            return end;
        double x = to.X - from.X, y = to.Y - from.Y, near = Math.Clamp(((centre.X - from.X) * x + (centre.Y - from.Y) * y) / (x * x + y * y), start, end);
        return near > start && !Takes(by, Vec3.Lerp(from, to, near)) ? near : end;
    }

    /// <summary>How deep something stands in the way of the lower side of a tool on a straight way; 0 when nothing does.</summary>
    /// <param name="frame">Of a tool that leans; null for an upright one.</param>
    /// <param name="lowest">As low as the whole move comes: what is clear there needs no look for its other parts.</param>
    /// <param name="end">How long the tool is.</param>
    /// <remarks>Where the tool is under the part, as in a hole that goes through, its lower side is looked at where the part begins: what stands there is in its way too.</remarks>
    private double Under(Heightmap map, Vec3 a, Vec3 b, PlaneFrame? frame, ToolProfile tool, int before, double lowest, double end)
    {
        if (frame is null ? !IsOver(a, b, tool.Radius) : map.CellsUnder(TiltedSweep.Cylinder(a, b, frame, tool.Radius, 0)) is null)
            return 0;
        // From here on in the plane of the tool, where it stands upright.
        if (frame is not null)
            (a, b) = (frame.ToPlane(a), frame.ToPlane(b));
        double r = tool.Radius, x = b.X - a.X, y = b.Y - a.Y, length = Math.Sqrt(x * x + y * y);
        var (ux, uy) = length > 1e-9 ? (x / length, y / length) : (1.0, 0.0);
        if (length <= 1e-9)
        {
            end += Math.Abs(b.Z - a.Z);
            a = b = a.Z < b.Z ? a : b;
            length = 0;
        }
        double side = tool.HeightAt(r), slope = length > 0 ? (b.Z - a.Z) / length : 0;
        var up = frame?.Z ?? Upwards;
        // No lower than this: under it there is nothing.
        double floor = frame is null ? stock.Min.Z : double.NegativeInfinity;
        lowest = Math.Max(lowest, floor);
        if (IsAllInOne())
            return 0;

        // Lines at the same places for every move, so that what was found clear can be kept.
        int level = (int)Math.Floor(Math.Log2(Math.Max(Math.Clamp(map.Cell, r / 64, r / 4), Math.Sqrt((length + 2 * r) * 2 * r / MostSquares)) / map.Cell) + 1e-9);
        double step = map.Cell * Math.Pow(2, level), size = step, deepest = 0;
        while (size < r / 2)
            size *= 2;
        var clear = frame is null && Math.Max(Math.Min(a.Z, b.Z), floor) >= OpenFrom ? ClearOf(level, step) : null;
        lowest = Math.Max(lowest, OpenFrom);
        double left = First(Math.Min(a.X, b.X) - r, stock.Min.X), front = First(Math.Min(a.Y, b.Y) - r, stock.Min.Y), right = Math.Max(a.X, b.X) + r, back = Math.Max(a.Y, b.Y) + r;
        for (double v = front; v < back; v += size)
        {
            for (double u = left; u < right; u += size)
                Square(u, v, size);
        }
        // Along its edge too: the tip of a wedge can reach in between two of those lines.
        int pieces = (int)Math.Ceiling(2 * Math.PI * r / step), steps = (int)Math.Ceiling(length / step);
        double edge = r * (1 - 1e-9);
        for (int k = 0; k < pieces; k++)
        {
            Round(a, k);
            if (length > 0)
                Round(b, k);
        }
        for (int k = 0; k < steps; k++)
        {
            Beside(k, edge);
            Beside(k, -edge);
        }
        return deepest;

        void Round(Vec3 tip, int k) => Along(t => Math.SinCos(2 * Math.PI * (k + t) / pieces) is var (sin, cos) ? (tip.X + edge * cos, tip.Y + edge * sin) : default, edge: true);

        void Beside(int k, double away) => Along(t => (a.X + ux * length * (k + t) / steps - uy * away, a.Y + uy * length * (k + t) / steps + ux * away), edge: true);

        double First(double at, double from) => from + Math.Floor((at - from) / size) * size;

        // The square with a point in it, and whether that is one of those that are kept.
        bool IsKept(double u, double v, out int square)
        {
            square = 0;
            if (clear is not var (from, across))
                return false;
            int i = (int)Math.Floor((u - stock.Min.X) / step), j = (int)Math.Floor((v - stock.Min.Y) / step);
            square = j * across + i;
            return i >= 0 && j >= 0 && i < across && square < from.Length;
        }

        bool IsKnown(int square, double z) => clear!.Value.From[square] is var from && (IsOpenUpwards ? from <= z + 1e-4 : Math.Abs(from - z) < 1e-4);

        // The left and the front side of a square, whole.
        bool Look(double u, double v, int square, double z)
        {
            var corner = At(u, v, z);
            if (!IsClear(corner, At(u + step, v, z), before) || !IsClear(corner, At(u, v + step, z), before)
                || (TakerOf(corner, before) is { } by && CentreOf(by) is { } centre && centre.X >= u && centre.X <= u + step && centre.Y >= v && centre.Y <= v + step
                    && TakerOf(centre with { Z = z }, before) is null))
                return false;
            clear!.Value.From[square] = (float)z;
            return true;
        }

        // All four sides of the squares that a piece of the edge begins and ends in.
        bool IsKnownAt((double U, double V) p) => Known(p.U, p.V) && Known(p.U + step, p.V) && Known(p.U, p.V + step);

        bool Known(double u, double v) => IsKept(u, v, out int square) && IsKnown(square, Math.Max(Math.Min(a.Z, b.Z), floor) + Tolerance);

        Vec3 At(double u, double v, double z) => frame is null ? new Vec3(u, v, z) : frame.ToPart(new Vec3(u, v, z));

        double Surface(double u, double v) => Over(a, b, tool, u, v) is var z && double.IsInfinity(z) ? z
            : Below(At(u, v, z), up) is var below && z + below < Math.Max(a.Z, b.Z) + end ? z + below : z;

        // A cut that goes on along the axis of the tool has all over a point that it has. Any other has to have it where the part is.
        bool IsOpen(Taker by) => by.Side == -1 && (MoveOf(by).Frame?.Z ?? Upwards) is var axis && (axis - up).Length < 1e-9;

        bool HasOver(Taker by, bool open, Vec3 p) => Takes(by, p) && (open || InRaw(p));

        // Most often a rapid goes back to where a single cut has been.
        bool IsAllInOne()
        {
            if (TakerOf(At(a.X, a.Y, a.Z + Tolerance), before) is not { } by || !IsStraight(by))
                return false;
            int round = CutHistory.Round(r);
            bool open = IsOpen(by);
            for (int k = 0; k < round; k++)
            {
                var (sin, cos) = Math.SinCos(2 * Math.PI * k / round);
                if (!Has(a) || (length > 0 && !Has(b)))
                    return false;

                bool Has(Vec3 tip) => HasOver(by, open, At(tip.X + r * cos, tip.Y + r * sin, tip.Z + Tolerance))
                    && (side <= 0 || HasOver(by, open, At(tip.X + r * cos, tip.Y + r * sin, tip.Z + side + Tolerance)));
            }
            return true;
        }

        void Square(double u, double v, double size)
        {
            // Beside the way of the tool, or beside the stock.
            double half = size / 2, reach = half * Math.Sqrt(2), cu = u + half - a.X, cv = v + half - a.Y, along = cu * ux + cv * uy;
            double away = Math.Sqrt(Math.Pow(cu - Math.Clamp(along, 0, length) * ux, 2) + Math.Pow(cv - Math.Clamp(along, 0, length) * uy, 2));
            if (away > r + reach)
                return;
            double from = a.Z + slope * Math.Clamp(along - r - reach, 0, length), to = a.Z + slope * Math.Clamp(along + r + reach, 0, length);
            double low = Math.Max(Math.Min(from, to), floor) + Tolerance, high = Math.Max(Math.Max(from, to) + side + Tolerance, low);
            var middle = At(u + half, v + half, (low + high) / 2);
            double room = reach + (high - low) / 2, enter = 0, leave = double.PositiveInfinity;
            if (!Clip(middle.X, up.X, stock.Min.X - room, stock.Max.X + room, ref enter, ref leave) || !Clip(middle.Y, up.Y, stock.Min.Y - room, stock.Max.Y + room, ref enter, ref leave)
                || !Clip(middle.Z, up.Z, stock.Min.Z - room, stock.Max.Z + room, ref enter, ref leave))
                return;
            if (size > step * 1.5)
            {
                if (TakerOf(At(u + half, v + half, low), before) is { } by && IsStraight(by) && IsOpen(by) is var open && HasAll(by, open, low) && (high - low < 1e-9 || HasAll(by, open, high)))
                    return;
                Square(u, v, half);
                Square(u + half, v, half);
                Square(u, v + half, half);
                Square(u + half, v + half, half);
                return;
            }
            if (IsKept(u + half, v + half, out int square) && (IsKnown(square, low) || (IsOpenUpwards && lowest + Tolerance < low && Look(u, v, square, lowest + Tolerance)) || Look(u, v, square, low)))
                return;
            Along(t => (u + t * size, v));
            Along(t => (u, v + t * size));

            bool HasAll(Taker by, bool open, double z) => HasOver(by, open, At(u, v, z)) && HasOver(by, open, At(u + size, v, z)) && HasOver(by, open, At(u, v + size, z))
                && HasOver(by, open, At(u + size, v + size, z));
        }

        // From one cut to the next along a short line, from 0 to 1 of it.
        void Along(Func<double, (double U, double V)> place, bool edge = false)
        {
            if (edge && IsKnownAt(place(0)) && IsKnownAt(place(1)))
                return;
            double start = 0, end = 1;
            bool first = Reaches(0), last = Reaches(1);
            if (!first && !last)
                return;
            if (!first)
                start = Edge(1, 0, Reaches).Has;
            if (!last)
                end = Edge(0, 1, Reaches).Has;
            for (int k = 0; k < 64; k++)
            {
                if (TakerOf(On(start), before) is not { } by)
                {
                    var (u, v) = place(start);
                    Deep(u, v);
                    return;
                }
                // The pin that circles leave in their middle can be thinner than the lines are apart.
                if (frame is null && CentreOf(by) is { } centre && Surface(centre.X, centre.Y) is var z && !double.IsInfinity(z) && TakerOf(At(centre.X, centre.Y, z + Tolerance), before) is null)
                    Deep(centre.X, centre.Y);
                double to = frame is null ? HoleBetween(by, On(0), On(1), start, end) : end;
                if (Takes(by, On(to)))
                    return;
                start = Edge(start, to, t => Takes(by, On(t))).Not;
            }

            bool Reaches(double t) => place(t) is var (u, v) && !double.IsInfinity(Surface(u, v));

            Vec3 On(double t) => place(t) is var (u, v) && Surface(u, v) is var z && !double.IsInfinity(z) ? At(u, v, z + Tolerance) : At(u, v, a.Z + side + Tolerance);
        }

        void Deep(double u, double v)
        {
            var p = At(u, v, Surface(u, v) + Tolerance);
            deepest = Math.Max(deepest, Math.Min(end > 0 ? end : double.PositiveInfinity, Tolerance + Reach(p, up, deepest - Tolerance, before)));
        }
    }

    /// <summary>How far something goes on from a point where it stands, seen from the cuts alone: the grid may know nothing of it.</summary>
    /// <param name="least">Less than this is of no interest: then 0.</param>
    private double Reach(Vec3 p, Vec3 up, double least, int before)
    {
        const double step = 0.1;
        double height = Math.Max(0, least);
        if (height > 0 && !Goes(height))
            return 0;
        while (Goes(height + step))
            height += step;
        return Edge(height, height + step, Goes).Has;

        bool Goes(double z) => TakerOf(p + up * z, before) is null;
    }

    /// <summary>Where something ends between a point that has it and one that does not: the last place with it, and the first without.</summary>
    private static (double Has, double Not) Edge(double has, double not, Func<double, bool> holds)
    {
        for (int k = 0; k < 14; k++)
        {
            double middle = (has + not) / 2;
            if (holds(middle)) has = middle;
            else not = middle;
        }
        return (has, not);
    }
}
