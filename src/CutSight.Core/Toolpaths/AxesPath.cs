using CutSight.Core.Geometry;

namespace CutSight.Core.Toolpaths;

/// <summary>What the points of a move are counted from on a mill with five axes.</summary>
internal enum AxesSpace
{
    /// <summary>The axes of the machine: the part turns under the coordinates.</summary>
    Machine,

    /// <summary>The part: the coordinates turn with it (tool centre point control, a tilted working plane).</summary>
    Part,

    /// <summary>The directions of the machine, from a zero that is carried round with the part (Haas G254).</summary>
    Carried,
}

/// <summary>Where the rotary axes stand during a move, until <see cref="AxesPath.Place"/> puts the move on the part.</summary>
/// <param name="Zero">The zero that is carried round, for <see cref="AxesSpace.Carried"/>.</param>
/// <param name="Minutes">How long the move takes, with inverse time feed (G93); 0 when F is a speed.</param>
/// <param name="Degree">What a degree counts for in the feed beside the millimetres of the other axes, mm; 0 when F is the speed on the part.</param>
internal sealed record AxesStep(AxisAngles From, AxisAngles To, MachineAxes Axes, AxesSpace Space, Vec3 Zero = default, double Minutes = 0, double Degree = 0)
{
    /// <summary>A point of the move on the part.</summary>
    public Vec3 OnPart(Vec3 p, AxisAngles at) => OnPart(p, at, Axes, Space, Zero);

    public static Vec3 OnPart(Vec3 p, AxisAngles at, MachineAxes axes, AxesSpace space, Vec3 zero) => space switch
    {
        AxesSpace.Part => p,
        AxesSpace.Carried => zero + axes.DirectionOnPart(p - zero, at),
        _ => axes.OnPart(p, at),
    };

    /// <summary>A point of the part in the coordinates of a move.</summary>
    public static Vec3 FromPart(Vec3 p, AxisAngles at, MachineAxes axes, AxesSpace space, Vec3 zero) => space switch
    {
        AxesSpace.Part => p,
        AxesSpace.Carried => axes.OnMachine(p, at) - axes.OnMachine(zero, at) + zero,
        _ => axes.OnMachine(p, at),
    };
}

/// <summary>Puts the moves of a mill with five axes on the part.</summary>
internal static class AxesPath
{
    private const double Chord = 0.01; // mm between a curve round an axis and the pieces it is made of

    /// <summary>
    /// The largest turn of a cutting tool in one piece, degrees: 40 mm above the tip its side is 0.1 mm from where it should be. A rapid only has to be
    /// clear of the part.
    /// </summary>
    private const double Lean = 0.15, RapidLean = 1;

    /// <summary>The path of the tool on the part; moves that turn an axis in short pieces.</summary>
    public static IReadOnlyList<Move> Place(IReadOnlyList<Move> path)
    {
        var placed = new List<Move>(path.Count);
        AxisAngles? at = null;
        foreach (var move in path)
        {
            // A corner that compensation adds comes after the move it is a copy of: the axes are there already.
            var own = move is { IsCorner: true, Step: { } step } && at is { } there ? move with { Step = step with { From = there, To = there } } : move;
            foreach (var piece in OnPart(own))
                placed.Add(piece with { Index = placed.Count, SourceIndex = move.ProgramIndex });
            at = own.Step?.To ?? at;
        }
        return placed;
    }

    /// <summary>A programmed move on the part in one piece: what bends there is the straight line between its ends.</summary>
    public static Move PlaceWhole(Move move)
    {
        var pieces = OnPart(move).ToList();
        return pieces.Count == 1 ? pieces[0] with { Index = move.Index, SourceIndex = move.SourceIndex } : pieces[0] with
        {
            Index = move.Index,
            SourceIndex = move.SourceIndex,
            Kind = move.IsRapid ? MoveKind.Rapid : MoveKind.Linear,
            End = pieces[^1].End,
            Center = Vec3.Zero,
            Frame = pieces[^1].Frame,
            Axes = pieces[0].Axes is { } axes ? axes with { End = pieces[^1].Axes!.End } : null,
            Swings = pieces.Sum(p => p.Swings),
        };
    }

    private static IEnumerable<Move> OnPart(Move move) => move.Step is not { } step ? [move] : step.From.IsNear(step.To) ? Standing(move, step) : Turning(move, step);

