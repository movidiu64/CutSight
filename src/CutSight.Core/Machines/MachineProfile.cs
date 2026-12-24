using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.Core.Machines;

/// <summary>How far an axis goes, mm: only its length, or also where that is in machine coordinates.</summary>
/// <param name="Length">From one end to the other.</param>
/// <param name="From">The lower end in machine coordinates; null when only the length is known.</param>
public sealed partial record AxisTravel(double Length, double? From = null)
{
    [GeneratedRegex(@"^\s*(?<a>[+-]?(?:\d+(?:[.,]\d+)?|[.,]\d+))(?:\s*(?:\.\.+|…|;)\s*(?<b>[+-]?(?:\d+(?:[.,]\d+)?|[.,]\d+)))?\s*$")]
    private static partial Regex Written();

    /// <summary><c>762</c>, or the two ends in machine coordinates <c>-762..0</c>; null when it is neither.</summary>
    public static AxisTravel? Parse(string text)
    {
        if (Written().Match(text) is not { Success: true } m)
            return null;
        double a = Number("a");
        if (!m.Groups["b"].Success)
            return a > 0 && a < 1e6 ? new AxisTravel(a) : null;
        double b = Number("b");
        return a != b && Math.Abs(a) < 1e6 && Math.Abs(b) < 1e6 ? new AxisTravel(Math.Abs(b - a), Math.Min(a, b)) : null;

        double Number(string group) => double.Parse(m.Groups[group].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    public override string ToString() => From is double from
        ? FormattableString.Invariant($"{from:0.###}..{from + Length:0.###}")
        : Length.ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>
/// A machine of the shop, saved by name: how far it goes, how fast it turns, the control its programs are for. What is not
/// known is null and is not checked. Lengths in mm, feeds in mm/min.
/// </summary>
public sealed record MachineProfile
{
    public required string Name { get; init; }

    /// <summary>A wire EDM machine.</summary>
    public bool Wire { get; init; }

    /// <summary>A lathe. Neither this nor <see cref="Wire"/>: a milling machine.</summary>
    public bool Lathe { get; init; }

    /// <summary>What programs it is for.</summary>
    [JsonIgnore]
    public ToolUse Use => Wire ? ToolUse.Wire : Lathe ? ToolUse.Turning : ToolUse.Milling;

    /// <summary>The control's id in <see cref="ControlCatalog"/>, for programs that do not show themselves which one they are for.</summary>
    public string? Control { get; init; }

    /// <summary>On a lathe the way of the slide, so half of what the diameter changes; Y stays empty there.</summary>
    public AxisTravel? X { get; init; }
    public AxisTravel? Y { get; init; }
    public AxisTravel? Z { get; init; }

    /// <summary>Highest spindle speed, rpm.</summary>
    public double? Spindle { get; init; }

    /// <summary>Lathe: the largest diameter that it turns.</summary>
    public double? MaxDiameter { get; init; }

    /// <summary>Highest feed while cutting.</summary>
    public double? Feed { get; init; }

    /// <summary>Rapid traverse of X and Y (and of Z, unless <see cref="RapidZ"/> is set), for the time and the path of the rapids.</summary>
    public double? Rapid { get; init; }

    /// <summary>Rapid traverse of Z, where it is another one.</summary>
    public double? RapidZ { get; init; }

    /// <summary>How a rapid of more than one axis runs; null: as the manual of the control says, if it does.</summary>
    public RapidShape? Rapids { get; init; }

    /// <summary>Wire EDM: the guides, the travel of U / V and the largest angle.</summary>
    public WireMachine? Guides { get; init; }

    /// <summary>For a template: the page of the maker its values are from.</summary>
    public string? Source { get; init; }

    /// <summary>A machine of a list by its name; capitals and spaces make no difference.</summary>
    public static MachineProfile? Find(IEnumerable<MachineProfile> machines, string? name)
    {
        static string Plain(string text) => new(text.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        return string.IsNullOrWhiteSpace(name) || Plain(name) is not { Length: > 0 } plain ? null : machines.FirstOrDefault(m => Plain(m.Name) == plain);
    }
}
