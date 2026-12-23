using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// MAHO / Philips 432: G64, the geometric calculations. A block gives what the drawing gives (an angle, a point on the
/// line, a centre, "tangent to the next") and the control works out where the elements meet. Blocks are kept until one
/// ends at a programmed point; those from the last known point to it are then worked out together by <see cref="PhilipsContour"/>.
/// Written after chapter 10 of the Philips Programming Manual CNC 3460/700 (432 M700), 891025.
/// </summary>
public sealed partial class Interpreter
{
    private static readonly char I1 = PhilipsWords.Indexed('I', 1), J1 = PhilipsWords.Indexed('J', 1);

    /// <summary>Codes that are not allowed while G64 is on (10.2.7).</summary>
    private static readonly int[] NotWithGeometry =
        [110, 140, 220, 230, 290, 450, 460, 470, 480, 490, 500, 510, 520, 530, 540, 550, 560, 570, 580, 590,
         720, 730, 740, 770, 780, 790, 810, 820, 830, 840, 850, 860, 870, 880, 890, 910, 920, 930, 1410, 1820];

    /// <summary>Blocks between two known points; more are not worked out together.</summary>
    private const int MostGeometryBlocks = 200;

    /// <summary>A block kept until the end of its stretch is known, with what was in force in it.</summary>
    private sealed class GeometryBlock(PhilipsElement element)
    {
        public PhilipsElement Element { get; } = element;

        /// <summary>The length of a chamfer (G1 I); it is no element of its own.</summary>
        public double? Chamfer { get; init; }

        /// <summary>The block ends at a programmed point: nothing after it is needed.</summary>
        public bool EndsAtPoint { get; init; }

        /// <summary>Where the third axis goes (mm), when the block gives it.</summary>
        public double? Depth { get; init; }

        public bool IsRapid { get; init; }
        public double Feed { get; set; }
        public CutterCompensation Compensation { get; set; }
    }

    /// <summary>A point in the plane as chapter 10.2.7 draws it: X Y, X −Z or −Z Y, counter-clockwise as G3.</summary>
    private static Point2 InPlane(Vec3 p, Plane plane) => plane switch
    {
        Plane.XY => new(p.X, p.Y),
        Plane.ZX => new(p.X, -p.Z),
        _ => new(-p.Z, p.Y),
    };

    private static Vec3 FromPlane(Point2 p, double depth, Plane plane) => plane switch
    {
        Plane.XY => new Vec3(p.X, p.Y, depth),
        Plane.ZX => new Vec3(p.X, depth, -p.Y),
        _ => new Vec3(depth, p.Y, -p.X),
    };

