using CutSight.Core.Geometry;

namespace CutSight.Core.Toolpaths;

/// <summary>
/// A move on the side of a turned part that the second spindle leaves free. The part stands still in the view, so the tool works from its other end;
/// the points of the move are on the part, in the coordinates of the first side.
/// </summary>
/// <param name="Zero">Where on the part the program's zero of this side is, Z in the coordinates of the first side.</param>
/// <param name="Mirrored">The program is written as for the main spindle, with Z− into the part (G14 on a Haas); otherwise Z+ goes into it.</param>
public sealed record SecondSide(double Zero, bool Mirrored)
{
    /// <summary>A Z of the program of this side, on the part; and the other way round, which is the same when it is mirrored.</summary>
    internal double OnPart(double z) => Mirrored ? Zero - z : Zero + z;

    /// <summary>The Z that the control shows for a place on the part.</summary>
    public double InProgram(double z) => Mirrored ? Zero - z : z - Zero;
}

/// <summary>Which chucks hold the part, from a move on, and where they stand in the view.</summary>
/// <param name="FromMove">The first move it holds for, in <see cref="Toolpath.Moves"/>.</param>
/// <param name="Main">The chuck of the main spindle.</param>
/// <param name="Second">That of the second spindle.</param>
/// <param name="MainMoved">
/// How far the main chuck, with the bar in it, stands from its first place, mm: below 0 once the second spindle has pulled the bar out of it, or while the
/// view stays with the part in the second spindle.
/// </param>
/// <param name="CutAt">The part is taken away here, and what is left of this Z stays in the main spindle; null when nothing was cut off.</param>
public sealed record SpindleStage(int FromMove, bool Main, bool Second, double MainMoved = 0, double? CutAt = null)
{
    /// <summary>How far the second chuck stands from where it took the part, mm; once the part is taken, the part is there with it.</summary>
    public double SecondMoved { get; init; }

    /// <summary>Where the two were before. They go from there to their places along the first move of the stage, when that is one of theirs.</summary>
    public double MainBefore { get; init; }
    public double SecondBefore { get; init; }

    /// <summary>The part has left the main spindle.</summary>
    public bool Taken { get; init; }

    /// <summary>The second side comes first in the program: of the main spindle nothing is known yet.</summary>
    public bool NoMain { get; init; }
}

/// <summary>Lays the moves of the second side on the part.</summary>
internal static class SecondSidePath
{
    public static Vec3 OnPart(Vec3 p, SecondSide side) => p with { Z = side.OnPart(p.Z) };

    /// <summary>A move as something sees it that stands away from its first place, and may go on while the move runs.</summary>
    public static Move SeenFrom(Move move, double before, double after) => before == 0 && after == 0 ? move : move with
    {
        Start = move.Start with { Z = move.Start.Z - before },
        End = move.End with { Z = move.End.Z - after },
        Center = move.IsArc ? move.Center with { Z = move.Center.Z - before } : move.Center,
    };

    public static Move Place(Move move, SecondSide side)
    {
        var placed = move with { Second = side, Start = OnPart(move.Start, side), End = OnPart(move.End, side), Center = move.IsArc ? OnPart(move.Center, side) : move.Center };
        if (!side.Mirrored)
            return placed;
        // Seen in a mirror, what turned to the right turns to the left. In X/Y, square to the mirror, nothing changes.
        var frame = move.Frame is { } f ? new PlaneFrame(f.X with { Z = -f.X.Z }, f.Y with { Z = -f.Y.Z }, f.Z with { Z = -f.Z.Z }) : null;
        if (frame is not null)
            frame = frame with { Y = Cross(frame.Z, frame.X) }; // right-handed again
        else if (move.Plane == Plane.XY)
            return placed;
        return placed with
        {
            Frame = frame,
            Kind = move.Kind switch { MoveKind.ArcClockwise => MoveKind.ArcCounterClockwise, MoveKind.ArcCounterClockwise => MoveKind.ArcClockwise, var k => k },
            Compensation = move.Compensation switch { CutterCompensation.Left => CutterCompensation.Right, CutterCompensation.Right => CutterCompensation.Left, var c => c },
        };
    }

    private static Vec3 Cross(Vec3 a, Vec3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
}
