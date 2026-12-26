using Avalonia.Media;
using Avalonia.Media.Immutable;
using CutSight.App.Rendering;
using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>A row of the operations list.</summary>
public sealed class OperationRow
{
    internal OperationRow(Operation operation, LoadedProgram program, Rgb colour)
    {
        Operation = operation;
        Brush = new ImmutableSolidColorBrush(Color.FromRgb(Part(colour.R), Part(colour.G), Part(colour.B)));
        var path = program.Toolpath;
        var tool = operation.FirstMove >= 0 ? path.ToolFor(path.Moves[operation.FirstMove]) : path.Tools.GetValueOrDefault(operation.Tool);
        double k = path.InchUnits ? 1 / 25.4 : 1;
        Title = tool switch
        {
            { Shape: ToolShape.Wire } => path.WireRegister(operation.Tool),
            { Turning: { } insert } => $"T{operation.Tool}  {insert.Describe(path.InchUnits).Local}",
            { } => FormattableString.Invariant($"T{operation.Tool}  Ø{tool.Diameter * k:0.###} {tool.ShapeName.Local}"),
            null when operation.Tool == 0 => T("No tool set"),
            null => $"T{operation.Tool}",
        };
        var (start, end) = program.Timeline.SpanOf(operation);
        Detail = T($"line {operation.StartLine + 1}") + " · " + ClockText.Of(end - start);
    }

    internal Operation Operation { get; }

    public IBrush Brush { get; }

    public string Title { get; }

    public string Detail { get; }

    // The colours of the 3D view are linear light, those of a brush are not.
    private static byte Part(float linear) =>
        (byte)Math.Clamp(255 * (linear <= 0.0031308f ? 12.92f * linear : 1.055f * MathF.Pow(linear, 1 / 2.4f) - 0.055f), 0, 255);
}

/// <summary>A row of the messages list.</summary>
public sealed class MessageRow(Diagnostic message)
{
    private static readonly IBrush Red = Avalonia.Media.Brush.Parse("#FF8A84").ToImmutable(), Amber = Avalonia.Media.Brush.Parse("#FFC857").ToImmutable(),
        Plain = Avalonia.Media.Brush.Parse("#B3F2F2F2").ToImmutable();

    public int Line => message.Line;

    public string Place => T($"line {message.Line + 1}");

    public string Text => message.Text.Local;

    public IBrush Ink => message.Severity switch { DiagnosticSeverity.Error => Red, DiagnosticSeverity.Warning => Amber, _ => Plain };
}

internal static class ClockText
{
    public static string Of(double seconds)
    {
        var time = seconds >= TimeSpan.MaxValue.TotalSeconds ? TimeSpan.MaxValue : TimeSpan.FromSeconds(seconds);
        return time.TotalHours >= 1 ? ToolpathTimeline.FormatDuration(time) : time.ToString(@"m\:ss");
    }
}
