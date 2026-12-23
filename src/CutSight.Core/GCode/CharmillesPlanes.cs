using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// Charmilles 4-axis cutting, given on two planes: the reference plane (W), where X / Y are, and the secondary
/// plane, R above it. In twist mode (G32) the shape on the secondary plane is the programmed one turned by C,
/// scaled by K and shifted by X / Y; in normal mode (G27) U / V set the wire off its upright position there.
/// The simulator needs the wire on the other face of the part, which is on the line through both planes.
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>G32 with C, K, X, Y, and R, U, V: taken out of the block. True when U / V move the wire.</summary>
    private bool CharmillesPlaneWords(List<int> gCodes, Dictionary<char, Word> words, int line, State s)
    {
        bool twist = gCodes.Remove(320);
        if (words.Remove('R', out var r) && (twist || gCodes.Contains(270) || gCodes.Contains(920)))
        {
            double distance = Length(r, s);
            if (Math.Abs(distance) < 1e-9)
                s.Warning(line, "R0: the secondary plane cannot be on the reference plane; left out.");
            else
                s.SecondaryPlane = distance;
        }
        if (gCodes.Contains(270))
            s.Twist = null;

        if (twist)
        {
            // C stays from an earlier G32 (0 at the start); K is 1 and the shift 0 unless written.
            if (words.Remove('C', out var c))
                s.TwistAngle = Angle(c);
            double scale = words.Remove('K', out var k) ? Angle(k) : 1;
            if (scale < 0)
            {
                s.Error(line, "G32: the scale K has no sign.");
                scale = -scale;
            }
            var shift = new Vec3(words.Remove('X', out var x) ? Length(x, s) : 0, words.Remove('Y', out var y) ? Length(y, s) : 0, 0);
            s.TaperMode = false;
            s.TaperAngle = 0;
            s.SecondaryOffset = Vec3.Zero;
            if (PlanesKnown("G32 (twist mode)"))
            {
                double radians = s.TwistAngle * Math.PI / 180;
                s.Twist = new PlaneTwist(scale * Math.Cos(radians), scale * Math.Sin(radians), shift);
                s.InfoOnce("ch-g32", line, "Twist mode (G32): the shape on the secondary plane is the programmed one, turned (C) and scaled (K) about the program zero and shifted (X, Y). The wire offset is applied to both shapes.");
            }
        }
        else if (gCodes.Any(g => g is 280 or 290 or 300))
        {
            s.Twist = null;
            s.SecondaryOffset = Vec3.Zero; // U / V are for G27 only
        }

        bool u = words.Remove('U', out var uw), v = words.Remove('V', out var vw);
        if (!u && !v)
            return false;
        if (s.Twist is not null || s.TaperMode)
        {
            s.Error(line, "U / V are only for the normal mode (G27); left out.");
            return false;
        }
        int motion = gCodes.LastOrDefault(g => g is 0 or 10 or 20 or 30, s.Motion switch
        {
            MotionCw => 20,
            MotionCcw => 30,
            _ => 10,
        });
        if (motion is 20 or 30)
        {
            s.Error(line, "U / V are only for straight moves (G00 / G01), not for arcs; left out.");
            return false;
        }
        if (!PlanesKnown("U / V"))
            return false;
        // Modal, from the upright wire; in G91 added to the last value.
        double Offset(bool written, Word word, double current) => !written ? current : s.Absolute ? Length(word, s) : current + Length(word, s);
        s.SecondaryOffset = new Vec3(Offset(u, uw, s.SecondaryOffset.X), Offset(v, vw, s.SecondaryOffset.Y), 0);
        return true;

        bool PlanesKnown(LocalText what)
        {
            if (s.Wire is not { Thickness: double } wire)
            {
                s.WarnOnce("ch-planes", line, $"{what} without the part height H: the other face is not known, so only the reference plane is shown.");
                return false;
            }
            if (s.SecondaryPlane is null)
            {
                s.SecondaryPlane = wire.TableToNext - wire.TableToProgram;
                s.InfoOnce("ch-r", line, $"{what} without R (the distance to the secondary plane): the other face of the part is taken for it.");
            }
            return true;
        }
    }

    /// <summary>What G32 does to a point of the reference plane: turned and scaled about the program zero, then shifted.</summary>
    /// <param name="Cos">Scale times the cosine of the angle.</param>
    /// <param name="Sin">Scale times the sine of the angle.</param>
    private readonly record struct PlaneTwist(double Cos, double Sin, Vec3 Shift)
    {
        /// <summary>
        /// Where the wire is on a plane at <paramref name="ratio"/> of the way to the secondary plane (1 = on it).
        /// Both ends run along their shapes together, so this is a turn, a scale and a shift as well: arcs stay arcs.
        /// </summary>
        public Vec3 At(double ratio, Vec3 p)
        {
            double a = 1 + ratio * (Cos - 1), b = ratio * Sin;
            return new Vec3(a * p.X - b * p.Y + ratio * Shift.X, b * p.X + a * p.Y + ratio * Shift.Y, p.Z);
        }
    }

    private sealed partial class State
    {
        /// <summary>Fanuc wire: U / V also with arcs.</summary>
        public bool Fanuc { get; set; }

        /// <summary>Charmilles R, Fanuc I of G92: the secondary plane's height above the reference plane (negative: below).</summary>
        public double? SecondaryPlane { get; set; }

        /// <summary>Charmilles G32, null in the other modes.</summary>
        public PlaneTwist? Twist { get; set; }

        /// <summary>Charmilles C, degrees, counter-clockwise.</summary>
        public double TwistAngle { get; set; }

        /// <summary>Charmilles and Fanuc U / V: how far the wire is from upright on the secondary plane.</summary>
        public Vec3 SecondaryOffset { get; set; }

        /// <summary>The other face of the part, as a part of the way from the reference plane to the secondary one.</summary>
        private double FaceRatio => Wire is { TableToNext: double tn, TableToProgram: double tp } && SecondaryPlane is double r ? (tn - tp) / r : 0;

        /// <summary>Where the wire is on the other face when it stands at <paramref name="p"/> on the reference plane.</summary>
        private Vec3 OnOtherFace(Vec3 p) =>
            Twist is { } twist ? twist.At(FaceRatio, p) : new Vec3(p.X + FaceRatio * SecondaryOffset.X, p.Y + FaceRatio * SecondaryOffset.Y, p.Z);

        /// <summary>The other end's move with G32 or U / V; null when the wire stands upright all along or the program has neither.</summary>
        private MoveFace? PlaneFace(MoveKind kind, Vec3 start, Vec3 end, Vec3 centre, int line)
        {
            if (SecondaryPlane is null || (Twist is null && SecondaryOffset == Vec3.Zero && Lean == Vec3.Zero))
                return null;
            var from = start + Lean;
            var face = new MoveFace(kind, from, OnOtherFace(end), OnOtherFace(centre));
            if (kind is not (MoveKind.ArcClockwise or MoveKind.ArcCounterClockwise))
                return face;
            if (Fanuc)
            {
                if (CentreOnOtherFace(centre, from, face.End) is { } own)
                    return Distance(own, from) < 1e-9 ? face with { Kind = MoveKind.Linear } : face with { Center = own };
                WarnOnce("four-axis-arc", line, "U / V change during an arc and K / L do not give a centre that fits: on the auxiliary plane the wire is drawn straight between the two points.");
                return face with { Kind = MoveKind.Linear };
            }
            if (!OnOtherFace(start).ApproximatelyEquals(from))
            {
                WarnOnce("ch-arc", line, "An arc right after the wire's lean changes (G32, G27, U / V): on the other face the wire is drawn straight to its end point. Change the lean on a straight move.");
                return face with { Kind = MoveKind.Linear };
            }
            // A scale of 0 on this face: the wire turns about a point.
            return Distance(face.Center, from) < 1e-9 ? face with { Kind = MoveKind.Linear } : face;
        }
    }
}
