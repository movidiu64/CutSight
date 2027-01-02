using CutSight.Core.Geometry;

namespace CutSight.Core.Toolpaths;

/// <summary>
/// The rotary table of a mill, the A axis: it turns the part about a line along X. The part stands still here and the tool goes round it,
/// so a direction of A is that of the tool: positive as the fingers of the right hand go round +X (ISO 841, and the manual of the Haas rotary tables, 2.6), which turns the tool from
/// above the part to its front (−Y) at A90.
/// </summary>
/// <param name="Y">Where the axis is, in the coordinates of G54, mm.</param>
/// <param name="Z">Its height there.</param>
/// <param name="Reversed">The table turns the other way: positive goes to +Y.</param>
public sealed record RotaryTable(double Y = 0, double Z = 0, bool Reversed = false)
{
    /// <summary>A place of the machine on the part, with the table at an angle in degrees.</summary>
    public Vec3 OnPart(Vec3 p, double a) => About(p, Reversed ? -a : a);

    /// <summary>A place on the part as the machine has it.</summary>
    public Vec3 OnMachine(Vec3 p, double a) => About(p, Reversed ? a : -a);

    /// <summary>How far a point is from the axis.</summary>
    public double Out(Vec3 p) => Math.Sqrt((p.Y - Y) * (p.Y - Y) + (p.Z - Z) * (p.Z - Z));

    /// <summary>The axes of the machine as directions on the part; null when the tool stands along Z.</summary>
    public PlaneFrame? Frame(double a)
    {
        var (sin, cos) = SinCos(Reversed ? -a : a);
        return cos > 1 - 1e-12 ? null : new PlaneFrame(new Vec3(1, 0, 0), new Vec3(0, cos, sin), new Vec3(0, -sin, cos));
    }

    private Vec3 About(Vec3 p, double degrees)
    {
        var (sin, cos) = SinCos(degrees);
        double y = p.Y - Y, z = p.Z - Z;
        return new Vec3(p.X, Y + y * cos - z * sin, Z + y * sin + z * cos);
    }

    /// <summary>Quarter turns exactly: a face milled at A90 is square to the one at A0.</summary>
    internal static (double Sin, double Cos) SinCos(double degrees)
    {
        double turn = Math.IEEERemainder(degrees, 360);
        return Math.Abs(turn) switch
        {
            < 1e-9 => (0, 1),
            > 180 - 1e-9 => (0, -1),
            > 90 - 1e-9 and < 90 + 1e-9 => (Math.Sign(turn), 0),
            _ => Math.SinCos(turn * Math.PI / 180),
        };
    }
}

/// <summary>A move of a mill with a rotary table: where A is at its start and at its end, degrees. The points of the move are on the part.</summary>
public sealed record RotaryMotion(double StartA, double EndA, RotaryTable Table)
{
    /// <summary>The table turns during the move.</summary>
    public bool Turns => Math.Abs(EndA - StartA) > 1e-9;

    /// <summary>A point of the part as the machine has it, with A where it is a part of the way through the move.</summary>
    public (Vec3 Point, double A) OnMachine(Vec3 onPart, double fraction)
    {
        double a = StartA + (EndA - StartA) * fraction;
        return (Table.OnMachine(onPart, a), a);
    }
}

/// <summary>Where the table stands during a move, until <see cref="RotaryPath.Place"/> puts the move on the part.</summary>
/// <param name="Minutes">How long the move takes, with inverse time feed (G93); 0 when F is a speed.</param>
/// <param name="Degree">What a degree counts for in the feed beside the millimetres of the other axes, mm; 0 when F is the speed on the part.</param>
/// <param name="Wrap">The Y of the move runs round a cylinder (Haas G107): the table turns by it, whatever From and To say.</param>
internal sealed record RotaryAngle(double From, double To, RotaryTable Table, double Minutes, double Degree, RotaryWrap? Wrap = null);

/// <summary>
/// Haas G107: a drawing in X and Y laid round a cylinder about the rotary axis. The tool stays at one Y of the machine and the table turns under it,
/// so that what is at +Y on the drawing comes to the +Y side of the part: the drawing is not mirrored.
/// </summary>
/// <param name="Radius">The cylinder whose circumference the Y of the drawing is measured on, mm.</param>
/// <param name="Y">The Y where the mapping begins, on the machine and on the drawing, mm.</param>
/// <param name="A">Where the table is there, degrees.</param>
internal sealed record RotaryWrap(double Radius, double Y, double A, RotaryTable Table)
{
    public double Angle(double y) => A - (Table.Reversed ? -1 : 1) * (y - Y) / Radius * 180 / Math.PI;

