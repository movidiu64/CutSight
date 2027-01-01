using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

internal enum CornerKind
{
    /// <summary>An arc tangent to both moves.</summary>
    Round,

    /// <summary>A straight cut, the size away from the corner on both moves.</summary>
    Chamfer,

    /// <summary>A straight cut of the given length, the same distance from the corner on both moves (Philips G11).</summary>
    ChamferLength,

    /// <summary>The first contour point is reached on an arc tangent to the contour (Heidenhain G26).</summary>
    Approach,

    /// <summary>The last contour point is left on an arc tangent to the contour (Heidenhain G27).</summary>
    Departure,

    /// <summary>Klartext APPR LT: a straight line along the contour's direction to the first contour point.</summary>
    ApproachTangent,

    /// <summary>Klartext APPR LN: a straight line at right angles to the contour.</summary>
    ApproachNormal,

    /// <summary>Klartext APPR CT: an arc of a given angle.</summary>
    ApproachArc,
}

/// <summary>What goes between a move and the next one: its radius or length (mm) and its own feed, if it has one.</summary>
internal readonly record struct CornerCut(double Size, CornerKind Kind, double? Feed = null, double Angle = 0)
{
    /// <summary>Wire, 4 axes: the radius on the other face of the part.</summary>
    public double OtherSize { get; init; }

    /// <summary>The line of the program it belongs to, when that is not the line of the move before it.</summary>
    public int? Line { get; init; }
}

public sealed partial class Interpreter
{
    /// <summary>
    /// The corners asked for with R on a wire's G01, with ,R and ,C on a mill or with Heidenhain's
    /// G24–G27: the move and the next one are shortened, and an arc or a chamfer goes between them.
    /// What does not fit is left as programmed with a warning.
    /// </summary>
    private static void CutCorners(State s, int first = 0)
    {
        var moves = s.Moves;
        var inserted = new List<int>();
        var added = new List<Move>();
        foreach (int index in s.Corners.Keys.Where(k => k >= first).OrderByDescending(k => k))
        {
            var corner = s.Corners[index];
            if (index + 1 >= moves.Count)
                continue;
            var between = corner.Kind switch
            {
                CornerKind.Approach => Approach(s, index, corner),
                CornerKind.Departure => Departure(s, index, corner),
                CornerKind.ApproachTangent or CornerKind.ApproachNormal or CornerKind.ApproachArc => LeadIn(s, index, corner),
                _ => Corner(s, index, corner),
            };
            if (between is null)
                continue;
            inserted.Add(index);
            added.Add(between);
        }
        if (inserted.Count == 0)
            return;
        // In one pass at the end: inserting one by one takes hours in a program with an endless loop.
        inserted.Reverse();
        added.Reverse();
        InsertAfter(moves, inserted, k => added[k]);
        InsertAfter(s.MoveShifts, inserted, k => s.MoveShifts[inserted[k]]);
        InsertAfter(s.Modes, inserted, k => s.Modes[inserted[k]]);
        for (int i = 0; i < moves.Count; i++)
        {
            if (moves[i].Index != i)
                moves[i] = moves[i] with { Index = i };
        }
        // Pauses and tool changes point at move indexes: move them past the inserted moves.
        foreach (int count in s.Dwells.Keys.OrderDescending().ToArray())
        {
            int before = InsertedBefore(count);
            if (before > 0)
            {
                s.Dwells[count + before] = s.Dwells[count];
                s.Dwells.Remove(count);
            }
        }
        for (int k = 0; k < s.ToolChanges.Count; k++)
        {
            var change = s.ToolChanges[k];
            s.ToolChanges[k] = change with { MoveIndex = change.MoveIndex + InsertedBefore(change.MoveIndex - 1) };
        }
        s.Lathe?.Second?.Inserted(InsertedBefore);

        int InsertedBefore(int index)
        {
            int at = inserted.BinarySearch(index);
            return at < 0 ? ~at : at;
        }
    }

