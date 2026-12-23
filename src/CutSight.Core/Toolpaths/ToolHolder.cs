using System.Globalization;
using System.Text.RegularExpressions;

namespace CutSight.Core.Toolpaths;

/// <summary>A cylinder of a tool holder, mm.</summary>
public readonly record struct HolderStep(double Diameter, double Length);

/// <summary>A tool holder: cylinders on top of each other from the tool up, the first one at the stick-out.</summary>
public sealed class ToolHolder : IEquatable<ToolHolder>
{
    private const string Number = @"(\d+(?:[.,]\d*)?|[.,]\d+)";

    private static readonly Regex Written = new($@"^\s*(?:D\s*{Number}\s*L\s*{Number}[\s,;]*)+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private ToolHolder(IReadOnlyList<HolderStep> steps) => Steps = steps;

    public IReadOnlyList<HolderStep> Steps { get; }

    /// <summary>Reads a holder written as <c>D32 L50 D50 L30</c>: a diameter and a length for each cylinder. Null when it is not one.</summary>
    public static ToolHolder? Parse(string text, double unitScale = 1)
    {
        if (Written.Match(text) is not { Success: true } match)
            return null;
        var steps = new List<HolderStep>();
        for (int i = 0; i < match.Groups[1].Captures.Count; i++)
        {
            var step = new HolderStep(Value(1, i), Value(2, i));
            if (step.Diameter is not (> 0 and < 1e4) || step.Length is not (> 0 and < 1e4))
                return null;
            steps.Add(step);
        }
        return new ToolHolder(steps);

        double Value(int group, int i) =>
            double.Parse(match.Groups[group].Captures[i].Value.Replace(',', '.'), CultureInfo.InvariantCulture) * unitScale;
    }

    /// <summary>The holder in mm, as <see cref="Parse"/> reads it.</summary>
    public override string ToString() =>
        string.Join(" ", Steps.Select(s => FormattableString.Invariant($"D{s.Diameter:0.###} L{s.Length:0.###}")));

    public bool Equals(ToolHolder? other) => other is not null && Steps.SequenceEqual(other.Steps);

    public override bool Equals(object? obj) => Equals(obj as ToolHolder);

    public override int GetHashCode() => Steps.Aggregate(Steps.Count, HashCode.Combine);
}
