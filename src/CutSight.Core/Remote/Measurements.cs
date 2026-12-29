using System.Text.Json.Nodes;
using CutSight.Core.Analysis;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Measure;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Remote;

/// <summary>
/// Measurements for AI programs, as numbers: elements of the program and the distance between two of them, the holes, the
/// stock at a point, and the comparison with a part or another program. Lengths are millimetres, lines count from 1.
/// </summary>
public static class Measurements
{
    public const int HolesAtOnce = 200;
    private const int ElementsAtOnce = 50;

    /// <summary>How far a wall may be from a circle to be called round, mm: arcs are cut as short straight pieces.</summary>
    private const double Roundness = 0.01;

    /// <summary>How far from a surface the sizes are taken (above a floor, below the top), mm.</summary>
    private const double Clearance = 0.01;

    /// <summary>A number for JSON, which has none for infinity.</summary>
    public static JsonNode? Number(double value, int digits = 4) =>
        double.IsFinite(value) ? JsonValue.Create(Math.Round(value, digits) + 0.0) : null; // + 0.0: no "-0"

    public static JsonArray Point(Vec3 p, int digits = 4) => new(Number(p.X, digits), Number(p.Y, digits), Number(p.Z, digits));

    // ---------------------------------------------------------------- the program

    /// <summary>What a line programs, or with a second line the distance between the first elements of the two; null when a line makes no move.</summary>
    public static JsonObject? Program(Toolpath toolpath, int line, int? other = null)
    {
        var moves = OnLine(toolpath, line);
        if (moves.Count == 0)
            return null;
        if (other is not int second)
        {
            return new JsonObject
            {
                ["line"] = line,
                ["elements"] = new JsonArray([.. moves.Take(ElementsAtOnce).Select(Element)]),
                ["total"] = moves.Count,
            };
        }
        var others = OnLine(toolpath, second);
        if (others.Count == 0)
            return null;
        Move a = moves[0], b = others[0];
        var between = PathMeasure.Between(PathPick.Element(a, a.End), PathPick.Element(b, b.End));
        return new JsonObject
        {
            ["from"] = Element(a),
            ["to"] = Element(b),
            ["measured"] = between.Title.English,
            ["values"] = Values(between),
        };
    }

    /// <summary>The programmed moves of a line that cut; its rapids when it has no others.</summary>
    private static List<Move> OnLine(Toolpath toolpath, int line)
    {
        var all = toolpath.ProgrammedMovesOnLine(line - 1).Select(i => toolpath.ProgrammedMoves[i]).ToList();
        var cutting = all.Where(m => !m.IsRapid).ToList();
        return cutting.Count > 0 ? cutting : all;
    }

    private static JsonObject Element(Move move)
    {
        var measured = PathMeasure.Of(PathPick.Element(move, move.End));
        return new JsonObject
        {
            ["line"] = move.Line + 1,
            ["element"] = measured.Title.English,
            ["rapid"] = move.IsRapid,
            ["start"] = Place(move, move.Start),
            ["end"] = Place(move, move.End),
            ["values"] = Values(measured),
        };
    }

    /// <summary>A lathe has X as a diameter, as the program writes it, and no Y; what a driven tool cuts is somewhere round the part.</summary>
    private static JsonNode Place(Move move, Vec3 p) =>
        move.Turning is null || move.Driven is not null ? Point(p) : new JsonObject { ["xDiameter"] = Number(2 * p.X), ["z"] = Number(p.Z) };

    private static JsonObject Values(PathMeasureResult result)
    {
        var values = new JsonObject();
        foreach (var value in result.Values)
            values[value.Label.English + (value.IsAngle ? " (degrees)" : "")] = Number(value.Value);
        return values;
    }

    // ---------------------------------------------------------------- holes