    /// <summary>Puts an item after each of the places (ascending) in a list.</summary>
    private static void InsertAfter<T>(List<T> list, List<int> places, Func<int, T> item)
    {
        var result = new List<T>(list.Count + places.Count);
        int from = 0;
        for (int k = 0; k < places.Count; k++)
        {
            result.AddRange(list.GetRange(from, places[k] + 1 - from));
            result.Add(item(k));
            from = places[k] + 1;
        }
        result.AddRange(list.GetRange(from, list.Count - from));
        list.Clear();
        list.AddRange(result);
    }

    /// <summary>A round or a chamfer between move <paramref name="index"/> and the next; both are shortened.</summary>
    private static Move? Corner(State s, int index, CornerCut corner)
    {
        var moves = s.Moves;
        var a = moves[index];
        var b = moves[index + 1];
        if (a.Other is not null || b.Other is not null)
            return FourAxisCorner(s, index, corner);
        double r = corner.Size;
        bool chamfer = corner.Kind is CornerKind.Chamfer or CornerKind.ChamferLength;
        if (a.IsRapid || b.IsRapid || (chamfer && (a.IsArc || b.IsArc)) || a.Plane != Plane.XY || b.Plane != Plane.XY
            || Math.Abs(a.End.Z - a.Start.Z) > 1e-9 || Math.Abs(b.End.Z - b.Start.Z) > 1e-9)
        {
            s.WarnOnce($"round-{a.Line}", a.Line, $"{(chamfer ? (LocalText)"A chamfer is simulated between two straight cutting moves" : "Corner rounding (R) is simulated between two cutting moves")} in the XY plane only; this corner stays sharp.");
            return null;
        }
        if (PlanarLength(a) < 1e-9 || PlanarLength(b) < 1e-9)
            return null;
        var (ux, uy) = Direction(a, atEnd: true);
        var (vx, vy) = Direction(b, atEnd: false);
        double cross = ux * vy - uy * vx;
        if (Math.Abs(cross) < 1e-6)
            return null; // straight on, or back: nothing to round
        var point = a.End;

        Vec3 p1, p2, centre = Vec3.Zero;
        if (chamfer)
        {
            if (corner.Kind == CornerKind.ChamferLength)
                r /= 2 * Math.Sqrt((1 + ux * vx + uy * vy) / 2); // its two ends are this far from the corner
            p1 = new Vec3(point.X - ux * r, point.Y - uy * r, point.Z);
            p2 = new Vec3(point.X + vx * r, point.Y + vy * r, point.Z);
            if (r > PlanarLength(a) + 1e-9 || r > PlanarLength(b) + 1e-9)
                return DoesNotFit();
        }
        else
        {
            // The centre is r from both moves, on the inside of the turn: where their offsets meet.
            int side = cross > 0 ? 1 : -1;
            if (OffsetMeeting(a, b, side * r, point) is not { } c || Foot(a, c) is not { } onA || Foot(b, c) is not { } onB)
                return DoesNotFit();
            (centre, p1, p2) = (c, onA, onB);
        }

        moves[index] = a with { End = p1 };
        moves[index + 1] = b with { Start = p2 };
        return a with
        {
            Kind = chamfer ? MoveKind.Linear : cross > 0 ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise,
            Start = p1,
            End = p2,
            Center = centre,
            Feed = corner.Feed ?? b.Feed,
            SameRadius = s.IsWire && !chamfer,
        };

        Move? DoesNotFit()
        {
            s.Warning(a.Line, chamfer ? (LocalText)$"Chamfer C{corner.Size:0.###} does not fit between these moves; the corner stays sharp."
                : $"Corner radius R{corner.Size:0.###} does not fit between these moves; the corner stays sharp.");
            return null;
        }
    }