    /// <summary>
    /// A block while G64 is on. When it needs the geometry its words are taken out and what is left to do is returned;
    /// null when it is a plain block.
    /// </summary>
    private Action? PhilipsGeometry(List<int> gCodes, Dictionary<char, Word> words, bool absolute, int line, State s)
    {
        var plane = s.Plane;
        foreach (int g in gCodes)
        {
            bool otherPlane = g is 170 or 180 or 190 && plane != (g == 170 ? Plane.XY : g == 180 ? Plane.ZX : Plane.YZ);
            if (otherPlane || NotWithGeometry.Contains(g))
            {
                s.Error(line, $"{FormatG(g)} is not allowed while the geometric calculations are on (G64); end them with G63 first (manual 10.2.7).");
                FinishGeometry(s);
                return null;
            }
        }
        if (!(gCodes.All(g => g is 0 or 10 or 20 or 30 or 400 or 410 or 420 or 430 or 440 or 640 or 900 or 940 or 950 or 170 or 180 or 190)))
            return null; // G4 and the like

        var (letterU, letterV, letterW) = plane switch { Plane.XY => ('X', 'Y', 'Z'), Plane.ZX => ('X', 'Z', 'Y'), _ => ('Z', 'Y', 'X') };
        var (centreU, centreV) = plane switch { Plane.XY => ('I', 'J'), Plane.ZX => ('I', 'K'), _ => ('K', 'J') };
        var (supportU, supportV) = plane switch { Plane.XY => (X1, Y1), Plane.ZX => (X1, Z1), _ => (Z1, Y1) };
        double signU = plane == Plane.YZ ? -1 : 1, signV = plane == Plane.ZX ? -1 : 1;
        int motion = gCodes.LastOrDefault(g => g is 0 or 10 or 20 or 30, s.Motion);
        bool arc = motion is MotionCw or MotionCcw;
        bool Has(char letter) => words.ContainsKey(letter);
        double? Mm(char letter) => words.TryGetValue(letter, out var w) ? Length(w, s) : null;
        double? Number(char letter) => words.TryGetValue(letter, out var w) ? w.Value : null;

        bool polar = Has(B2) && Has(L2), point = Has('P');
        int coordinates = polar || point ? 2 : (Has(letterU) ? 1 : 0) + (Has(letterV) ? 1 : 0);
        bool centre = Has(centreU) || Has(centreV) || Has(B3);
        bool special = Has(R1) || Has(J1) || Has(I1) || Has(K1) || Has(supportU) || Has(supportV)
            || (arc ? coordinates == 0 && (centre || Has('R')) : Has('I') || (Has(B1) && !Has(L1) && coordinates != 1));
        bool inPlane = special || coordinates > 0 || centre || Has('R') || Has(B1);
        if (!special && !(inPlane && s.Geometry!.Count > 0))
        {
            if (Has(letterW))
                FinishGeometry(s); // a move of the third axis alone: the tool must be at a known point
            return null;
        }
        if (!absolute)
        {
            s.Error(line, "G64: only absolute positions (G90) are allowed while the geometric calculations are on (manual 10.2.7); the block is left out.");
            return Nothing();
        }

        // The end point, or the point on the line.
        double? u = Mm(letterU) * signU, v = Mm(letterV) * signV;
        if (polar)
            (u, v) = InPlane(PhilipsPolar(plane, Number(B2)!.Value, Mm(L2)!.Value), plane) is var end ? (end.X, end.Y) : default;
        else if (point)
        {
            int number = (int)Math.Round(Number('P')!.Value);
            if (!s.PhilipsPoints.TryGetValue(number, out var known))
            {
                s.Error(line, $"P{number}: this point is not defined (G78) before it; the block is left out.");
                return Nothing();
            }
            var (pu, pv) = plane switch { Plane.XY => (known.X, known.Y), Plane.ZX => (known.X, -known.Z), _ => (-known.Z, known.Y) };
            (u, v) = (pu, pv);
            coordinates = (u is null ? 0 : 1) + (v is null ? 0 : 1);
        }
        double? radius = Mm('R'), angle = Number(B1), depth = Mm(letterW);
        int side = (int)(Number(J1) ?? 0), tangent = (int)(Number(R1) ?? -1);
        if (side is < 0 or > 2 || tangent is < -1 or > 2)
        {
            s.Error(line, "G64: J1= is 1 (left) or 2 (right), R1= is 0, 1 or 2; the block is left out.");
            return Nothing();
        }

        GeometryBlock block;
        if (arc)
        {
            bool between = !centre && coordinates == 0 && tangent < 0 && side == 0 && Has('R');
            int match = (int)(Number(K1) ?? 0);
            if (match != 0 && !(match / 10 is 1 or 2 && match % 10 <= 7 && between))
            {
                s.Error(line, "G64: K1= goes with a matching circle (G2 / G3 with R alone); its first digit is 1 (left) or 2 (right), the second the type 0 to 7. The block is left out.");
                return Nothing();
            }
            double? cu = Mm(centreU) * signU, cv = Mm(centreV) * signV;
            if (Has(B3) && Mm(L3) is double distance)
                (cu, cv) = InPlane(PhilipsPolar(plane, Number(B3)!.Value, distance), plane) is var at ? (at.X, at.Y) : default;
            var element = new PhilipsElement(line, true)
            {
                Turn = motion == MotionCcw ? 1 : -1, IsBetween = between, Match = match, Tangent = tangent, Crossing = side,
                Radius = radius is double r ? Math.Abs(r) : null, CentreU = cu, CentreV = cv, EndU = u, EndV = v, Angle = angle,
            };
            if (depth is not null)
                s.Error(line, "Helix interpolation is not allowed while the geometric calculations are on (G64, manual 10.2.7); the third axis is left out.");
            block = new GeometryBlock(element) { EndsAtPoint = element.End is not null };
        }
        else if (Has('I') && coordinates == 0 && !Has(B1) && !Has(R1))
        {
            block = new GeometryBlock(new PhilipsElement(line, false)) { Chamfer = Math.Abs(Mm('I')!.Value) };
        }
        else
        {
            double? beside = Mm(I1);
            Point2? support = null;
            if (Mm(supportU) is double su && Mm(supportV) is double sv)
                support = new(su * signU, sv * signV);
            else if (beside is not null && u is double pu && v is double pv)
                (support, u, v) = (new Point2(pu, pv), null, null);
            if (support is null && (beside is not null || Has(supportU) || Has(supportV)))
            {
                s.Error(line, "G64: a point on the line needs both of its coordinates (with I1=, or as X1= Y1=); the block is left out.");
                return Nothing();
            }
            if (beside is double off && Math.Abs(off) > 1e-9)
            {
                if (angle is not double known)
                {
                    s.Error(line, "G64: a parallel line (I1=) needs the angle B1= of the line; the block is left out.");
                    return Nothing();
                }
                // More than 0: to the right of the known line, seen along it.
                double a = known * Math.PI / 180;
                support = new(support!.Value.X + off * Math.Sin(a), support.Value.Y - off * Math.Cos(a));
            }
            var given = support ?? (u is double eu && v is double ev ? new Point2(eu, ev) : null);
            bool ends = (u is not null && v is not null) || (angle is not null && (u is not null || v is not null));
            // Two points on two lines that follow each other and no angle: the first one is their corner (10.3.6, 10.3.7).
            bool fromPoints = false;
            if (angle is null && given is Point2 to && Corner(s, plane) is Point2 corner && Point2.Distance(corner, to) > 1e-9)
                (angle, fromPoints) = (Math.Atan2(to.Y - corner.Y, to.X - corner.X) * 180 / Math.PI, true);
            block = new GeometryBlock(new PhilipsElement(line, false)
            {
                Angle = angle, AngleFromPoints = fromPoints, Support = support, EndU = u, EndV = v, Tangent = tangent, Crossing = side,
            })
            {
                IsRapid = motion == MotionRapid, Depth = depth, EndsAtPoint = ends,
            };
        }
        Take();
        return () =>
        {
            // The feed and the compensation of the block are read by now.
            if (!block.IsRapid)
                RequireFeed(line, s);
            (block.Feed, block.Compensation) = (s.Feed, s.Compensation);
            if (s.Geometry is not { } kept)
                return;
            if (kept.Count == 0 && (block.Chamfer is not null || block.Element.IsBetween))
            {
                s.Warning(line, "G64: the block before ends at a programmed point, the tool goes there: no chamfer, rounding or matching circle is made after it. Program the point with I1=0 to have one (manual 10.2.4.4).");
                return;
            }
            kept.Add(block);
            if (block.EndsAtPoint && block.Element is { Tangent: < 0, Crossing: 0 })
                SolveGeometry(s, ended: true);
            else if (kept.Count >= MostGeometryBlocks)
                FinishGeometry(s);
        };

        void Take()
        {
            foreach (char letter in new[] { 'X', 'Y', 'Z', 'I', 'J', 'K', 'R', 'P', B1, B2, B3, L1, L2, L3, I1, J1, K1, R1, X1, Y1, Z1 })
                words.Remove(letter);
        }

        Action Nothing()
        {
            Take();
            return () => { };
        }

        // Where the line before ends, or would end without the rounding or chamfer after it.
        static Point2? Corner(State s, Plane plane)
        {
            var kept = s.Geometry!;
            int last = kept.Count - 1;
            if (last >= 0 && (kept[last].Element.IsBetween || kept[last].Chamfer is not null))
                last--;
            return last < 0 ? InPlane(s.Position, plane) : kept[last].Element.IsArc ? null : kept[last].Element.Support ?? kept[last].Element.End;
        }
    }

