using System.Globalization;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;

namespace CutSight.Core.Toolpaths;

/// <summary>
/// Cutter radius compensation (G41/G42), computed with look-ahead over the whole program. In G18 / G19
/// the moves are turned into a frame where their plane is XY (ZX: Z, X; YZ: Y, Z — both right-handed, so
/// left and right of the travel are seen from the plane's third axis, as on the control), compensated
/// there and turned back.
/// <list type="bullet">
/// <item>Start-up and cancel as Fanuc type A: at the end of the G41/G42 block the tool stands
/// perpendicular to the start of the next move; the G40 move starts perpendicular to the end
/// of the previous one.</item>
/// <item>Inside corners: both offset moves are trimmed at their intersection. If a trimmed move
/// would run backwards, or the offsets do not meet, the tool does not fit (interference) and an
/// error is reported.</item>
/// <item>Outside corners: an arc of the cutter radius around the corner, or (Fanuc's default)
/// straight moves: to the intersection of the offsets when the path turns by up to 90°, along
/// both offsets by the radius and across when it turns more. The part is cut the same; the
/// tool goes further out on the straight moves.</item>
/// <item>Moves without XY motion (Z only) keep the current offset; a G40 on such a move ends
/// the offset on the move before it.</item>
/// <item>LinuxCNC starts in its own way: see <see cref="CompensatingControl.LinuxCnc"/>.</item>
/// <item>Cancelling on an arc is an error, as starting on one is.</item>
/// </list>
/// </summary>
internal static partial class CutterCompensator
{
    private const double Eps = 1e-9;
    private const double PointTolerance = 1e-6;

    /// <summary>
    /// Offset ends closer than this (mm) are one point: CAM programs round coordinates to 0.001 or
    /// 0.0001, so moves meant to be tangent meet at a hair of an angle. Treating that as a real
    /// corner makes offset circles that only touch miss each other, or cross a hair beyond the
    /// arc's end.
    /// </summary>
    private const double TangentTolerance = 0.005;

    /// <summary>
    /// Offset shapes that miss each other by less than this (mm) still meet: CAM rounds an arc's
    /// end points to 0.001, so its radius at the start and end differ by a hair, and an offset
    /// line nearly tangent to it can pass a hair outside the offset circle.
    /// </summary>
    private const double MeetTolerance = 0.01;

    /// <summary>LinuxCNC: a corner that turns by less than this (radians) is none, and one this close to a full reversal is an outside one.</summary>
    private const double LinuxCncCorner = 0.05;

    /// <summary>A wire whose lean changes: a corner that turns by less than this (the sine) is none.</summary>
    private const double SideCorner = 0.05;

    /// <param name="control">How the corners are made, how compensation starts, and what the control does with a tool that does not fit.</param>
    /// <param name="narrowPlaces">Also warn where the contour comes back beside itself with less room than the tool needs (milling).</param>
    /// <remarks>Moves with <see cref="Move.MeetsAtCorner"/> start and end compensation as on Philips.</remarks>
    public static IReadOnlyList<Move> Apply(IReadOnlyList<Move> moves, List<Diagnostic> diagnostics, bool straightOutsideCorners = false,
        CompensatingControl control = CompensatingControl.Other, bool narrowPlaces = false)
    {
        if (moves.All(m => m.Plane == Plane.XY && ReferenceEquals(m.Tilt, moves[0].Tilt)))
            return ApplyInPlane(moves, diagnostics, straightOutsideCorners, control, narrowPlaces);
        if (!moves.Any(m => m.Compensation != CutterCompensation.Off && m.CompensationRadius > 0))
            return moves;

        // Each run of moves in one plane, or in one tilted plane, on its own (it does not change while compensation is on).
        var output = new List<Move>(moves.Count + 16);
        for (int first = 0; first < moves.Count;)
        {
            var (plane, tilt) = (moves[first].Plane, moves[first].Tilt);
            int end = first;
            while (end < moves.Count && moves[end].Plane == plane && ReferenceEquals(moves[end].Tilt, tilt))
                end++;
            var run = new List<Move>(end - first);
            for (int k = first; k < end; k++)
                run.Add(ToXy(moves[k] with { Index = k - first, SourceIndex = -1 }));
            // Where the offset of the plane before has left the tool, when this run goes on from there.
            Vec3? from = first > 0 && output.Count > 0 && ReferenceEquals(moves[first - 1].Tilt, tilt) && Vec3.Distance(moves[first - 1].End, moves[first].Start) < PointTolerance
                && Vec3.Distance(output[^1].End, moves[first].Start) > PointTolerance ? output[^1].End : null;
            foreach (var moved in ApplyInPlane(run, diagnostics, straightOutsideCorners, control, narrowPlaces))
            {
                var m = moved;
                if (from is { } left)
                {
                    left = ToXy(moves[first] with { Start = left }).Start;
                    if (m.IsArc)
                        output.Add(FromXy(Connector(m, left, m.Start), plane) with { Index = output.Count, SourceIndex = first });
                    else
                        m = m with { Start = left };
                    from = null;
                }
                int source = first + (m.SourceIndex >= 0 ? m.SourceIndex : m.Index);
                output.Add(FromXy(m, plane) with { Index = output.Count, SourceIndex = source });
            }
            first = end;
        }
        return output;
    }

