using System.Globalization;
using CutSight.Core.Languages;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Analysis;

/// <summary>One line of the properties of an operation.</summary>
/// <param name="Assumed">The program does not say it: CutSight took a usual value.</param>
public sealed record Fact(LocalText Name, LocalText Value, bool Assumed = false);

/// <summary>A size of a tool that is not given and that a check needs, with its word in a CUTSIGHT comment.</summary>
public enum ToolSize
{
    /// <summary>SH: the shank or the bar that holds an insert.</summary>
    Shank,

    /// <summary>SO: how far the tool stands out of its holder.</summary>
    StickOut,

    /// <summary>FL: the length of the flutes of a milling tool.</summary>
    Flutes,
}

/// <summary>What the operation that is chosen does: its tool and how it cuts, in the units of the program.</summary>
public sealed record OperationFacts(IReadOnlyList<Fact> Tool, IReadOnlyList<Fact> Cut)
{
    public static OperationFacts Find(Toolpath toolpath, Operation operation)
    {
        var moves = operation.FirstMove < 0 ? [] : Enumerable.Range(operation.FirstMove, operation.LastMove - operation.FirstMove + 1).Select(i => toolpath.Moves[i]).ToList();
        var cuts = moves.Where(m => !m.IsRapid && !m.NotCutting).ToList();
        var tool = ToolOf(toolpath, operation);
        return new(tool is null ? [] : ToolFacts(toolpath, tool, cuts), CutFacts(toolpath, cuts));
    }

    public static ToolDefinition? ToolOf(Toolpath toolpath, Operation operation) =>
        toolpath.Tools.GetValueOrDefault(operation.Tool) ?? (operation.FirstMove >= 0 ? toolpath.ToolFor(toolpath.Moves[operation.FirstMove]) : null);

    /// <summary>Nothing in the program or in the settings says what the tool is: all of its sizes are assumed.</summary>
    public static bool IsUnknown(ToolDefinition tool) => tool.Shape != ToolShape.Wire && (tool.Description == "assumed" || tool.Turning is { ShapeUnknown: true });

    /// <summary>The sizes that the checks of shanks and holders need and that are not given. None for a tool that is not known at all, or for a wire.</summary>
    public static IReadOnlyList<ToolSize> Missing(ToolDefinition tool)
    {
        if (tool.Shape == ToolShape.Wire || IsUnknown(tool))
            return [];
        var missing = new List<ToolSize>();
        if (tool.Turning is { } insert)
        {
            if (insert.Shank is null)
                missing.Add(ToolSize.Shank);
            if (insert.StickOut is null && (insert.Inside || insert.Holder?.IsBar == true || insert.Kind == TurningToolKind.Groove))
                missing.Add(ToolSize.StickOut);
            return missing;
        }
        // The usual flutes of a drill are those of the standard for its size.
        if (tool.FluteLength <= 0 && tool.Shape != ToolShape.Drill)
            missing.Add(ToolSize.Flutes);
        if (tool.StickOut <= 0)
            missing.Add(ToolSize.StickOut);
        return missing;
    }

    /// <summary>The tool with a size filled in, mm.</summary>
    public static ToolDefinition With(ToolDefinition tool, ToolSize size, double value) => (tool.Turning, size) switch
    {
        ({ } insert, ToolSize.Shank) => tool with { Turning = insert with { Shank = value } },
        ({ } insert, ToolSize.StickOut) => tool with { Turning = insert with { StickOut = value } },
        (null, ToolSize.Shank) => tool with { ShankDiameter = value },
        (null, ToolSize.StickOut) => tool.WithLengths(tool.FluteLength, value),
        (null, ToolSize.Flutes) => tool.WithLengths(value, tool.StickOut),
        _ => tool,
    };

    private static List<Fact> ToolFacts(Toolpath toolpath, ToolDefinition tool, List<Move> cuts)
    {
        bool inch = toolpath.InchUnits, unknown = IsUnknown(tool);
        var facts = new List<Fact>();
        if (tool.Shape == ToolShape.Wire)
        {
            facts.Add(new("Wire", $"Ø{Size(tool.Diameter, inch)}", tool.Description == "assumed"));
            if (tool.WireOffset is double offset)
                facts.Add(new("Offset", Plain(Size(offset, inch))));
            return facts;
        }
        if (tool.Turning is { } insert)
        {
            facts.Add(insert.Code is { } code ? new("Insert", Plain(code)) : new("Cuts with", insert.Describe(inch), unknown));
            if (insert.Holder is { } holder)
                facts.Add(new("Tool holder", Plain(holder.ToString())));
            if (insert.Shank is double shank)
                facts.Add(new(insert.Inside ? "Bar" : "Shank", Plain(Size(shank, inch))));
            if (insert.StickOut is double reach)
                facts.Add(new("Stands out", Plain(Size(reach, inch))));
            if (insert.Kind == TurningToolKind.Insert)
            {
                int? given = cuts.Select(m => m.Turning?.Tip).FirstOrDefault(t => t is not null) ?? insert.Tip;
                facts.Add(new("Tip direction", $"{given ?? TurningOutline.DefaultTip(insert)}", given is null));
            }
            return facts;
        }
        LocalText size = tool.Shape switch
        {
            ToolShape.Bull => (LocalText)$"Ø{Size(tool.Diameter, inch)} {tool.ShapeName} R{Size(tool.CornerRadius, inch)}",
            ToolShape.Drill => (LocalText)$"Ø{Size(tool.Diameter, inch)} {tool.ShapeName} {tool.EffectivePointAngle:0.#}°",
            _ => (LocalText)$"Ø{Size(tool.Diameter, inch)} {tool.ShapeName}",
        };
        facts.Add(new("Tool", size, unknown));
        facts.Add(new("Flute length", Plain(Size(tool.EffectiveFluteLength, inch)), tool.FluteLength <= 0));
        facts.Add(new("Stands out", Plain(Size(tool.EffectiveStickOut, inch)), tool.StickOut <= 0));
        if (tool.Holder is { } own)
            facts.Add(new("Tool holder", Plain(own.Write(inch))));
        else if (tool.HeldBy is not null)
            facts.Add(new("Tool holder", "as in its shape"));
        return facts;
    }