    /// <summary>
    /// G26 after the move to the first contour point: the tool centre goes straight to an arc of
    /// radius R, on the tool's side of the contour, that ends at the point along the contour.
    /// </summary>
    private static Move? Approach(State s, int index, CornerCut corner)
    {
        var a = s.Moves[index];
        var b = s.Moves[index + 1];
        if (a.IsArc || PlanarLength(b) < 1e-9 || TangentArc(b, atEnd: false, corner.Size, a.Start) is not { } arc)
        {
            s.Warning(a.Line, $"G26 R{corner.Size:0.###}: the arc does not fit between the start point and the contour; the approach is drawn straight.");
            return null;
        }
        var from = arc.Point with { Z = a.End.Z };
        s.Moves[index] = a with { End = from };
        return b with
        {
            Line = a.Line,
            Kind = arc.Left ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise,
            Start = from,
            End = a.End,
            Center = arc.Centre with { Z = a.End.Z },
            Feed = corner.Feed ?? (a.IsRapid ? b.Feed : a.Feed),
        };
    }

    /// <summary>G27 after the move to the last contour point: an arc along the contour, then straight to the end point.</summary>
    private static Move? Departure(State s, int index, CornerCut corner)
    {
        var a = s.Moves[index];
        var b = s.Moves[index + 1];
        if (b.IsArc || PlanarLength(a) < 1e-9 || TangentArc(a, atEnd: true, corner.Size, b.End) is not { } arc)
        {
            s.Warning(a.Line, $"G27 R{corner.Size:0.###}: the arc does not fit between the contour and the end point; the departure is drawn straight.");
            return null;
        }
        var to = arc.Point with { Z = a.End.Z };
        s.Moves[index + 1] = b with { Start = to };
        return a with
        {
            Kind = arc.Left ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise,
            Start = a.End,
            End = to,
            Center = arc.Centre with { Z = a.End.Z },
            Feed = corner.Feed ?? a.Feed,
            Line = corner.Line ?? a.Line,
        };
    }

    /// <summary>
    /// The arc tangent to a contour move at its start or end, and its other end: there the tool centre's
    /// path goes on straight to (or comes straight from) <paramref name="outside"/>.
    /// </summary>
    private static (Vec3 Centre, Vec3 Point, bool Left)? TangentArc(Move contour, bool atEnd, double radius, Vec3 outside)
    {
        var point = atEnd ? contour.End : contour.Start;
        var (dx, dy) = Direction(contour, atEnd);
        bool left = contour.Compensation switch
        {
            CutterCompensation.Left => true,
            CutterCompensation.Right => false,
            _ => dx * (outside.Y - point.Y) - dy * (outside.X - point.X) >= 0,
        };
        double side = left ? 1 : -1;
        double tool = contour.Compensation == CutterCompensation.Off ? 0 : contour.CompensationRadius;
        double programmed = radius + tool; // the arc on the contour; the tool centre is its radius nearer the centre
        var centre = new Vec3(point.X - dy * side * programmed, point.Y + dx * side * programmed, 0);
        double ox = outside.X - centre.X, oy = outside.Y - centre.Y, distance = Math.Sqrt(ox * ox + oy * oy);
        if (radius <= 0 || distance <= radius)
            return null;
        // Of the two tangents from the point outside, the one that runs in the arc's direction.
        double turn = Math.Acos(radius / distance) * side * (atEnd ? -1 : 1);
        double angle = Math.Atan2(oy, ox) + turn;
        return (centre, new Vec3(centre.X + programmed * Math.Cos(angle), centre.Y + programmed * Math.Sin(angle), 0), left);
    }

    private static double PlanarLength(Move m) => m.IsArc ? Math.Abs(ArcMath.Sweep(m)) * ArcMath.Radii(m).Start : PlanarDistance(m.Start, m.End);

    /// <summary>Unit direction of travel in XY at the start or the end of a move.</summary>
    private static (double X, double Y) Direction(Move m, bool atEnd)
    {
        double x, y;
        if (m.IsArc)
        {
            var p = atEnd ? m.End : m.Start;
            double side = m.Kind == MoveKind.ArcCounterClockwise ? 1 : -1;
            (x, y) = (-(p.Y - m.Center.Y) * side, (p.X - m.Center.X) * side);
        }
        else
        {
            (x, y) = (m.End.X - m.Start.X, m.End.Y - m.Start.Y);
        }
        double length = Math.Sqrt(x * x + y * y);
        return length < 1e-12 ? (0, 0) : (x / length, y / length);
    }