    internal static Move ToXy(Move m)
    {
        if (m.Plane == Plane.XY)
            return m;
        static Vec3 Map(Vec3 p, Plane plane)
        {
            var (u, v, w) = PlaneMap.ToUvw(p, plane);
            return new Vec3(u, v, w);
        }
        return m with { Start = Map(m.Start, m.Plane), End = Map(m.End, m.Plane), Center = Map(m.Center, m.Plane), Plane = Plane.XY };
    }

    internal static Move FromXy(Move m, Plane plane)
    {
        if (plane == Plane.XY)
            return m;
        return m with
        {
            Start = PlaneMap.FromUvw(m.Start.X, m.Start.Y, m.Start.Z, plane),
            End = PlaneMap.FromUvw(m.End.X, m.End.Y, m.End.Z, plane),
            Center = PlaneMap.FromUvw(m.Center.X, m.Center.Y, m.Center.Z, plane),
            Plane = plane,
        };
    }

    private static IReadOnlyList<Move> ApplyInPlane(IReadOnlyList<Move> moves, List<Diagnostic> diagnostics, bool straightOutsideCorners,
        CompensatingControl control, bool narrowPlaces)
    {
        bool linuxCnc = control == CompensatingControl.LinuxCnc;
        bool directionCheck = control == CompensatingControl.Fanuc;
        if (!moves.Any(IsCompensated))
            return moves;

        var output = new List<Move>(moves.Count + 16);
        var center = moves[0].Start;
        bool active = false;
        double last = 0; // the radius of the last compensated move
        var misfits = new List<int>(); // moves that are told already

        int source = 0;
        void Emit(Move m) => output.Add(m with { Index = output.Count, SourceIndex = source });

        for (int i = 0; i < moves.Count; i++)
        {
            var m = moves[i];
            source = i;
            if (!IsCompensated(m))
            {
                if (active && m.IsArc && PlanarLength(m) >= Eps)
                {
                    diagnostics.Add(new Diagnostic(m.Line, DiagnosticSeverity.Error, linuxCnc
                        ? "An arc right after G40: LinuxCNC stops with an error, cutter compensation ends on a straight move (G0 / G1). The tool jumps onto the programmed arc."
                        : "Cutter compensation must be cancelled on a straight move (G0/G1), not on an arc (Fanuc alarm PS0034); the tool jumps onto the programmed arc."));
                }
                else if (active && linuxCnc && PlanarLength(m) is var way && way >= Eps && way < 2 * last - Eps)
                {
                    diagnostics.Add(new Diagnostic(m.Line, DiagnosticSeverity.Error,
                        $"The move after G40 is {way:0.###} mm long, less than the cutter diameter {2 * last:0.###}: LinuxCNC stops with an error."));
                }
                // Comp off (or cancelled by this move): continue from where the tool really is.
                if (m.IsArc && !Near(center, m.Start))
                {
                    Emit(Connector(m, center, m.Start));
                    center = m.Start;
                }
                Emit(m.IsArc ? m : m with { Start = center });
                center = m.End;
                active = false;
                continue;
            }

            int side = Side(m);
            double r = last = m.CompensationRadius;

            if (PlanarLength(m) < Eps)
            {
                var end = new Vec3(center.X, center.Y, m.End.Z);
                Emit(m with { Start = center, End = end, Source = MoveSource.Compensated });
                center = end;
                continue;
            }

            int next = NextPlanar(moves, i + 1);
            bool nextCompensated = next >= 0 && IsCompensated(moves[next]);

            bool entry = false;
            if (!active && linuxCnc)
            {
                double way = Distance2D(center, m.End);
                if (way <= r)
                {
                    diagnostics.Add(new Diagnostic(m.Line, DiagnosticSeverity.Error,
                        $"The entry move of the cutter compensation is {way:0.###} mm long, not more than the cutter radius {r:0.###}: LinuxCNC stops with an error."));
                }
                if (m.IsArc)
                    m = EntryArc(m, center, side * r);
                active = entry = true; // to its end and round the corner as any other move
            }
            else if (!active && m.MeetsAtCorner)
            {
                if (m.IsArc)
                    m = EntryArc(m, center, side * r); // its centre is worked out again (Philips, p. 6-12)
                active = entry = true;
            }
            else if (!active && m.LookAhead > 0 && LookAhead(moves, i, center, diagnostics) is { } found)
            {
                output.AddRange(found.Path.Select((move, k) => move with { Index = output.Count + k }).ToList());
                center = output[^1].End;
                active = true;
                i = found.Last;
                continue;
            }
            else if (!active)
            {
                if (m.IsArc)
                {
                    diagnostics.Add(new Diagnostic(m.Line, DiagnosticSeverity.Error,
                        "Cutter compensation must start on a straight move (G0/G1), not on an arc (Fanuc alarm PS0034); this move is not compensated."));
                    if (!Near(center, m.Start))
                        Emit(Connector(m, center, m.Start));
                    Emit(m);
                    center = m.End;
                    continue;
                }

                // Type A start-up: end perpendicular to the start of the next move.
                var nextMove = nextCompensated ? moves[next] : m;
                var tangent = nextCompensated ? TangentStart(nextMove) : TangentEnd(m);
                var startEnd = OffsetPoint(m.End, tangent, Side(nextMove) * nextMove.CompensationRadius);
                Emit(m with { Start = center, End = startEnd, Source = MoveSource.Compensated });
                center = startEnd;
                active = true;
                continue;
            }

            Vec3 segmentEnd;
            List<Move>? corner = null;
            Vec3 afterCorner;
            var tEnd = TangentEnd(m);
            var aEnd = OffsetPoint(m.End, tEnd, side * r);

            // Philips: the move that cancels is a side of the corner too, and the tool leaves from where the offsets meet.
            bool leaving = !nextCompensated && next >= 0 && moves[next].MeetsAtCorner && !moves[next].IsArc && PlanarLength(moves[next]) >= Eps;
            bool meets = leaving || (entry ? m.MeetsAtCorner && !m.IsArc : control == CompensatingControl.Philips);
            if (!nextCompensated && !leaving)
            {
                segmentEnd = aEnd; // cancel follows: end perpendicular to this move
                afterCorner = aEnd;
            }
            else
            {
                var n = leaving ? moves[next] with { Compensation = m.Compensation, CompensationRadius = r } : moves[next];
                var tStart = TangentStart(n);
                var bStart = OffsetPoint(m.End, tStart, Side(n) * n.CompensationRadius);
                double cross = Cross(tEnd, tStart);
                bool inside = side * cross > Eps;
                var reference = new V2((aEnd.X + bStart.X) / 2, (aEnd.Y + bStart.Y) / 2);
                if (m.Corner == CompensationCorner.Meet && !inside && Side(n) == side && Math.Abs(cross) > 1e-7)
                    inside = true; // Heidenhain M97: outside too, where the offsets cross
                bool hair = linuxCnc && Math.Abs(cross) < Math.Sin(LinuxCncCorner);
                if (hair && Dot(tEnd, tStart) < 0)
                {
                    // Straight back: outside, but next to an arc with the tool on its outer side it stays above the arc.
                    bool Over(Move arc) => arc.IsArc && (arc.Kind == MoveKind.ArcClockwise) == (side > 0);
                    inside = Over(n) || (Over(m) && !n.IsArc);
                    reference -= tEnd * r;
                }

                if (m.Corner == CompensationCorner.Lean)
                {
                    // Two sides that lean differently meet where their lines cross. Straight on, the next side goes from this lean to its own.
                    bool turns = Math.Abs(cross) > SideCorner;
                    if (turns && Intersect(Offset(m, side * r), Offset(n, Side(n) * n.CompensationRadius), reference) is V2 meeting)
                    {
                        segmentEnd = afterCorner = new Vec3(meeting.X, meeting.Y, m.End.Z);
                    }
                    else if (!turns && Dot(tEnd, tStart) > 0)
                    {
                        segmentEnd = afterCorner = aEnd;
                    }
                    else
                    {
                        segmentEnd = aEnd;
                        afterCorner = bStart;
                        corner = [Connector(m, aEnd, bStart)];
                    }
                }
                else if ((m.Corner == CompensationCorner.Open && inside)
                    || (hair && Dot(tEnd, tStart) > 0 && Side(n) == side)
                    || Distance2D(aEnd, bStart) < PointTolerance
                    || (Side(n) == side && Distance2D(aEnd, bStart) < Math.Min(TangentTolerance, 0.1 * Math.Max(r, n.CompensationRadius))))
                {
                    segmentEnd = afterCorner = aEnd; // tangent continuation (also when only rounding apart)
                }
                else if (Side(n) == side && inside)
                {
                    // Inside corner: trim both offset moves where they meet.
                    var hit = Intersect(Offset(m, side * r), Offset(n, Side(n) * n.CompensationRadius), reference);
                    if (hit is V2 x && !m.IsArc && !meets && RoundingReversal(m, center, x))
                    {
                        // A corner of a hair (a short CAM move whose direction is off by its rounding):
                        // the offsets cross a hair before this move starts. Tangent, not interference.
                        segmentEnd = afterCorner = aEnd;
                        if (directionCheck)
                        {
                            diagnostics.Add(new Diagnostic(m.Line, DiagnosticSeverity.Warning, $"A corner of a hair at this short move (CAM rounding): its offset would run back by {-Dot((V2.Of(m.End) - V2.Of(m.Start)).Normalized, x - V2.Of(center)):0.####} mm, so it is drawn as tangent. " +
                                $"The control's direction check stops here (Fanuc alarm PS0041) unless interference avoidance is on (No. 19607 CAV = 1)."));
                        }
                    }
                    else if (hit is V2 x2)
                    {
                        segmentEnd = afterCorner = new Vec3(x2.X, x2.Y, m.End.Z);
                    }
                    else
                    {
                        // Fanuc: alarm (no intersection). The tool would cut into one side or the other.
                        diagnostics.Add(new Diagnostic(m.Line, DiagnosticSeverity.Error, control switch
                        {
                            CompensatingControl.LinuxCnc => "Cutter compensation: the offset moves do not meet at this corner (LinuxCNC stops with an error); the tool does not fit here.",
                            CompensatingControl.Philips => "Cutter compensation: the offset moves do not meet at this corner; the tool does not fit here. What the control does then is not in its manual: the straight move drawn between them is assumed.",
                            _ => "Cutter compensation: the offset moves do not meet at this corner (Fanuc alarm PS0033); the tool does not fit here.",
                        }));
                        segmentEnd = aEnd;
                        afterCorner = bStart;
                        corner = [Connector(m, aEnd, bStart)];
                    }
                }
                else if (Side(n) == side && Math.Abs(cross) <= 1e-7 && Dot(tEnd, tStart) > 0)
                {
                    // Straight on with another radius (a new D): the next move goes from this
                    // offset to its own, as on the control; no corner.
                    segmentEnd = afterCorner = aEnd;
                }
                else if (Side(n) == side && meets && Dot(tEnd, tStart) >= -1e-12
                    && Intersect(Offset(m, side * r), Offset(n, side * n.CompensationRadius), reference) is V2 apex
                    && (apex - V2.Of(m.End)).Length <= 2 * r)
                {
                    segmentEnd = afterCorner = new Vec3(apex.X, apex.Y, m.End.Z);
                }
                else if (Side(n) == side)
                {
                    // Outside corner (or a reversal).
                    segmentEnd = aEnd;
                    afterCorner = bStart;
                    if (linuxCnc && n.IsRapid)
                    {
                        corner = [Connector(m, aEnd, bStart) with { Kind = MoveKind.Rapid, Feed = 0 }];
                    }
                    else if (straightOutsideCorners && !meets)
                    {
                        corner = StraightCorner(m, aEnd, bStart, tEnd, tStart, side, r);
                        if (corner.Count == 2 && !m.IsArc && Dot(V2.Of(aEnd) - V2.Of(center), tEnd) < 0)
                        {
                            // A step smaller than the radius: the control goes straight to where the offsets meet, not first
                            // back to beside the end of the step (Fanuc 0i-F p. 252: no alarm, and some material stays).
                            segmentEnd = corner[0].End;
                            corner.RemoveAt(0);
                        }
                    }
                    else
                    {
                        bool ccw = Math.Abs(cross) > Eps && !hair ? cross > 0 : side < 0;
                        corner =
                        [
                            m with
                            {
                                Kind = ccw ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise,
                                Start = aEnd,
                                End = bStart,
                                Center = new Vec3(m.End.X, m.End.Y, aEnd.Z),
                                Plane = Plane.XY,
                                Source = MoveSource.CornerArc,
                                Feed = linuxCnc ? n.Feed : m.Feed,
                            },
                        ];
                    }
                }
                else
                {
                    // G41 ↔ G42 switch: join the two offsets with a straight move.
                    segmentEnd = aEnd;
                    afterCorner = bStart;
                    corner = [Connector(m, aEnd, bStart)];
                }
            }

            // A programmed full circle stays a full circle: a near-tangent join a hair off must
            // not turn it into an arc of almost nothing.
            if (m.IsArc && Math.Abs(ArcMath.Sweep(m)) >= 2 * Math.PI - 1e-9
                && Distance2D(center, segmentEnd) < Math.Max(TangentTolerance, 0.01 * r))
            {
                bool joined = Distance2D(segmentEnd, afterCorner) < PointTolerance;
                segmentEnd = new Vec3(center.X, center.Y, segmentEnd.Z);
                if (joined)
                    afterCorner = segmentEnd;
            }

            var offsetMove = m with { Start = center, End = segmentEnd, Source = MoveSource.Compensated };
            if (!entry && CheckInterference(m, offsetMove, side * r, diagnostics, control))
                misfits.Add(i);
            Emit(offsetMove);
            if (corner is not null)
            {
                for (int k = 0; k < corner.Count; k++)
                {
                    var piece = corner[k];
                    Emit(k == corner.Count - 1 ? piece with { End = new Vec3(afterCorner.X, afterCorner.Y, piece.Start.Z) } : piece);
                }
            }
            center = new Vec3(afterCorner.X, afterCorner.Y, segmentEnd.Z);
        }

        if (narrowPlaces)
            FindNarrowPlaces(moves, output, misfits, diagnostics);
        return output;
    }

