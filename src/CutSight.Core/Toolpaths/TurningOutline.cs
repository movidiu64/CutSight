namespace CutSight.Core.Toolpaths;

/// <summary>A point of a lathe tool or a turned part: along the spindle, and the radius from its axis.</summary>
public readonly record struct TurnPoint(double Z, double R)
{
    public static TurnPoint operator +(TurnPoint a, TurnPoint b) => new(a.Z + b.Z, a.R + b.R);
}

/// <summary>
/// The insert of a lathe tool seen from above, as it cuts: a convex outline about the programmed point (the imaginary tip, or the centre of
/// the nose for the directions 0 and 9). Built for direction 3 and turned over for the others.
/// </summary>
public static class TurningOutline
{
    /// <summary>Corner angle for an insert that nobody describes: the slimmest one, so that nothing is said to rub that may not.</summary>
    public const double AssumedAngle = 35;

    /// <summary>Width of a grooving blade that nobody describes, mm.</summary>
    public const double AssumedWidth = 3;

    private const double DefaultEdge = 12, BladeLength = 25, ThreadTop = 12;

    // A common shank and bar, for the drawing of a tool that does not say its own.
    private const double AssumedShank = 20, AssumedBar = 12, ShankLength = 80;

    /// <summary>From the middle of a boring bar to the tip, of its diameter: 11 mm for a bar of 16, 17 mm for one of 25.</summary>
    private const double BarOffset = 0.7;

    private const int ArcSteps = 24;

    /// <summary>The direction the tool is drawn and cuts in when neither the program nor its comment says it.</summary>
    public static int DefaultTip(TurningTool tool) => tool.Kind == TurningToolKind.Thread ? tool.Inside ? 6 : 8 : tool.Inside ? 2 : 3;

    /// <summary>
    /// How far the main edge leans back from a square shoulder, degrees. The holder or its angle says it; without them it is that of common
    /// holders: an 80° insert at 95°, a 55° or 35° one at 93°, a triangle at 91° and a square at 75°.
    /// </summary>
    private static double Lean(TurningTool tool)
    {
        double angle = tool.Angle ?? AssumedAngle;
        return tool.Approach is double approach ? approach - 90
            : tool.Holder is { } holder && angle < 180 ? holder.Lean(angle)
            : angle switch { <= 55 => 3, <= 60 => 1, <= 82 => 5, 90 => -15, >= 180 => 0, _ => 85 - angle };
    }

    /// <summary>The angle between the main edge and the feed, given or that of common holders; null for a tool that has none.</summary>
    public static double? ApproachAngle(TurningTool tool) =>
        tool is { Kind: TurningToolKind.Insert, Angle: > 0 and < 180 } ? 90 + Lean(tool) : null;

    /// <summary>
    /// Degrees from the axis that a tool turning towards the chuck (or a boring bar) can go down into the part before the back edge of its
    /// insert rubs; below 0 when it rubs on a cylinder already. Null when the insert is not known, or has no such edge.
    /// </summary>
    public static double? BackClearance(TurningTool tool) =>
        tool is { Kind: TurningToolKind.Insert, Angle: > 0 and < 180 and var angle } ? 90 - angle - Lean(tool) : null;

    /// <summary>What the edges of an insert can cut in its holder, in a sentence; null for other tools.</summary>
    public static LocalText? Abilities(TurningTool tool)
    {
        if (BackClearance(tool) is not double back || ApproachAngle(tool) is not double approach)
            return null;
        if (back <= 0)
            return "Only for facing: along the axis its other edge rubs.";
        LocalText shoulder = approach >= 90 ? "It cuts a square shoulder." : (LocalText)$"No square shoulder: its edge leaves a slope of {approach:0.#}°.";
        return $"{shoulder} Behind it the contour can go down by {back:0.#}° at most.";
    }

    public static IReadOnlyList<TurnPoint> Insert(TurningTool tool)
    {
        int tip = tool.Tip ?? DefaultTip(tool);
        double nose = Math.Max(tool.NoseRadius ?? 0, 0);
        bool neutral = tip is 5 or 6 or 7 or 8;
        var shape = tool.Kind switch
        {
            TurningToolKind.Thread => Thread(tool, double.PositiveInfinity),
            TurningToolKind.Groove => Blade(tool.Width ?? AssumedWidth, nose, neutral, tool.Face, WorksInside(tool) ? BladeLength : tool.StickOut ?? BladeLength),
            _ when tool.Angle >= 180 => Round(Math.Max(nose, 0.1), neutral),
            _ => Corner(tool, nose, neutral),
        };
        return [.. shape.Select(p => Place(tool, tip, p))];
    }

