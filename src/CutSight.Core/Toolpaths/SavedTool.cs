using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.Editing;

namespace CutSight.Core.Toolpaths;

/// <summary>What a program and its tools are for.</summary>
public enum ToolUse
{
    Milling,
    Turning,
    Wire,
}

/// <summary>A tool kept by name for other programs, as the text that a CUTSIGHT comment has after its T number.</summary>
/// <param name="Text">CNMG120408 PCLNR2525M12 · D10 FL30 SO45 · D0.25 G0.02 for a wire.</param>
/// <param name="Inch">The numbers of the text are inches.</param>
public sealed partial record SavedTool(string Name, ToolUse Use, string Text, bool Inch = false)
{
    [GeneratedRegex(@"^\s*D\s*(\d+(?:\.\d*)?|\.\d+)(?:\s*G\s*(\d+(?:\.\d*)?|\.\d+))?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WirePattern();

    /// <summary>Common tools, to start from: sizes by the standards of inserts and holders, drills, mills and the usual wires.</summary>
    public static IReadOnlyList<SavedTool> Common { get; } =
    [
        .. new[]
        {
            "CNMG120408 PCLNR2525M12", "WNMG080408 MWLNR2525M08", "DNMG150608 DDJNR2525M15", "DCMT11T304 SDJCR2020K11", "VBMT160404 SVJBR2525M16", "TNMG160408 MTJNR2525M16",
            "SNMG120408 PSSNR2525M12", "RCMT10T3M0 SRDCN2525M10", "CCMT060204 A10K-SCLCR06 SO30", "CCMT09T304 A16R-SCLCR09 SO50", "DCMT11T304 A20S-SDUCR11 SO60",
            "GROOVE W3 R0.2 SH20 SO15", "GROOVE ID W3 R0.2 SH16 SO40", "GROOVE FACE W3 R0.2 SH20 SO15", "THREAD 60DEG SH20", "THREAD ID 60DEG SH16 SO40", "THREAD 55DEG SH20",
            "D8.5 DRILL", "D6 RADIAL", "D10 RADIAL", "D10 AXIAL", "D5 DRILL RADIAL", "D5 DRILL AXIAL",
        }.Select(t => new SavedTool(t, ToolUse.Turning, t)),
        .. new[] { "D6", "D8", "D10", "D12", "D16", "D20", "D50 FL10", "D6 BALL", "D10 BALL", "D10 R1", "D12 R0.5", "D5 DRILL", "D6.8 DRILL", "D8.5 DRILL", "D10.2 DRILL", "D10 SPOT 90DEG" }
            .Select(t => new SavedTool(t, ToolUse.Milling, t)),
        .. new[] { "D0.1", "D0.15", "D0.2", "D0.25", "D0.3", "D0.35" }.Select(t => new SavedTool(t, ToolUse.Wire, t)),
    ];

    /// <summary>The tool; null when the text is none of this use.</summary>
    public ToolDefinition? Read(int number = 0) => Read(Use, Text, Inch, number);

    /// <summary>It can be put into programs of this kind: only into those of its own, except drills and mills, which a lathe takes too, as driven tools.</summary>
    public bool Fits(ToolUse program) => Read() is { } tool && Fits(tool, Use, program);

    public static bool Fits(ToolDefinition tool, ToolUse use, ToolUse program) =>
        use == program || (tool.Shape is not (ToolShape.Turning or ToolShape.Wire) && use != ToolUse.Wire && program != ToolUse.Wire);

    public static ToolUse UseOf(Toolpath program) => program.IsWireEdm ? ToolUse.Wire : program.IsTurning ? ToolUse.Turning : ToolUse.Milling;

    /// <summary>Reads what <see cref="Write"/> writes, and the comments that people write for such a tool. Null for a tool of another use.</summary>
    public static ToolDefinition? Read(ToolUse use, string text, bool inch, int number = 0)
    {
        double scale = inch ? 25.4 : 1;
        if (text.AsSpan().IndexOfAny('(', ')') >= 0)
            return null; // a comment cannot carry it
        switch (use)
        {
            case ToolUse.Wire:
                if (WirePattern().Match(text) is not { Success: true } wire)
                    return null;
                double diameter = Number(wire.Groups[1]) * scale;
                return diameter is > 0 and < 5 ? new ToolDefinition(number, ToolShape.Wire, diameter) { WireGap = wire.Groups[2].Success ? Number(wire.Groups[2]) * scale : 0 } : null;
            case ToolUse.Turning:
                return (ToolDefinition.FromTurningComment(number, text, scale) ?? ToolDefinition.FromComment(number, text, scale)) is { Shape: not ToolShape.Wire } tool ? tool : null;
            default:
                return ToolDefinition.FromComment(number, text, scale);
        }

        static double Number(Group g) => double.Parse(g.Value, CultureInfo.InvariantCulture);
    }

    /// <summary>The tool as a comment has it, without its T number.</summary>
    public static string Write(ToolDefinition tool, bool inch)
    {
        string text = tool.Shape == ToolShape.Wire ? SettingsComments.ForWire(tool.Diameter, tool.WireGap > 0 ? tool.WireGap : null, null, null, inch)!.Value.Text : SettingsComments.For(tool, inch).Text;
        return text[(text.IndexOf(' ') + 1)..];
    }
}