    /// <summary>
    /// LinuxCNC, an arc as the entry move: from where the tool is, without an offset yet, to the offset end of the arc.
    /// Its centre moves along the radius at the end until both are as far from it.
    /// </summary>
    private static Move EntryArc(Move m, Vec3 from, double signedRadius)
    {
        var end = V2.Of(OffsetPoint(m.End, TangentEnd(m), signedRadius));
        var toCentre = (V2.Of(m.Center) - V2.Of(m.End)).Normalized;
        var chord = V2.Of(from) - end;
        double along = Dot(chord, toCentre);
        if (Math.Abs(along) < Eps)
            return m;
        var centre = end + toCentre * (Dot(chord, chord) / (2 * along));
        return m with { Center = new Vec3(centre.X, centre.Y, m.Center.Z) };
    }

    /// <summary>
    /// Whether trimming a straight move at an inside corner to <paramref name="hit"/> would turn it
    /// back by no more than CAM rounding (<see cref="MeetTolerance"/>).
    /// </summary>
    private static bool RoundingReversal(Move m, Vec3 start, V2 hit)
    {
        var programmed = V2.Of(m.End) - V2.Of(m.Start);
        var offset = hit - V2.Of(start);
        double along = Dot(programmed.Normalized, offset);
        return along < 0 && -along <= MeetTolerance;
    }