    /// <summary>
    /// The tooth of a threading insert: what of it is sure, for its width is only that of the usual sizes. As high as the thread is deep, or up to
    /// where the flanks end.
    /// </summary>
    internal static IReadOnlyList<TurnPoint> Tooth(TurningTool tool, bool toFlankEnds)
    {
        int tip = tool.Tip ?? DefaultTip(tool);
        return [.. Thread(tool, toFlankEnds || tool.ThreadLead <= 0 ? 0 : 0.65 * tool.ThreadLead).Select(p => Place(tool, tip, p))];
    }

    /// <summary>
    /// What holds the insert: a shank across the axis, or a bar along it for a tool that works inside. Of a common size where the tool does not say
    /// its own (<see cref="TurningTool.Shank"/>): then it is only good for the drawing.
    /// </summary>
    public static IReadOnlyList<TurnPoint> Shank(TurningTool tool)
    {
        double shank = tool.Shank ?? AssumedShank, bar = tool.Shank ?? AssumedBar;
        int tip = tool.Tip ?? DefaultTip(tool);
        bool neutral = tip is 5 or 6 or 7 or 8, along = IsBar(tool);
        TurnPoint[] shape;
        if (tool.Kind == TurningToolKind.Insert)
        {
            var (_, low, high, far) = HeadSpace(tool, neutral);
            shape = along && !neutral ? Box(far, Math.Max(tool.StickOut ?? ShankLength, far + 1), low, high) : Box(low, high, far, far + ShankLength);
        }
        else
        {
            var insert = Insert(tool with { Tip = neutral ? 8 : 3, Inside = false, Backward = false });
            double top = insert.Max(p => p.R), left = tool.HeadOffset - shank ?? (neutral ? -shank / 2 : 0);
            if (along && tip is not (5 or 7))
            {
                // The insert lies in the end of the bar, which is no further ahead than it.
                double from = neutral ? insert.Min(p => p.Z) : insert.Max(p => p.Z), middle = tool.HeadOffset ?? BarOffset * bar;
                shape = Box(from, Math.Max(tool.StickOut ?? ShankLength, from + 1), middle - bar / 2, middle + bar / 2);
            }
            else
            {
                shape = along ? Box(-6, tool.StickOut ?? ShankLength, top, top + bar) : Box(left, left + shank, top, top + ShankLength);
            }
        }
        return [.. shape.Select(p => Place(tool, tip, p))];

        static TurnPoint[] Box(double z0, double z1, double r0, double r1) => [new(z0, r0), new(z1, r0), new(z1, r1), new(z0, r1)];
    }

    /// <summary>
    /// The head between the insert and the full shank: its sides run back from the two edges of the insert, as the holder's angle has them. Empty for
    /// tools that have none of their own.
    /// </summary>
    public static IReadOnlyList<TurnPoint> Head(TurningTool tool)
    {
        if (tool.Kind != TurningToolKind.Insert)
            return [];
        int tip = tool.Tip ?? DefaultTip(tool);
        bool neutral = tip is 5 or 6 or 7 or 8, bar = IsBar(tool) && !neutral;
        var (seat, low, high, far) = HeadSpace(tool, neutral);
        double angle = tool.Angle is > 0 and < 180 and var a ? a : 85, main = neutral && !HasApproach(tool) ? -angle / 2 : Lean(tool), back = main + angle;
        const double long_ = 1000;
        // What lies between the two sides, up to the shank and no wider than it.
        List<TurnPoint> shape = [seat, seat + Along(main, long_), seat + Along((main + back) / 2, 2 * long_), seat + Along(back, long_)];
        shape = bar ? Below(Below(shape, p => far - p.Z), p => high - p.R)
            : Below(Below(Below(shape, p => far - p.R), p => high - p.Z), p => p.Z - Math.Min(low, seat.Z));
        return [.. shape.Select(p => Place(tool, tip, p))];
    }

    private static bool HasApproach(TurningTool tool) => tool.Approach is not null || tool.Holder is not null;