    /// <summary>G63, or a block that needs a known point while there is none.</summary>
    private void FinishGeometry(State s)
    {
        if (s.Geometry is { Count: > 0 })
            SolveGeometry(s, ended: false);
    }

    /// <summary>Works out the blocks kept since the last known point and makes their moves.</summary>
    private static void SolveGeometry(State s, bool ended)
    {
        var kept = s.Geometry!.ToList();
        s.Geometry!.Clear();
        var plane = s.Plane;
        var start = InPlane(s.Position, plane);
        var blocks = kept.Where(b => b.Chamfer is null).ToList();
        var run = blocks.Select(b => b.Element).ToList();
        var contour = PhilipsContour.Solve(run, start, open: !ended);
        if (contour.Failed is not null && ended && run is [.., { IsBetween: true } arc, { IsArc: false, End: Point2 point }])
        {
            // A rounding to a point: the arc itself ends there, the way off the contour in 10.3.7.
            (arc.EndU, arc.EndV) = (point.X, point.Y);
            var other = PhilipsContour.Solve(run[..^1], start, open: false);
            if (other.Failed is null)
                contour = other;
        }

        var (feed, compensation) = (s.Feed, s.Compensation);
        double depth = plane switch { Plane.XY => s.Position.Z, Plane.ZX => s.Position.Y, _ => s.Position.X };
        for (int i = 0; i < contour.Moves.Count; i++)
        {
            var block = blocks[i];
            var (e, to, centre) = contour.Moves[i];
            (s.Feed, s.Compensation) = (block.Feed, block.Compensation);
            depth = block.Depth ?? depth;
            var end = FromPlane(to, depth, plane);
            if (!e.IsArc)
                AddLinear(block.IsRapid ? MoveKind.Rapid : MoveKind.Linear, end, e.Line, s);
            else if (!e.IsBetween || !end.ApproximatelyEquals(s.Position))
                s.Add(e.Turn > 0 ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise, s.Position, end, FromPlane(centre, depth, plane), e.Line);
            s.Position = end;
            int next = kept.IndexOf(block) + 1;
            if (next < kept.Count && kept[next].Chamfer is double chamfer && i + 1 < contour.Moves.Count && s.Moves.Count > 0)
                s.Corners[s.Moves.Count - 1] = new CornerCut(chamfer * CornerScale(s), CornerKind.ChamferLength);
        }
        (s.Feed, s.Compensation) = (feed, compensation);

        foreach (var e in contour.Turned)
            s.Warning(e.Line, "G64: the line runs against its angle B1=, which is given in the direction of movement (manual 10.2.4.1); no contour fits otherwise.");
        if (contour.Failed is { } failed)
        {
            s.Error(failed.Line, $"G64: {contour.Why}. The blocks from the last programmed point to the next one are left out.");
            if (ended && run[^1].End is Point2 last)
                s.Position = FromPlane(last, depth, plane);
        }
        else if (!ended)
        {
            s.Error(run[^1].Line, "G64: where this element ends is not known: a block with an absolute position must follow before the calculations end (manual 10.2.7). It is left out.");
        }
        else if (contour.Ambiguous is { } either)
        {
            s.InfoOnce("ph-g64-k1", either.Line, "G64: two roundings or matching circles fit here; the one with the shorter arc is drawn. K1= in its block names another one.");
        }
    }
}
