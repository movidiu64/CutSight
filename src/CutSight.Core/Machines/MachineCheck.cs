using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machines;

/// <summary>How much of an axis a program takes.</summary>
/// <param name="Needs">From the lowest to the highest place, mm; in Z the most that one tool takes.</param>
/// <param name="Travel">What the machine has.</param>
/// <param name="LowLine">Line of the lowest place.</param>
/// <param name="HighLine">Line of the highest place.</param>
public sealed record AxisUse(char Axis, double Needs, AxisTravel Travel, int LowLine, int HighLine)
{
    /// <summary>The program fits nowhere on this axis.</summary>
    public bool TooLong => Needs > Travel.Length + MachineCheck.Tolerance;
}

/// <summary>A program against the machine chosen for it.</summary>
/// <param name="Axes">The axes whose travel is known and that the program moves.</param>
/// <param name="AtItsPlace">
/// X and Y were also compared with the limits in machine coordinates. Otherwise only the lengths were: a program that
/// fits by its size can still run into a limit, depending on where its zero is.
/// </param>
/// <param name="Tilted">The travels were not compared: the program tilts its working plane.</param>
/// <param name="Travel">What does not fit the travels.</param>
/// <param name="Speeds">What does not fit the spindle speed or the feed.</param>
public sealed record MachineFit(MachineProfile Machine, IReadOnlyList<AxisUse> Axes, bool AtItsPlace, bool Tilted,
    IReadOnlyList<Diagnostic> Travel, IReadOnlyList<Diagnostic> Speeds)
{
    public IEnumerable<Diagnostic> Messages => Travel.Concat(Speeds);
}

/// <summary>Whether a program fits the machine: its travels, the spindle speed and the feed.</summary>
public static class MachineCheck
{
    internal const double Tolerance = 1e-3;

