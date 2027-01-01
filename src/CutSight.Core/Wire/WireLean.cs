using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Wire;

/// <summary>What of the wire machine decides how far the wire can lean, mm and degrees; null where it is not known.</summary>
/// <param name="UpperGuide">From the table up to the upper guide.</param>
/// <param name="LowerGuide">From the table down to the lower guide.</param>
/// <param name="Travel">How far U and V go to each side of the upright wire.</param>
/// <param name="MaxAngle">The largest angle from upright that the guides and nozzles take.</param>
public sealed record WireMachine(double? UpperGuide = null, double? LowerGuide = null, double? Travel = null, double? MaxAngle = null)
{
    /// <summary>From guide to guide, when both heights are known.</summary>
    public double? Span => UpperGuide + LowerGuide;

    /// <summary>These values, with those of another where there are none.</summary>
    public WireMachine Or(WireMachine other) =>
        new(UpperGuide ?? other.UpperGuide, LowerGuide ?? other.LowerGuide, Travel ?? other.Travel, MaxAngle ?? other.MaxAngle);
}

/// <summary>A value at its largest, and the line where it is.</summary>
public readonly record struct WirePeak(double Value, int Line);

/// <summary>
/// How far the wire of a tapered program leans at most, and what U and V need for it: the upper guide against the lower one.
/// </summary>
/// <param name="Angle">From upright, degrees.</param>
/// <param name="U">Along X, to one side, mm.</param>
/// <param name="V">Along Y, to one side, mm.</param>
/// <param name="Span">The distance between the guides that U and V are worked out for, mm.</param>
/// <param name="Estimated">The heights of the guides are not known: <paramref name="Span"/> comes from the part.</param>
public sealed record WireLean(WirePeak Angle, WirePeak U, WirePeak V, double Span, bool Estimated)
{
    /// <summary>
    /// What the guides are further apart than the part is thick when they stand as close as they can: 0.8 in, as Sodick
    /// reckons the largest taper angle from the travel of U (Mark 25 programming manual, page 8-2).
    /// </summary>
    public const double ClosestGuides = 20.32;

    /// <summary>The largest lean of a program; null for one with an upright wire, or without the heights of its two faces.</summary>
    public static WireLean? Find(Toolpath toolpath)
    {
        if (Leaning(toolpath) is not { Count: > 0 } slopes || Heights(toolpath) is not var (bottom, top))
            return null;
        bool estimated = toolpath.WireMachine.Span is null;
        double span = toolpath.WireMachine.Span ?? top - bottom + ClosestGuides;
        WirePeak Largest(Func<Vec3, double> value)
        {
            var (line, slope) = slopes.MaxBy(s => value(s.Slope));
            return new WirePeak(value(slope), line);
        }
        return new WireLean(Largest(AngleOf), Largest(s => Math.Abs(s.X) * span), Largest(s => Math.Abs(s.Y) * span), span, estimated);
    }

    /// <summary>
    /// Where the wire passes the two guides when it goes through a point of the program plane and one of the other face;
    /// null when the heights are not known. In the coordinates of the path, whose program plane is at <paramref name="program"/>'s Z.
    /// </summary>
    public static (Vec3 Lower, Vec3 Upper)? Guides(Toolpath toolpath, Vec3 program, Vec3 other)
    {
        if (toolpath.Wire is not { TableToProgram: double tp, TableToNext: double tn }
            || toolpath.WireMachine is not { UpperGuide: double upper, LowerGuide: double lower })
            return null;
        double table = program.Z - tp;
        double lean = Math.Abs(tn - tp) < 1e-9 ? 0 : 1 / (tn - tp);
        Vec3 At(double height) => new(program.X + (other.X - program.X) * lean * (height - tp),
            program.Y + (other.Y - program.Y) * lean * (height - tp), table + height);
        return (At(-lower), At(upper));
    }

