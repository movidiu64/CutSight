using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Solids;

namespace CutSight.Core.Export;

/// <summary>
/// A face that goes all the way round, such as the wall of a hole, has a line round it at each end and nothing in between. CAD wants it cut open
/// along one line, the seam, which is gone along twice. Without it a program adds the line by itself and tells that it had to repair the part.
/// </summary>
public sealed partial class StepWriter
{
    private readonly Dictionary<SolidCorner, Vec3> _turned = [];
    private double _within;

    private Vec3 At(SolidCorner corner) => _turned.TryGetValue(corner, out var at) ? at : corner.At;

    /// <summary>
    /// A whole circle starts anywhere. All those round the same axis start in the same direction here, so that the seam between two goes straight:
    /// towards a corner of the line at the other end of a face, where that is no circle.
    /// </summary>
    private void TurnCircles(SolidShape shape)
    {
        _within = shape.Within;
        var edges = shape.Faces.SelectMany(f => f.Loops).SelectMany(l => l).Select(e => e.Edge).Distinct().ToList();
        var used = edges.SelectMany(e => ReferenceEquals(e.A, e.B) ? [e.A] : new[] { e.A, e.B }).GroupBy(c => c).ToDictionary(g => g.Key, g => g.Count());
        var circles = edges.Where(e => ReferenceEquals(e.A, e.B) && e.Curve is SolidCircle && used[e.A] == 1).ToList();
        foreach (var edge in circles)
        {
            var c = (SolidCircle)edge.Curve;
            _turned[edge.A] = c.Centre + Start(c.Axis) * c.Radius;
        }
        var fixedOnes = new HashSet<SolidEdge>();
        foreach (var face in shape.Faces.Where(f => f.Loops.Count == 2 && f.Tip is null && f.Loops.Count(l => l.Count == 1) == 1))
        {
            var ring = face.Loops.First(l => l.Count == 1)[0].Edge;
            if (!used.TryGetValue(ring.A, out int times) || times != 1 || fixedOnes.Contains(ring) || Round.Of(face, ring, _within) is not { } round)
                continue;
            if (round.Nearest(face.Loops.First(l => l.Count > 1)) is not { } corner)
                continue;
            var way = round.Out(corner.At);
            foreach (var edge in circles)
            {
                var c = (SolidCircle)edge.Curve;
                if (!round.IsAbout(c, _within) || !fixedOnes.Add(edge))
                    continue;
                _turned[edge.A] = c.Centre + way * c.Radius;
            }
        }
    }

    /// <summary>A direction square to an axis, the same one whichever way the axis points.</summary>
    private static Vec3 Start(Vec3 axis)
    {
        double most = new[] { axis.X, axis.Y, axis.Z }.MaxBy(Math.Abs);
        return FaceFit.Across(most < 0 ? axis * -1 : axis).U;
    }

    /// <summary>A face that goes round its axis, as seen from a circle at its one end.</summary>
    private sealed record Round(FaceModel Model, Vec3 Axis, SolidCircle Circle, bool Forward, bool Hollow)
    {
        public static Round? Of(SolidFace face, SolidEdge ring, double within)
        {
            var m = face.Model;
            if (m.Shape is FaceShape.Plane or FaceShape.Free || !ReferenceEquals(ring.A, ring.B) || ring.Curve is not SolidCircle circle)
                return null;
            var round = new Round(m, m.Shape == FaceShape.Sphere ? circle.Axis : m.Axis, circle, face.Loops.First(l => ReferenceEquals(l[0].Edge, ring))[0].Forward, face.Hollow);
            return round.IsAbout(circle, within) ? round : null;
        }

        public bool IsAbout(SolidCircle c, double within)
        {
            var off = c.Centre - Model.Centre;
            return Vec3.Cross(c.Axis, Axis).Length <= 1e-6 && (off - Axis * Vec3.Dot(off, Axis)).Length <= within;
        }

        public Vec3 Out(Vec3 p)
        {
            var d = p - Model.Centre;
            return (d - Axis * Vec3.Dot(d, Axis)).Unit();
        }

        /// <summary>Into the face from a place on the circle: that is on the left, going along the circle and seen from outside.</summary>
        public Vec3 Inside(Vec3 a)
        {
            var way = Vec3.Cross(Circle.Axis, a - Circle.Centre) * (Forward ? 1 : -1);
            return Vec3.Cross(Model.Normal(a) * (Hollow ? -1 : 1), way).Unit();
        }

        public bool IsStraight => Model.Shape is FaceShape.Cylinder or FaceShape.Cone;

        /// <summary>The circle that the face has on one side of its axis.</summary>
        public (Vec3 Centre, double Radius) Bow(Vec3 way) => Model.Shape == FaceShape.Sphere ? (Model.Centre, Model.Radius) : (Model.Centre + way * Model.Radius, Model.Round);

        /// <summary>How far a place is from the circle, along the face and square to the circle; an angle where the face is bent that way.</summary>
        private double Far(Vec3 p)
        {
            var way = Out(p);
            var a = Circle.Centre + way * Circle.Radius;
            var inside = Inside(a);
            if (IsStraight)
                return Vec3.Dot(p - a, inside);
            var from = a - Bow(way).Centre;
            var to = p - Bow(way).Centre;
            double angle = Math.Atan2(Vec3.Dot(to, inside), Vec3.Dot(to, from) / from.Length);
            return angle < 0 ? angle + 2 * Math.PI : angle;
        }

