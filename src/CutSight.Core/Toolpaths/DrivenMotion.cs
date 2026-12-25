using CutSight.Core.GCode;
using CutSight.Core.Geometry;

namespace CutSight.Core.Toolpaths;

/// <summary>
/// A move of a driven tool on a lathe: the spindle holds the part or turns it slowly (C axis), and the tool cuts. The points of the move are on
/// the part, which stands still here while the tool goes round it.
/// </summary>
/// <param name="Radial">The tool stands across the spindle's axis, along X; otherwise along Z.</param>
/// <param name="StartC">Where the C axis is at the start of the move, degrees.</param>
/// <param name="EndC">Where it is at the end.</param>
public sealed record DrivenMotion(bool Radial, double StartC, double EndC)
{
    /// <summary>A point of the part as the machine has it: X as a radius, Y and Z, with the C axis where it is a part of the way through the move.</summary>
    public (Vec3 Point, double C) OnMachine(Vec3 onPart, double fraction)
    {
        double c = StartC + (EndC - StartC) * fraction;
        return (Lathe.Turned(onPart, -c), c);
    }
}

/// <summary>How the coordinates of a lathe move with C or Y lie on the part, while the program is read.</summary>
internal enum LatheMap
{
    /// <summary>X, Y and Z of the machine, with the part turned by C.</summary>
    Machine,

    /// <summary>G12.1, G112: X and Y on the face of the part, as on a mill.</summary>
    Polar,

    /// <summary>G07.1, G107: Y runs round a cylinder.</summary>
    Cylinder,
}

/// <summary>Where the part stands during a move of a lathe with C or Y, until <see cref="DrivenPath.Place"/> puts the move on the part.</summary>
/// <param name="From">C at the start, degrees; for a cylinder and the face the C of their zero.</param>
/// <param name="Radial">How the tool stands, where the program tells: by the plane, the cycle or the interpolation.</param>
/// <param name="Sure">No other than a driven tool runs such a move.</param>
/// <param name="Cylinder">The radius the Y of the cylinder is measured on, mm.</param>
/// <param name="Degree">What a degree counts for in the feed beside the millimetres of the other axes, mm; 0 when F is the speed on the part.</param>
internal sealed record LatheAngle(double From, double To, LatheMap Map, bool? Radial, bool Sure, double Cylinder, double Degree);

/// <summary>Puts the moves of driven tools on the part.</summary>
internal static class DrivenPath
{
    private const double Chord = 0.01; // mm between a curve round the axis and the pieces it is made of

    /// <summary>
    /// For each move how its tool stands, true across the axis and false along it; null where a tool that does not turn itself cuts.
    /// </summary>
    /// <param name="toolOf">What is known of a tool.</param>
    public static bool?[] Find(IReadOnlyList<Move> moves, Func<int, ToolDefinition?> toolOf, List<Diagnostic> diagnostics)
    {
        var stands = new bool?[moves.Count];
        for (int first = 0; first < moves.Count;)
        {
            int end = first;
            while (end < moves.Count && moves[end].Tool == moves[first].Tool)
                end++;
            var run = Enumerable.Range(first, end - first);
            var tool = toolOf(moves[first].Tool);
            bool driven = tool is null ? run.Any(i => moves[i].Angle is { Sure: true })
                : tool.Turning is null && run.Any(i => moves[i].Angle is not null || (!moves[i].IsRapid && (Math.Abs(moves[i].Start.X) > 1e-3 || Math.Abs(moves[i].End.X) > 1e-3)));
            if (driven)
                Stand(first, end, tool);
            first = end;
        }
        return stands;

        void Stand(int first, int end, ToolDefinition? tool)
        {
            if (tool?.Radial is bool said)
            {
                Array.Fill(stands, said, first, end - first);
                return;
            }
            for (int i = first; i < end; i++)
                stands[i] = moves[i].Angle?.Radial;
            // What comes before the first move that tells goes with it, what comes after with the last one.
            bool? known = stands.Skip(first).Take(end - first).FirstOrDefault(s => s is not null);
            if (known is null)
            {
                known = Plunge(first, end) ?? true;
                string name = FormattableString.Invariant($"T{moves[first].Tool:00}");
                diagnostics.Add(new Diagnostic(moves[first].Line, DiagnosticSeverity.Info, known.Value
                    ? (LocalText)$"{name} is a driven tool, and nothing says how it stands: across the spindle's axis (along X) is assumed, as it first goes into the part. Write RADIAL or AXIAL in its comment, such as (CUTSIGHT T{moves[first].Tool} D10 RADIAL)."
                    : $"{name} is a driven tool, and nothing says how it stands: along the spindle's axis (Z) is assumed, as it first goes into the part. Write RADIAL or AXIAL in its comment, such as (CUTSIGHT T{moves[first].Tool} D10 AXIAL).",
                    DiagnosticKind.Assumption));
            }
            for (int i = first; i < end; i++)
                stands[i] = known = stands[i] ?? known;
        }

        // The first cut along one axis only, into the part.
        bool? Plunge(int first, int end)
        {
            for (int i = first; i < end; i++)
            {
                var move = moves[i];
                if (move.Kind != MoveKind.Linear || move.Angle is { } angle && Math.Abs(angle.To - angle.From) > 1e-9 || Math.Abs(move.End.Y - move.Start.Y) > 1e-9)
                    continue;
                double x = move.End.X - move.Start.X, z = move.End.Z - move.Start.Z;
                if (Math.Abs(z) < 1e-9 && x < -1e-9)
                    return true;
                if (Math.Abs(x) < 1e-9 && (move.Second is { Mirrored: false } ? -z : z) < -1e-9)
                    return false;
            }
            return null;
        }
    }