    /// <summary>Whether a message of <see cref="Apply"/> says that an offset move does not fit, and not how compensation starts or ends.</summary>
    internal static bool SaysNoFit(Diagnostic d) =>
        d.Message.StartsWith("Cutter compensation interference:", StringComparison.Ordinal) || d.Message.Contains("do not meet at this corner", StringComparison.Ordinal);

    private static bool IsCompensated(Move m) =>
        m.Compensation != CutterCompensation.Off && m.CompensationRadius > 0 && (!m.IsArc || m.Plane == Plane.XY);

    /// <summary>+1 when the tool is left of the path (G41), -1 when right (G42).</summary>
    private static int Side(Move m) => m.Compensation == CutterCompensation.Right ? -1 : 1;

    /// <summary>The next move in XY, or the first one without compensation (a G40, even on a Z move).</summary>
    private static int NextPlanar(IReadOnlyList<Move> moves, int from)
    {
        for (int i = from; i < moves.Count; i++)
        {
            if (!IsCompensated(moves[i]) || PlanarLength(moves[i]) >= Eps)
                return i;
        }
        return -1;
    }

    /// <summary>
    /// Fanuc's outside corner: turning by up to 90°, to where the two offsets meet; turning more,
    /// along each offset by the radius and straight across between them.
    /// </summary>
    private static List<Move> StraightCorner(Move m, Vec3 aEnd, Vec3 bStart, V2 tEnd, V2 tStart, int side, double r)
    {
        var template = m with { Kind = m.IsRapid ? MoveKind.Rapid : MoveKind.Linear, Center = Vec3.Zero, Plane = Plane.XY, Source = MoveSource.CornerArc };
        Move Line(Vec3 from, Vec3 to) => template with { Start = from, End = to };
        double z = aEnd.Z;
        if (Dot(tEnd, tStart) >= -1e-12)
        {
            // Up to 90°: the offset lines (tangents at the corner) meet at corner + r (n1 + n2) / (1 + n1·n2).
            var n1 = tEnd.LeftNormal * side;
            var n2 = tStart.LeftNormal * side;
            double k = r / (1 + Dot(n1, n2));
            var p = new Vec3(m.End.X + (n1.X + n2.X) * k, m.End.Y + (n1.Y + n2.Y) * k, z);
            return [Line(aEnd, p), Line(p, bStart)];
        }
        var a = new Vec3(aEnd.X + tEnd.X * r, aEnd.Y + tEnd.Y * r, z);
        var b = new Vec3(bStart.X - tStart.X * r, bStart.Y - tStart.Y * r, z);
        return [Line(aEnd, a), Line(a, b), Line(b, bStart)];
    }

