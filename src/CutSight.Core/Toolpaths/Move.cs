using CutSight.Core.Geometry;

namespace CutSight.Core.Toolpaths;

public enum MoveKind
{
    Rapid,
    Linear,
    ArcClockwise,
    ArcCounterClockwise,
}

public enum CutterCompensation
{
    Off,
    Left,
    Right,
}

/// <summary>How the compensated tool goes past the corner at the end of a move, on Heidenhain.</summary>
internal enum CompensationCorner
{
    /// <summary>As usual: on an arc outside, at the crossing of the offsets inside.</summary>
    Round,

    /// <summary>M97: at the crossing of the offsets outside too, for steps smaller than the radius.</summary>
    Meet,

    /// <summary>M98: inside a corner that is open, on to beside the end of the move.</summary>
    Open,

    /// <summary>A wire on the other face of the part, where its lean changes at the corner: where the two sides meet, inside and outside alike.</summary>
    Lean,
}

/// <summary>Where a move of the tool-centre path comes from.</summary>
public enum MoveSource
{
    /// <summary>Exactly as programmed (no compensation).</summary>
    Program,

    /// <summary>A programmed move offset by the cutter radius.</summary>
    Compensated,

    /// <summary>An arc added by cutter compensation around an outside corner.</summary>
    CornerArc,

    /// <summary>A straight move added to join two moves that do not meet.</summary>
    Connector,
}

/// <summary>
/// Wire, 4 axes: what the wire does on the other face of the part (at TN) while a move runs on the program
/// plane (TP). It has its own shape: a circle above a square, or a point below a circle.
/// </summary>
public sealed record MoveFace(MoveKind Kind, Vec3 Start, Vec3 End, Vec3 Center)
{
    /// <summary>The move with this shape instead of its own.</summary>
    public Move On(Move move) => move with { Kind = Kind, Start = Start, End = End, Center = Center, Other = null };

    public static MoveFace Of(Move move) => new(move.Kind, move.Start, move.End, move.Center);
}

