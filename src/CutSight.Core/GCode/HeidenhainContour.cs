using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// Heidenhain SL cycles: a contour put together from subprograms (cycle 14 = G37) with the data of cycle 20 (G120),
/// pilot-drilled (21), roughed out (22), its floor and sides finished (23, 24); and the open contour of cycle 25.
/// Written after the TNC 640 Cycle Programming manual (3/2014, chapter 7). The main loop runs the contour's
/// subprograms like any others; their moves are taken out and the cycle's are made from them. In Klartext the contour
/// may come from a formula too (SEL CONTOUR, CONTOUR DEF; chapter 9).
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>Subcontours one cycle 14 may list.</summary>
    private const int MaxSubcontours = 12;

    /// <summary>Lines and arcs of all subcontours together; the control takes 16384, which would take too long here.</summary>
    private const int MaxContourElements = 6000;

    /// <summary>Paths beside each other from a wall to the middle.</summary>
    private const int MaxContourRings = 1000;

    /// <summary>Where the tool is put before a subcontour, to see which axes its first block gives (mm).</summary>
    private const double Nowhere = 1e7;

    private static bool IsContourCycle(int cycle) => cycle is (>= 121 and <= 125) or 275;

    /// <summary>An SL cycle whose contour subprograms are being run.</summary>
    private sealed class ContourCycle
    {
        public required int Cycle { get; init; }
        public required int Line { get; set; }
        public required IReadOnlyList<int> Labels { get; init; }

        /// <summary>CONTOUR DEF: what each label is; null with cycle 14.</summary>
        public IReadOnlyList<ContourPart>? Parts { get; init; }

        /// <summary>SEL CONTOUR: the only label is a program with DECLARE CONTOUR and the formula.</summary>
        public bool IsProgram { get; init; }

        public required int FirstMove { get; init; }

        /// <summary>The datum shift at the cycle call; the contour is kept from there.</summary>
        public required Vec3 Shift { get; init; }

        /// <summary>Puts everything the subprograms may have changed back as it was at the cycle call.</summary>
        public required Action Restore { get; init; }

        public int Next { get; set; }

        /// <summary>The line after the cycle call.</summary>
        public int ReturnTo { get; set; }

        /// <summary>Calls open while a subprogram runs; 0 before the first.</summary>
        public int Depth { get; set; }

        public bool Failed { get; set; }

        public List<(int Label, List<PlaneCurve> Curves, CutterCompensation Side)> Contours { get; } = [];

        /// <summary>The subcontour being declared, and the calls open while its program runs (0: none).</summary>
        public ContourDeclaration Declaration { get; set; }
        public int DeclarationDepth { get; set; }

        /// <summary>QC n → its area, and the one set last: the contour that is machined.</summary>
        public Dictionary<int, ContourRule> Rules { get; } = new();
        public ContourRule? Rule { get; set; }
        public bool HasFormula { get; set; }

        /// <summary>The contour begins with an APPR block (an open slot, for cycle 275).</summary>
        public bool HasApproach { get; set; }

        /// <summary>Lines and arcs read so far.</summary>
        public int Elements { get; set; }
    }

    /// <summary>The cycle call: the contour's subprograms are asked for.</summary>
    private static void StartContourCycle(int cycle, int line, State s)
    {
        void Refuse(LocalText why) => s.Error(line, $"G{cycle} (SL cycle): {why}; nothing is machined.");
        if (s.ContourCycle is not null)
        {
            Refuse("called inside a contour subprogram");
            return;
        }
        if (s.Contour is not { Labels: { Count: > 0 } labels } contour)
        {
            Refuse("the contour is not given (cycle 14 / G37 with the label numbers)");
            return;
        }
        if (cycle is 125 or 275)
        {
            if (contour.IsProgram || contour.Parts is not null)
            {
                Refuse("takes its contour from cycle 14 (G37), not from a formula");
                return;
            }
            labels = [labels[0]]; // only the first label counts
        }
        if (labels.Count > MaxSubcontours)
            s.Error(line, $"G37 (cycle 14) lists {labels.Count} subcontours; the control takes at most {MaxSubcontours}.");
        if (s.Compensation != CutterCompensation.Off)
            s.Error(line, "The SL cycle is called with RL / RR (G41 / G42) on: the control stops with an error message. Cancel it with R0 (G40) first.");
        if (s.Plane != Plane.XY)
        {
            Refuse("works in the XY plane only");
            return;
        }

        s.ContourCycle = new ContourCycle
        {
            Cycle = cycle,
            Line = line,
            Labels = labels,
            Parts = contour.Parts,
            IsProgram = contour.IsProgram,
            FirstMove = s.Moves.Count,
            Shift = s.Shift,
            Restore = RestorePoint(s, contour.IsProgram),
        };
    }

    /// <summary>What puts the state back as it is now, after the contour's subprograms.</summary>
    /// <param name="withParameters">The Q parameters too: a program with a formula has some of its own for its contours, often Q1, Q2 … like the cycles.</param>
    private static Action RestorePoint(State s, bool withParameters)
    {
        var (position, compensation, feed, motion, absolute) = (s.Position, s.Compensation, s.Feed, s.Motion, s.Absolute);
        var mirror = (s.MirrorX, s.MirrorY, s.MirrorZ, s.MirrorAt);
        var turned = (s.ScaleFactors, s.ScaleCentre, s.RotationDegrees, s.RotationCentre, s.RotationPlane);
        var (shift, pole, planePole) = (s.LocalShift, s.HhPole, s.HhPlanePole);
        var (built, written) = (s.Built, s.HhShift);
        var path = (s.HhLastArc, s.HhTangent, s.HhPolar);
        var parameters = withParameters ? new Dictionary<int, double>(s.Q) : null;
        return () =>
        {
            (s.MirrorX, s.MirrorY, s.MirrorZ, s.MirrorAt) = mirror;
            (s.ScaleFactors, s.ScaleCentre, s.RotationDegrees, s.RotationCentre, s.RotationPlane) = turned;
            (s.Built, s.HhShift) = (built, written);
            s.UpdateTransform(rebase: false);
            s.LocalShift = shift;
            s.UpdateShift();
            (s.HhPole, s.HhPlanePole) = (pole, planePole);
            (s.HhLastArc, s.HhTangent, s.HhPolar) = path;
            (s.Position, s.Compensation, s.Feed, s.Motion, s.Absolute) = (position, compensation, feed, motion, absolute);
            if (parameters is null)
                return;
            s.Q.Clear();
            foreach (var (q, value) in parameters)
                s.Q[q] = value;
        };
    }

    /// <summary>Ready for the next subcontour; null when there is none left. The label is looked up by the main loop.</summary>
    private static int? NextSubcontour(State s)
    {
        var cycle = s.ContourCycle!;
        if (cycle.Next >= cycle.Labels.Count)
            return null;
        PutNowhere(s);
        return cycle.Labels[cycle.Next++];
    }

    /// <summary>The state in which a subcontour begins.</summary>
    private static void PutNowhere(State s)
    {
        s.Compensation = CutterCompensation.Off;
        s.Position = new Vec3(Nowhere, Nowhere, s.Position.Z);
        if (s.Feed <= 0)
            s.Feed = 1; // the contour's own feed is not used
    }

    /// <summary>A contour subprogram has come back: its moves become a subcontour.</summary>
    private void ReadSubcontour(State s)
    {
        var cycle = s.ContourCycle!;
        if (cycle.IsProgram)
        {
            RemoveMoves(cycle.FirstMove, s);
            if (cycle.Rule is null && !cycle.Failed)
            {
                s.Error(cycle.Line, "The program that SEL CONTOUR names declares no contour (DECLARE CONTOUR); nothing is machined.");
                cycle.Failed = true;
            }
            else if (!cycle.HasFormula && cycle.Rules.Count > 1)
            {
                s.Warning(cycle.Line, "The program that SEL CONTOUR names has no contour formula (QC10 = QC1 | QC2 …): only the subcontour declared last is machined.");
            }
            return;
        }
        int label = cycle.Labels[cycle.Next - 1];
        if (ReadContour(ContourName(cycle, label), s) is not var (curves, side))
            return;
        cycle.Contours.Add((label, curves, side));
    }

    private static string ContourName(ContourCycle cycle, int label) =>
        cycle.Parts is { } parts ? $"{(parts[cycle.Next - 1].IsPocket ? 'P' : 'I')}{cycle.Next}" : $"LBL {label}";

    /// <summary>The moves of a contour subprogram as lines and arcs, closed (but not for the cycles with an open contour); null when they are none.</summary>
    private (List<PlaneCurve> Curves, CutterCompensation Side)? ReadContour(string name, State s)
    {
        var cycle = s.ContourCycle!;
        void Refuse(LocalText why)
        {
            s.Error(cycle.Line, $"Contour {name}: {why}; nothing is machined.");
            cycle.Failed = true;
        }

        cycle.HasApproach = s.Corners.TryGetValue(cycle.FirstMove, out var corner)
            && corner.Kind is CornerKind.Approach or CornerKind.ApproachTangent or CornerKind.ApproachNormal or CornerKind.ApproachArc;
        if (s.Moves.Count > cycle.FirstMove)
            CutCorners(s, cycle.FirstMove); // RND and CHF in the contour
        var read = s.Moves.Skip(cycle.FirstMove)
            .Select((m, i) =>
            {
                var by = s.MoveShifts[cycle.FirstMove + i] - cycle.Shift;
                return by == Vec3.Zero ? m : m with { Start = m.Start + by, End = m.End + by, Center = m.Center + by };
            }).ToList();
        RemoveMoves(cycle.FirstMove, s);
        if (read.Any(m => m.Plane != Plane.XY))
        {
            Refuse("arcs at right angles to XY have no place in it");
            return null;
        }
        if (read.Count > 0 && read.Skip(1).Any(m => Math.Abs(m.End.Z - m.Start.Z) > 1e-9))
            s.Warning(cycle.Line, $"Contour {name}: coordinates of the spindle axis are not allowed in a contour subprogram; they are left out.");
        read.RemoveAll(m => !m.IsArc && PlanarDistance(m.Start, m.End) < 1e-9);
        if (read.Count < 2)
        {
            Refuse("the subprogram has no contour");
            return null;
        }
        if (Math.Abs(read[0].End.X) > Nowhere / 10 || Math.Abs(read[0].End.Y) > Nowhere / 10 || read[0].IsArc)
        {
            Refuse("its first block must be a straight line with both coordinates, X and Y");
            return null;
        }
        read.RemoveAt(0); // the way to the first contour point

        static Point2 At(Vec3 v) => new(v.X, v.Y);
        bool open = cycle.Cycle is 125 or 275;
        var curves = new List<PlaneCurve>();
        var first = At(read[0].Start);
        for (int i = 0; i < read.Count; i++)
        {
            var m = read[i];
            Point2 from = i == 0 ? first : curves[^1].End, to = At(m.End);
            if (!open && i == read.Count - 1 && Point2.Distance(to, first) < 0.01)
                to = first;
            var curve = m.IsArc ? PlaneCurve.Arc(from, to, At(m.Center), m.Kind == MoveKind.ArcCounterClockwise) : PlaneCurve.Line(from, to);
            if (curve.Length > 1e-7)
                curves.Add(curve);
        }
        if (curves.Count == 0)
        {
            Refuse("the subprogram has no contour");
            return null;
        }
        if (!open && Point2.Distance(curves[^1].End, first) > 1e-7)
        {
            s.Warning(cycle.Line, $"Contour {name} is not closed: it ends {Point2.Distance(curves[^1].End, first).ToString("0.###", CultureInfo.InvariantCulture)} mm from its first point; a straight line closes it here.");
            curves.Add(PlaneCurve.Line(curves[^1].End, first));
        }
        cycle.Elements += curves.Count;
        if (cycle.Elements > MaxContourElements)
        {
            Refuse($"more than {MaxContourElements} contour elements in all subcontours");
            return null;
        }
        return (curves, read[0].Compensation);
    }

    /// <summary>
    /// The path of an SL cycle, in the coordinates of the drawing (the contour's are transformed already); heights are
    /// given in program coordinates.
    /// </summary>
    private sealed class ContourPath(State s, int line)
    {
        private Point2 _at = new(s.Transform.Apply(s.Position).X, s.Transform.Apply(s.Position).Y);

        public Point2 At => _at;
        public double Height { get; private set; } = s.Position.Z;

        private Vec3 Shown(Point2 p, double z) => new(p.X, p.Y, s.Transform.Apply(s.Position with { Z = z }).Z);

        private void Add(MoveKind kind, Point2 to, double z, Point2? centre, double feed)
        {
            Vec3 start = Shown(_at, Height), end = Shown(to, z);
            if (centre is null && start.ApproximatelyEquals(end))
                return;
            s.AddShown(kind, start, end, centre is { } c ? Shown(c, z) : Vec3.Zero, feed, line);
            (_at, Height) = (to, z);
        }

        public void Rapid(Point2 to) => Add(MoveKind.Rapid, to, Height, null, 0);

        public void RapidTo(double z) => Add(MoveKind.Rapid, _at, z, null, 0);

        public void Line(Point2 to, double feed) => Add(MoveKind.Linear, to, Height, null, feed);

        public void LineTo(double z, double feed) => Add(MoveKind.Linear, _at, z, null, feed);

        public void Follow(PlaneCurve curve, double feed, double? z = null)
        {
            // An arc that ends where it starts is a full circle, so a crumb of one (round a corner of a hair) is a line.
            bool isCrumb = Math.Abs(curve.Sweep) < 1 && Point2.Distance(curve.Start, curve.End) < 1e-3;
            if (curve.IsArc && !isCrumb)
                Add(curve.Sweep > 0 ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise, curve.End, z ?? Height, curve.Centre, feed);
            else
                Add(MoveKind.Linear, curve.End, z ?? Height, null, feed);
        }

        /// <summary>The program goes on from here.</summary>
        public void Finish() => s.Position = s.ToProgram(Shown(_at, Height));
    }

    /// <summary>All subcontours are read: the cycle's own moves.</summary>
    private void MillContour(State s)
    {
        var cycle = s.ContourCycle!;
        s.ContourCycle = null;
        cycle.Restore();
        if (cycle.Failed)
            return;
        if (cycle.Cycle == 275)
        {
            TrochoidalSlot(cycle, s);
            return;
        }
        int line = cycle.Line, code = cycle.Cycle;
        void Refuse(LocalText why) => s.Error(line, $"G{code}: {why}; nothing is machined.");

        double depth = CycleLength(s, 1), surface = CycleLength(s, 5);
        if (Math.Abs(depth) < 1e-12)
        {
            s.WarnOnce($"hh-zero-{line}", line, $"G{code}: Q1 (milling depth) is 0: the control does not run the cycle.");
            return;
        }
        if (depth > 0)
        {
            Refuse("Q1 (milling depth) is positive: the control works upwards from below the surface");
            return;
        }
        double scale = CornerScale(s); // cycle 11 makes the contour bigger, not the tool
        double toolRadius = s.ApproachRadius(line);
        if (toolRadius <= 0)
        {
            Refuse("needs the tool radius");
            return;
        }
        double plungeFeed = CycleLength(s, 11), feed = CycleLength(s, 12);
        if (feed <= 0)
            feed = s.MinuteFeed(line);
        if (plungeFeed <= 0)
            plungeFeed = feed;
        if (feed <= 0)
            RequireFeed(line, s);
        double clear = Math.Max(CycleLength(s, 7), surface); // Q7: over everything
        double infeed = Math.Abs(CycleLength(s, 10));
        if (code != 123 && infeed < 1e-9)
        {
            Refuse("Q10 (plunging depth) must not be 0");
            return;
        }
        var data = new ContourData
        {
            Surface = surface,
            Bottom = surface + depth,
            Side = CycleLength(s, 3) * scale,
            Floor = Math.Max(0, CycleLength(s, 4)),
            // Cycle 25 has no set-up clearance of its own.
            Above = Math.Min(clear, surface + (code == 125 ? 2 : Math.Max(0, CycleLength(s, 6)))),
            Clear = clear,
            Overlap = CycleValue(s, 2, 1) is > 0 and < 2 and var q ? q : 1,
            Rounding = Math.Max(0, CycleLength(s, 8)) * scale,
            Infeed = infeed,
            Feed = feed,
            PlungeFeed = plungeFeed,
            Tool = toolRadius,
            Climb = CycleValue(s, 9, 1) >= 0,
        };
        if (code != 125 && data.Levels(data.Surface, data.Bottom).Take(MaxCycleMoves + 1).Count() > MaxCycleMoves)
        {
            Refuse("Q10 (plunging depth) gives too many passes");
            return;
        }

        if (code == 125)
        {
            OpenContour(cycle, data, line, s);
            return;
        }

        // Normally one area down to the bottom; where subcontours have depths of their own, one for each layer.
        var layers = LayersOf(cycle, data, code, s);
        if (layers is null)
            return;
        var path = new ContourPath(s, line);
        path.RapidTo(Math.Max(path.Height, data.Clear));
        foreach (var layer in layers)
        {
            double top = layer.Top < data.Surface ? layer.Top + data.Floor : layer.Top;
            switch (code)
            {
                case 121:
                    PilotDrill(layer.Area, data, layer, path, line, s);
                    break;
                case 122:
                    if (CycleValue(s, 18, 0) != 0)
                        s.InfoOnce("hh-q18", line, "Q18 (coarse roughing tool): on the control the finer tool clears only what the coarse one left; here it goes over the whole contour. The finished shape is the same, the time is longer.");
                    RoughOut(layer.Area, data, top, layer.Bottom + data.Floor, CycleValue(s, 19, 0) > 0, path, line, s);
                    break;
                case 123:
                    RoughOut(layer.Area, data with { Infeed = double.PositiveInfinity }, Math.Min(data.Surface, layer.Bottom + data.Floor), layer.Bottom, false, path, line, s);
                    break;
                default:
                    FinishSides(layer.Area, data with { Side = CycleLength(s, 14) * scale }, layer, path, line, s);
                    break;
            }
        }
        path.RapidTo(data.Clear);
        path.Finish();
    }

    /// <summary>What is cleared between two depths.</summary>
    private sealed record ContourLayer(ContourArea Area, double Top, double Bottom);

    /// <summary>The areas of the contour from the surface down; null when there is nothing to machine.</summary>
    private List<ContourLayer>? LayersOf(ContourCycle cycle, ContourData data, int code, State s)
    {
        int line = cycle.Line;
        void Refuse(LocalText why) => s.Error(line, $"G{code}: {why}; nothing is machined.");
        var rule = cycle.Rule;
        if (cycle.Parts is { } parts)
        {
            // CONTOUR DEF: each pocket is added, each island taken out, in their order.
            for (int i = 0; i < parts.Count; i++)
            {
                var part = new ContourRule(cycle.Contours[i].Curves, ContourDepth(parts[i].Depth, s));
                if (rule is null && !parts[i].IsPocket)
                {
                    Refuse("CONTOUR DEF must begin with a pocket (P1), the deepest one");
                    return null;
                }
                rule = rule is null ? part : new ContourRule(rule, parts[i].IsPocket ? ContourOperator.Union : ContourOperator.Without, part);
            }
        }
        if (rule is null)
        {
            var contours = cycle.Contours.Select(c =>
            {
                bool clockwise = ContourArea.SignedArea(c.Curves) < 0;
                if (c.Side == CutterCompensation.Off)
                    s.Warning(line, $"Contour LBL {c.Label} has no radius compensation: RL / RR (G41 / G42) tells whether it is a pocket or an island; it is taken as a pocket.");
                return new ContourArea.Contour(c.Curves, c.Side == CutterCompensation.Off || clockwise == (c.Side == CutterCompensation.Right));
            }).ToList();
            if (code != 124 && !contours.Any(c => c.IsPocket))
            {
                Refuse("the contour has islands only, no pocket round them");
                return null;
            }
            return [new(new ContourArea(contours, _options.CancellationToken), data.Surface, data.Bottom)];
        }

        double whole = data.Surface - data.Bottom, above = 0;
        var curves = rule.Contours().ToList();
        var layers = new List<ContourLayer>();
        foreach (double depth in rule.Depths(whole).Where(d => d > 1e-9).Distinct().Order())
        {
            double middle = (above + depth) / 2;
            var area = new ContourArea(curves, p => rule.IsInside(p, middle, whole), _options.CancellationToken);
            if (area.Walls.Count > 0)
                layers.Add(new(area, data.Surface - above, data.Surface - depth));
            above = depth;
        }
        if (layers.Count == 0)
        {
            Refuse("the contour formula leaves no area");
            return null;
        }
        if (layers.Sum(l => (long)data.Levels(l.Top, l.Bottom).Take(MaxCycleMoves + 1).Count()) > MaxCycleMoves)
        {
            Refuse("Q10 (plunging depth) gives too many passes");
            return null;
        }
        if (layers.Count > 1)
            s.InfoOnce("hh-layers", line, "Subcontours with depths of their own: the contour is machined in layers, each to its floor. The order of the paths is an assumption; the finished shape is the same.");
        return layers;
    }

    /// <summary>The data of cycle 20 and the cycle called, mm.</summary>
    private sealed record ContourData
    {
        public required double Surface { get; init; }
        public required double Bottom { get; init; }

        /// <summary>Allowance left on the walls.</summary>
        public required double Side { get; init; }
        public required double Floor { get; init; }

        /// <summary>The set-up clearance above the surface, from where the tool goes on at feed.</summary>
        public required double Above { get; init; }

        /// <summary>The clearance height.</summary>
        public required double Clear { get; init; }

        /// <summary>Q2: tool radii between two paths.</summary>
        public required double Overlap { get; init; }

        /// <summary>Q8: radius of the tool centre's path in inside corners.</summary>
        public required double Rounding { get; init; }
        public required double Infeed { get; init; }
        public required double Feed { get; init; }
        public required double PlungeFeed { get; init; }
        public required double Tool { get; init; }
        public required bool Climb { get; init; }

        /// <summary>The depths of the passes.</summary>
        public IEnumerable<double> Levels(double from, double bottom)
        {
            for (double z = from; z > bottom + 1e-9;)
            {
                z = Math.Max(bottom, z - Infeed);
                yield return z;
            }
        }
    }

    /// <summary>One pass of clearing: closed paths from the inside out; before one marked Lift the tool goes up and over.</summary>
    private static List<(List<PlaneCurve> Path, bool Lift)>? ClearingPlan(ContourArea area, ContourData data, double tool, double levels, Point2 from)
    {
        double distance = tool + data.Side, step = data.Overlap * tool;
        var outer = area.Paths(distance);
        var rings = new List<List<List<PlaneCurve>>> { outer.Select(p => ContourArea.Rounded(p, data.Rounding)).ToList() };
        long moves = outer.Sum(p => p.Count);
        // No part of the area is wider than the whole of it.
        double width = outer.Select(p => Math.Min(p.Max(e => e.MaxX) - p.Min(e => e.MinX), p.Max(e => e.MaxY) - p.Min(e => e.MinY))).DefaultIfEmpty(0).Max();
        if (width / 2 / step > MaxContourRings)
            return null;
        for (int k = 1; ; k++)
        {
            var ring = area.Paths(distance + k * step);
            if (data.Overlap > 1 && rings[^1].Count > 0)
            {
                // Paths wider apart than the tool's radius leave a rest in the middle: once more, half way.
                var between = area.Paths(distance + (k - 0.5) * step);
                var last = between.Where(p => !ring.Any(r => IsWithin(r, p, between))).ToList();
                if (last.Count > 0)
                    ring = [.. ring, .. last];
            }
            if (ring.Count == 0)
                break;
            rings.Add(ring);
            moves += ring.Sum(p => p.Count);
            if (moves * levels > MaxCycleMoves)
                return null;
        }

        // Each separate pocket on its own: every path belongs to the smallest one round it.
        var pockets = outer.Where(p => ContourArea.SignedArea(p) >= 0).OrderBy(ContourArea.SignedArea).ToList();
        List<PlaneCurve>? PocketOf(List<PlaneCurve> p) =>
            pockets.FirstOrDefault(o => ReferenceEquals(o, p) || ContourArea.IsIn(o, p[0].At(0.5)));
        var parts = pockets.ToDictionary(p => p, _ => rings.Select(_ => new List<List<PlaneCurve>>()).ToList());
        for (int k = 0; k < rings.Count; k++)
        {
            for (int i = 0; i < rings[k].Count; i++)
            {
                if (PocketOf(k == 0 ? outer[i] : rings[k][i]) is { } pocket)
                    parts[pocket][k].Add(rings[k][i]);
            }
        }

        var plan = new List<(List<PlaneCurve>, bool)>();
        var at = from;
        while (pockets.Count > 0)
        {
            var pocket = pockets.MinBy(p => p.Min(e => e.Distance(at)))!;
            pockets.Remove(pocket);
            bool lift = true;
            for (int k = rings.Count - 1; k >= 0; k--)
            {
                var here = parts[pocket][k];
                while (here.Count > 0)
                {
                    // The nearest that can be reached without lifting, otherwise the nearest.
                    var next = here.Select(p => (Path: p, Start: StartNear(p, at))).OrderBy(c => Point2.Distance(c.Start[0].Start, at)).ToList();
                    int pick = lift ? -1 : next.FindIndex(c => area.IsClear(at, c.Start[0].Start, distance));
                    var (chosen, turned) = next[Math.Max(pick, 0)];
                    here.Remove(chosen);
                    plan.Add((data.Climb ? turned : Backwards(turned), pick < 0));
                    at = turned[0].Start;
                    lift = false;
                }
            }
        }
        return plan;
    }

    /// <summary>True when a closed path lies in the same part of the area as another, wider one.</summary>
    private static bool IsWithin(List<PlaneCurve> inner, List<PlaneCurve> outer, List<List<PlaneCurve>> all)
    {
        var p = inner[0].At(0.5);
        // The part of the area that holds the point: inside its outer path, outside its islands.
        var around = all.Where(o => ContourArea.SignedArea(o) > 0 && ContourArea.IsIn(o, p)).MinBy(ContourArea.SignedArea);
        return around is not null && (ReferenceEquals(around, outer)
            || (ContourArea.SignedArea(outer) <= 0 && ContourArea.IsIn(around, outer[0].At(0.5))));
    }

    /// <summary>A closed path begun at its point nearest to another point.</summary>
    private static List<PlaneCurve> StartNear(List<PlaneCurve> path, Point2 p)
    {
        int nearest = 0;
        for (int i = 1; i < path.Count; i++)
        {
            if (path[i].Distance(p) < path[nearest].Distance(p) - 1e-9)
                nearest = i;
        }
        return StartAt(path, nearest, path[nearest].Nearest(p));
    }

    private static List<PlaneCurve> StartAt(List<PlaneCurve> path, int index, double t)
    {
        var curve = path[index];
        if (t * curve.Length < 1e-4)
            return [.. path.Skip(index), .. path.Take(index)];
        if ((1 - t) * curve.Length < 1e-4)
            return [.. path.Skip(index + 1), .. path.Take(index + 1)];
        return [curve.Part(t, 1), .. path.Skip(index + 1), .. path.Take(index), curve.Part(0, t)];
    }

    private static List<PlaneCurve> Backwards(List<PlaneCurve> path) => path.AsEnumerable().Reverse().Select(e => e.Reversed()).ToList();

    /// <summary>Cycles 22 and 23: at each depth the paths from the inside out.</summary>
    private static void RoughOut(ContourArea area, ContourData data, double from, double bottom, bool ramp, ContourPath path, int line, State s)
    {
        var levels = double.IsInfinity(data.Infeed) ? [bottom] : data.Levels(from, bottom).ToList();
        if (ClearingPlan(area, data, data.Tool, levels.Count, path.At) is not { } plan)
        {
            s.Error(line, "The SL cycle has too many passes: Q2 (path overlap) or Q10 (plunging depth) is very small for this contour; nothing is machined.");
            return;
        }
        if (plan.Count == 0)
        {
            s.Error(line, $"The tool (radius {data.Tool:0.###} mm{(data.Side > 0 ? (LocalText)" with the allowance Q3" : "")}) does not fit in the contour; nothing is machined.");
            return;
        }
        s.InfoOnce("hh-sl", line, "SL cycles (G121–G124): the contour is cleared with paths beside its walls, from the inside out. The order of the paths is an assumption; the finished shape is the same.");
        if (data.Overlap > 1)
            s.InfoOnce("hh-sl-overlap", line, $"Q2 = {data.Overlap:0.###}: with an overlap factor over 1 some material may be left in acute inside corners, on the control too (Cycle Programming 3/2014, p. 190). Its paths may lie elsewhere than here.");
        if (ramp)
            s.InfoOnce("hh-sl-plunge", line, "Q19: the tool goes down along its first path. The angle (ANGLE in the control's tool table) is not in the program; 3° is drawn.");
        double above = from;
        foreach (double z in levels)
        {
            foreach (var (ring, lift) in plan)
            {
                if (lift)
                {
                    path.RapidTo(data.Above);
                    path.Rapid(ring[0].Start);
                    path.RapidTo(Math.Min(data.Above, above + (data.Above - data.Surface)));
                    if (ramp)
                        RampDown(ring, above, z, data, path);
                    else
                        path.LineTo(z, data.PlungeFeed);
                }
                else
                {
                    path.Line(ring[0].Start, data.Feed);
                }
                foreach (var curve in ring)
                    path.Follow(curve, data.Feed);
            }
            above = z;
        }
    }

    /// <summary>Down along a closed path, round and round, and back to its start at the new depth.</summary>
    private static void RampDown(List<PlaneCurve> ring, double from, double to, ContourData data, ContourPath path)
    {
        path.LineTo(from, data.PlungeFeed);
        double length = ring.Sum(e => e.Length), turns = Math.Ceiling((from - to) / Math.Tan(AssumedPlungeAngle) / length - 1e-9);
        if (turns > 200)
        {
            path.LineTo(to, data.PlungeFeed); // no room to go down along it
            return;
        }
        double gone = 0, all = length * Math.Max(1, turns);
        for (int i = 0; i < Math.Max(1, turns); i++)
        {
            foreach (var curve in ring)
            {
                gone += curve.Length;
                path.Follow(curve, data.PlungeFeed, from + (to - from) * Math.Min(1, gone / all));
            }
        }
        path.LineTo(to, data.PlungeFeed);
    }

    /// <summary>Cycle 21: holes where the rough-out tool Q13 will go down.</summary>
    private void PilotDrill(ContourArea area, ContourData data, ContourLayer layer, ContourPath path, int line, State s)
    {
        int number = (int)Math.Round(CycleValue(s, 13, 0));
        double radius = s.ToolDiameter(number) / 2 ?? 0;
        if (radius <= 0)
        {
            radius = data.Tool;
            s.Warning(line, $"G121: the radius of the rough-out tool Q13={number} is not known (set it with the tool's pencil or a comment); the drill's own is taken to find the points.");
        }
        double top = layer.Top < data.Surface ? layer.Top + data.Floor : layer.Top, bottom = layer.Bottom + data.Floor;
        if (ClearingPlan(area, data, radius, 1, path.At) is not { Count: > 0 } plan)
        {
            s.Error(line, "G121: the rough-out tool does not fit in the contour; nothing is drilled.");
            return;
        }
        // Up to 0.6 mm above the last depth at rapid; in holes deeper than 30 mm a fiftieth of the depth, 7 mm at most.
        double total = data.Surface - bottom, stop = total <= 30 ? 0.6 : Math.Min(total / 50, 7);
        foreach (var (ring, lift) in plan)
        {
            if (!lift)
                continue;
            path.RapidTo(data.Above);
            path.Rapid(ring[0].Start);
            double last = top;
            foreach (double z in data.Levels(top, bottom))
            {
                if (last < top)
                {
                    path.RapidTo(data.Above);
                    path.RapidTo(Math.Min(data.Above, last + stop));
                }
                path.LineTo(z, data.PlungeFeed);
                last = z;
            }
            path.RapidTo(data.Above);
        }
    }

    /// <summary>Cycle 24: each wall on its own, onto it and off it on an arc.</summary>
    private static void FinishSides(ContourArea area, ContourData data, ContourLayer layer, ContourPath path, int line, State s)
    {
        double distance = data.Tool + data.Side;
        var walls = area.Paths(distance).Select(p => ContourArea.Rounded(p, data.Rounding)).ToList();
        if (walls.Count == 0)
        {
            s.Error(line, $"G124: the tool (radius {data.Tool:0.###} mm) does not fit in the contour; nothing is machined.");
            return;
        }
        int levels = data.Levels(layer.Top, layer.Bottom).Count();
        if (walls.Sum(p => (long)p.Count + 4) * levels > MaxCycleMoves)
        {
            s.Error(line, "G124: Q10 (plunging depth) gives too many passes; nothing is machined.");
            return;
        }
        while (walls.Count > 0)
        {
            var at = path.At;
            var wall = walls.MinBy(p => p.Min(e => e.Distance(at)))!;
            walls.Remove(wall);
            var (ring, radius) = Approach(area, wall, distance, data.Tool);
            var first = ring[0];
            var side = first.Direction(0).Left(); // away from the wall
            if (!data.Climb)
                ring = Backwards(ring);
            var along = ring[0].Direction(0);
            var centre = first.Start + side * radius;
            Point2 onto = centre - along * radius, off = centre + along * radius;
            path.RapidTo(data.Above);
            path.Rapid(radius > 0 ? onto : first.Start);
            double above = layer.Top;
            foreach (double z in data.Levels(layer.Top, layer.Bottom))
            {
                if (above < layer.Top)
                    path.Line(radius > 0 ? onto : first.Start, data.Feed);
                path.LineTo(z, data.PlungeFeed);
                if (radius > 0)
                    path.Follow(PlaneCurve.Arc(onto, first.Start, centre, data.Climb), data.Feed);
                foreach (var curve in ring)
                    path.Follow(curve, data.Feed);
                if (radius > 0)
                    path.Follow(PlaneCurve.Arc(first.Start, off, centre, data.Climb), data.Feed);
                above = z;
            }
            path.RapidTo(data.Above);
        }
    }

    /// <summary>The wall's path begun where there is most room for an arc onto it, in the middle of a long element, and the arc's radius.</summary>
    private static (List<PlaneCurve> Path, double Radius) Approach(ContourArea area, List<PlaneCurve> wall, double distance, double tool)
    {
        var elements = Enumerable.Range(0, wall.Count).OrderBy(i => wall[i].IsArc ? 1 : 0).ThenByDescending(i => wall[i].Length).Take(24).ToList();
        for (double radius = tool; radius > tool / 20; radius /= 2)
        {
            foreach (int i in elements)
            {
                var p = wall[i].At(0.5);
                Point2 along = wall[i].Direction(0.5), centre = p + along.Left() * radius;
                bool room = true;
                for (int k = 0; k <= 12 && room; k++)
                {
                    double a = Math.PI * k / 12;
                    var on = centre + along * (-radius * Math.Cos(a)) - along.Left() * (radius * Math.Sin(a));
                    room = area.Clearance(on, distance) >= distance - 1e-4;
                }
                // The chord back to the start of the arc for the next depth.
                if (room && area.IsClear(centre - along * radius, centre + along * radius, distance))
                    return (StartAt(wall, i, 0.5), radius);
            }
        }
        return (StartAt(wall, elements[0], 0.5), 0);
    }

    /// <summary>Cycle 25: along an open contour, beside it on the side RL / RR tells.</summary>
    private void OpenContour(ContourCycle cycle, ContourData data, int line, State s)
    {
        var (label, curves, side) = cycle.Contours[0];
        // Cycle 270 (10/2017, 7.11): its own side, and how the tool comes to the contour and leaves it.
        int approach = s.HhTrainData ? (int)Math.Round(CycleValue(s, 390, 0)) : 0;
        if (s.HhTrainData)
        {
            side = (int)Math.Round(CycleValue(s, 391, 0)) switch { 1 => CutterCompensation.Left, 2 => CutterCompensation.Right, _ => CutterCompensation.Off };
            if (side != CutterCompensation.Off && s.Transform.PlaneDeterminant(Plane.XY) < 0)
                side = side == CutterCompensation.Left ? CutterCompensation.Right : CutterCompensation.Left;
        }
        if (s.HhCycleGiven.Contains(18) && Math.Abs(CycleValue(s, 18, 0)) > 0.5)
            s.Warning(line, "G125: only what the coarse roughing tool Q18 left would be milled; the whole contour is drawn.");
        if (side == CutterCompensation.Off)
            s.Info(line, $"G125: contour LBL {label} has no radius compensation; the tool centre runs on it.");
        // The path is worked out left of the contour.
        bool right = side == CutterCompensation.Right;
        var contour = right ? Backwards(curves) : curves;
        double distance = side == CutterCompensation.Off ? 0 : Math.Max(0, data.Tool + data.Side);
        var pieces = ContourArea.PathsBeside(contour, distance, _options.CancellationToken);
        // Climb milling keeps the wall on the right, which is the direction worked out.
        double way = CycleValue(s, 15, 1);
        if (pieces.Count == 0)
        {
            s.Error(line, $"G125: the tool (radius {data.Tool:0.###} mm) does not fit beside the contour; nothing is machined.");
            return;
        }
        if (pieces.Count > 1)
            s.Warning(line, "G125: the contour is narrower than the tool somewhere; the parts it cannot reach are left out.");
        int levels = data.Levels(data.Surface, data.Bottom).Take(MaxCycleMoves).Count();
        if (pieces.Sum(p => (long)p.Count + 4) * levels > MaxCycleMoves)
        {
            s.Error(line, "G125: Q10 (plunging depth) gives too many passes; nothing is machined.");
            return;
        }
        s.InfoOnce("hh-sl25", line, approach is >= 1 and <= 3
            ? "G125 (contour train): the tool comes to the contour and leaves it as G270 says (Q390 – Q394). Q15 gives climb (+1) or up-cut milling (−1), whatever way the contour is written."
            : way == 0
            ? "G125 (contour train): the tool goes straight down at the beginning of the contour and up at its end, to and fro from depth to depth (Q15=0)."
            : side == CutterCompensation.Off ? "G125 (contour train): the tool goes straight down at the beginning of the contour and up at its end."
            : "G125 (contour train): the tool goes straight down at the beginning of the contour and up at its end. Q15 gives climb (+1) or up-cut milling (−1), whatever way the contour is written.");
        var path = new ContourPath(s, line);
        path.RapidTo(Math.Max(path.Height, data.Clear));
        foreach (var piece in pieces)
        {
            bool forward = way >= 0;
            double above = data.Surface;
            bool down = false;
            var depths = data.Levels(data.Surface, data.Bottom).ToList();
            for (int i = 0; i < depths.Count; i++)
            {
                double z = depths[i];
                var pass = new List<PlaneCurve>(forward ? piece : Backwards(piece));
                double scale = Math.Abs(CornerScale(s));
                double extended = s.HhCycleGiven.Contains(448) ? Math.Max(0, CycleLength(s, 448)) * scale : 0;
                if (extended > 0)
                {
                    pass.Insert(0, PlaneCurve.Line(pass[0].Start - pass[0].Direction(0) * extended, pass[0].Start));
                    pass.Add(PlaneCurve.Line(pass[^1].End, pass[^1].End + pass[^1].Direction(1) * extended));
                }
                // To and fro, the tool goes down where it is at the ends of the contour, without leaving it.
                bool comes = way != 0 || i == 0, leaves = way != 0 || i == depths.Count - 1;
                var (arrival, departure) = Leads(approach, pass, forward ? 1 : -1, scale, s);
                if (comes && arrival is not null)
                    pass.Insert(0, arrival);
                if (leaves && departure is not null)
                    pass.Add(departure);
                if (!down || Point2.Distance(path.At, pass[0].Start) > 1e-6)
                {
                    path.RapidTo(data.Clear);
                    path.Rapid(pass[0].Start);
                    path.RapidTo(Math.Min(data.Clear, above + (data.Above - data.Surface)));
                    down = true;
                }
                path.LineTo(z, data.PlungeFeed);
                foreach (var curve in pass)
                    path.Follow(curve, data.Feed);
                if (way == 0)
                    forward = !forward;
                above = z;
            }
            path.RapidTo(data.Clear);
        }
        path.Finish();
    }

    /// <summary>
    /// Q390 of cycle 270: 1 on an arc of radius Q392 through the angle Q393, 2 straight on and 3 at right angles, both by Q394; from and to
    /// the side the tool is on (<paramref name="free"/> +1 left of the way, −1 right).
    /// </summary>
    private static (PlaneCurve? Arrival, PlaneCurve? Departure) Leads(int approach, List<PlaneCurve> pass, int free, double scale, State s)
    {
        Point2 first = pass[0].Start, last = pass[^1].End, into = pass[0].Direction(0), outOf = pass[^1].Direction(1);
        double length = Math.Abs(CycleLength(s, 394)) * scale, radius = Math.Abs(CycleLength(s, 392)) * scale, angle = Math.Abs(CycleValue(s, 393, 0)) * Math.PI / 180;
        PlaneCurve? Turn(Point2 at, Point2 along, int direction)
        {
            if (radius < 1e-6 || angle < 1e-6)
                return null;
            var centre = at + along.Left() * (free * radius);
            double turn = Math.Min(angle, 2 * Math.PI - 1e-3) * free * direction, cos = Math.Cos(turn), sin = Math.Sin(turn);
            var arm = at - centre;
            var far = centre + new Point2(arm.X * cos - arm.Y * sin, arm.X * sin + arm.Y * cos);
            return direction < 0 ? PlaneCurve.Arc(far, at, centre, free > 0) : PlaneCurve.Arc(at, far, centre, free > 0);
        }
        return approach switch
        {
            1 => (Turn(first, into, -1), Turn(last, outOf, 1)),
            2 when length > 1e-6 => (PlaneCurve.Line(first - into * length, first), PlaneCurve.Line(last, last + outOf * length)),
            3 when length > 1e-6 => (PlaneCurve.Line(first + into.Left() * (free * length), first), PlaneCurve.Line(last, last + outOf.Left() * (free * length))),
            _ => (null, null),
        };
    }
}
