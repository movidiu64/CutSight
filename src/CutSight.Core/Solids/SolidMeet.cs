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
        double step = cell, gone = 0;
        across = (across - a.Normal(at) * Vec3.Dot(across, a.Normal(at))).Unit();
        for (int round = 0; round < 12; round++)
        {
            // The one goes away from the other with the square of the way: three places give the lowest.
            double x = Off(-step), y = Off(0), z = Off(step), bend = x - 2 * y + z;
            if (Math.Abs(bend) < 1e-13)
                return null;
            double by = Math.Clamp(step * (x - z) / (2 * bend), -8 * step, 8 * step);
            at = a.Foot(at + across * by);
            gone += by;
            if (Math.Abs(by) < 1e-7)
                break;
        }
        return (at, gone, b.Distance(at));

        double Off(double by) => b.Distance(a.Foot(at + across * by));
    }

    /// <summary>How far from the real line that of the drawn triangles can be: the flatter two surfaces run into each other, the farther.</summary>
    public static double Reach(FaceModel a, FaceModel b, double cell) => Math.Max(8 * cell, 1.5 * Math.Sqrt(2 * Math.Max(Bend(a), Bend(b)) * cell));

    private static double Bend(FaceModel m) => m.Shape switch { FaceShape.Plane or FaceShape.Free => 0, FaceShape.Torus => m.Round, _ => Math.Abs(m.Radius) };
}
