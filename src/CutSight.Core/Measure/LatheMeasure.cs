using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Measure;

/// <summary>
/// Measures on a lathe: in the plane of Z and X, with X as a diameter, as the drawing and the program have it. Distances and arcs are true
/// sizes in that plane.
/// </summary>
internal static class LatheMeasure
{
    private const double Eps = 1e-9;

    public static bool Is(Move move) => move.Turning is not null && move.Driven is null;

    // The plane of the lathe laid flat, Z to the right and X up: there the rules for a mill seen from above hold.

    public static Vec3 Flat(Vec3 p) => new(p.Z, p.X, 0);

    public static Vec3 Back(Vec3 flat) => new(flat.Y, 0, flat.X);

    public static Move Flat(Move m) => m with
    {
        Start = Flat(m.Start),
        End = Flat(m.End),
        Center = Flat(m.Center),
        Plane = Plane.XY,
        Turning = null,
    };

    public static PathMeasureResult Of(PathPick pick)
    {
        var m = pick.Move;
        switch (pick.Kind)
        {
            case PickKind.Line:
            {
                double dz = m.End.Z - m.Start.Z, dr = m.End.X - m.Start.X, length = Vec3.Distance(m.Start, m.End);
                var values = new List<MeasureValue>();
                var dimensions = new List<Dimension> { new(DimensionKind.Linear, m.Start, m.End, m.End, length) };
                bool cylinder = Math.Abs(dr) < Eps && Math.Abs(m.Start.X) > Eps;
                if (cylinder)
                {
                    values.Add(new("Ø", 2 * Math.Abs(m.Start.X)));
                    dimensions.Add(Across((m.Start + m.End) * 0.5));
                }
                values.Add(new("Length", length));
                values.Add(new("ΔZ", dz));
                values.Add(new("ΔØ", 2 * dr));
                if (Math.Abs(dr) > Eps && Math.Abs(dz) > Eps)
                {
                    double angle = Math.Atan2(Math.Abs(dr), Math.Abs(dz)) * 180 / Math.PI;
                    values.Add(new("Angle to the axis", angle, true));
                    values.Add(new("Cone angle", 2 * angle, true));
                }
                if (!cylinder)
                    values.Add(new("Start Ø", 2 * m.Start.X));
                values.Add(new("Start Z", m.Start.Z));
                if (!cylinder)
                    values.Add(new("End Ø", 2 * m.End.X));
                values.Add(new("End Z", m.End.Z));
                return new("Line", values, dimensions);
            }
            case PickKind.Arc when GeometryMeasure.Arc(m) is { } arc:
            {
                var on = ArcMath.PointAt(m, 0.5);
                return new("Arc",
                [
                    new("R", arc.Radius),
                    new("Centre Ø", 2 * arc.Centre.X), new("Centre Z", arc.Centre.Z),
                    new("Sweep", Math.Abs(arc.Sweep), true),
                    new("Arc length", m.Length),
                    new("Start Ø", 2 * m.Start.X), new("Start Z", m.Start.Z),
                    new("End Ø", 2 * m.End.X), new("End Z", m.End.Z),
                ],
                [new(DimensionKind.Radius, arc.Centre, on, on, arc.Radius)]);
            }
            default:
            {
                var p = pick.Position;
                return new(PathMeasure.SnapName(pick.Snap), [new("Ø", 2 * p.X), new("Z", p.Z)], Math.Abs(p.X) > Eps ? [Across(p)] : []);
            }
        }
    }

    /// <summary>The diameter at a point, drawn from one side of the part to the other.</summary>
    private static Dimension Across(Vec3 p) => new(DimensionKind.Diameter, p with { X = -p.X }, p, p with { X = 0 }, 2 * Math.Abs(p.X));

    public static PathMeasureResult Between(PathPick a, PathPick b)
    {
        if (a.Kind == PickKind.Point && b.Kind == PickKind.Point)
        {
            double distance = Vec3.Distance(a.Position, b.Position);
            return new("Between points",
            [
                new("Distance", distance),
                new("ΔZ", b.Position.Z - a.Position.Z),
                new("ΔØ", 2 * (b.Position.X - a.Position.X)),
            ],
            [new(DimensionKind.Linear, a.Position, b.Position, b.Position, distance)]);
        }

        var flat = PathMeasure.Between(Flat(a), Flat(b));
        var values = flat.Values.Select(v => v.Label.English == "Meet at Y" ? v with { Label = "Meet at Ø", Value = 2 * v.Value } : v with { Label = Named(v.Label) })
            .Where(v => v.Label.English != "Distance in space").ToList();
        if (a.Kind == PickKind.Line && b.Kind == PickKind.Line && IsCylinder(a.Move) && IsCylinder(b.Move))
        {
            values.Add(new("Ø1", 2 * Math.Abs(a.Move.Start.X)));
            values.Add(new("Ø2", 2 * Math.Abs(b.Move.Start.X)));
        }
        return flat with { Values = values, Dimensions = [.. flat.Dimensions.Select(d => d with { A = Back(d.A), B = Back(d.B), C = Back(d.C) })] };
    }

    private static bool IsCylinder(Move m) => Math.Abs(m.End.X - m.Start.X) < Eps && Math.Abs(m.End.Z - m.Start.Z) > Eps;

    private static PathPick Flat(PathPick pick) => pick with { Position = Flat(pick.Position), Move = Flat(pick.Move) };

    /// <summary>There is no "seen from above" here.</summary>
    internal static LocalText Named(LocalText label) => label.English switch
    {
        "Distance XY" => "Distance",
        "Perpendicular XY" => "Perpendicular",
        "To the end of the line XY" => "To the end of the line",
        "To the circle XY" => "To the circle",
        "To the centre XY" => "To the centre",
        "Centre to line XY" => "Centre to line",
        "Line to circle XY" => "Line to circle",
        "Centre to centre XY" => "Centre to centre",
        "Meet at X" => "Meet at Z",
        _ => label,
    };
}
