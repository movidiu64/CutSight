using CutSight.Core.Geometry;

namespace CutSight.Core.Toolpaths;

/// <summary>What a move of a lathe has besides the rest: the spindle turns the part, and its speed can follow the diameter.</summary>
/// <param name="SurfaceSpeed">G96: the cutting speed in m/min that the spindle keeps; 0 with a fixed speed (G97).</param>
/// <param name="MaxSpeed">The spindle speed that G96 does not go over (G50 S), rpm; null when the program sets none.</param>
/// <param name="FeedPerTurn">The feed in mm per revolution (G99); 0 when it is per minute (G98).</param>
/// <param name="Lead">On a threading move: the lead along the axis with the longer way, mm; 0 elsewhere.</param>
/// <param name="Offset">The offset number of the T word in force.</param>
/// <param name="Tip">The direction of the tip for the nose radius (0–9, as on the control), when the program says it.</param>
/// <param name="MachineSpeed">The highest spindle speed of the machine, rpm; null when it is not known.</param>
public sealed record TurningMotion(double SurfaceSpeed, double? MaxSpeed, double FeedPerTurn, double Lead, int Offset, int? Tip = null, double? MachineSpeed = null)
{
    public bool IsThread => Lead > 0;

    /// <summary>How much the lead grows with each turn (G34 K), mm; less than zero when it gets shorter.</summary>
    public double LeadChange { get; init; }

    /// <summary>How far the spindle has turned past its mark when the thread begins (Q), degrees: the starts of a thread with several.</summary>
    public double StartAngle { get; init; }

    /// <summary>The turns that a thread takes over a way along its axis.</summary>
    public double TurnsOver(double way) => way <= 0 || Lead <= 0 ? 0 : LeadChange == 0 ? way / Lead
        : (Math.Sqrt(Math.Max(0, Lead * Lead + 2 * LeadChange * way)) - Lead) / LeadChange;

    /// <summary>The way along the axis after some turns.</summary>
    public double WayAfter(double turns) => Lead * turns + LeadChange * turns * turns / 2;
}

/// <summary>
/// The lathe's plane: Z along the spindle and X as a radius, in <see cref="Vec3"/> (X, 0, Z). The program writes X as
/// a diameter; everything inside is a radius.
/// </summary>
public static class Lathe
{
    /// <summary>Spindle speed when nothing limits it, for the time only, rpm.</summary>
    public const double AssumedMaxSpeed = 3000;

    public static Vec3 Point(double z, double radius) => new(radius, 0, z);

    /// <summary>A point turned about the spindle's axis, by degrees counter-clockwise as seen from the tailstock.</summary>
    public static Vec3 Turned(Vec3 p, double degrees)
    {
        if (degrees == 0)
            return p;
        // Whole quarters come out exactly.
        double whole = degrees % 360, sin, cos;
        (sin, cos) = whole switch
        {
            0 => (0, 1),
            90 or -270 => (1, 0),
            180 or -180 => (0, -1),
            270 or -90 => (-1, 0),
            _ => Math.SinCos(whole * Math.PI / 180),
        };
        return new Vec3(p.X * cos - p.Y * sin, p.X * sin + p.Y * cos, p.Z);
    }

    /// <summary>The angle of a place round the spindle's axis, 0–360°: where C is when a driven tool stands over it.</summary>
    public static double AngleOf(Vec3 p)
    {
        double angle = Math.Atan2(p.Y, p.X) * 180 / Math.PI;
        return angle < -1e-6 ? angle + 360 : Math.Max(angle, 0);
    }

    /// <summary>
    /// From the centre of the nose to the imaginary tip, in nose radii: tip 3 is that of a tool that turns the outside towards the chuck,
    /// 2 of a boring bar (Fanuc B-64604EN-1, figure 5.2.2 (a)); 0 and 9 are the centre itself.
    /// </summary>
    public static Vec3 TipVector(int tip) => tip switch
    {
        1 => Point(1, 1),
        2 => Point(-1, 1),
        3 => Point(-1, -1),
        4 => Point(1, -1),
        5 => Point(1, 0),
        6 => Point(0, 1),
        7 => Point(-1, 0),
        8 => Point(0, -1),
        _ => Vec3.Zero,
    };

    /// <summary>Spindle speed at a radius, rpm.</summary>
    public static double SpindleAt(TurningMotion motion, double speed, double radius)
    {
        if (motion.SurfaceSpeed <= 0)
            return speed;
        double max = Math.Min(motion.MaxSpeed ?? motion.MachineSpeed ?? AssumedMaxSpeed, motion.MachineSpeed ?? double.PositiveInfinity);
        double around = 2 * Math.PI * Math.Abs(radius) / 1000; // metres
        return around * max <= motion.SurfaceSpeed ? max : motion.SurfaceSpeed / around;
    }

    /// <summary>
    /// The feed in mm/min that gives a move the time it takes: with G96 the speed changes along it, and with it a feed per turn.
    /// </summary>
    public static double MinuteFeed(TurningMotion motion, double speed, MoveKind kind, Vec3 start, Vec3 end, Vec3 centre)
    {
        double turn = 0, from = Math.Atan2(start.X - centre.X, start.Z - centre.Z), round = Vec3.Distance(start, centre);
        if (kind is MoveKind.ArcClockwise or MoveKind.ArcCounterClockwise)
        {
            // With X up and Z to the right, clockwise is where the angle gets smaller.
            turn = Math.Atan2(end.X - centre.X, end.Z - centre.Z) - from;
            turn = kind == MoveKind.ArcClockwise ? (turn >= -1e-9 ? turn - 2 * Math.PI : turn) : turn <= 1e-9 ? turn + 2 * Math.PI : turn;
        }
        double RadiusAt(double part) => turn == 0 ? start.X + (end.X - start.X) * part : centre.X + round * Math.Sin(from + turn * part);

        const int steps = 16;
        double turns = 0; // the mean of one over the speed
        for (int i = 0; i < steps; i++)
        {
            double n = SpindleAt(motion, speed, RadiusAt((i + 0.5) / steps));
            if (n <= 0)
                return 0;
            turns += 1 / n / steps;
        }
        return motion.FeedPerTurn / turns;
    }

    /// <summary>How far a move goes along the axis with the longer way, on which a thread has its lead.</summary>
    public static double LongerWay(Vec3 start, Vec3 end) => Math.Max(Math.Abs(end.Z - start.Z), Math.Abs(end.X - start.X));
}