/// <summary>
/// One motion of the programmed point (tool tip, before any compensation), in millimetres and
/// in program coordinates.
/// </summary>
/// <param name="Index">Position in <see cref="Toolpath.Moves"/>.</param>
/// <param name="Line">Zero-based source line, the same numbering Scintilla uses.</param>
/// <param name="Center">Arc centre; <see cref="Vec3.Zero"/> for straight moves. Only the in-plane coordinates matter.</param>
/// <param name="Feed">Feed rate in mm/min (0 for rapids).</param>
/// <param name="CompensationRadius">Cutter radius used for G41/G42 on this move; 0 when off or unknown.</param>
/// <param name="Source">For the tool-centre path: programmed, offset or added by compensation.</param>
/// <param name="SourceIndex">For the tool-centre path: index of the programmed move it comes from (-1 = same as <paramref name="Index"/>).</param>
/// <param name="NotCutting">Nothing in the material on this move (a wire not threaded yet): it neither cuts nor collides, except for <see cref="WithoutPower"/> and <see cref="Probes"/>.</param>
/// <param name="Taper">Wire taper angle in degrees on this move: positive leans left of the travel (G51), negative right (G52).</param>
/// <param name="SameRadius">Wire: a corner rounded with R on G01; with taper its radius is the same on both faces.</param>
/// <param name="Other">Wire, 4 axes (G74, G141 / G142): the move programmed for the other face; null when it follows this one.</param>
/// <param name="Frame">Tilted working plane (3+2 machining): its axes, along which the tool stands and arcs turn; null when it is not tilted. The points are always the part's.</param>
public sealed record Move(
    int Index,
    int Line,
    MoveKind Kind,
    Vec3 Start,
    Vec3 End,
    Vec3 Center,
    Plane Plane,
    double Feed,
    int Tool,
    double SpindleSpeed,
    CutterCompensation Compensation,
    double CompensationRadius = 0,
    MoveSource Source = MoveSource.Program,
    int SourceIndex = -1,
    bool NotCutting = false,
    double Taper = 0,
    bool SameRadius = false,
    MoveFace? Other = null,
    PlaneFrame? Frame = null)
{
    /// <summary>While a program is read: the tilted plane whose coordinates the points are in, until <see cref="TiltedPlane.Place"/>.</summary>
    internal TiltedPlane? Tilt { get; init; }

    /// <summary>Wire: the program gives no feed here and none is known for the condition; the feed is an estimate.</summary>
    internal bool EstimatedFeed { get; init; }

    /// <summary>Wire: taper is on with an angle of 0, so this is an upright side of a contour whose other sides lean.</summary>
    internal bool UprightSide { get; init; }

    /// <summary>
    /// Wire: threaded, but without EDM power (Sodick M06). It does not cut (<see cref="NotCutting"/>), so it has to stay clear of the stock and of
    /// what holds it, as on a rapid.
    /// </summary>
    public bool WithoutPower { get; init; }

    /// <summary>
    /// A probing move (G31, LinuxCNC G38). Its tip stops at what it touches, which is no fault (<see cref="NotCutting"/>); what is above the tip
    /// has to stay clear as on any other move until then.
    /// </summary>
    public bool Probes { get; init; }

    /// <summary>A lathe: what the move has besides the rest (surface speed, feed per revolution, thread); null on other machines.</summary>
    public TurningMotion? Turning { get; init; }

    /// <summary>A lathe: how a driven tool stands and where the C axis is; null for the tools that the part turns against.</summary>
    public DrivenMotion? Driven { get; init; }

    /// <summary>While a program is read: where the part of a lathe stands, until <see cref="DrivenPath.Place"/>.</summary>
    internal LatheAngle? Angle { get; init; }

    /// <summary>A lathe: the part is in the second spindle, and its other side is worked on; null in the main one.</summary>
    public SecondSide? Second { get; init; }

    /// <summary>A lathe: the slides stand still and the second spindle moves the part, so in the view the tool goes along it. No block of the program.</summary>
    public bool Carried { get; init; }

    /// <summary>
    /// A lathe: how far the second spindle goes along Z meanwhile, mm; 0 when it stands. On a move of its own the tool stands still; on one that is
    /// <see cref="Carried"/> the view goes over to the other spindle.
    /// </summary>
    public double Slides { get; init; }

    /// <summary>A mill with a rotary table: where the table is; null without one.</summary>
    public RotaryMotion? Rotary { get; init; }

    /// <summary>While a program is read: where the rotary table stands, until <see cref="RotaryPath.Place"/>.</summary>
    internal RotaryAngle? Turn { get; init; }

    /// <summary>A mill with five axes: where its rotary axes are; null without them, and on one with only a table A (<see cref="Rotary"/>).</summary>
    public AxesMotion? Axes { get; init; }

    /// <summary>While a program is read: where the rotary axes stand and what the points are counted from, until <see cref="AxesPath.Place"/>.</summary>
    internal AxesStep? Step { get; init; }

    /// <summary>How far the rotary axes turn on a move whose tip stays where it is, degrees: its time comes from that. 0 on all other moves.</summary>
    internal double Swings { get; init; }

    /// <summary>
    /// While a program is read: a move that switches compensation on goes to where its own offset meets that of the next one, and one that
    /// switches it off begins where the offsets of both meet (Philips); without it, at right angles to the contour.
    /// </summary>
    internal bool MeetsAtCorner { get; init; }

    /// <summary>While a program is read: how the tool goes round the corner at the end of this move, when not as usual (Heidenhain M97, M98).</summary>
    internal CompensationCorner Corner { get; init; }

    /// <summary>While a program is read: how many blocks ahead the compensation looks for places the tool does not fit into (Heidenhain M120); 0 for none.</summary>
    internal int LookAhead { get; init; }

    /// <summary>While corners are cut: the plane the move was in before it was laid into X/Y.</summary>
    internal Plane? OwnPlane { get; init; }

    /// <summary>A piece of a rapid whose axes run each at its own speed: how fast the tool goes along it, mm/min; 0 for the rapid of the machine.</summary>
    internal double RapidSpeed { get; init; }

    /// <summary>An arc or a line in X/Y (or parallel to it), not in G18 / G19 or a tilted plane.</summary>
    public bool IsLevel => Plane == Plane.XY && Frame is null;

    /// <summary>Index of the programmed move (in <see cref="Toolpath.ProgrammedMoves"/>) this move comes from.</summary>
    public int ProgramIndex => SourceIndex >= 0 ? SourceIndex : Index;

    public bool IsArc => Kind is MoveKind.ArcClockwise or MoveKind.ArcCounterClockwise;

    /// <summary>The wire leans on this move: a taper angle, or a path of its own on the other face.</summary>
    public bool Leans => Taper != 0 || Other is not null;

    /// <summary>Added by compensation round an outside corner, not a move of the program.</summary>
    public bool IsCorner => Source is MoveSource.CornerArc or MoveSource.Connector;

    public bool IsRapid => Kind == MoveKind.Rapid;

    /// <summary>The way that its time comes from.</summary>
    internal double Paced => Math.Max(Length, Math.Max(Slides, Swings));

    /// <summary>Path length in mm (arc length for arcs, including the helical component).</summary>
    public double Length => IsArc ? ArcMath.PathLength(this) : Vec3.Distance(Start, End);
}