    /// <summary>The places where a tool goes straight down, once each, with every tool that does.</summary>
    public static JsonObject Holes(Toolpath toolpath, int skip = 0)
    {
        var holes = GeometryMeasure.Holes(toolpath);
        var tools = new Dictionary<(long, long, bool), List<(int Tool, double Bottom, int Line)>>();
        static (long, long, bool) Place(Vec3 p, bool second) => ((long)Math.Round(p.X * 1e4), (long)Math.Round(p.Y * 1e4), second);
        // At the second spindle of a lathe the tool goes in from the other end, towards Z+.
        bool IsSecond(SnapPoint hole) => toolpath.ProgrammedMoves[hole.MoveIndex].Second is not null;
        foreach (var hole in holes)
            tools.TryAdd(Place(hole.Position, IsSecond(hole)), []);
        foreach (var move in toolpath.ProgrammedMoves)
        {
            bool second = move.Second is not null;
            if (move.IsRapid || move.IsArc || move.Driven is { Radial: true } || (second ? move.End.Z <= move.Start.Z : move.End.Z >= move.Start.Z) || Vec3.Distance(move.Start with { Z = 0 }, move.End with { Z = 0 }) > 1e-9
                || !tools.TryGetValue(Place(move.End, second), out var here))
                continue;
            int same = here.FindIndex(t => t.Tool == move.Tool);
            if (same < 0)
                here.Add((move.Tool, move.End.Z, move.Line));
            else if (second ? move.End.Z > here[same].Bottom : move.End.Z < here[same].Bottom)
                here[same] = here[same] with { Bottom = move.End.Z };
        }
        return new JsonObject
        {
            ["note"] = toolpath.Moves.Any(m => m.Driven is { Radial: true }) ? "Only holes along Z. The program also works from the side of the part, along X: what is drilled there is not in this list."
                : toolpath.TurnedTable is not null ? "Only holes along Z, at A0. The program also turns the part with a rotary table: what is drilled at other angles is not in this list."
                : toolpath.TurnsAxes ? "Only holes along Z of the part. The program also turns its rotary axes: what is drilled at other angles is not in this list." : null,
            ["total"] = holes.Count,
            ["holes"] = new JsonArray([.. holes.Skip(skip).Take(HolesAtOnce).Select(hole => (JsonNode)new JsonObject
            {
                ["x"] = Number(hole.Position.X),
                ["y"] = Number(hole.Position.Y),
                ["bottomZ"] = Number(hole.Position.Z),
                ["line"] = hole.Line + 1,
                ["side"] = IsSecond(hole) ? "second spindle, towards Z+" : null,
                ["tools"] = new JsonArray([.. tools[Place(hole.Position, IsSecond(hole))].Select(t => (JsonNode)new JsonObject
                {
                    ["tool"] = t.Tool,
                    ["shape"] = toolpath.Tools.GetValueOrDefault(t.Tool)?.ShapeName.English,
                    ["diameter"] = toolpath.Tools.GetValueOrDefault(t.Tool) is { } tool ? Number(tool.Diameter) : null,
                    ["bottomZ"] = Number(t.Bottom),
                    ["line"] = t.Line + 1,
                })]),
            })]),
        };
    }

    // ---------------------------------------------------------------- the stock

    /// <summary>A turned part across its axis: the diameters of the material there, from the axis out.</summary>
    public static JsonObject Turned(TurnedStock part, double z)
    {
        var answer = new JsonObject { ["z"] = Number(z) };
        int slice = (int)Math.Round((z - part.Bar.Min.Z) / part.Step);
        if (slice < 0 || slice >= part.Slices)
        {
            answer["place"] = "outside the stock";
            return answer;
        }
        answer["material"] = new JsonArray([.. part.RingsOf(slice).Select(r => new JsonObject { ["fromDiameter"] = Number(2 * r.Inner, 3), ["toDiameter"] = Number(2 * r.Outer, 3) })]);
        if (part.Milled is { } gone && gone.HasCuts(gone.SliceAt(z)))
            answer["note"] = "Driven tools have cut here too: these are the diameters that were turned.";
        return answer;
    }

    /// <summary>
    /// The stock at a point: how high it is there, and the sizes through the point along X and Y. Without a height, of the free space
    /// over a floor (halfway up its walls) and of the material just under the surface; with one, of what is at that height.
    /// </summary>
    public static JsonObject Stock(StockProbe probe, Heightmap map, double x, double y, double? z = null)
    {
        var stock = map.Stock;
        var answer = new JsonObject { ["x"] = Number(x), ["y"] = Number(y) };
        if (probe.SurfaceAt(x, y) is not double surface)
        {
            answer["place"] = "outside the stock";
            return answer;
        }
        bool through = surface <= stock.Min.Z + 1e-6;
        answer["place"] = through ? "cut through" : surface >= stock.Max.Z - 1e-6 ? "untouched top" : "cut";
        answer["surfaceZ"] = through ? null : Number(surface, 3);
        answer["depthBelowTop"] = Number(stock.Max.Z - surface, 3);
        answer["materialAboveBottom"] = Number(surface - stock.Min.Z, 3);
        if (z is double height)
        {
            if (height <= stock.Min.Z || height >= stock.Max.Z)
                answer["atZ"] = $"Outside the stock, which is between Z{stock.Min.Z:0.###} and Z{stock.Max.Z:0.###}.";
            else
                answer["atZ"] = Section(probe, new Vec3(x, y, height));
            return answer;
        }
        if (surface < stock.Max.Z - 1e-6 && Halfway(probe, stock, x, y, surface) is double middle)
            answer["freeSpace"] = Section(probe, new Vec3(x, y, middle));
        if (!through)
            answer["materialUnder"] = Section(probe, new Vec3(x, y, surface - Clearance));
        return answer;
    }

