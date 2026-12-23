using CutSight.Core.Geometry;

namespace CutSight.Core.Toolpaths;

/// <summary>A tilted working plane: the map from the coordinates programmed in it to the part's.</summary>
internal sealed class TiltedPlane
{
    private readonly PlaneFrame? _frame;
    private readonly bool _mirrored;

    public TiltedPlane(Affine3 map)
    {
        Map = map;
        var x = Unit(map.ApplyLinear(new Vec3(1, 0, 0)));
        var y = Unit(map.ApplyLinear(new Vec3(0, 1, 0)));
        var z = Unit(map.ApplyLinear(new Vec3(0, 0, 1)));
        _mirrored = map.PlaneDeterminant(Plane.XY) < 0;
        _frame = z.Z > 1 - 1e-12 ? null : new PlaneFrame(x, y, z); // turned about Z only: the tool still stands upright
    }

    public Affine3 Map { get; }

    public bool IsUpright => _frame is null;

    /// <summary>A move of this plane, where it is on the part.</summary>
    public Move Place(Move m)
    {
        var placed = m with
        {
            Start = Map.Apply(m.Start),
            End = Map.Apply(m.End),
            Center = m.IsArc ? Map.Apply(m.Center) : m.Center,
            Frame = _frame,
            Tilt = null,
        };
        if (_frame is not null || !_mirrored)
            return placed; // in the plane's own axes an arc turns the way it was programmed
        return placed with
        {
            Kind = m.Kind switch
            {
                MoveKind.ArcClockwise => MoveKind.ArcCounterClockwise,
                MoveKind.ArcCounterClockwise => MoveKind.ArcClockwise,
                _ => m.Kind,
            },
            Compensation = m.Compensation switch
            {
                CutterCompensation.Left => CutterCompensation.Right,
                CutterCompensation.Right => CutterCompensation.Left,
                _ => m.Compensation,
            },
        };
    }

    private static Vec3 Unit(Vec3 v) => v.Length > 1e-12 ? v * (1 / v.Length) : v;
}