    /// <summary>The rotary axes stand still: the move as it is, turned with the part.</summary>
    private static IEnumerable<Move> Standing(Move move, AxesStep step)
    {
        var axes = step.Axes;
        var at = step.To;
        var motion = new AxesMotion(at, at, axes, step.Space == AxesSpace.Part);
        var tool = axes.Frame(at);
        if (step.Space == AxesSpace.Part && move.Frame is { } plane && (plane.Z - axes.ToolAxis(at)).Length < 1e-5)
            tool = plane; // the tool stands square on the tilted plane: its own axes, in which the arcs are
        if (!move.IsArc)
        {
            yield return move with { Step = null, Axes = motion, Start = step.OnPart(move.Start, at), End = step.OnPart(move.End, at), Frame = tool };
            yield break;
        }
        // An arc stays one where the tool stands square to its plane, or along it: then its plane is one of those of the frame.
        bool isSquare = step.Space == AxesSpace.Part
            ? move.Frame is null ? tool is null : ReferenceEquals(tool, move.Frame)
            : !axes.HasHead && (tool is not null || move.Plane == Plane.XY || at.Turn == 0) || axes.HasHead && tool is null && at.Turn == 0;
        if (isSquare)
        {
            yield return move with
            {
                Step = null,
                Axes = motion,
                Start = step.OnPart(move.Start, at),
                End = step.OnPart(move.End, at),
                Center = step.OnPart(move.Center, at),
                Frame = tool,
            };
            yield break;
        }
        var points = ArcMath.Tessellate(move, Chord / 2);
        for (int i = 1; i < points.Count; i++)
        {
            yield return move with
            {
                Step = null,
                Axes = motion,
                Kind = MoveKind.Linear,
                Start = step.OnPart(points[i - 1], at),
                End = step.OnPart(points[i], at),
                Center = Vec3.Zero,
                Plane = Plane.XY,
                Frame = tool,
            };
        }
    }

    private static IEnumerable<Move> Turning(Move move, AxesStep step)
    {
        var (axes, held) = (step.Axes, step.Space == AxesSpace.Part);
        double most = Math.Max(Math.Abs(step.From.Tilt), Math.Abs(step.To.Tilt));
        // How far the tool turns over against the part: C alone does not lean an upright one.
        double lean = Math.Abs(step.To.Tilt - step.From.Tilt) + Math.Abs(step.To.Turn - step.From.Turn) * Math.Abs(Math.Sin(Math.Min(most, 90) * Math.PI / 180));
        double degrees = Math.Abs(step.To.Tilt - step.From.Tilt) + Math.Abs(step.To.Turn - step.From.Turn);

        // The places on the way, with the part of the move that is done there.
        var points = ArcMath.Tessellate(move, Chord / 2);
        var stops = new List<(Vec3 Point, double Part)> { (points[0], 0) };
        for (int i = 1; i < points.Count; i++)
        {
            var (a, b) = (points[i - 1], points[i]);
            double p0 = (i - 1.0) / (points.Count - 1), p1 = (double)i / (points.Count - 1);
            double pieces = Math.Clamp(lean * (p1 - p0) / (move.IsRapid ? RapidLean : Lean), 1, 5000);
            if (!held) // a curve is followed however many turns it has
                pieces = Math.Max(pieces, Math.Min(degrees, 360 * RotaryPath.MostTurns) * (p1 - p0) / Bend(Math.Max(Out(a), Out(b))));
            int count = Math.Max(1, (int)Math.Ceiling(pieces - 1e-9));
            for (int k = 1; k <= count; k++)
                stops.Add((Vec3.Lerp(a, b, (double)k / count), p0 + (p1 - p0) * k / count));
        }

        // The time of the whole move, as the control reckons it.
        double way = !held && step.Degree > 0 ? Math.Sqrt(Math.Pow(Vec3.Distance(move.Start, move.End), 2)
            + (Math.Pow(step.To.Tilt - step.From.Tilt, 2) + Math.Pow(step.To.Turn - step.From.Turn, 2)) * step.Degree * step.Degree) : 0;
        double minutes = move.IsRapid ? 0 : step.Minutes > 0 ? step.Minutes : way > 0 && move.Feed > 0 ? way / move.Feed : 0;
        for (int i = 1; i < stops.Count; i++)
        {
            var (from, to) = (stops[i - 1], stops[i]);
            AxisAngles a0 = AxisAngles.Lerp(step.From, step.To, from.Part), a1 = AxisAngles.Lerp(step.From, step.To, to.Part);
            var (start, end) = (step.OnPart(from.Point, a0), step.OnPart(to.Point, a1));
            double length = Vec3.Distance(start, end), swing = length < 1e-9 ? a0.To(a1) : 0;
            // The tool stands as at the end of the piece, so what comes next finds it as this one left it.
            yield return move with
            {
                Step = null,
                Axes = new AxesMotion(a0, a1, axes, held),
                Kind = move.IsRapid ? MoveKind.Rapid : MoveKind.Linear,
                Start = start,
                End = end,
                Center = Vec3.Zero,
                Feed = minutes > 0 ? Math.Max(length, swing) / (minutes * (to.Part - from.Part)) : move.Feed,
                Plane = Plane.XY,
                Frame = axes.Frame(a1),
                Swings = swing,
            };
        }

        // How far the place on the part is from an axis that turns: on a head, which holds the tip, nothing bends.
        double Out(Vec3 p)
        {
            double out0 = 0;
            foreach (var axis in axes.All)
            {
                if (axis.Head)
                    continue;
                var v = p - (step.Space == AxesSpace.Carried ? step.Zero : axis.Centre);
                var d = axis.Direction;
                double along = v.X * d.X + v.Y * d.Y + v.Z * d.Z;
                out0 = Math.Max(out0, axis.Letter == 'C' ? v.Length : (v - d * along).Length);
            }
            return Math.Max(out0, 0.1);
        }
    }

    /// <summary>The turn whose chord stays close enough to a circle, degrees.</summary>
    private static double Bend(double radius) => Math.Clamp(2 * Math.Acos(Math.Clamp(1 - Chord / radius, -1, 1)) * 180 / Math.PI, 0.1, 5);
}
