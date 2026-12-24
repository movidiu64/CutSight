using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Measure;

/// <summary>
/// Measures what driven tools of a lathe cut. On the face of the part, seen from the tailstock, as on a mill; from the side in the plane
/// square to the tool. A place has besides X, Y and Z the diameter it lies on and its angle round the spindle, as the drawing gives holes.
/// </summary>
internal static class DrivenMeasure
{
    public static bool Is(Move move) => move.Driven is not null;

    public static double DiameterOf(Vec3 p) => 2 * Math.Sqrt(p.X * p.X + p.Y * p.Y);

    public static PathMeasureResult Of(PathPick pick)
    {
        var m = pick.Move;
        if (pick.Kind == PickKind.Point)
            return new(PathMeasure.SnapName(pick.Snap), Place(pick.Position), []);
        if (m.Frame is null)
            return PathMeasure.Of(pick with { Move = AsMilled(m) });
        if (pick.Kind == PickKind.Arc && GeometryMeasure.Arc(m) is { } arc)
        {
            var on = ArcMath.PointAt(m, 0.5);
            var values = new List<MeasureValue> { new("R", arc.Radius), new("Ø", arc.Diameter), new("Centre Z", arc.Centre.Z), new("Centre angle C", Lathe.AngleOf(arc.Centre), true) };
            if (!arc.FullCircle)
                values.Add(new("Sweep", Math.Abs(arc.Sweep), true));
            values.Add(new("Arc length", m.Length));
            return new(arc.FullCircle ? "Circle" : "Arc", values, [arc.FullCircle
                ? new Dimension(DimensionKind.Diameter, arc.Centre * 2 - on, on, arc.Centre, arc.Diameter)
                : new Dimension(DimensionKind.Radius, arc.Centre, on, on, arc.Radius)]);
        }
        return new("Line",
        [
            new("Length", m.Length), new("ΔZ", m.End.Z - m.Start.Z),
            new("Start Ø", DiameterOf(m.Start)), new("Start angle C", Lathe.AngleOf(m.Start), true), new("Start Z", m.Start.Z),
            new("End Ø", DiameterOf(m.End)), new("End angle C", Lathe.AngleOf(m.End), true), new("End Z", m.End.Z),
        ], [new(DimensionKind.Linear, m.Start, m.End, m.End, m.Length)]);
    }

    /// <summary>One of the two at least is of a driven tool.</summary>
    public static PathMeasureResult Between(PathPick a, PathPick b)
    {
        // What was turned is the same all round: only its height and diameter say something beside a milled place.
        if (!Is(a.Move) || !Is(b.Move))
            return new("Between points", [new("ΔZ", b.Position.Z - a.Position.Z), new("ΔØ", DiameterOf(b.Position) - DiameterOf(a.Position))], []);
        if (a.Move.Frame == b.Move.Frame && (a.Kind != PickKind.Point || b.Kind != PickKind.Point || a.Move.Frame is null))
        {
            if (a.Move.Frame is not { } frame)
            {
                var milled = PathMeasure.Between(AsMilled(a), AsMilled(b));
                return a.Kind == PickKind.Point && b.Kind == PickKind.Point ? milled with { Values = [.. milled.Values, Turn(a.Position, b.Position)] } : milled;
            }
            var flat = PathMeasure.Between(Flat(a, frame), Flat(b, frame));
            return flat with
            {
                Values = [.. flat.Values.Where(v => v.Label.English is not ("Distance in space" or "Meet at X" or "Meet at Y")).Select(v => v with { Label = LatheMeasure.Named(v.Label) })],
                Dimensions = [.. flat.Dimensions.Select(d => d with { A = frame.ToPart(d.A), B = frame.ToPart(d.B), C = frame.ToPart(d.C) })],
            };
        }
        var (p, q) = (a.Position, b.Position);
        double distance = Vec3.Distance(p, q);
        return new("Between points", [new("Distance", distance), Turn(p, q), new("ΔZ", q.Z - p.Z), new("ΔX", q.X - p.X), new("ΔY", q.Y - p.Y)],
            [new(DimensionKind.Linear, p, q, q, distance)]);
    }

    private static List<MeasureValue> Place(Vec3 p) => [new("On Ø", DiameterOf(p)), new("Angle C", Lathe.AngleOf(p), true), new("X", p.X), new("Y", p.Y), new("Z", p.Z)];

    /// <summary>How far the C axis turns from one place to the other, the short way.</summary>
    private static MeasureValue Turn(Vec3 p, Vec3 q)
    {
        double turn = Math.Abs(Lathe.AngleOf(q) - Lathe.AngleOf(p));
        return new("Between them about C", turn > 180 ? 360 - turn : turn, true);
    }

    private static Move AsMilled(Move move) => move with { Driven = null, Turning = null };

    private static PathPick AsMilled(PathPick pick) => pick with { Move = AsMilled(pick.Move) };

    private static PathPick Flat(PathPick pick, PlaneFrame frame) => pick with { Position = frame.ToPlane(pick.Position), Move = Flat(pick.Move, frame) };

    /// <summary>A move of a tool that stands along <paramref name="frame"/>, in the coordinates of its plane.</summary>
    public static Move Flat(Move m, PlaneFrame frame) => AsMilled(m) with
    {
        Start = frame.ToPlane(m.Start),
        End = frame.ToPlane(m.End),
        Center = frame.ToPlane(m.Center),
        Frame = null,
    };
}
