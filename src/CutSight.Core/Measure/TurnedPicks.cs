using CutSight.Core.Geometry;
using CutSight.Core.Languages;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Measure;

/// <summary>Picks on a turned part, for <see cref="PathMeasure"/>: a cylinder, a face or a cone as a whole, a corner, or a place of a curve.</summary>
/// <param name="path">The program that cut it: the part is worked out in slices, and a place that is within one of them from the end of a move is there.</param>
public sealed class TurnedPicks(TurnedStock stock, Toolpath path)
{
    private readonly double[] _ends = [.. path.Moves.Where(m => !m.IsRapid).Select(m => m.End.Z).Distinct()];

    private readonly IReadOnlyList<TurnedFace> _faces = new TurnedSurface(stock).Faces;

    private readonly int _version = stock.Version;

    /// <summary>The part these picks are on.</summary>
    public TurnedStock Stock => stock;

    /// <summary>Whether they are of this part as it is now: while simulating it is cut on and stays the same object.</summary>
    public bool AreOf(TurnedStock part) => ReferenceEquals(stock, part) && part.Version == _version;

    /// <summary>The surface at a place; null when none is within <paramref name="reach"/> mm.</summary>
    public PathPick? At(double z, double radius, double reach = double.PositiveInfinity)
    {
        int best = -1;
        TurnPoint on = default;
        for (int i = 0; i < _faces.Count; i++)
        {
            var near = Nearest(_faces[i], z, radius);
            double distance = Distance(near, new(z, radius));
            if (distance < reach)
                (best, on, reach) = (i, near, distance);
        }
        if (best < 0)
            return null;

        // One surface can be cut by many moves.
        var face = _faces[best];
        var (from, to) = (face.From, face.To);
        for (bool more = true; more;)
        {
            more = false;
            foreach (var next in _faces)
            {
                if (!SameLine(face, next))
                    continue;
                if (Distance(next.From, to) < 1e-6 && Distance(next.To, from) > 1e-6)
                    (to, more) = (next.To, true);
                else if (Distance(next.To, from) < 1e-6 && Distance(next.From, to) > 1e-6)
                    (from, more) = (next.From, true);
            }
        }
        // A face lies between two slices.
        bool isFace = Math.Abs(to.Z - from.Z) < 1.01 * stock.Step && Math.Abs(to.R - from.R) > Math.Abs(to.Z - from.Z);
        double z0 = isFace ? Programmed((from.Z + to.Z) / 2, stock.Step) : Programmed(from.Z, Reach(from));
        (from, to) = (new(z0, from.R), new(isFace ? z0 : Programmed(to.Z, Reach(to)), to.R));
        double middle = (from.R + to.R) / 2;
        if (Math.Abs(from.R - to.R) < 1e-3)
            (from, to) = (new(from.Z, middle), new(to.Z, middle));
        bool isCylinder = from.R == to.R;
        var at = Lathe.Point(isFace ? z0 : on.Z, isCylinder ? from.R : on.R);
        var move = new Move(-1, -1, MoveKind.Linear, Lathe.Point(from.Z, from.R), Lathe.Point(to.Z, to.R), Vec3.Zero, Plane.ZX, 0, 0, 0, CutterCompensation.Off)
        {
            Turning = new TurningMotion(0, null, 0, 0, 0),
        };
        // A round is cut as short pieces of a cone: a length and an angle of one of them say nothing.
        bool isRound = !isFace && !isCylinder && (IsArc(face.By) || Distance(from, to) < 0.4);
        return isRound || Distance(from, to) < 4 * stock.Step ? PathPick.Point(SnapKind.Nearest, at, move) : PathPick.Element(move, at);
    }