    /// <summary>Where the two moves shifted to their left by <paramref name="offset"/> meet, nearest to the corner.</summary>
    private static Vec3? OffsetMeeting(Move a, Move b, double offset, Vec3 corner)
    {
        // A straight move is a point and a direction, an arc a centre and a radius.
        (double X, double Y, double Dx, double Dy, double Radius) Offset(Move m)
        {
            if (m.IsArc)
            {
                double radius = PlanarDistance(m.Center, ReferenceEquals(m, a) ? m.End : m.Start);
                return (m.Center.X, m.Center.Y, 0, 0, radius + (m.Kind == MoveKind.ArcCounterClockwise ? -offset : offset));
            }
            var (dx, dy) = Direction(m, atEnd: false);
            return (m.Start.X - dy * offset, m.Start.Y + dx * offset, dx, dy, 0);
        }
        var p = Offset(a);
        var q = Offset(b);
        if ((a.IsArc && p.Radius <= 0) || (b.IsArc && q.Radius <= 0))
            return null;
        var found = new List<(double X, double Y)>();
        if (!a.IsArc && !b.IsArc)
        {
            double cross = p.Dx * q.Dy - p.Dy * q.Dx;
            double t = ((q.X - p.X) * q.Dy - (q.Y - p.Y) * q.Dx) / cross;
            found.Add((p.X + t * p.Dx, p.Y + t * p.Dy));
        }
        else if (a.IsArc && b.IsArc)
        {
            double dx = q.X - p.X, dy = q.Y - p.Y, d = Math.Sqrt(dx * dx + dy * dy);
            if (d < 1e-9)
                return null;
            double along = (d * d + p.Radius * p.Radius - q.Radius * q.Radius) / (2 * d);
            double h = p.Radius * p.Radius - along * along;
            if (h < -1e-9)
                return null;
            h = Math.Sqrt(Math.Max(0, h));
            foreach (int sign in new[] { 1, -1 })
                found.Add((p.X + (dx * along - dy * h * sign) / d, p.Y + (dy * along + dx * h * sign) / d));
        }
        else
        {
            var (line, circle) = a.IsArc ? (q, p) : (p, q);
            double t = (circle.X - line.X) * line.Dx + (circle.Y - line.Y) * line.Dy;
            double fx = line.X + t * line.Dx - circle.X, fy = line.Y + t * line.Dy - circle.Y;
            double h = circle.Radius * circle.Radius - fx * fx - fy * fy;
            if (h < -1e-9)
                return null;
            h = Math.Sqrt(Math.Max(0, h));
            foreach (int sign in new[] { 1, -1 })
                found.Add((line.X + (t + sign * h) * line.Dx, line.Y + (t + sign * h) * line.Dy));
        }
        // The meeting whose round touches both moves; of two, the one nearest to the corner.
        foreach (var (x, y) in found.OrderBy(f => (f.X - corner.X) * (f.X - corner.X) + (f.Y - corner.Y) * (f.Y - corner.Y)))
        {
            var c = new Vec3(x, y, corner.Z);
            if (Foot(a, c) is not null && Foot(b, c) is not null)
                return c;
        }
        return null;
    }

    /// <summary>The point of the move nearest to <paramref name="p"/>, or null when it lies beyond the move's ends.</summary>
    private static Vec3? Foot(Move m, Vec3 p)
    {
        if (!m.IsArc)
        {
            double dx = m.End.X - m.Start.X, dy = m.End.Y - m.Start.Y, length = Math.Sqrt(dx * dx + dy * dy);
            double along = ((p.X - m.Start.X) * dx + (p.Y - m.Start.Y) * dy) / length;
            return along < -1e-9 || along > length + 1e-9 ? null
                : new Vec3(m.Start.X + dx * along / length, m.Start.Y + dy * along / length, m.Start.Z);
        }
        double x = p.X - m.Center.X, y = p.Y - m.Center.Y, distance = Math.Sqrt(x * x + y * y);
        if (distance < 1e-9)
            return null;
        double radius = ArcMath.Radii(m).Start;
        double sweep = ArcMath.Sweep(m);
        double start = Math.Atan2(m.Start.Y - m.Center.Y, m.Start.X - m.Center.X);
        double turned = (Math.Atan2(y, x) - start) * Math.Sign(sweep) % (2 * Math.PI);
        double slack = 1e-9 / radius;
        if (turned < -slack)
            turned += 2 * Math.PI;
        return turned > Math.Abs(sweep) + slack ? null
            : new Vec3(m.Center.X + x / distance * radius, m.Center.Y + y / distance * radius, m.Start.Z);
    }