    /// <summary>
    /// Where the head has its corner under the nose, the two sides of the shank (along the axis; of a bar across it), and how far from the tip the full
    /// shank begins.
    /// </summary>
    private static (TurnPoint Seat, double Low, double High, double Far) HeadSpace(TurningTool tool, bool neutral)
    {
        var insert = Insert(tool with { Tip = neutral ? 8 : 3, Inside = false, Backward = false });
        double nose = Math.Max(tool.NoseRadius ?? 0, 0), angle = tool.Angle is > 0 and < 180 and var a ? a : 180;
        double main = neutral && !HasApproach(tool) ? -angle / 2 : Lean(tool), inside = Math.Min(1, (tool.Edge ?? DefaultEdge) / 8);
        var seat = angle >= 180 ? new TurnPoint(neutral ? 0 : 0.6 * nose, 0.6 * nose)
            : new TurnPoint(neutral ? 0 : nose, nose) + Along(main + angle / 2, (inside - nose) / Math.Sin(angle / 2 * Math.PI / 180));
        if (IsBar(tool) && !neutral)
        {
            double bar = tool.Shank ?? AssumedBar, middle = tool.HeadOffset ?? BarOffset * bar;
            return (seat, middle - bar / 2, middle + bar / 2, tool.HeadLength ?? Math.Max(insert.Max(p => p.Z) + 2, bar / 2));
        }
        double shank = tool.Shank ?? AssumedShank;
        double side = tool.HeadOffset ?? (neutral || tool.Holder?.Style is { Offset: false, Angle: > 40 and < 75 } || tool.Holder is { Hand: 'N' } ? 0.5
            : tool.Holder?.Style is { Offset: false } ? 0.88 : 1.27) * shank;
        return (seat, side - shank, side, tool.HeadLength ?? Math.Max(insert.Max(p => p.R) + 5, 1.1 * shank));
    }

    /// <summary>The part of a convex shape where a linear measure is not below zero.</summary>
    private static List<TurnPoint> Below(List<TurnPoint> shape, Func<TurnPoint, double> room)
    {
        var left = new List<TurnPoint>();
        for (int i = 0; i < shape.Count; i++)
        {
            var (a, b) = (shape[i], shape[(i + 1) % shape.Count]);
            double ra = room(a), rb = room(b);
            if (ra >= 0)
                left.Add(a);
            if (ra * rb < 0)
                left.Add(new(a.Z + (b.Z - a.Z) * ra / (ra - rb), a.R + (b.R - a.R) * ra / (ra - rb)));
        }
        return left;
    }

    /// <summary>The insert is held by a bar along the axis, not by a shank across it.</summary>
    public static bool IsBar(TurningTool tool) => WorksInside(tool) || (tool.Kind == TurningToolKind.Groove && tool.Face);

    /// <summary>The comment says so, or the tip points outwards and no square holder is named.</summary>
    private static bool WorksInside(TurningTool tool) => tool.Inside || (tool.Tip is 1 or 2 or 6 && tool.Holder is null or { IsBar: true });

    /// <summary>What the bar of a tool that works inside is clamped in, when it is known how far it stands out; empty otherwise.</summary>
    public static IReadOnlyList<TurnPoint> Clamping(TurningTool tool)
    {
        if (!IsBar(tool) || tool.StickOut is not double reach)
            return [];
        var bar = Shank(tool);
        double low = bar.Min(p => p.R), high = bar.Max(p => p.R), wall = 0.5 * (high - low);
        bool away = bar.Max(p => p.Z) > -bar.Min(p => p.Z); // from the chuck
        double from = away ? reach : -reach, to = from + (away ? 40 : -40);
        return [new(from, low - wall), new(to, low - wall), new(to, high + wall), new(from, high + wall)];
    }

    /// <summary>A point of the outline for direction 3 (or 8), turned over for the direction of the tool.</summary>
    private static TurnPoint Place(TurningTool tool, int tip, TurnPoint p)
    {
        p = PlaceForward(tool, tip, p);
        return tool.Backward ? p with { Z = -p.Z } : p;
    }

    private static TurnPoint PlaceForward(TurningTool tool, int tip, TurnPoint p)
    {
        double nose = Math.Max(tool.NoseRadius ?? 0, 0);
        if (tool.Kind == TurningToolKind.Thread)
            return tool.Inside || tip is 1 or 2 or 6 ? p with { R = -p.R } : p;
        return tip switch
        {
            1 => new TurnPoint(-p.Z, -p.R),
            2 => p with { R = -p.R },
            4 => p with { Z = -p.Z },
            5 => new TurnPoint(-p.R, p.Z),
            6 => p with { R = -p.R },
            7 => new TurnPoint(p.R, p.Z),
            0 or 9 => new TurnPoint(p.Z - nose, p.R - nose),
            _ => p,
        };
    }

    private static TurnPoint Along(double degreesFromRadius, double length)
    {
        double a = degreesFromRadius * Math.PI / 180;
        return new(length * Math.Sin(a), length * Math.Cos(a));
    }