    /// <summary>The path of the tool with the moves of driven tools on the part, those that turn it in short pieces.</summary>
    public static IReadOnlyList<Move> Place(IReadOnlyList<Move> path, bool?[] stands)
    {
        var placed = new List<Move>(path.Count);
        foreach (var move in path)
        {
            foreach (var piece in OnPart(move, stands[move.ProgramIndex]))
                placed.Add(piece with { Index = placed.Count, SourceIndex = move.ProgramIndex });
        }
        return placed;
    }

    /// <summary>A programmed move on the part, in one piece: what turns the part is drawn as the straight line between its ends.</summary>
    public static Move PlaceWhole(Move move, bool? stands)
    {
        var pieces = OnPart(move, stands).ToList();
        return pieces.Count == 1 ? pieces[0] with { Index = move.Index, SourceIndex = move.SourceIndex }
            : pieces[0] with { Index = move.Index, SourceIndex = move.SourceIndex, End = pieces[^1].End, Driven = pieces[0].Driven! with { EndC = pieces[^1].Driven!.EndC } };
    }

    private static IEnumerable<Move> OnPart(Move move, bool? stands)
    {
        if (stands is not bool radial)
        {
            // The part turns: where C was does not matter any more, and the tool is drawn at the height of the axis.
            yield return move.Angle is null ? move
                : move with { Angle = null, Start = move.Start with { Y = 0 }, End = move.End with { Y = 0 }, Center = move.Center with { Y = 0 } };
            yield break;
        }
        var angle = move.Angle ?? new LatheAngle(0, 0, LatheMap.Machine, null, false, 0, 0);
        if (angle.Map == LatheMap.Cylinder ? Math.Abs(move.End.Y - move.Start.Y) > 1e-9 || move.IsArc : Math.Abs(angle.To - angle.From) > 1e-9)
        {
            foreach (var piece in Round(move, angle, radial))
                yield return piece;
            yield break;
        }
        double c = angle.Map == LatheMap.Cylinder ? CylinderAngle(angle, move.Start.Y) : angle.From;
        Vec3 On(Vec3 p) => Lathe.Turned(angle.Map == LatheMap.Cylinder ? p with { Y = 0 } : p, c);
        yield return Stood(move with { Start = On(move.Start), End = On(move.End), Center = move.IsArc ? On(move.Center) : move.Center }, radial, c, c);
    }

    private static double CylinderAngle(LatheAngle angle, double y) => angle.From + y / angle.Cylinder * 180 / Math.PI;

