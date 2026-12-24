using System.Globalization;
using System.Text.RegularExpressions;

namespace CutSight.Core.Toolpaths;

/// <summary>A cylinder of a tool holder, or a cone with another diameter at its upper end, mm.</summary>
public readonly record struct HolderStep(double Diameter, double Length, double UpperDiameter)
{
    public HolderStep(double diameter, double length)
        : this(diameter, length, diameter)
    {
    }

    public bool IsCone => Math.Abs(UpperDiameter - Diameter) > 1e-6;
}

/// <summary>A tool holder: cylinders and cones on top of each other from the tool up, the first one at the stick-out.</summary>
public sealed class ToolHolder : IEquatable<ToolHolder>
{
    private const string Number = @"(?:\d+(?:[.,]\d*)?|[.,]\d+)";

    private static readonly Regex Written = new($@"^\s*(?:D\s*(?<low>{Number})(?:\s*/\s*(?<high>{Number}))?\s*L\s*(?<length>{Number})(?<end>[\s,;]*))+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Step = new($@"D\s*(?<low>{Number})(?:\s*/\s*(?<high>{Number}))?\s*L\s*(?<length>{Number})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private ToolHolder(IReadOnlyList<HolderStep> steps, StandardHolder? standard = null) => (Steps, Standard) = (steps, standard);

    public IReadOnlyList<HolderStep> Steps { get; }

    /// <summary>What it is by its name; null for one given by its own steps.</summary>
    public StandardHolder? Standard { get; }

    /// <summary>From the tool to the upper end, mm.</summary>
    public double Length => Steps.Sum(s => s.Length);

    public static ToolHolder Of(StandardHolder standard) => new(standard.Steps(), standard);

    /// <summary>One of these steps, from the tool up. Null when a size cannot be right.</summary>
    public static ToolHolder? Of(IEnumerable<HolderStep> steps)
    {
        var list = steps.ToList();
        return list.Count > 0 && list.All(s => s.Diameter is > 0 and < 1e4 && s.UpperDiameter is > 0 and < 1e4 && s.Length is > 0 and < 1e4) ? new ToolHolder(list) : null;
    }

    /// <summary>
    /// Reads a holder by its name, <c>BT40-ER32-70</c>, or written as <c>D32 L50 D50 L30</c>: a diameter and a length for each
    /// cylinder, two diameters for a cone (<c>D32/50 L30</c>). Null when it is neither.
    /// </summary>
    public static ToolHolder? Parse(string text, double unitScale = 1)
    {
        if (StandardHolder.Parse(text, unitScale) is { } standard)
            return Of(standard);
        if (!Written.IsMatch(text))
            return null;
        return Of(Step.Matches(text).Select(m =>
        {
            double low = Value(m.Groups["low"]);
            return new HolderStep(low, Value(m.Groups["length"]), m.Groups["high"].Success ? Value(m.Groups["high"]) : low);
        }));

        double Value(Group group) => double.Parse(group.Value.Replace(',', '.'), CultureInfo.InvariantCulture) * unitScale;
    }

    /// <summary>The holder in mm, as <see cref="Parse"/> reads it.</summary>
    public override string ToString() => Write(false);

    /// <summary>The holder as <see cref="Parse"/> reads it: its name, or its steps.</summary>
    public string Write(bool inch) => Standard?.Write(inch) ?? WriteSteps(inch);

    public string WriteSteps(bool inch)
    {
        return string.Join(" ", Steps.Select(s => $"D{N(s.Diameter)}{(s.IsCone ? "/" + N(s.UpperDiameter) : "")} L{N(s.Length)}"));

        string N(double value) => (inch ? value / 25.4 : value).ToString(inch ? "0.####" : "0.###", CultureInfo.InvariantCulture);
    }

    public bool Equals(ToolHolder? other) => other is not null && Standard == other.Standard && Steps.SequenceEqual(other.Steps);

    public override bool Equals(object? obj) => Equals(obj as ToolHolder);

    public override int GetHashCode() => Steps.Aggregate(Steps.Count, HashCode.Combine);
}