    private static List<Fact> CutFacts(Toolpath toolpath, List<Move> cuts)
    {
        var facts = new List<Fact>();
        if (cuts.Count == 0)
            return facts;
        bool inch = toolpath.InchUnits;
        double unit = inch ? 1 / 25.4 : 1;
        if (toolpath.IsWireEdm)
        {
            string feed = Span(cuts.Select(m => m.Feed * unit), "0.###");
            bool assumed = cuts.Exists(m => m.EstimatedFeed);
            facts.Add(inch ? new("Feed", $"F{feed} in/min", assumed) : new("Feed", $"F{feed} mm/min", assumed));
            return facts;
        }

        var constant = cuts.Where(m => m.Turning is { SurfaceSpeed: > 0 }).ToList();
        if (constant.Count > 0)
        {
            string surface = Span(constant.Select(m => m.Turning!.SurfaceSpeed / (inch ? 0.3048 : 1)), "0");
            facts.Add(inch ? new("Speed", $"G96 S{surface} ft/min") : new("Speed", $"G96 S{surface} m/min"));
            if (constant.Select(m => m.Turning!.MaxSpeed).Max() is double most)
                facts.Add(new("At most", $"S{most:0} rpm"));
            else
                facts.Add(new("At most", "not limited (G50 S)", true));
        }
        var fixedSpeed = cuts.Where(m => m.Turning is not { SurfaceSpeed: > 0 }).Select(m => m.SpindleSpeed).ToList();
        if (fixedSpeed.Count > 0)
            facts.Add(fixedSpeed.TrueForAll(s => s <= 0) ? new("Speed", "not given (S)") : new("Speed", $"S{Span(fixedSpeed.Where(s => s > 0), "0")} rpm"));

        var threads = cuts.Where(m => m.Turning is { IsThread: true }).ToList();
        if (threads.Count > 0)
        {
            string lead = Span(threads.Select(m => m.Turning!.Lead * unit), "0.####");
            facts.Add(inch ? new("Lead", $"{lead} in") : new("Lead", $"{lead} mm"));
        }
        var others = cuts.Except(threads).ToList();
        var perTurn = others.Where(m => m.Turning is { FeedPerTurn: > 0 }).Select(m => m.Turning!.FeedPerTurn * unit).ToList();
        var perMinute = others.Where(m => m.Turning is not { FeedPerTurn: > 0 }).Select(m => m.Feed * unit).Where(f => f > 0).ToList();
        if (perTurn.Count > 0)
        {
            string each = Span(perTurn, "0.####");
            facts.Add(inch ? new("Feed", $"F{each} in/turn") : new("Feed", $"F{each} mm/turn"));
        }
        if (perMinute.Count > 0)
        {
            string feed = Span(perMinute, "0.##");
            facts.Add(inch ? new("Feed", $"F{feed} in/min") : new("Feed", $"F{feed} mm/min"));
        }

        double lowest = cuts.Min(m => Math.Min(m.Start.Z, m.End.Z));
        // At the second spindle of a lathe as far as it goes into the part from the other end, as the program has it.
        if (cuts.Find(m => m.Second is not null)?.Second is { } side)
            lowest = side.InProgram(cuts.Max(m => Math.Max(m.Start.Z, m.End.Z)));
        facts.Add(new(toolpath.IsTurning ? "Furthest Z" : "Lowest Z", $"Z{lowest * unit:0.####}"));
        return facts;
    }

    /// <summary>A size or a code: the same in every language.</summary>
    private static LocalText Plain(string value) => LocalText.Format("{0}", value);

    private static string Size(double value, bool inch) => (inch ? value / 25.4 : value).ToString(inch ? "0.####" : "0.###", CultureInfo.InvariantCulture) + (inch ? "\"" : "");

    /// <summary>One value, or the smallest and the largest.</summary>
    private static string Span(IEnumerable<double> values, string format)
    {
        var all = values.ToList();
        string least = all.Min().ToString(format, CultureInfo.InvariantCulture), most = all.Max().ToString(format, CultureInfo.InvariantCulture);
        return least == most ? least : $"{least}–{most}";
    }
}