    private static IEnumerable<Move> Round(Move move, LatheAngle angle, bool radial)
    {
        // In the coordinates of the program first: straight pieces, an arc on the cylinder in short ones.
        var points = ArcMath.Tessellate(move, Chord / 2);
        double C(Vec3 p, double part) => angle.Map == LatheMap.Cylinder ? CylinderAngle(angle, p.Y) : angle.From + (angle.To - angle.From) * part;
        Vec3 On(Vec3 p, double c) => Lathe.Turned(angle.Map == LatheMap.Cylinder ? p with { Y = 0 } : p, c);

        var stops = new List<(Vec3 Point, double C, double Part)>();
        for (int i = 1; i < points.Count; i++)
        {
            var (a, b) = (points[i - 1], points[i]);
            double p0 = (i - 1.0) / (points.Count - 1), p1 = (double)i / (points.Count - 1);
            double turn = Math.Abs(C(b, p1) - C(a, p0));
            double out0 = Math.Sqrt(a.X * a.X + (angle.Map == LatheMap.Cylinder ? 0 : a.Y * a.Y)), out1 = Math.Sqrt(b.X * b.X + (angle.Map == LatheMap.Cylinder ? 0 : b.Y * b.Y));
            double step = Math.Clamp(2 * Math.Acos(Math.Clamp(1 - Chord / Math.Max(Math.Max(out0, out1), 0.1), -1, 1)) * 180 / Math.PI, 0.5, 5);
            int count = Math.Max(1, (int)Math.Ceiling(turn / step - 1e-9));
            if (stops.Count == 0)
                stops.Add((a, C(a, 0), 0));
            for (int k = 1; k <= count; k++)
            {
                double part = p0 + (p1 - p0) * k / count;
                var at = Vec3.Lerp(a, b, (double)k / count);
                stops.Add((at, C(at, part), part));
            }
        }

        // The time of the whole move, as the control reckons it: millimetres and degrees together, or the way on the cylinder.
        double way = angle.Map == LatheMap.Cylinder ? move.Length
            : angle.Degree > 0 ? Math.Sqrt(Math.Pow(Vec3.Distance(move.Start, move.End), 2) + Math.Pow((angle.To - angle.From) * angle.Degree, 2)) : 0;
        double minutes = way > 0 && move.Feed > 0 ? way / move.Feed : 0;
        for (int i = 1; i < stops.Count; i++)
        {
            var (from, to) = (stops[i - 1], stops[i]);
            var (start, end) = (On(from.Point, from.C), On(to.Point, to.C));
            double length = Vec3.Distance(start, end);
            if (length < 1e-9 && i < stops.Count - 1)
                continue;
            double feed = minutes > 0 && length > 0 ? length / (minutes * (to.Part - from.Part)) : move.Feed;
            yield return Stood(move with { Kind = move.IsRapid ? MoveKind.Rapid : MoveKind.Linear, Start = start, End = end, Center = Vec3.Zero, Feed = feed }, radial, from.C, to.C);
        }
    }

    /// <summary>The tool as it stands: along Z as on a mill, or along X, turned with the part.</summary>
    private static Move Stood(Move move, bool radial, double from, double to)
    {
        double middle = (from + to) / 2;
        var driven = new DrivenMotion(radial, from, to);
        if (!radial)
        {
            // Only an arc that is not across the axis has to know how the part stands.
            var axes = move is { IsArc: true, Plane: not Plane.XY } && Math.Abs(middle) > 1e-9
                ? new PlaneFrame(Lathe.Turned(new Vec3(1, 0, 0), middle), Lathe.Turned(new Vec3(0, 1, 0), middle), new Vec3(0, 0, 1)) : null;
            return move with { Angle = null, Driven = driven, Frame = axes };
        }
        // The tool's axis is the third one of its plane, so the first two are Y and Z, and the planes go round by one.
        var frame = new PlaneFrame(Lathe.Turned(new Vec3(0, 1, 0), middle), new Vec3(0, 0, 1), Lathe.Turned(new Vec3(1, 0, 0), middle));
        return move with { Angle = null, Driven = driven, Frame = frame, Plane = move.Plane switch { Plane.YZ => Plane.XY, Plane.ZX => Plane.YZ, _ => Plane.ZX } };
    }
}