    private static double PlanarLength(Move m) => m.IsArc ? 1 : Distance2D(m.Start, m.End);

    private static Move Connector(Move template, Vec3 from, Vec3 to) => template with
    {
        Kind = template.IsRapid ? MoveKind.Rapid : MoveKind.Linear,
        Start = from,
        End = to,
        Center = Vec3.Zero,
        Source = MoveSource.Connector,
    };

    // ---------------------------------------------------------------- geometry in XY

    private readonly record struct V2(double X, double Y)
    {
        public static V2 operator +(V2 a, V2 b) => new(a.X + b.X, a.Y + b.Y);
        public static V2 operator -(V2 a, V2 b) => new(a.X - b.X, a.Y - b.Y);
        public static V2 operator *(V2 a, double s) => new(a.X * s, a.Y * s);
        public double Length => Math.Sqrt(X * X + Y * Y);
        public V2 Normalized => Length < Eps ? new V2(0, 0) : this * (1 / Length);
        public V2 LeftNormal => new(-Y, X);
        public static V2 Of(Vec3 p) => new(p.X, p.Y);
    }

    /// <summary>An offset move as an infinite line (point + unit direction) or a full circle.</summary>
    private readonly record struct OffsetShape(bool IsCircle, V2 Point, V2 Direction, double Radius);

