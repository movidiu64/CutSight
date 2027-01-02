using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Core.Solids;

/// <summary>Where the surfaces of two faces meet: over an edge, or smoothly, where the one only touches the other.</summary>
internal static class SolidMeet
{
    /// <summary>The nearest point that is on both; null when there is none near.</summary>
    public static Vec3? Cross(FaceModel a, FaceModel b, Vec3 from, double far)
    {
        var p = from;
        for (int round = 0; round < 40; round++)
        {
            double da = a.Distance(p), db = b.Distance(p);
            if (Math.Abs(da) < 1e-10 && Math.Abs(db) < 1e-10)
                return p;
            var (na, nb) = (a.Normal(p), b.Normal(p));
            double c = Vec3.Dot(na, nb), det = 1 - c * c;
            if (det < 1e-10)
                return null;
            // The shortest step that both ask for.
            p -= na * ((da - c * db) / det) + nb * ((db - c * da) / det);
            if (!((p - from).Length < far))
                return null;
        }
        return Math.Abs(a.Distance(p)) < 1e-7 && Math.Abs(b.Distance(p)) < 1e-7 ? p : null;
    }

    /// <summary>
    /// Where one that goes over smoothly into the other touches it, straight across the line between them: how far that is, and how far apart
    /// the two still are there. Null when they do not run up to each other like that.
    /// </summary>
    public static (Vec3 At, double By, double Gap)? Touch(FaceModel a, FaceModel b, Vec3 from, Vec3 across, double cell)
    {
        var at = a.Foot(from);
        double step = cell, gone = 0, last = 0;
        across = (across - a.Normal(at) * Vec3.Dot(across, a.Normal(at))).Unit();
        if ((Seam(a, b) ?? Seam(b, a)) is { } seam && Math.Abs(Vec3.Dot(across, seam.Normal)) > 0.5)
        {
            for (int round = 0; round < 12; round++)
            {
                double by = Vec3.Dot(seam.At - at, seam.Normal) / Vec3.Dot(across, seam.Normal);
                at = a.Foot(at + across * by);
                gone += by;
                if (Math.Abs(by) < 1e-9)
                    break;
            }
            return (at, gone, b.Distance(at));
        }
        for (int round = 0; round < 12; round++)
        {
            // The one goes away from the other with the square of the way: three places give the lowest.
            double x = Off(-step), y = Off(0), z = Off(step), bend = x - 2 * y + z;
            if (Math.Abs(bend) < 1e-13)
                return null;
            double by = Math.Clamp(step * (x - z) / (2 * bend), -8 * step, 8 * step);
            // Where they part even more slowly, as at the foot of a rounded corner, that is twice as far as it should be: it would go to and fro.
            if (by * last < 0)
                by /= 2;
            last = by;
            at = a.Foot(at + across * by);
            gone += by;
            if (Math.Abs(by) < 1e-7)
                break;
        }
        return (at, gone, b.Distance(at));

        double Off(double by) => b.Distance(a.Foot(at + across * by));
    }

    /// <summary>
    /// The plane in which a round that goes straight on passes over into one that turns, or a cylinder into the ball or the round at its end. At the foot
    /// of such a round the two part so slowly that the place can't be told from how far apart they are.
    /// </summary>
    public static (Vec3 At, Vec3 Normal)? Seam(FaceModel a, FaceModel b)
    {
        const double same = 0.01;
        if (a.Shape != FaceShape.Cylinder || b.Shape is not (FaceShape.Torus or FaceShape.Sphere))
            return null;
        var d = b.Centre - a.Centre;
        double away = (d - a.Axis * Vec3.Dot(d, a.Axis)).Length, radius = Math.Abs(a.Radius);
        if (b.Shape == FaceShape.Sphere)
            return away < same && Math.Abs(radius - Math.Abs(b.Radius)) < same ? (b.Centre, a.Axis) : null;
        double along = Math.Abs(Vec3.Dot(a.Axis, b.Axis));
        bool isRound = along < 1e-3 && Math.Abs(radius - b.Round) < same && Math.Abs(away - b.Radius) < same && Math.Abs(Vec3.Dot(d, b.Axis)) < same;
        bool isAbove = along > 1 - 1e-6 && away < same && Math.Abs(Math.Abs(radius - b.Radius) - b.Round) < same;
        return isRound || isAbove ? (b.Centre, a.Axis) : null;
    }

    /// <summary>
    /// The circle in which the round at the foot of a wall touches the floor. Places found on it can be far beside it, as the two are still one there; <c>Near</c> is
    /// how far that is when they part by a height.
    /// </summary>
    public static (Vec3 Centre, Vec3 Axis, double Radius, double Near)? Touching(FaceModel floor, FaceModel round, double height)
    {
        if (floor.Shape != FaceShape.Plane || round.Shape != FaceShape.Torus || Math.Abs(Vec3.Dot(floor.Axis, round.Axis)) < 1 - 1e-6)
            return null;
        double above = floor.Distance(round.Centre);
        return Math.Abs(Math.Abs(above) - round.Round) > height ? null
            : (round.Centre - floor.Axis * above, round.Axis, round.Radius, Math.Sqrt(2 * round.Round * height));
    }

    /// <summary>How far from the real line that of the drawn triangles can be: the flatter two surfaces run into each other, the farther.</summary>
    public static double Reach(FaceModel a, FaceModel b, double cell) => Math.Max(8 * cell, 1.5 * Math.Sqrt(2 * Math.Max(Bend(a), Bend(b)) * cell));

    private static double Bend(FaceModel m) => m.Shape switch { FaceShape.Plane or FaceShape.Free => 0, FaceShape.Torus => Math.Abs(m.Radius) + m.Round, _ => Math.Abs(m.Radius) };
}