    /// <summary>What does not fit the machine as it is set: the angle, the travel of U / V, the upper guide in the part.</summary>
    internal static IEnumerable<Diagnostic> Check(Toolpath toolpath)
    {
        var machine = toolpath.WireMachine;
        string unit = toolpath.InchUnits ? "in" : "mm";
        double scale = toolpath.InchUnits ? 1 / 25.4 : 1;
        Diagnostic Warn(int line, LocalText text) => new(line, DiagnosticSeverity.Warning, text, DiagnosticKind.Check);

        if (machine.UpperGuide is double upper && Heights(toolpath) is var (_, top) && upper < top - 1e-6 && toolpath.Moves.Count > 0)
            yield return Warn(toolpath.Moves[0].Line, $"The upper guide is set {upper * scale:0.###} {unit} above the table, but the part goes up to {top * scale:0.###} {unit}.");

        if ((machine.MaxAngle ?? machine.Travel) is null || Find(toolpath) is not { } lean)
            yield break;
        if (machine.MaxAngle is double most && lean.Angle.Value > most + 1e-3)
        {
            var (first, count) = Over(AngleOf, most + 1e-3);
            yield return Warn(lean.Angle.Line, $"The wire leans {lean.Angle.Value:0.##}° here, more than the {most:0.##}° set for the machine (lines over it: {count}, from line {first + 1}).");
        }
        if (machine.Travel is double travel)
        {
            foreach (var (axis, peak, part) in new (string, WirePeak, Func<Vec3, double>)[] { ("U", lean.U, s => s.X), ("V", lean.V, s => s.Y) })
            {
                if (peak.Value <= travel + 1e-3)
                    continue;
                var (first, count) = Over(s => Math.Abs(part(s)) * lean.Span, travel + 1e-3);
                yield return Warn(peak.Line, lean.Estimated
                    ? $"{axis} needs about {peak.Value * scale:0.###} {unit} here, more than the {travel * scale:0.###} {unit} it travels to each side (lines over it: {count}, from line {first + 1}). Estimated for guides {lean.Span * scale:0.###} {unit} apart: set their heights in Machines."
                    : (LocalText)$"{axis} needs {peak.Value * scale:0.###} {unit} here, more than the {travel * scale:0.###} {unit} it travels to each side (lines over it: {count}, from line {first + 1}).");
            }
        }

        (int First, int Count) Over(Func<Vec3, double> value, double limit)
        {
            var lines = Leaning(toolpath).Where(s => value(s.Slope) > limit).Select(s => s.Line).ToHashSet();
            return (lines.Min(), lines.Count);
        }
    }

    private static double AngleOf(Vec3 slope) => Math.Atan(Math.Sqrt(slope.X * slope.X + slope.Y * slope.Y)) * 180 / Math.PI;

    /// <summary>The lower and the upper face of the part, above the table.</summary>
    private static (double Bottom, double Top)? Heights(Toolpath toolpath) =>
        toolpath.Wire is { Thickness: not null, TableToProgram: double tp, TableToNext: double tn }
            ? (toolpath.WirePlanes.Select(p => Math.Min(p.Program, p.Next)).Append(Math.Min(tp, tn)).Min(),
                toolpath.WirePlanes.Select(p => Math.Max(p.Program, p.Next)).Append(Math.Max(tp, tn)).Max())
            : null;

    /// <summary>How far the wire goes sideways for each millimetre of height (X, Y), at points along each move where it leans.</summary>
    private static List<(int Line, Vec3 Slope)> Leaning(Toolpath toolpath)
    {
        var found = new List<(int, Vec3)>();
        if (toolpath.Wire is not { Thickness: not null })
            return found;
        for (int i = 0; i < toolpath.Moves.Count; i++)
        {
            if (!toolpath.WireLeans(i))
                continue;
            var move = toolpath.Moves[i];
            if (toolpath.PlanesOf(move.ProgramIndex) is not var (tp, tn) || Math.Abs(tn - tp) < 1e-9)
                continue;
            // Between two straight lines it is largest at an end.
            int steps = move.IsArc || toolpath.OtherMoves(i).Skip(1).Any() || toolpath.OtherMoves(i).Any(m => m.IsArc) ? 16 : 1;
            for (int k = 0; k <= steps; k++)
                Add((double)k / steps, 0);
            for (int k = 1; k <= 16 && toolpath.Swings(i).Count > 0; k++)
                Add(1, k / 16.0);

            void Add(double fraction, double swing)
            {
                if (toolpath.OtherEnd(i, fraction, swing) is not { } other)
                    return;
                var here = ToolpathTimeline.PointAt(move, fraction);
                found.Add((move.Line, new Vec3((other.X - here.X) / (tn - tp), (other.Y - here.Y) / (tn - tp), 0)));
            }
        }
        return found;
    }
}