    /// <summary>A point of the drawing on the part.</summary>
    public Vec3 OnPart(Vec3 p) => Table.OnPart(p with { Y = Y }, Angle(p.Y));
}

/// <summary>Puts the moves of a mill with a rotary table on the part.</summary>
internal static class RotaryPath
{
    private const double Chord = 0.01; // mm between a curve round the axis and the pieces it is made of

    /// <summary>
    /// The largest turn of a cutting tool in one piece, degrees: the edge of a D20 mill is less than 0.1 mm from where it should be. With more, each
    /// piece leaves its own step on the floor. A rapid only has to be clear of the part.
    /// </summary>
    private const double Lean = 0.5, RapidLean = 5;

    /// <summary>More turns than this in one move are a wrong number: they would need all the memory there is, and are drawn in pieces that are too long.</summary>
    public const double MostTurns = 1000;

    /// <summary>How many times a move turns the table round.</summary>
    public static double TurnsOf(Move move) => move.Turn switch
    {
        { Wrap: { } wrap } => Math.Abs(wrap.Angle(move.End.Y) - wrap.Angle(move.Start.Y)) / 360,
        { } turn => Math.Abs(turn.To - turn.From) / 360,
        _ => 0,
    };

    /// <summary>The path of the tool on the part; moves that turn the table in short pieces.</summary>
    public static IReadOnlyList<Move> Place(IReadOnlyList<Move> path)
    {
        var placed = new List<Move>(path.Count);
        double at = 0;
        foreach (var move in path)
        {
            // A corner that compensation adds comes after the move it is a copy of: the table is there already.
            var own = move is { IsCorner: true, Turn: { Wrap: null } turn } ? move with { Turn = turn with { From = at, To = at } } : move;
            foreach (var piece in OnPart(own))
                placed.Add(piece with { Index = placed.Count, SourceIndex = move.ProgramIndex });
            at = own.Turn is { Wrap: { } wrap } ? wrap.Angle(own.End.Y) : own.Turn?.To ?? at;
        }
        return placed;
    }

    /// <summary>A programmed move on the part, in one piece: round the axis it is an arc, what cannot be one is the straight line between its ends.</summary>
    public static Move PlaceWhole(Move move)
    {
        var pieces = OnPart(move).ToList();
        if (pieces.Count == 1)
            return pieces[0] with { Index = move.Index, SourceIndex = move.SourceIndex };
        var whole = pieces[0] with { Index = move.Index, SourceIndex = move.SourceIndex, End = pieces[^1].End, Frame = pieces[^1].Frame, Rotary = pieces[0].Rotary! with { EndA = pieces[^1].Rotary!.EndA } };
        var (table, turn) = (whole.Rotary.Table, whole.Rotary.EndA - whole.Rotary.StartA);
        bool level = move.Kind == MoveKind.Linear && (move.Turn!.Wrap is not null || Math.Abs(move.End.Y - move.Start.Y) < 1e-9) && Math.Abs(move.End.Z - move.Start.Z) < 1e-9;
        return !level || Math.Abs(turn) > 360 - 1e-6 || table.Out(whole.Start) < 1e-3 ? whole : whole with
        {
            Kind = turn > 0 != table.Reversed ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise,
            Plane = Plane.YZ,
            Center = new Vec3(whole.Start.X, table.Y, table.Z),
            Frame = null,
        };
    }

