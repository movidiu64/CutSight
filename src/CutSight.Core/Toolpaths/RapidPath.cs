using CutSight.Core.GCode;
using CutSight.Core.Geometry;

namespace CutSight.Core.Toolpaths;

/// <summary>How a machine runs a rapid move of more than one axis.</summary>
public enum RapidShape
{
    /// <summary>Neither the control nor the machine tells: drawn as a straight line, checked both ways.</summary>
    NotKnown,

    /// <summary>The axes set off and arrive together: a straight line.</summary>
    Straight,

    /// <summary>Each axis runs at its own rapid speed until it is there: the path has corners.</summary>
    EachAxis,
}

/// <summary>
/// The path of a rapid whose axes run each at its own speed: all together at first, then without the ones that have
/// arrived. Worked out from the speeds alone; acceleration, which rounds its corners a little, is left out.
/// </summary>
public static class RapidPath
{
    /// <summary>A corner nearer than this to the straight line is none, mm.</summary>
    private const double Tolerance = 0.005;

    /// <summary>What the control does by its manual, where the machine does not say; see docs/controls.</summary>
    public static RapidShape Of(Dialect dialect) =>
        dialect.LinuxCnc || dialect.HeidenhainCycles || dialect.PhilipsCycles ? RapidShape.Straight : RapidShape.NotKnown;

    /// <summary>
    /// What a machine does with the programs of a control. The machine wins, but for one with another control: where the manual of the
    /// program's control has a straight line, a Haas that is chosen in Machines does not put corners in it.
    /// </summary>
    public static RapidShape Of(Dialect dialect, Machines.MachineProfile? machine)
    {
        var own = Of(dialect);
        bool isOther = own == RapidShape.Straight && machine?.Control is { } control && ControlCatalog.All.TryGetValue(control, out var its) && Of(its.Dialect) != own;
        return isOther ? own : machine?.Rapids ?? own;
    }

    /// <summary>
    /// The places a rapid goes through after its start, the last one its end, each with the time it is there in minutes;
    /// null when it is a straight line (one axis, or axes that arrive together).
    /// </summary>
    /// <param name="speeds">Rapid speed of each axis, mm/min.</param>
    public static IReadOnlyList<(Vec3 Point, double Minutes)>? Corners(Vec3 start, Vec3 end, Vec3 speeds)
    {
        var way = end - start;
        double x = Math.Abs(way.X) / speeds.X, y = Math.Abs(way.Y) / speeds.Y, z = Math.Abs(way.Z) / speeds.Z;
        double last = Math.Max(x, Math.Max(y, z));
        if (!(last > 0) || !double.IsFinite(last))
            return null;
        var corners = new List<(Vec3, double)>();
        foreach (double t in new[] { x, y, z }.Order())
        {
            if (t <= 0 || t >= last)
                continue;
            var at = new Vec3(start.X + way.X * Part(t, x), start.Y + way.Y * Part(t, y), start.Z + way.Z * Part(t, z));
            if (FromLine(at) > Tolerance && (corners.Count == 0 || Vec3.Distance(corners[^1].Item1, at) > Tolerance))
                corners.Add((at, t));
        }
        if (corners.Count == 0)
            return null;
        corners.Add((end, last));
        return corners;

        static double Part(double t, double whole) => whole > 0 ? Math.Min(1, t / whole) : 0;

        double FromLine(Vec3 p)
        {
            var d = p - start;
            double along = (d.X * way.X + d.Y * way.Y + d.Z * way.Z) / (way.X * way.X + way.Y * way.Y + way.Z * way.Z);
            return Vec3.Distance(p, start + way * along);
        }
    }

    /// <summary>The same as moves in place of the rapid, each with its speed along the path; null when it is a straight line.</summary>
    internal static IReadOnlyList<Move>? Pieces(Move move, Vec3 speeds)
    {
        // Rotary axes that stand still only turn the axes; how the slides run while they turn is not known.
        var table = move.Rotary is { Turns: false } ? move.Rotary : null;
        var axes = move.Axes is { Turns: false } ? move.Axes : null;
        var spindle = move.Driven is { } driven && driven.StartC == driven.EndC ? driven : null;
        if (!move.IsRapid || move.Carried || (move.NotCutting && move.Turning is null) || (move.Frame is not null && table is null && spindle is null && axes is null) || (move.Driven is not null && spindle is null) || move.Rotary is { Turns: true } || move.Axes is { Turns: true })
            return null;
        Vec3 OnMachine(Vec3 p) => table?.OnMachine(p, 1).Point ?? axes?.OnMachine(p, 1).Point ?? spindle?.OnMachine(p, 1).Point ?? p;
        Vec3 OnPart(Vec3 p) => table?.Table.OnPart(p, table.EndA) ?? axes?.Axes.OnPart(p, axes.End) ?? (spindle is null ? p : Lathe.Turned(p, spindle.EndC));
        var (start, end) = (OnMachine(move.Start), OnMachine(move.End));
        if (Corners(start, end, speeds) is not { } corners)
            return null;
        var pieces = new List<Move>(corners.Count);
        var (at, since) = (move.Start, 0.0);
        foreach (var (corner, minutes) in corners)
        {
            var point = minutes == corners[^1].Minutes ? move.End : OnPart(corner);
            pieces.Add(move with { Start = at, End = point, SourceIndex = move.ProgramIndex, RapidSpeed = Vec3.Distance(at, point) / (minutes - since) });
            (at, since) = (point, minutes);
        }
        return pieces;
    }

    /// <summary>The path of the tool with every rapid as the axes run it; the same list when none has a corner.</summary>
    internal static IReadOnlyList<Move> Bend(IReadOnlyList<Move> moves, Vec3 speeds)
    {
        List<Move>? bent = null;
        for (int i = 0; i < moves.Count; i++)
        {
            var pieces = Pieces(moves[i], speeds);
            if (pieces is not null && bent is null)
                bent = [.. moves.Take(i).Select(m => m with { SourceIndex = m.ProgramIndex })];
            if (bent is null)
                continue;
            foreach (var move in pieces ?? [moves[i]])
                bent.Add(move with { SourceIndex = move.ProgramIndex, Index = bent.Count });
        }
        return bent ?? moves;
    }
}