    /// <summary>Heidenhain G24 chamfer, G25 rounding, G26 / G27 approach and departure on an arc: R, and F for this element only.</summary>
    private void HeidenhainCorner(int g, Dictionary<char, Word> words, int line, State s)
    {
        bool given = words.Remove('R', out var size);
        double? feed = words.Remove('F', out var f) && f.Value > 0 ? (s.Inch ? f.Value * 25.4 : f.Value) : null;
        if (!given || size.Value <= 0)
        {
            s.Error(line, $"{FormatG(g)} needs R ({(g == 240 ? (LocalText)"the length of the chamfer" : "the radius of the arc")}).");
            return;
        }
        if (s.Moves.Count == 0)
        {
            s.Error(line, $"{FormatG(g)} needs a contour move before it.");
            return;
        }
        var kind = g switch { 240 => CornerKind.Chamfer, 250 => CornerKind.Round, 260 => CornerKind.Approach, _ => CornerKind.Departure };
        if (kind is CornerKind.Approach or CornerKind.Departure)
        {
            s.InfoOnce("hh-g26", line, "G26 / G27: the tool centre is drawn on an arc of radius R that touches the contour at its first or last point, with a straight line tangent to it.");
        }
        double length = Length(size, s);
        s.Corners[s.Moves.Count - 1] = new CornerCut(kind is CornerKind.Round or CornerKind.Chamfer ? length * CornerScale(s) : length, kind, feed);
    }

    /// <summary>Heidenhain G06 / G16: the arc to the end point that goes on in the direction of the move before it.</summary>
    private void HeidenhainTangentArc(List<int> gCodes, Dictionary<char, Word> words, bool absolute, int line, State s)
    {
        gCodes.RemoveAll(g => g is 0 or 10 or 20 or 30);
        words.Remove('I');
        words.Remove('J');
        var before = s.Moves.FindLast(m => PlanarLength(m) > 1e-9);
        if (before is null)
        {
            s.Error(line, "G06 / G16 (tangent arc) needs a contour move before it, to take the direction from; drawn as a straight move.");
            gCodes.Add(MotionLinear);
            return;
        }
        // The direction, from the coordinates shown back into the program's.
        var (dx, dy) = Direction(before, atEnd: true);
        var ex = s.Transform.ApplyLinear(new Vec3(1, 0, 0));
        var ey = s.Transform.ApplyLinear(new Vec3(0, 1, 0));
        double det = ex.X * ey.Y - ex.Y * ey.X;
        if (Math.Abs(det) > 1e-12)
            (dx, dy) = ((dx * ey.Y - dy * ey.X) / det, (ex.X * dy - ex.Y * dx) / det);
        double size = Math.Sqrt(dx * dx + dy * dy);
        (dx, dy) = (dx / size, dy / size);

        double To(char letter, double at) =>
            words.TryGetValue(letter, out var w) ? (absolute ? Length(w, s) - at : Length(w, s)) : 0;
        double vx = To('X', s.Position.X), vy = To('Y', s.Position.Y);
        double chord = vx * vx + vy * vy, off = dx * vy - dy * vx; // off: how far left of the direction the end lies
        if (Math.Abs(off) < 1e-7 * Math.Max(1, Math.Sqrt(chord)))
        {
            gCodes.Add(MotionLinear); // straight ahead
            return;
        }
        double radius = chord / (2 * off); // positive: centre on the left, counter-clockwise
        s.HhTangentCentre = (s.Position.X - dy * radius, s.Position.Y + dx * radius);
        gCodes.Add(off > 0 ? MotionCcw : MotionCw);
    }
}