    private static IEnumerable<Move> OnPart(Move move)
    {
        if (move.Turn is not { } turn)
        {
            yield return move;
            yield break;
        }
        var table = turn.Table;
        if (turn.Wrap is { } wrap)
        {
            foreach (var piece in OnCylinder(move, wrap))
                yield return piece;
            yield break;
        }
        if (Math.Abs(turn.To - turn.From) < 1e-9)
        {
            yield return move with
            {
                Turn = null,
                Rotary = new RotaryMotion(turn.To, turn.To, table),
                Start = table.OnPart(move.Start, turn.To),
                End = table.OnPart(move.End, turn.To),
                Center = move.IsArc ? table.OnPart(move.Center, turn.To) : move.Center,
                Frame = table.Frame(turn.To),
            };
            yield break;
        }

        // The places on the way, with the part of the move that is done there.
        var points = ArcMath.Tessellate(move, Chord / 2);
        var stops = new List<(Vec3 Point, double Part)> { (points[0], 0) };
        for (int i = 1; i < points.Count; i++)
        {
            var (a, b) = (points[i - 1], points[i]);
            double p0 = (i - 1.0) / (points.Count - 1), p1 = (double)i / (points.Count - 1);
            double degrees = Math.Abs(turn.To - turn.From) * (p1 - p0), most = Math.Max(Math.Max(table.Out(a), table.Out(b)), 0.1);
            double step = Step(most, move.IsRapid);
            int count = Math.Max(1, (int)Math.Ceiling(Math.Min(degrees, 360 * MostTurns) / step - 1e-9));
            for (int k = 1; k <= count; k++)
                stops.Add((Vec3.Lerp(a, b, (double)k / count), p0 + (p1 - p0) * k / count));
        }

        // The time of the whole move, as the control reckons it.
        double way = turn.Degree > 0 ? Math.Sqrt(Math.Pow(Vec3.Distance(move.Start, move.End), 2) + Math.Pow((turn.To - turn.From) * turn.Degree, 2)) : 0;
        double minutes = turn.Minutes > 0 ? turn.Minutes : way > 0 && move.Feed > 0 ? way / move.Feed : 0;
        double Angle(double part) => part >= 1 ? turn.To : turn.From + (turn.To - turn.From) * part;
        for (int i = 1; i < stops.Count; i++)
        {
            var (from, to) = (stops[i - 1], stops[i]);
            double a0 = Angle(from.Part), a1 = Angle(to.Part);
            var (start, end) = (table.OnPart(from.Point, a0), table.OnPart(to.Point, a1));
            // A tip on the axis itself goes nowhere: the degrees take the time then.
            double length = Vec3.Distance(start, end), swing = length < 1e-9 ? Math.Abs(a1 - a0) : 0;
            // The tool stands as at the end of the piece, so what comes next finds it as this one left it.
            yield return move with
            {
                Turn = null,
                Rotary = new RotaryMotion(a0, a1, table),
                Kind = move.IsRapid ? MoveKind.Rapid : MoveKind.Linear,
                Start = start,
                End = end,
                Center = Vec3.Zero,
                Feed = move.IsRapid ? 0 : minutes > 0 ? Math.Max(length, swing) / (minutes * (to.Part - from.Part)) : move.Feed,
                Plane = Plane.XY,
                Frame = table.Frame(a1),
                Swings = swing,
            };
        }
    }

    /// <summary>The turn whose chord stays close enough to a circle, and whose tool close enough to where it leans, degrees.</summary>
    private static double Step(double radius, bool rapid) =>
        Math.Clamp(2 * Math.Acos(Math.Clamp(1 - Chord / radius, -1, 1)) * 180 / Math.PI, 0.25, rapid ? RapidLean : Lean);

    /// <summary>A move of a drawing that is laid round a cylinder; its feed is the speed on the drawing.</summary>
    private static IEnumerable<Move> OnCylinder(Move move, RotaryWrap wrap)
    {
        var points = ArcMath.Tessellate(move, Chord / 2);
        for (int i = 1; i < points.Count; i++)
        {
            var (a, b) = (points[i - 1], points[i]);
            double degrees = Math.Abs(wrap.Angle(b.Y) - wrap.Angle(a.Y));
            double most = Math.Max(Math.Max(wrap.Table.Out(a with { Y = wrap.Y }), wrap.Table.Out(b with { Y = wrap.Y })), 0.1);
            int count = Math.Max(1, (int)Math.Ceiling(Math.Min(degrees, 360 * MostTurns) / Step(most, move.IsRapid) - 1e-9));
            for (int k = 0; k < count; k++)
            {
                Vec3 from = k == 0 ? a : Vec3.Lerp(a, b, (double)k / count), to = k == count - 1 ? b : Vec3.Lerp(a, b, (k + 1.0) / count);
                double flat = Vec3.Distance(from, to), a1 = wrap.Angle(to.Y);
                var (start, end) = (wrap.OnPart(from), wrap.OnPart(to));
                yield return move with
                {
                    Turn = null,
                    Rotary = new RotaryMotion(wrap.Angle(from.Y), a1, wrap.Table),
                    Kind = move.IsRapid ? MoveKind.Rapid : MoveKind.Linear,
                    Start = start,
                    End = end,
                    Center = Vec3.Zero,
                    Feed = move.IsRapid || flat <= 0 ? move.Feed : move.Feed * Vec3.Distance(start, end) / flat,
                    Plane = Plane.XY,
                    Frame = wrap.Table.Frame(a1),
                };
            }
        }
    }
}