    /// <summary>An insert by the corner that cuts: the nose, the edge on either side of it, and the rest of its shape.</summary>
    private static List<TurnPoint> Corner(TurningTool tool, double nose, bool neutral)
    {
        double angle = tool.Angle ?? AssumedAngle, edge = tool.Edge ?? DefaultEdge;
        double main = neutral && !HasApproach(tool) ? -angle / 2 : Lean(tool), back = main + angle;
        var centre = new TurnPoint(neutral ? 0 : nose, nose);
        // The sharp corner that the nose rounds off; the edges are measured from it.
        var corner = centre + Along((main + back) / 2, -nose / Math.Sin(angle / 2 * Math.PI / 180));
        var (a, b) = (corner + Along(main, edge), corner + Along(back, edge));
        var shape = new List<TurnPoint>();
        switch (tool.Insert?.Shape)
        {
            case 'W': // three corners of this angle, and one of 160° between each two
                double turn = 180 - angle, blunt = 120 - turn, at = back;
                var p = b;
                for (int i = 0; i < 3; i++)
                {
                    at -= i % 2 == 0 ? blunt : turn;
                    p += Along(at, edge);
                    shape.Add(p);
                }
                break;
            case 'P' or 'H' or 'O': // the same all round
                int sides = (int)Math.Round(360 / (180 - angle));
                double way = back;
                var q = b;
                for (int i = 0; i < sides - 3; i++)
                {
                    way -= 180 - angle;
                    q += Along(way, edge);
                    shape.Add(q);
                }
                break;
            default:
                if (Math.Abs(angle - 60) > 1e-9)
                    shape.Add(a + Along(back, edge));
                break;
        }
        shape.Add(a);
        if (nose > 1e-9)
        {
            // Round from square to the main edge to square to the back one.
            for (int i = 0; i <= ArcSteps; i++)
                shape.Add(centre + Along(main - 90 - (180 - angle) * i / ArcSteps, nose));
        }
        else
        {
            shape.Add(corner);
        }
        shape.Add(b);
        return shape;
    }

    private static List<TurnPoint> Round(double radius, bool neutral)
    {
        const int sides = 144;
        return [.. Enumerable.Range(0, sides).Select(i => new TurnPoint(neutral ? 0 : radius, radius) + Along(-360.0 * i / sides, radius))];
    }

    /// <summary>A grooving blade; one that cuts into the face stands along the axis.</summary>
    private static List<TurnPoint> Blade(double width, double nose, bool neutral, bool face, double reach)
    {
        double r = Math.Min(nose, width / 2), left = neutral ? -width / 2 : 0;
        var shape = new List<TurnPoint> { new(left, reach) };
        for (int i = 0; i <= ArcSteps && r > 1e-9; i++)
            shape.Add(new TurnPoint(left + r, r) + Along(-90 - 90.0 * i / ArcSteps, r));
        if (r <= 1e-9)
            shape.Add(new(left, 0));
        for (int i = 0; i <= ArcSteps && r > 1e-9; i++)
            shape.Add(new TurnPoint(left + width - r, r) + Along(-180 - 90.0 * i / ArcSteps, r));
        if (r <= 1e-9)
            shape.Add(new(left + width, 0));
        shape.Add(new(left + width, reach));
        if (!face || neutral) // a neutral one is turned by its direction
            return shape;
        shape = [.. shape.Select(p => new TurnPoint(p.R, p.Z))];
        shape.Reverse();
        return shape;
    }

    /// <summary>How far a threading insert reaches to each side of its point, mm: as the usual ones of its size do, or of the size for the lead.</summary>
    private static double ThreadReach(TurningTool tool)
    {
        double size = tool.Edge ?? (tool.ThreadLead switch { <= 3 => 16, <= 5 => 22, _ => 27 });
        return Math.Max(size switch { <= 11 => 0.9, <= 16 => 1.7, <= 22 => 2.5, _ => 3.1 }, tool.ThreadLead / 2);
    }

    /// <param name="height">Only the tooth, up to here but not over the end of the flanks (0: up to there); infinite for the whole insert.</param>
    private static List<TurnPoint> Thread(TurningTool tool, double height)
    {
        double angle = tool.Angle is > 0 and < 180 and var flank ? flank : 60, half = angle / 2 * Math.PI / 180, r = Math.Min(Math.Max(tool.NoseRadius ?? 0, 0), 1);
        // The nose touches the point; the flanks would meet a little under it.
        double under = r / Math.Sin(half) - r, ends = Math.Min(Math.Max(ThreadReach(tool) / Math.Tan(half) - under, r), ThreadTop - 1);
        bool whole = double.IsInfinity(height);
        double top = whole || height <= 0 ? ends : Math.Min(Math.Max(height, r), ends), wide = (top + under) * Math.Tan(half);
        var shape = new List<TurnPoint> { new(-wide, top) };
        if (whole)
            shape.Insert(0, new(-wide, ThreadTop));
        for (int i = 0; i <= ArcSteps && r > 1e-9; i++)
            shape.Add(new TurnPoint(0, r) + Along(-angle / 2 - 90 - (180 - angle) * i / ArcSteps, r));
        if (r <= 1e-9)
            shape.Add(new(0, 0));
        shape.Add(new(wide, top));
        if (whole)
            shape.Add(new(wide, ThreadTop));
        return shape;
    }
}
