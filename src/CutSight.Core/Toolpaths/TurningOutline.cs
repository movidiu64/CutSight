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

    private const double DefaultEdge = 12, BladeLength = 25, ThreadHeight = 6;

    // A common shank and bar, for the drawing of a tool that does not say its own.
    private const double AssumedShank = 20, AssumedBar = 12, ShankLength = 80;

    /// <summary>How far the corner of the insert stands out beside a boring bar, of its diameter: 11 mm from the middle of a 16 mm bar.</summary>
    private const double Set = 0.2;

    private const int ArcSteps = 24;

    /// <summary>The direction the tool is drawn and cuts in when neither the program nor its comment says it.</summary>
    public static int DefaultTip(TurningTool tool) => tool.Kind == TurningToolKind.Thread ? tool.Inside ? 6 : 8 : tool.Inside ? 2 : 3;

    /// <summary>
    /// How far the main edge leans back from a square shoulder, degrees: common holders set an 80° insert at 95°, a 55° or 35° one
    /// at 93°, a triangle at 91° and a square at 75°.
    /// </summary>
    private static double Lean(double angle) => angle switch { <= 55 => 3, <= 60 => 1, <= 82 => 5, 90 => -15, _ => 85 - angle };

    /// <summary>
    /// Degrees from the axis that a tool turning towards the chuck (or a boring bar) can go down into the part before the back edge of its
    /// insert rubs; null when the insert is not known, or has no such edge.
    /// </summary>
    public static double? BackClearance(TurningTool tool) =>
        tool is { Kind: TurningToolKind.Insert, Angle: > 0 and < 180 and var angle } ? 90 - angle - Lean(angle) : null;

    public static IReadOnlyList<TurnPoint> Insert(TurningTool tool)
    {
        int tip = tool.Tip ?? DefaultTip(tool);
        double nose = Math.Max(tool.NoseRadius ?? 0, 0);
        bool neutral = tip is 5 or 6 or 7 or 8;
        var shape = tool.Kind switch
        {
            TurningToolKind.Thread => Thread(tool.Angle is > 0 and < 180 and var flank ? flank : 60, nose),
            TurningToolKind.Groove => Blade(tool.Width ?? AssumedWidth, nose, neutral, tool.Face, tool.Inside ? BladeLength : tool.StickOut ?? BladeLength),
            _ when tool.Angle >= 180 => Round(Math.Max(nose, 0.1), neutral),
            _ => Corner(tool.Angle ?? AssumedAngle, nose, tool.Edge ?? DefaultEdge, neutral),
        };
        return [.. shape.Select(p => Place(tool, tip, p))];
    }

    /// <summary>
    /// What holds the insert: a shank across the axis, or a bar along it for a tool that works inside. Of a common size where the tool does not say
    /// its own (<see cref="TurningTool.Shank"/>): then it is only good for the drawing.
    /// </summary>
    public static IReadOnlyList<TurnPoint> Shank(TurningTool tool)
    {
        double shank = tool.Shank ?? AssumedShank, bar = tool.Shank ?? AssumedBar;
        int tip = tool.Tip ?? DefaultTip(tool);
        bool neutral = tip is 5 or 6 or 7 or 8;
        var insert = Insert(tool with { Tip = neutral ? 8 : 3, Inside = false });
        double top = insert.Max(p => p.R), side = insert.Max(p => p.Z);
        bool corner = tool.Kind == TurningToolKind.Insert && tool.Angle is not >= 180;
        double from = corner ? 0.55 * top : top, back = corner ? 0.55 * side : side;
        bool along = IsBar(tool);
        double length = along ? Math.Max((tool.StickOut ?? ShankLength) - back, 1) : ShankLength;
        double left = corner && !neutral ? 1 + Math.Max(0, Math.Tan(Lean(tool.Angle ?? AssumedAngle) * Math.PI / 180) * top) : neutral ? -shank / 2 : 0;
        TurnPoint[] shape = along && !neutral
            ? [new(back, Set * bar), new(back + length, Set * bar), new(back + length, (1 + Set) * bar), new(back, (1 + Set) * bar)]
            : along ? [new(-6, from), new(length, from), new(length, from + bar), new(-6, from + bar)]
            : [new(left, from), new(left + shank, from), new(left + shank, from + length), new(left, from + length)];
        return [.. shape.Select(p => Place(tool, tip, p))];
    }

    /// <summary>The insert is held by a bar along the axis, not by a shank across it.</summary>
    private static bool IsBar(TurningTool tool) => tool.Kind == TurningToolKind.Groove ? tool.Face || tool.Inside : tool.Inside;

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

    /// <summary>A corner of a rhombic, square or triangular insert: the nose, the two edges, and the far corner of a rhomb.</summary>
    private static List<TurnPoint> Corner(double angle, double nose, double edge, bool neutral)
    {
        double main = neutral ? -angle / 2 : Lean(angle), back = main + angle;
        var centre = new TurnPoint(neutral ? 0 : nose, nose);
        var shape = new List<TurnPoint>();
        // The sharp corner that the nose rounds off; the edges are measured from it.
        var corner = centre + Along((main + back) / 2, -nose / Math.Sin(angle / 2 * Math.PI / 180));
        if (Math.Abs(angle - 60) > 1e-9)
            shape.Add(corner + Along(main, edge) + Along(back, edge));
        shape.Add(corner + Along(main, edge));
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
        shape.Add(corner + Along(back, edge));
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

    private static List<TurnPoint> Thread(double angle, double nose)
    {
        double half = angle / 2 * Math.PI / 180, r = Math.Min(nose, 1);
        // The nose touches the point; the flanks would meet a little under it.
        double wide = (ThreadHeight - r + r / Math.Sin(half)) * Math.Tan(half);
        var shape = new List<TurnPoint> { new(-wide, 2 * ThreadHeight), new(-wide, ThreadHeight) };
        for (int i = 0; i <= ArcSteps && r > 1e-9; i++)
            shape.Add(new TurnPoint(0, r) + Along(-angle / 2 - 90 - (180 - angle) * i / ArcSteps, r));
        if (r <= 1e-9)
            shape.Add(new(0, 0));
        shape.Add(new(wide, ThreadHeight));
        shape.Add(new(wide, 2 * ThreadHeight));
        return shape;
    }
}