    /// <summary>Null without a machine or without moves.</summary>
    public static MachineFit? Find(Toolpath toolpath)
    {
        if (toolpath.Machine is not { } machine || toolpath.Moves.Count == 0)
            return null;
        var travels = new List<Diagnostic>();
        var speeds = new List<Diagnostic>();
        var messages = travels;
        string unit = toolpath.InchUnits ? "in" : "mm";
        double scale = toolpath.InchUnits ? 1 / 25.4 : 1;
        void Warn(int line, LocalText text) => messages.Add(new Diagnostic(line, DiagnosticSeverity.Warning, text, DiagnosticKind.Check));

        var axes = new List<AxisUse>();
        bool atItsPlace = false;
        bool tilted = toolpath.Moves.Any(IsTilted);
        if (tilted)
        {
            // The head or the table is tilted: X, Y and Z of the part are not those of the machine.
            messages.Add(new Diagnostic(toolpath.Moves.First(IsTilted).Line, DiagnosticSeverity.Info,
                toolpath.Moves.First(IsTilted).Axes is not { } turned ? $"The travels of {machine.Name} are not checked: the program tilts its working plane."
                    : turned.Axes.Assumed ? $"The travels of {machine.Name} are not checked: where its rotary axes are is not given. Write it, such as (CUTSIGHT AXES A TABLE Y0 Z-50 C TABLE X0 Y0)."
                    : (LocalText)$"The travels of {machine.Name} are not checked: with the head tilted they depend on its length and that of the tools.", DiagnosticKind.NotSimulated));
        }
        else
        {
            foreach (var (axis, travel) in new[] { ('X', machine.X), ('Y', machine.Y), ('Z', machine.Z) })
            {
                if (travel is null)
                    continue;
                if (machine.Lathe && axis == 'Y' && !toolpath.Moves.Any(m => m.Driven is not null && Outermost(m) > 1e-3))
                    continue;
                var use = machine.Wire && axis == 'Z' ? Thickness(toolpath, travel) : Longest(toolpath, axis, travel);
                if (use is null)
                    continue;
                axes.Add(use);
                if (use.TooLong)
                {
                    Warn(use.HighLine, machine.Wire && axis == 'Z'
                        ? $"The part is {use.Needs * scale:0.###} {unit} high, but Z of {machine.Name} travels {travel.Length * scale:0.###} {unit}."
                        : machine.Lathe && axis == 'X' ? $"The slide of X needs {use.Needs * scale:0.###} {unit} (Ø{use.Needs * 2 * scale:0.###} from line {use.LowLine + 1} to line {use.HighLine + 1}), but {machine.Name} travels {travel.Length * scale:0.###} {unit}."
                        : (LocalText)$"{axis} needs {use.Needs * scale:0.###} {unit} (from line {use.LowLine + 1} to line {use.HighLine + 1}), but {machine.Name} travels {travel.Length * scale:0.###} {unit}.");
                }
            }
            if (toolpath.WorkZero is { } zero && !machine.Lathe)
            {
                foreach (var (axis, travel, at) in new[] { ('X', machine.X, zero.X), ('Y', machine.Y, zero.Y) })
                {
                    if (travel?.From is not double from || Extent(toolpath.Moves, axis) is not var (low, high))
                        continue;
                    atItsPlace = true;
                    if (low.Value + at < from - Tolerance)
                        Warn(low.Line, $"{axis} goes to {(low.Value + at) * scale:0.###} {unit} on the machine, past the limit of {machine.Name} at {from * scale:0.###} {unit}.");
                    if (high.Value + at > from + travel.Length + Tolerance)
                        Warn(high.Line, $"{axis} goes to {(high.Value + at) * scale:0.###} {unit} on the machine, past the limit of {machine.Name} at {(from + travel.Length) * scale:0.###} {unit}.");
                }
            }
        }

        if (machine is { Lathe: true, MaxDiameter: double largest } && Extent(toolpath.Moves.Where(m => !m.IsRapid && !m.NotCutting && m.Driven is null), 'X') is var (_, widest)
            && 2 * widest.Value > largest + Tolerance)
            Warn(widest.Line, $"The program turns at Ø{2 * widest.Value * scale:0.###} {unit}, but {machine.Name} turns up to Ø{largest * scale:0.###} {unit}.");

        if (axes.Count > 0 && machine.Lathe)
            messages.Add(new Diagnostic(toolpath.Moves[0].Line, DiagnosticSeverity.Info,
                $"Compared with {machine.Name} by size only: where the zero of the program and the tips of the tools are on the machine is not known.", DiagnosticKind.Assumption));
        else if (axes.Count > 0 && !atItsPlace)
            messages.Add(new Diagnostic(toolpath.Moves[0].Line, DiagnosticSeverity.Info,
                $"Compared with {machine.Name} by size only: where the zero of the program is on the machine is not known. For its limits too, write the travels as limits (-762..0) in Machines and G54 in Setup → Zero points.",
                DiagnosticKind.Assumption));
        messages = speeds;
        if (!machine.Wire)
        {
            if (machine.Spindle is double fastest && Over(m => m.Turning is { SurfaceSpeed: > 0 } || m.Driven is not null ? 0 : m.SpindleSpeed, fastest) is var (speed, speedAt, speedLines))
                Warn(speedAt, $"S{speed:0} is more than the {fastest:0} rpm of {machine.Name} (lines over it: {speedLines}).");
            if (machine.Feed is double most && Over(m => m.IsRapid ? 0 : m.Feed, most) is var (feed, feedAt, feedLines))
                Warn(feedAt, $"The feed of {feed * scale:0.###} {unit}/min is more than the {most * scale:0.###} {unit}/min of {machine.Name} (lines over it: {feedLines}).");
        }
        return new MachineFit(machine, axes, atItsPlace, tilted, travels, speeds);

        (double Most, int Line, int Lines)? Over(Func<Move, double> value, double limit)
        {
            var over = toolpath.ProgrammedMoves.Where(m => value(m) > limit * (1 + 1e-9)).ToList();
            return over.Count == 0 ? null : (value(over.MaxBy(value)!), over.MaxBy(value)!.Line, over.Select(m => m.Line).Distinct().Count());
        }
    }