    /// <summary>Halfway up the lowest wall around a floor; null when it is open along X and along Y.</summary>
    private static double? Halfway(StockProbe probe, StockBox stock, double x, double y, double floor)
    {
        double lowest = double.MaxValue;
        foreach (var (dx, dy) in new[] { (1.0, 0.0), (0.0, 1.0) })
        {
            var low = probe.Extent(new Vec3(x, y, floor + Clearance), dx, dy);
            if (low.Material)
                return null;
            if (low.A is Vec3 a)
                lowest = Math.Min(lowest, Rim(probe, a, -dx, -dy) ?? stock.Max.Z);
            if (low.B is Vec3 b)
                lowest = Math.Min(lowest, Rim(probe, b, dx, dy) ?? stock.Max.Z);
        }
        return lowest < double.MaxValue && lowest > floor + 2 * Clearance ? floor + (lowest - floor) / 2 : null;
    }

    /// <summary>
    /// How high a wall goes, from a point at its foot: up as long as it rises, so that the cone a drill leaves
    /// or a round corner at the floor does not pass for the wall. Null outside the stock.
    /// </summary>
    private static double? Rim(StockProbe probe, Vec3 foot, double dx, double dy)
    {
        const double step = 0.05;
        const int most = 2000;
        double? height = probe.SurfaceAt(foot.X + dx * step, foot.Y + dy * step);
        for (int k = 2; k <= most && height is not null; k++)
        {
            if (probe.SurfaceAt(foot.X + dx * step * k, foot.Y + dy * step * k) is not double next || next <= height + 1e-6)
                break;
            height = next;
        }
        return height;
    }

    private static JsonObject Section(StockProbe probe, Vec3 at)
    {
        var alongX = probe.Extent(at, 1, 0);
        var section = new JsonObject
        {
            ["z"] = Number(at.Z, 3),
            ["is"] = alongX.Material ? "material" : "free",
            ["alongX"] = Along(alongX, p => p.X),
            ["alongY"] = Along(probe.Extent(at, 0, 1), p => p.Y),
        };
        if (Round(probe, at) is var (centreX, centreY, diameter))
            section["round"] = new JsonObject { ["diameter"] = Number(diameter, 3), ["centreX"] = Number(centreX, 3), ["centreY"] = Number(centreY, 3) };
        return section;
    }

    /// <summary>From where to where; null at a side that is open, and no size then.</summary>
    private static JsonObject Along((Vec3? A, Vec3? B, bool Material) extent, Func<Vec3, double> axis) => new()
    {
        ["from"] = extent.A is Vec3 a ? Number(axis(a), 3) : null,
        ["to"] = extent.B is Vec3 b ? Number(axis(b), 3) : null,
        ["size"] = extent.A is Vec3 first && extent.B is Vec3 second ? Number(Vec3.Distance(first, second), 3) : null,
    };

