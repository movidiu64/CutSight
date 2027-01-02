using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// A probing move (G31, LinuxCNC G38) stops at the part, and where that is is only known on the machine. It is drawn to its programmed
/// end without cutting, so the way back from there is through material that the probe never went into: as far as the
/// probing began, going back along it is no contact. On the way in, what is above the tip is checked like on any other move, as far as the
/// probe can go (<see cref="Move.Probes"/>).
/// </summary>
public sealed partial class Interpreter
{
    private sealed partial class State
    {
        private const double OnProbeWay = 1e-6;

        /// <summary>From where the probing began to where the tool is now, in the coordinates shown. It holds while no other move comes after it.</summary>
        private (Vec3 From, Vec3 To, Vec3 FromOnPart, int Moves, TiltedPlane? Tilt)? _probed;

        private Vec3 Shown(Vec3 programmed) => Transform.Apply(programmed) + Shift;

        private bool AfterProbe => _probed is { } way && way.Moves == Moves.Count && way.Tilt == Tilt && Vec3.Distance(way.To, Shown(Position)) < OnProbeWay;

        /// <summary>A straight move from the position, before the position is set to its end.</summary>
        private void AddStraight(MoveKind kind, Vec3 target, int line)
        {
            if (Lathe is null)
                Add(kind, Position, target, Vec3.Zero, line);
            else
                AddTurning(kind, Position, target, Vec3.Zero, line);
        }

        /// <summary>A probing move. A second touch further along the same line makes the way longer.</summary>
        /// <param name="away">LinuxCNC G38.4 and G38.5: it goes until the probe lets go.</param>
        public void AddProbing(Vec3 target, int line, bool away = false)
        {
            // Back out of the move before, the way is as clear as it was going in.
            bool back = away && AfterProbe;
            var (start, end) = (Shown(Position), Shown(target));
            var (from, onPart) = (start, Axes is null ? start : OnPart());
            if (AfterProbe && _probed is { } way && FromLine(end, way.From, way.To) < OnProbeWay && Vec3.Dot(end - way.From, way.To - way.From) > 0
                && Vec3.Distance(end, way.From) > Vec3.Distance(start, way.From))
                (from, onPart) = (way.From, way.FromOnPart);
            bool before = Probing;
            Probing = true;
            int first = Moves.Count;
            AddStraight(MoveKind.Linear, target, line);
            for (int i = first; i < Moves.Count && !back; i++)
                Moves[i] = Moves[i] with { Probes = true };
            Probing = before;
            _probed = (from, end, onPart, Moves.Count, Tilt);
        }

        /// <summary>
        /// The part of a straight move that goes back along the way of a probing move: added here, without contact. True when nothing of the
        /// move is left after it.
        /// </summary>
        public bool GoesBackFromProbe(MoveKind kind, Vec3 target, int line)
        {
            if (!AfterProbe || _probed is not { } way || Probing || TurnsTable || Compensation != CutterCompensation.Off
                || (Lathe is { Map: LatheMap.Machine } lathe && lathe.TargetC != lathe.C) || (FeedMode == InverseTimeFeed && kind != MoveKind.Rapid))
                return false;
            var end = Shown(target);
            double length = Vec3.Distance(way.To, way.From);
            if (length < OnProbeWay || FromLine(end, way.From, way.To) > OnProbeWay)
                return false;
            double left = Vec3.Dot(end - way.From, (way.To - way.From) * (1 / length)); // what stays of the way; less than nothing when it goes past its start
            if (left > length - OnProbeWay)
                return false;
            bool all = left > -OnProbeWay;
            var back = all ? target : ToProgram(way.From - Shift);
            Probing = true;
            AddStraight(kind, back, line);
            Probing = false;
            Position = back;
            _probed = left > OnProbeWay ? way with { To = end, Moves = Moves.Count } : null;
            return all;
        }

        /// <summary>The same for the way home along the Z of the machine: where the probing began, when that is straight above.</summary>
        private Vec3? ProbeStartAbove(Vec3 place)
        {
            if (!AfterProbe || _probed is not { } way)
                return null;
            var start = Axes!.Axes.OnMachine(way.FromOnPart, Axes.At);
            return start.Z > place.Z + OnProbeWay && Math.Abs(start.X - place.X) < OnProbeWay && Math.Abs(start.Y - place.Y) < OnProbeWay ? start : null;
        }

        /// <summary>From a point to the line through two others.</summary>
        private static double FromLine(Vec3 point, Vec3 from, Vec3 to)
        {
            double length = Vec3.Distance(from, to);
            if (length < 1e-12)
                return Vec3.Distance(point, from);
            var along = (to - from) * (1 / length);
            return Vec3.Distance(point, from + along * Vec3.Dot(point - from, along));
        }
    }
}