    /// <summary>
    /// The longest stretch of an axis that the machine has to have. Where the work offsets are not known, the places of G54
    /// and G55 cannot be compared: each is measured by itself. In Z each tool is, because its length moves the head, and on a
    /// lathe in X too: each tip is at another place of the turret.
    /// </summary>
    private static AxisUse? Longest(Toolpath toolpath, char axis, AxisTravel travel)
    {
        AxisUse? longest = null;
        foreach (var group in toolpath.Moves.Where(m => !m.Carried).GroupBy(m => (axis == 'Z' || toolpath.IsTurning ? m.Tool : 0, m.Second is not null ? -1 : toolpath.WorkOffsetsKnown ? 0 : WorkOf(m))))
        {
            // The second side is at another spindle: where that is on the machine the program does not tell.
            if (Extent(group, axis, group.Key.Item2 < 0 ? toolpath.SecondHome : toolpath.HomeHeight) is var (low, high) && (longest is null || high.Value - low.Value > longest.Needs))
                longest = new AxisUse(axis, high.Value - low.Value, travel, low.Line, high.Line);
        }
        return longest;

        int WorkOf(Move move) =>
            move.ProgramIndex < toolpath.ProgrammedMoves.Count ? toolpath.ModeOf(toolpath.ProgrammedMoves[move.ProgramIndex])?.WorkCode ?? 0 : 0;
    }

    /// <summary>The head or the table is turned. A driven tool of a lathe that stands across the axis and a part on a rotary table are not that.</summary>
    private static bool IsTilted(Move move) => move.Axes is { } axes ? !axes.SlidesKnown : move.Frame is not null && move.Driven is null && move.Rotary is null;

    /// <summary>The places a tool goes through as the machine has them when the part turns: with C or A where it is by then.</summary>
    private static IEnumerable<Vec3> OnMachine(Move move)
    {
        int parts = move.IsArc ? 32 : 1;
        return Enumerable.Range(0, parts + 1).Select(i =>
        {
            var (at, part) = (ToolpathTimeline.PointAt(move, (double)i / parts), (double)i / parts);
            return move.Axes is { } axes ? axes.OnMachine(at, part).Point : move.Rotary is { } rotary ? rotary.OnMachine(at, part).Point : move.Driven!.OnMachine(at, part).Point;
        });
    }

    private static double Outermost(Move move) => OnMachine(move).Max(p => Math.Abs(p.Y));

    private static AxisUse? Thickness(Toolpath toolpath, AxisTravel travel) =>
        toolpath.Wire?.Thickness is double thickness ? new AxisUse('Z', thickness, travel, toolpath.Moves[0].Line, toolpath.Moves[0].Line) : null;

    /// <summary>The lowest and the highest place of an axis, in program coordinates. Home in Z is only drawn somewhere: it does not count.</summary>
    private static ((double Value, int Line) Low, (double Value, int Line) High)? Extent(IEnumerable<Move> moves, char axis, double? home = null)
    {
        (double Value, int Line) low = (double.PositiveInfinity, 0), high = (double.NegativeInfinity, 0);
        Move? before = null;
        foreach (var move in moves.Append(null))
        {
            // A rapid that turns the part is cut in pieces: the slides go straight to its end.
            if (before is { IsRapid: true } && (before.Driven is not null || before.Rotary is { Turns: true } || before.Axes is { Turns: true }) && move is { IsRapid: true } && move.ProgramIndex == before.ProgramIndex)
            {
                before = move;
                continue;
            }
            if (before is not null)
                Take(before);
            before = move;
        }
        return low.Value <= high.Value ? (low, high) : null;

        void Take(Move move)
        {
            if (move.Driven is not null || move.Rotary is not null || move.Axes is not null)
            {
                foreach (var at in OnMachine(move).Skip(move.IsRapid ? 1 : 0))
                    Add(at, move.Line);
            }
            else if (move.IsArc)
            {
                var bounds = ArcMath.Bounds(move);
                Add(bounds.Min, move.Line);
                Add(bounds.Max, move.Line);
            }
            else
            {
                if (!move.IsRapid) // where the first rapid comes from is not known
                    Add(move.Start, move.Line);
                Add(move.End, move.Line);
            }
        }

        void Add(Vec3 at, int line)
        {
            double value = axis switch { 'X' => at.X, 'Y' => at.Y, _ => at.Z };
            if (axis == 'Z' && home is double z && Math.Abs(value - z) < 1e-6)
                return;
            if (value < low.Value) low = (value, line);
            if (value > high.Value) high = (value, line);
        }
    }
}