        /// <summary>The corner of the line at the other end that is nearest to the circle, when nothing of that line is on the way there.</summary>
        public SolidCorner? Nearest(IReadOnlyList<(SolidEdge Edge, bool Forward)> line)
        {
            var (u, v) = FaceFit.Across(Axis);
            var places = new List<(double Turn, double Far)>();
            foreach (var (edge, forward) in line)
            {
                var on = SolidCheck.Places(edge).Select(p => (Math.Atan2(Vec3.Dot(Out(p), v), Vec3.Dot(Out(p), u)), Far(p)));
                places.AddRange(forward ? on : on.Reverse());
            }
            double turned = 0;
            for (int k = 1; k < places.Count; k++)
                turned += Math.IEEERemainder(places[k].Turn - places[k - 1].Turn, 2 * Math.PI);
            if (Math.Abs(Math.Abs(turned) - 2 * Math.PI) > 0.1)
                return null;
            return line.Select(e => e.Forward ? e.Edge.A : e.Edge.B).OrderBy(c => Far(c.At)).FirstOrDefault(IsFree);

            bool IsFree(SolidCorner corner)
            {
                double turn = Math.Atan2(Vec3.Dot(Out(corner.At), v), Vec3.Dot(Out(corner.At), u)), far = Far(corner.At);
                for (int k = 1; k < places.Count; k++)
                {
                    double one = Math.IEEERemainder(places[k - 1].Turn - turn, 2 * Math.PI), two = Math.IEEERemainder(places[k].Turn - turn, 2 * Math.PI);
                    if (one * two > 0 || Math.Abs(one - two) > 2)
                        continue;
                    double there = Math.Abs(one - two) < 1e-12 ? Math.Min(places[k - 1].Far, places[k].Far) : places[k - 1].Far + (places[k].Far - places[k - 1].Far) * one / (one - two);
                    if (there < far - 1e-4)
                        return false;
                }
                return true;
            }
        }
    }

    /// <summary>
    /// The line round a face that is cut open from the circle at its one end to the other end, or to its tip or the pole of a sphere, and the axis and the
    /// start of the surface for it.
    /// </summary>
    private (List<(SolidEdge Edge, bool Forward)> Loop, Vec3 Axis, Vec3 First)? CutOpen(SolidFace face)
    {
        bool toPole = face.Model.Shape == FaceShape.Sphere && face.Loops.Count == 1;
        if (face.Loops.Count != (face.Tip is null && !toPole ? 2 : 1) || face.Loops.FirstOrDefault(l => l.Count == 1) is not { } ring || Round.Of(face, ring[0].Edge, _within) is not { } round)
            return null;
        var from = ring[0].Edge.A;
        var a = At(from);
        var (first, inside) = (round.Out(a), round.Inside(a));

        // Where the seam comes to the line at the other end.
        IEnumerable<(SolidEdge Edge, bool Forward)> other = [];
        SolidCorner to;
        if (toPole)
        {
            to = new(round.Model.Centre + round.Axis * Math.CopySign(round.Model.Radius, Vec3.Dot(inside, round.Axis)));
        }
        else if (face.Tip is { } tip)
        {
            to = tip;
        }
        else
        {
            var line = face.Loops.First(l => !ReferenceEquals(l, ring));
            int start = Enumerable.Range(0, line.Count).MaxBy(k => Vec3.Dot(round.Out(At(First(line[k]))), first));
            if (line.Count > 1 && !ReferenceEquals(round.Nearest(line), First(line[start])))
                return null;
            to = First(line[start]);
            other = line.Skip(start).Concat(line.Take(start));
        }

        var b = At(to);
        SolidCurve curve = SolidLine.Straight;
        IEnumerable<Vec3> places = [Vec3.Lerp(a, b, 0.5)];
        if (!round.IsStraight)
        {
            var (centre, radius) = round.Bow(first);
            var bow = new SolidCircle(centre, Vec3.Cross(a - centre, inside).Unit(), radius);
            places = Places(new SolidEdge(new(a), new(b), bow), bow);
            curve = bow;
        }
        else if (Vec3.Dot(b - a, inside) <= 0)
        {
            return null;
        }
        if (places.Append(b).Any(p => Math.Abs(round.Model.Distance(p)) > _within))
            return null;
        var seam = new SolidEdge(from, to, curve);
        return ([ring[0], (seam, true), .. other, (seam, false)], round.Axis, first);

        static SolidCorner First((SolidEdge Edge, bool Forward) e) => e.Forward ? e.Edge.A : e.Edge.B;
    }

    /// <summary>
    /// A sphere has no axis of its own, but STEP gives it one, and an edge through its pole has to be divided by CAD. Then it gets one on which the
    /// edges of the face stay far from the poles, and starts on the side away from the face.
    /// </summary>
    private static (Vec3 Axis, Vec3 First)? AwayFromPoles(SolidFace face)
    {
        var m = face.Model;
        var ways = face.Loops.SelectMany(l => l).SelectMany(e => SolidCheck.Places(e.Edge)).Select(p => (p - m.Centre).Unit()).ToList();
        if (Nearest(m.Axis) < 0.999)
            return null;
        var middle = ways.Aggregate(Vec3.Zero, (sum, w) => sum + w);
        middle = middle.Length < 1e-3 * ways.Count ? m.Axis : middle.Unit();
        var (u, v) = FaceFit.Across(middle);
        var axis = Enumerable.Range(0, 12).Select(k => u * Math.Cos(k * Math.PI / 12) + v * Math.Sin(k * Math.PI / 12)).MinBy(Nearest);
        return (axis, middle * -1);

        double Nearest(Vec3 axis) => ways.Max(w => Math.Abs(Vec3.Dot(w, axis)));
    }
}
