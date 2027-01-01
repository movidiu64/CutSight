using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>The path between the contour and the auxiliary point of a Klartext APPR or DEP block.</summary>
public enum LeadShape
{
    /// <summary>LCT: an arc tangent to the contour and to the straight line from the start / to the end point.</summary>
    LineAndArc,

    /// <summary>LT: a straight line along the contour's direction, LEN long.</summary>
    Tangent,

    /// <summary>LN: a straight line at right angles to the contour, LEN plus the tool radius long.</summary>
    Normal,

    /// <summary>CT: an arc tangent to the contour, radius R over the angle CCA.</summary>
    Arc,
}

/// <summary>A number of a Klartext block, or ± a Q parameter whose value is known when the block runs.</summary>
public readonly record struct QValue(double Number, int? Parameter = null)
{
    /// <summary>Reads "12.5", "+Q3" or "-Q3"; null when it is neither.</summary>
    public static QValue? Read(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return null;
        int at = text.IndexOfAny(['Q', 'q']);
        if (at >= 0)
            return int.TryParse(text.AsSpan(at + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int q) ? new QValue(text[0] == '-' ? -1 : 1, q) : null;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? new QValue(number) : null;
    }

    /// <param name="parameter">What a Q parameter has when the line runs.</param>
    public double In(Func<int, double> parameter) => Parameter is int q ? Number * parameter(q) : Number;
}

/// <summary>A Klartext APPR (approach) or DEP (departure): LEN or R as programmed, and CCA in degrees.</summary>
public readonly record struct HeidenhainLead(bool Approach, LeadShape Shape, QValue Size, QValue Angle = default);

public sealed partial class Interpreter
{
    /// <summary>Klartext APPR / DEP on a line that has run: onto the contour after its move, or off the contour.</summary>
    private static void AddLead(HeidenhainLead lead, int movesBefore, int line, State s)
    {
        double size = lead.Size.In(s.QValueOf), angle = lead.Angle.In(s.QValueOf);
        if (lead.Shape != LeadShape.Arc)
            size = Math.Abs(size);
        if (size == 0 || !double.IsFinite(size) || (lead.Shape == LeadShape.Arc && angle is not (> 0 and <= 360)))
        {
            s.Warning(line, lead.Approach ? "This APPR has no length or radius (LEN, R, CCA): it is drawn as a straight move to the first contour point."
                : "This DEP has no length or radius (LEN, R, CCA): the tool stays at the last contour point.");
            return;
        }
        if (!lead.Approach && lead.Shape != LeadShape.LineAndArc)
        {
            LeadOut(lead.Shape, size, angle, line, s);
        }
        else if (s.Moves.Count > movesBefore && (lead.Approach ? s.Moves.Count : movesBefore) is > 0 and int at)
        {
            var kind = lead.Shape switch
            {
                LeadShape.Tangent => CornerKind.ApproachTangent,
                LeadShape.Normal => CornerKind.ApproachNormal,
                LeadShape.Arc => CornerKind.ApproachArc,
                _ => lead.Approach ? CornerKind.Approach : CornerKind.Departure,
            };
            // The arc of DEP LCT has the feed of its own block, as the straight line after it; at rapid there is no cut, so the contour's stays.
            double? feed = !lead.Approach && s.Moves[at] is { IsRapid: false } away ? away.Feed : null;
            s.Corners[at - 1] = new CornerCut(size * (s.Inch ? 25.4 : 1), kind, feed, angle) { Line = lead.Approach ? null : line };
        }
    }

    /// <summary>
    /// APPR LT / LN / CT after the move to the first contour point: the move goes to the auxiliary
    /// point instead, and the straight line or the arc from there to the contour point is returned.
    /// </summary>
    private static Move? LeadIn(State s, int index, CornerCut corner)
    {
        var a = s.Moves[index];
        var b = s.Moves[index + 1];
        if (a.IsArc || PlanarLength(b) < 1e-9 || a.Plane != Plane.XY || b.Plane != Plane.XY)
            return DrawnStraight();
        var point = a.End;
        var (dx, dy) = Direction(b, atEnd: false);
        bool left = b.Compensation switch
        {
            CutterCompensation.Left => true,
            CutterCompensation.Right => false,
            _ => dx * (a.Start.Y - point.Y) - dy * (a.Start.X - point.X) >= 0,
        };
        double tool = b.Compensation == CutterCompensation.Off ? 0 : b.CompensationRadius;
        double side = left ? 1 : -1;
        var lead = b with { Line = a.Line, Kind = MoveKind.Linear, End = point, Feed = corner.Feed ?? (a.IsRapid ? b.Feed : a.Feed) };
        switch (corner.Kind)
        {
            case CornerKind.ApproachTangent:
                lead = lead with { Start = new Vec3(point.X - dx * corner.Size, point.Y - dy * corner.Size, point.Z) };
                break;
            case CornerKind.ApproachNormal:
                double length = corner.Size + tool;
                lead = lead with { Start = new Vec3(point.X - dy * side * length, point.Y + dx * side * length, point.Z) };
                a = a with { Compensation = CutterCompensation.Off, CompensationRadius = 0 }; // it starts on the line at right angles
                break;
            default:
                if (LeadArc(point, dx, dy, left, tool, corner.Size, -corner.Angle) is not { } arc)
                    return DrawnStraight();
                lead = lead with { Start = arc.Other, Center = arc.Centre, Kind = arc.Left ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise };
                break;
        }
        s.Moves[index] = a with { End = lead.Start };
        return lead;

        Move? DrawnStraight()
        {
            s.Warning(a.Line, "This APPR does not fit the contour after it: the approach is drawn straight to the first contour point.");
            return null;
        }
    }

    /// <summary>
    /// DEP LT / LN / CT: from the last contour point off the contour, with the tool centre's own
    /// distance to it; the compensation ends there.
    /// </summary>
    private static void LeadOut(LeadShape shape, double length, double angle, int line, State s)
    {
        if (s.Moves.Count == 0 || s.LastProgrammed is not { } last || s.Moves[^1] is not { Plane: Plane.XY } shown || PlanarLength(last) < 1e-9)
        {
            s.Warning(line, "DEP without a contour move in the XY plane just before it: the tool stays where it is.");
            return;
        }
        double unit = s.Inch ? 25.4 : 1, size = length * unit;
        double tool = shown.Compensation == CutterCompensation.Off ? 0 : shown.CompensationRadius / Math.Max(CornerScale(s), 1e-9);
        bool mirrored = s.Transform.PlaneDeterminant(Plane.XY) < 0;
        bool left = shown.Compensation != CutterCompensation.Right ^ (mirrored && shown.Compensation != CutterCompensation.Off);
        double side = left ? 1 : -1;
        var (dx, dy) = Direction(last, atEnd: true);
        var point = s.Position;
        switch (shape)
        {
            case LeadShape.Tangent:
                AddLinear(MoveKind.Linear, new Vec3(point.X - dy * side * tool + dx * size, point.Y + dx * side * tool + dy * size, point.Z), line, s);
                break;
            case LeadShape.Normal:
                AddLinear(MoveKind.Linear, new Vec3(point.X - dy * side * (size + tool), point.Y + dx * side * (size + tool), point.Z), line, s);
                break;
            default:
                if (LeadArc(point, dx, dy, left, tool, size, angle) is not { } arc)
                {
                    s.Warning(line, "The arc of this DEP CT is smaller than the tool: the tool stays at the last contour point.");
                    return;
                }
                if (shown.Compensation != CutterCompensation.Off)
                    s.Compensation = left ? CutterCompensation.Left : CutterCompensation.Right;
                s.Add(arc.Left ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise, point, arc.Other, arc.Centre, line);
                s.Compensation = CutterCompensation.Off;
                // The compensation ends beside the arc's end point, where the tool centre is.
                double turn = angle * (arc.Left ? 1 : -1) * Math.PI / 180;
                double ex = dx * Math.Cos(turn) - dy * Math.Sin(turn), ey = dx * Math.Sin(turn) + dy * Math.Cos(turn);
                s.Position = new Vec3(arc.Other.X - ey * side * tool, arc.Other.Y + ex * side * tool, point.Z);
                break;
        }
    }

    /// <summary>
    /// The arc tangent to the contour at a point: on the tool's side with R &gt; 0, on the other side with
    /// R &lt; 0; R is the tool centre's radius. <paramref name="degrees"/> &gt; 0 runs on from the point, &lt; 0 comes to it.
    /// </summary>
    private static (Vec3 Centre, Vec3 Other, bool Left)? LeadArc(Vec3 point, double dx, double dy, bool toolLeft, double tool, double radius, double degrees)
    {
        bool left = toolLeft == radius > 0;
        double programmed = radius > 0 ? radius + tool : -radius - tool;
        if (programmed <= 1e-6)
            return null;
        double side = left ? 1 : -1;
        double cx = point.X - dy * side * programmed, cy = point.Y + dx * side * programmed;
        double turn = degrees * side * Math.PI / 180, px = point.X - cx, py = point.Y - cy;
        var other = new Vec3(cx + px * Math.Cos(turn) - py * Math.Sin(turn), cy + px * Math.Sin(turn) + py * Math.Cos(turn), point.Z);
        return (new Vec3(cx, cy, point.Z), other, left);
    }
}
