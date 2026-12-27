namespace CutSight.Desktop.Rendering;

/// <summary>What the XAML of this viewer binds to. The drawing itself knows no Avalonia.</summary>
internal sealed partial record LegendEntry
{
    public IBrush Brush { get; } = CutSight.Desktop.PageParts.Brush(Colour);
}
