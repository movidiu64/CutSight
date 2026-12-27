using CutSight.Core.Geometry;

namespace CutSight.Core.Toolpaths;

/// <summary>One rotary axis of a 5-axis mill, as the program has it: its angles are those of the tool going round the part, as the fingers of the right hand go round the axis (ISO 841).</summary>
/// <param name="Letter">A turns about X, B about Y, C about Z.</param>
/// <param name="Head">It turns the tool; else it is a table, which turns the part the other way.</param>
/// <param name="Centre">A point of the axis in the coordinates of G54 with all rotary axes at 0, mm. Its place along the axis does not count.</param>
/// <param name="Reversed">Positive goes the other way.</param>
/// <param name="Min">The least angle it goes to, degrees; null when it is not limited, or not known.</param>
/// <param name="Max">The largest one.</param>
public sealed record RotaryAxis(char Letter, bool Head = false, Vec3 Centre = default, bool Reversed = false, double? Min = null, double? Max = null)
{
    /// <summary>The disc of a table C, mm: it lies at the height of <see cref="Centre"/> and turns and tilts with the part. 0 when it is not known.</summary>
    public double Diameter { get; init; }

    /// <summary>The direction it turns about.</summary>
    public Vec3 Direction => Letter switch { 'A' => new Vec3(1, 0, 0), 'B' => new Vec3(0, 1, 0), _ => new Vec3(0, 0, 1) };

    /// <summary>Whether an angle is inside its travel.</summary>
    public bool Reaches(double angle) => !(angle < Min - 1e-6) && !(angle > Max + 1e-6);

    /// <summary>A direction, turned as the tool is by this angle.</summary>
    internal Vec3 Turn(Vec3 v, double degrees)
    {
        var (sin, cos) = RotaryTable.SinCos(Reversed ? -degrees : degrees);
        return Letter switch
        {
            'A' => new Vec3(v.X, v.Y * cos - v.Z * sin, v.Y * sin + v.Z * cos),
            'B' => new Vec3(v.X * cos + v.Z * sin, v.Y, v.Z * cos - v.X * sin),
            _ => new Vec3(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos, v.Z),
        };
    }

    internal Vec3 About(Vec3 p, double degrees) => Turn(p - Centre, degrees) + Centre;
}

/// <summary>Where the two rotary axes of a mill stand, degrees; 0 for the one that a machine does not have.</summary>
/// <param name="Tilt">The A or the B axis, which leans the tool against the part.</param>
/// <param name="Turn">The C axis.</param>
public readonly record struct AxisAngles(double Tilt, double Turn)
{
    public static AxisAngles Lerp(AxisAngles from, AxisAngles to, double t) =>
        t >= 1 ? to : t <= 0 ? from : new(from.Tilt + (to.Tilt - from.Tilt) * t, from.Turn + (to.Turn - from.Turn) * t);

    /// <summary>The larger of the two turns to another place, degrees.</summary>
    public double To(AxisAngles other) => Math.Max(Math.Abs(other.Tilt - Tilt), Math.Abs(other.Turn - Turn));

    public bool IsNear(AxisAngles other) => To(other) < 1e-9;
}

/// <summary>Which of the two ways to bring the tool along a direction is meant (Heidenhain SEQ+, SEQ-).</summary>
internal enum TiltSign
{
    Any,
    Positive,
    Negative,
}

/// <summary>
/// The rotary axes of a 5-axis mill: one that tilts (A or B) and one that turns (C), each a table under the part or a head that holds the tool.
/// The part stands still here and the tool goes round it: on every such machine the tool stands along C · tilt · Z on the part. As tables the
/// tilting one carries the turning one, as heads it is the other way round.
/// </summary>
/// <param name="Tilt">A or B; null when the machine has only C.</param>
/// <param name="Turn">C; null when it has only A or B.</param>
public sealed record MachineAxes(RotaryAxis? Tilt, RotaryAxis? Turn)
{
    /// <summary>The program does not say how the machine is built: tables through the zero of G54 are taken for it.</summary>
    public bool Assumed { get; init; }

    /// <summary>The axes from the part to the tool's side: the one that turns first.</summary>
    public IEnumerable<RotaryAxis> All => new[] { Turn, Tilt }.OfType<RotaryAxis>();