    /// <summary>
    /// What a driven tool cut at a place of the surface: a hole, the wall beside the way of the tool as an element of the program moved by its
    /// radius, or a place on the floor. Null when something else is there.
    /// </summary>
    /// <param name="hit">Where a ray met the part.</param>
    public PathPick? Milled(TurnedHit hit)
    {
        if (hit.OnSection || hit.By < 0 || path.Moves[hit.By] is not { Driven: { } driven } move)
            return null;
        var tool = path.ToolFor(move);
        double radius = tool.Diameter / 2, near = Math.Max(2 * stock.Step, 0.3);
        // In the plane the tool goes over, with the tool along Z.
        var frame = driven.Radial ? move.Frame : null;
        Vec3 Into(Vec3 p) => frame?.ToPlane(p) ?? p;
        Vec3 Out(Vec3 p) => frame?.ToPart(p) ?? p;
        var flat = move with { Start = Into(move.Start), End = Into(move.End), Center = Into(move.Center), Frame = null, Driven = null, Turning = null };
        var at = Into(hit.Point);
        PathPick Place(SnapKind kind, Vec3 p) => PathPick.Point(kind, Out(p), move with { Index = -1 });
        double dx = flat.End.X - flat.Start.X, dy = flat.End.Y - flat.Start.Y, way = Math.Sqrt(dx * dx + dy * dy);
        if (way < 1e-6 && !flat.IsArc)
            return Place(SnapKind.Hole, flat.Start.Z < flat.End.Z ? flat.Start : flat.End);

        var on = PathMeasure.ClosestOnElement(flat, at);
        double x = at.X - on.X, y = at.Y - on.Y, beside = Math.Sqrt(x * x + y * y);
        if (Math.Abs(beside - radius) > near || at.Z < on.Z + near)
            return Place(SnapKind.Nearest, Math.Abs(at.Z - on.Z) <= near && tool.Shape is not (ToolShape.Ball or ToolShape.Drill) ? at with { Z = on.Z } : at);
        var straight = move with { Index = -1 };
        if (!flat.IsArc)
        {
            // Past its ends the wall is round, as the tool is.
            double side = (dx * y - dy * x) / way;
            if (Math.Abs(Math.Abs(side) - radius) > near / 2 || way < 0.4)
                return Place(SnapKind.Nearest, at);
            var by = new Vec3(-dy / way * radius * Math.Sign(side), dx / way * radius * Math.Sign(side), 0);
            return PathPick.Element(straight with { Start = Out(flat.Start + by), End = Out(flat.End + by) }, Out(on + by));
        }
        var from = flat.Start - flat.Center;
        double round = Math.Sqrt(from.X * from.X + from.Y * from.Y), wall = Math.Sqrt((at.X - flat.Center.X) * (at.X - flat.Center.X) + (at.Y - flat.Center.Y) * (at.Y - flat.Center.Y));
        double scale = (wall > round ? round + radius : round - radius) / round;
        if (scale <= 1e-6)
            return Place(SnapKind.Nearest, at);
        Vec3 Scaled(Vec3 p) => new(flat.Center.X + (p.X - flat.Center.X) * scale, flat.Center.Y + (p.Y - flat.Center.Y) * scale, p.Z);
        return PathPick.Element(straight with { Start = Out(Scaled(flat.Start)), End = Out(Scaled(flat.End)) }, Out(Scaled(on)));
    }

    public static LocalText Name(PathPick pick)
    {
        if (pick.Move.Driven is not null)
            return pick.Kind == PickKind.Point ? pick.Snap == SnapKind.Hole ? "Hole" : "Milled surface" : pick.Kind == PickKind.Arc ? "Milled round wall" : "Milled wall";
        if (pick.Kind == PickKind.Point)
            return pick.Snap == SnapKind.End ? "Corner" : "Surface";
        var (a, b) = (pick.Move.Start, pick.Move.End);
        return Math.Abs(a.Z - b.Z) < 1e-9 ? "Face" : Math.Abs(a.X - b.X) < 1e-9 ? "Cylinder" : "Cone";
    }

    private bool IsArc(int by) => by >= 0 && path.Moves[by].IsArc;

    /// <summary>How far from an end of a surface the program can have it: where a round runs into it, the first part of the round is as good as straight.</summary>
    private double Reach(TurnPoint end) =>
        _faces.Any(f => IsArc(f.By) && Distance(Nearest(f, end.Z, end.R), end) < 1e-3) ? 0.4 : stock.Step;

    private double Programmed(double z, double reach)
    {
        double near = _ends.DefaultIfEmpty(double.NaN).MinBy(e => Math.Abs(e - z));
        return Math.Abs(near - z) <= 1.01 * reach ? near : z;
    }

    private static bool SameLine(TurnedFace a, TurnedFace b) =>
        Math.Abs(a.Out.Z - b.Out.Z) < 1e-4 && Math.Abs(a.Out.R - b.Out.R) < 1e-4
        && Math.Abs((b.From.Z - a.From.Z) * a.Out.Z + (b.From.R - a.From.R) * a.Out.R) < 1e-3;

    private static TurnPoint Nearest(TurnedFace face, double z, double radius)
    {
        double dz = face.To.Z - face.From.Z, dr = face.To.R - face.From.R, square = dz * dz + dr * dr;
        double t = square < 1e-18 ? 0 : Math.Clamp(((z - face.From.Z) * dz + (radius - face.From.R) * dr) / square, 0, 1);
        return new(face.From.Z + dz * t, face.From.R + dr * t);
    }

    private static double Distance(TurnPoint a, TurnPoint b) => Math.Sqrt((a.Z - b.Z) * (a.Z - b.Z) + (a.R - b.R) * (a.R - b.R));
}
