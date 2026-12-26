using System.Windows.Media;

namespace CutSight.App.Rendering;

/// <summary>What the XAML of this viewer binds to. The drawing itself knows no WPF, so that another window can use it.</summary>
internal sealed partial record LegendEntry
{
    public Brush Brush { get; } = Freeze(new SolidColorBrush(Color.FromScRgb(1, Colour.R, Colour.G, Colour.B)));

    private static Brush Freeze(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }
}