    public RotaryAxis? this[char letter] => Tilt?.Letter == letter ? Tilt : Turn?.Letter == letter ? Turn : null;

    /// <summary>A head leans the tool in the machine.</summary>
    public bool HasHead => Tilt is { Head: true } || Turn is { Head: true };

    /// <summary>Whether a machine can be built like this. A head with C over a table that tilts would only turn the tool about itself.</summary>
    public bool IsPossible => (Tilt is not null || Turn is not null) && Tilt?.Letter is null or 'A' or 'B' && Turn?.Letter is null or 'C' && !(Turn is { Head: true } && Tilt is not { Head: true });

    public double AngleOf(char letter, AxisAngles at) => letter == 'C' ? at.Turn : at.Tilt;

    /// <summary>A direction of the machine's axes, on the part.</summary>
    public Vec3 DirectionOnPart(Vec3 v, AxisAngles at)
    {
        if (Tilt is { Head: false })
            v = Tilt.Turn(v, at.Tilt);
        return Turn is { Head: false } ? Turn.Turn(v, at.Turn) : v;
    }

    /// <summary>The axes that turn with the tool, as directions of the machine: only heads turn them.</summary>
    internal (Vec3 X, Vec3 Y, Vec3 Z) HeadDirections(AxisAngles at)
    {
        return (Of(new Vec3(1, 0, 0)), Of(new Vec3(0, 1, 0)), Of(new Vec3(0, 0, 1)));

        Vec3 Of(Vec3 v)
        {
            if (Tilt is { Head: true })
                v = Tilt.Turn(v, at.Tilt);
            return Turn is { Head: true } ? Turn.Turn(v, at.Turn) : v;
        }
    }

    /// <summary>A place of the machine on the part. With heads the place is that of the tip.</summary>
    public Vec3 OnPart(Vec3 p, AxisAngles at)
    {
        if (Tilt is { Head: false })
            p = Tilt.About(p, at.Tilt);
        return Turn is { Head: false } ? Turn.About(p, at.Turn) : p;
    }

    /// <summary>A place on the part as the machine has it.</summary>
    public Vec3 OnMachine(Vec3 p, AxisAngles at)
    {
        if (Turn is { Head: false })
            p = Turn.About(p, -at.Turn);
        return Tilt is { Head: false } ? Tilt.About(p, -at.Tilt) : p;
    }

    /// <summary>A direction on the part, turned as the tool is by both axes.</summary>
    private Vec3 Turned(Vec3 v, AxisAngles at)
    {
        if (Tilt is not null)
            v = Tilt.Turn(v, at.Tilt);
        return Turn is null ? v : Turn.Turn(v, at.Turn);
    }

    /// <summary>The way the tool stands on the part, from its tip to the spindle.</summary>
    public Vec3 ToolAxis(AxisAngles at) => Turned(new Vec3(0, 0, 1), at);

    /// <summary>The axes that turn with the tool, on the part; null when the tool stands along Z.</summary>
    public PlaneFrame? Frame(AxisAngles at)
    {
        var z = ToolAxis(at);
        return z.Z > 1 - 1e-12 ? null : new PlaneFrame(Turned(new Vec3(1, 0, 0), at), Turned(new Vec3(0, 1, 0), at), z);
    }