    /// <summary>The circle a hole or a boss has around a point at its height; null when it is not round.</summary>
    private static (double X, double Y, double Diameter)? Round(StockProbe probe, Vec3 at)
    {
        const int directions = 12;
        var wall = new List<(double X, double Y)>(2 * directions);
        for (int k = 0; k < directions; k++)
        {
            var (sin, cos) = Math.SinCos(Math.PI * k / directions + 0.05); // off the axes: not only the flats of a square
            if (probe.Extent(at, cos, sin) is not { A: Vec3 a, B: Vec3 b })
                return null;
            wall.Add((a.X - at.X, a.Y - at.Y));
            wall.Add((b.X - at.X, b.Y - at.Y));
        }
        // The circle x² + y² = 2ax + 2by + c that fits best, about the middle of the points.
        double mx = wall.Average(p => p.X), my = wall.Average(p => p.Y), uu = 0, vv = 0, uv = 0, us = 0, vs = 0;
        foreach (var (x, y) in wall)
        {
            double u = x - mx, v = y - my, s = u * u + v * v;
            (uu, vv, uv, us, vs) = (uu + u * u, vv + v * v, uv + u * v, us + u * s, vs + v * s);
        }
        double det = uu * vv - uv * uv;
        if (det < 1e-12)
            return null;
        double a0 = (us * vv - vs * uv) / (2 * det) + mx, b0 = (vs * uu - us * uv) / (2 * det) + my;
        var radii = wall.Select(p => Math.Sqrt((p.X - a0) * (p.X - a0) + (p.Y - b0) * (p.Y - b0))).ToList();
        double radius = radii.Average();
        return radii.All(r => Math.Abs(r - radius) <= Roundness) ? (at.X + a0, at.Y + b0, 2 * radius) : null;
    }

    // ---------------------------------------------------------------- the comparison

    public static JsonObject Comparison(ComparisonSummary summary, double tolerance, double cell)
    {
        double Percent(int cells) => summary.Cells == 0 ? 0 : 100.0 * cells / summary.Cells;
        static JsonObject? Worst(double depth, (double X, double Y)? at) => at is not var (x, y) ? null
            : new JsonObject { ["mm"] = Number(depth, 3), ["x"] = Number(x, 3), ["y"] = Number(y, 3) };
        return new JsonObject
        {
            ["toleranceMm"] = Number(tolerance),
            ["inTolerancePercent"] = Number(Percent(summary.InTolerance), 2),
            ["cutTooDeepPercent"] = Number(Percent(summary.Gouged), 2),
            ["materialLeftPercent"] = Number(Percent(summary.Left), 2),
            ["deepestCut"] = Worst(summary.DeepestGouge, summary.GougeAt),
            ["mostLeft"] = Worst(summary.MostLeft, summary.LeftAt),
            ["cellMm"] = Number(cell),
        };
    }

    /// <summary>The same for a turned part: shares of its surface, and places by their diameter and Z.</summary>
    public static JsonObject Comparison(TurnedComparison result, TurnedReference with, double tolerance, double step)
    {
        double Percent(double surface) => result.Surface <= 0 ? 0 : 100 * surface / result.Surface;
        static JsonObject? Worst(double off, TurnPoint? at, double? angle)
        {
            if (at is not { } p)
                return null;
            var worst = new JsonObject { ["mm"] = Number(off, 3), ["diameter"] = Number(2 * p.R, 3), ["z"] = Number(p.Z, 3) };
            if (angle is double c)
                worst["c"] = Number(c, 2);
            return worst;
        }
        var answer = new JsonObject
        {
            ["toleranceMm"] = Number(tolerance),
            ["inTolerancePercent"] = Number(Percent(result.Same), 2),
            ["cutTooDeepPercent"] = Number(Percent(result.TooDeep), 2),
            ["materialLeftPercent"] = Number(Percent(result.Left), 2),
            ["deepestCut"] = Worst(result.Deepest, result.DeepestAt, result.DeepestC),
            ["mostLeft"] = Worst(result.Most, result.MostAt, result.MostC),
            ["sliceMm"] = Number(step),
        };
        if (with.IsPart)
            answer["notCompared"] = "threads, and the bar behind the part";
        if (with.IsPart && result.Patches is not null)
            answer["angle"] = "C0 of the program is the X axis of the model";
        else if (!with.IsRound)
            answer["notRound"] = "the part is not the same all round: its largest circle is compared";
        return answer;
    }

    /// <summary>What changed from another program to the one shown, by tool; "look" where it is deeper, faster or nearer to the fixture.</summary>
    public static JsonArray Changes(IReadOnlyList<ToolChanges> tools) => new([.. tools.Select(t => (JsonNode)new JsonObject
    {
        ["name"] = t.Name ?? "program",
        ["same"] = t.Changes.Count == 0,
        ["changes"] = new JsonArray([.. t.Changes.Select(c => (JsonNode)new JsonObject { ["text"] = c.Text.English, ["look"] = c.Look, ["line"] = c.Line + 1 })]),
    })]);
}