    private static double Cross(V2 a, V2 b) => a.X * b.Y - a.Y * b.X;

    private static double Dot(V2 a, V2 b) => a.X * b.X + a.Y * b.Y;

    private static double Distance2D(Vec3 a, Vec3 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static bool Near(Vec3 a, Vec3 b) => a.ApproximatelyEquals(b, PointTolerance);

    private static V2 TangentAt(Move m, Vec3 p)
    {
        if (!m.IsArc)
            return (V2.Of(m.End) - V2.Of(m.Start)).Normalized;
        var radial = (V2.Of(p) - V2.Of(m.Center)).Normalized;
        return m.Kind == MoveKind.ArcCounterClockwise ? radial.LeftNormal : radial.LeftNormal * -1;
    }

    private static V2 TangentStart(Move m) => TangentAt(m, m.Start);

    private static V2 TangentEnd(Move m) => TangentAt(m, m.End);

    /// <summary>The point offset by a signed distance (positive = left) from a path point with this tangent.</summary>
    private static Vec3 OffsetPoint(Vec3 p, V2 tangent, double signedRadius)
    {
        var n = tangent.LeftNormal * signedRadius;
        return new Vec3(p.X + n.X, p.Y + n.Y, p.Z);
    }

    /// <summary>Offset radius of an arc: left of a CCW arc is towards the centre.</summary>
    private static double OffsetArcRadius(Move arc, double signedRadius)
    {
        double radius = (V2.Of(arc.End) - V2.Of(arc.Center)).Length;
        int direction = arc.Kind == MoveKind.ArcCounterClockwise ? 1 : -1;
        return radius - direction * signedRadius;
    }

    private static OffsetShape Offset(Move m, double signedRadius)
    {
        if (m.IsArc)
            return new OffsetShape(true, V2.Of(m.Center), default, OffsetArcRadius(m, signedRadius));
        var t = TangentStart(m);
        return new OffsetShape(false, V2.Of(OffsetPoint(m.Start, t, signedRadius)), t, 0);
    }

    /// <summary>The intersection of two offset shapes nearest to <paramref name="reference"/>.</summary>
    private static V2? Intersect(OffsetShape a, OffsetShape b, V2 reference)
    {
        var candidates = Crossings(a, b);
        if (candidates.Count == 0)
            return null;
        return candidates.MinBy(c => (c - reference).Length);
    }

    private static List<V2> Crossings(OffsetShape a, OffsetShape b)
    {
        var candidates = new List<V2>(2);
        if (!a.IsCircle && !b.IsCircle)
        {
            double denominator = Cross(a.Direction, b.Direction);
            if (Math.Abs(denominator) > Eps)
                candidates.Add(a.Point + a.Direction * (Cross(b.Point - a.Point, b.Direction) / denominator));
        }
        else if (a.IsCircle && b.IsCircle)
        {
            CircleCircle(a, b, candidates);
        }
        else
        {
            var (line, circle) = a.IsCircle ? (b, a) : (a, b);
            LineCircle(line, circle, candidates);
        }
        return candidates;
    }

    private static void LineCircle(OffsetShape line, OffsetShape circle, List<V2> result)
    {
        if (circle.Radius <= Eps)
            return;
        var f = line.Point - circle.Point;
        double b = Dot(f, line.Direction);
        double c = Dot(f, f) - circle.Radius * circle.Radius;
        double discriminant = b * b - c; // R² − (distance of the line from the centre)²
        double r = circle.Radius;
        if (discriminant < r * r - (r + MeetTolerance) * (r + MeetTolerance))
            return;
        double root = Math.Sqrt(Math.Max(0, discriminant));
        result.Add(line.Point + line.Direction * (-b - root));
        result.Add(line.Point + line.Direction * (-b + root));
    }

    private static void CircleCircle(OffsetShape a, OffsetShape b, List<V2> result)
    {
        if (a.Radius <= Eps || b.Radius <= Eps)
            return;
        var d = b.Point - a.Point;
        double distance = d.Length;
        if (distance < Eps || distance > a.Radius + b.Radius + MeetTolerance || distance < Math.Abs(a.Radius - b.Radius) - MeetTolerance)
            return;
        double along = (a.Radius * a.Radius - b.Radius * b.Radius + distance * distance) / (2 * distance);
        double h = Math.Sqrt(Math.Max(0, a.Radius * a.Radius - along * along));
        var unit = d * (1 / distance);
        var mid = a.Point + unit * along;
        result.Add(mid + unit.LeftNormal * h);
        result.Add(mid - unit.LeftNormal * h);
    }

    /// <summary>The offset move must keep the direction of the programmed one; otherwise the tool does not fit. True when that was told.</summary>
    private static bool CheckInterference(Move programmed, Move offset, double signedRadius, List<Diagnostic> diagnostics, CompensatingControl control)
    {
        LocalText? problem = null;
        LocalText onControl = control switch
        {
            CompensatingControl.Fanuc => " (Fanuc alarm PS0041)",
            CompensatingControl.Heidenhain => " (the control stops: \"Tool radius too large\")",
            CompensatingControl.LinuxCnc => " (LinuxCNC stops with an error)",
            _ => "",
        };
        LocalText then = "";
        bool philips = control == CompensatingControl.Philips;
        if (programmed.IsArc)
        {
            double offsetRadius = OffsetArcRadius(programmed, signedRadius);
            if (philips && Math.Abs(offsetRadius) <= PointTolerance)
                return false; // as large as the arc: the tool stands in it (an error only when it is larger, p. 6-21)
            if (offsetRadius <= PointTolerance)
            {
                problem = (LocalText)(
                    $"the cutter radius {Math.Abs(signedRadius):0.###} is not smaller than the arc radius {offsetRadius + Math.Abs(signedRadius):0.###}");
                if (philips)
                    then = " The control shows an error and stops here (manual p. 6-21). The path after it is drawn as if it went on.";
            }
            else
            {
                // An arc that runs backwards has its ends crossed, so it sweeps the long way round,
                // close to a full turn; a hair more than programmed is only rounding where it joins.
                double programmedSweep = Math.Abs(ArcMath.Sweep(programmed));
                double sweep = Math.Abs(ArcMath.Sweep(offset));
                if (programmedSweep < 2 * Math.PI - 1e-6 && sweep > programmedSweep + Math.Max(0.01, 0.5 * (2 * Math.PI - programmedSweep)))
                {
                    problem = "the compensated arc would run backwards";
                    if (philips)
                    {
                        then = (LocalText)(
                            $" The control does not stop: it keeps the direction of the arc and goes round the long way, {sweep * 180 / Math.PI:0}° on a radius of {offsetRadius:0.###} mm, through the part, as drawn (manual p. 6-21).");
                    }
                }
            }
        }
        else
        {
            var programmedDirection = V2.Of(programmed.End) - V2.Of(programmed.Start);
            var offsetDirection = V2.Of(offset.End) - V2.Of(offset.Start);
            if (Dot(programmedDirection, offsetDirection) < -Eps)
            {
                problem = (LocalText)(
                    $"the compensated move would run backwards by {offsetDirection.Length:0.#######} mm (programmed length in the plane {programmedDirection.Length:0.#######} mm, offset {Math.Abs(signedRadius):0.####} mm)");
                if (philips)
                    then = " The control does not stop: it runs the path as drawn and cuts into the contour (manual p. 6-21).";
            }
        }

        if (problem is null)
            return false;
        diagnostics.Add(new Diagnostic(programmed.Line, DiagnosticSeverity.Error,
            $"Cutter compensation interference: {problem}{onControl}; the tool does not fit here.{then}"));
        return true;
    }
}

/// <summary>Whose cutter compensation it is: the corners, the start, and what happens when the tool does not fit.</summary>
internal enum CompensatingControl
{
    /// <summary>No rules of its own are known (wire).</summary>
    Other,

    /// <summary>Fanuc and Haas check the direction of every offset move: PS0041 even for a reversal of a hair, so a corner joined as tangent because of rounding gets a warning.</summary>
    Fanuc,

    /// <summary>Stops with "Tool radius too large".</summary>
    Heidenhain,

    /// <summary>
    /// Philips 432: an outside corner goes to where the offsets meet, a sharp one round an arc (p. 6-10 - 6-11). It stops only at an inside
    /// arc smaller than the tool; any other path that does not fit it runs, and damages the part (p. 6-21).
    /// </summary>
    Philips,

    /// <summary>
    /// LinuxCNC's start: the tool goes to the side of the entry move itself, at its end, and the corner to the next move is one like
    /// any other (an arc outside, trimmed inside). The entry move may be an arc. Round an outside corner before a rapid it goes straight.
    /// </summary>
    LinuxCnc,
}