    /// <summary>
    /// The angles that bring the tool along a direction on the part; null when no angles in the travel of the axes do. Of the two ways there are, the
    /// one with the smaller turn of the axis that carries the other, then of the other, then nearer to 0, is taken (Fanuc B-64484EN/05, 22.6.3; so
    /// does the TNC 640, ISO manual 9/2016, p. 479). Along Z the axis C may stand anywhere: it stays where it is.
    /// </summary>
    internal AxisAngles? Along(Vec3 direction, AxisAngles from, TiltSign sign = TiltSign.Any)
    {
        double length = direction.Length;
        if (length < 1e-12)
            return null;
        var (x, y, z) = (direction.X / length, direction.Y / length, direction.Z / length);
        double lean = Math.Sqrt(x * x + y * y), tilt = Math.Atan2(lean, z) * 180 / Math.PI;
        var found = new List<AxisAngles>();
        foreach (double way in lean < 1e-9 ? [tilt] : new[] { tilt, -tilt })
        {
            if (Tilt is null)
            {
                if (lean < 1e-6 && z > 0)
                    found.Add(from);
                continue;
            }
            // A leans the tool to -Y, B to +X; C turns that way to where the direction points.
            double angle = Tilt.Reversed ? -way : way;
            double flat = lean < 1e-9 ? double.NaN : (Tilt.Letter == 'A' ? Math.Atan2(x, -y) : Math.Atan2(y, x)) * 180 / Math.PI + (way < 0 ? 180 : 0);
            if (Turn is null)
            {
                if (double.IsNaN(flat) || Math.Abs(Math.IEEERemainder(flat, 360)) < 1e-4)
                    found.AddRange(Turns(angle, from.Tilt, Tilt).Select(a => new AxisAngles(a, 0)));
                continue;
            }
            foreach (double a in Turns(angle, from.Tilt, Tilt))
            {
                if (double.IsNaN(flat))
                    found.Add(new AxisAngles(a, from.Turn));
                else
                    found.AddRange(Turns(Turn.Reversed ? -flat : flat, from.Turn, Turn).Select(c => new AxisAngles(a, c)));
            }
        }
        if (sign != TiltSign.Any && found.Exists(f => Math.Abs(f.Tilt) > 1e-9))
            found.RemoveAll(f => sign == TiltSign.Positive ? f.Tilt < -1e-9 : f.Tilt > 1e-9);
        if (found.Count == 0)
            return null;
        // The axis that carries the other: the tilting table under C, the head with C over the one that tilts, a table before a head.
        bool turnFirst = Tilt is null or { Head: true };
        double First(AxisAngles a) => turnFirst ? a.Turn : a.Tilt;
        double Second(AxisAngles a) => turnFirst ? a.Tilt : a.Turn;
        return found.OrderBy(a => Rounded(First(a) - First(from))).ThenBy(a => Rounded(Second(a) - Second(from)))
            .ThenBy(a => Rounded(First(a))).ThenBy(a => Rounded(Second(a))).ThenByDescending(First).First();

        static double Rounded(double v) => Math.Round(Math.Abs(v), 6);
    }

    /// <summary>An angle and the same place whole turns away: the nearest to where the axis is that its travel allows.</summary>
    private static IEnumerable<double> Turns(double angle, double from, RotaryAxis axis)
    {
        double nearest = from + Math.IEEERemainder(angle - from, 360);
        nearest = Math.Abs(nearest - Math.Round(nearest)) < 1e-9 ? Math.Round(nearest) : nearest;
        var found = new[] { nearest, nearest - 360, nearest + 360 }.Where(axis.Reaches).OrderBy(a => Math.Abs(a - from)).ToList();
        return found.Count == 0 ? [] : Math.Abs(Math.Abs(found[0] - from) - 180) < 1e-9 ? found : found.Take(1);
    }
}

/// <summary>A move of a mill with two rotary axes, or with one that is not a table A: where they are at its start and at its end. The points of the move are on the part.</summary>
/// <param name="TipHeld">The control keeps the tip on the programmed path while the axes turn (tool centre point control).</param>
public sealed record AxesMotion(AxisAngles Start, AxisAngles End, MachineAxes Axes, bool TipHeld)
{
    /// <summary>The rotary axes turn during the move.</summary>
    public bool Turns => !Start.IsNear(End);

    /// <summary>A point of the part as the machine has it, with the axes where they are a part of the way through the move.</summary>
    public (Vec3 Point, AxisAngles At) OnMachine(Vec3 onPart, double fraction)
    {
        var at = AxisAngles.Lerp(Start, End, fraction);
        return (Axes.OnMachine(onPart, at), at);
    }

    /// <summary>Where the slides of the machine are is known: the place of the tables is given, and no head leans over whose length would count.</summary>
    public bool SlidesKnown => Start.IsNear(default) && End.IsNear(default) || !Axes.Assumed && !(Axes.HasHead && (Start.Tilt != 0 || End.Tilt != 0));
}
