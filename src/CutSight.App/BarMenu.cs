using System.Windows;
using System.Windows.Media;

namespace CutSight.App;

/// <summary>What the menus of the bar show besides the text of an item (drawn by the styles in MenuStyles.xaml).</summary>
public static class BarMenu
{
    /// <summary>Outline drawn in front of the item, on a 16 × 16 field.</summary>
    public static readonly DependencyProperty IconProperty =
        DependencyProperty.RegisterAttached("Icon", typeof(Geometry), typeof(BarMenu), new PropertyMetadata(null));

    /// <summary>A few words under the item: what it does.</summary>
    public static readonly DependencyProperty DetailProperty =
        DependencyProperty.RegisterAttached("Detail", typeof(string), typeof(BarMenu), new PropertyMetadata(null));

    public static Geometry? GetIcon(DependencyObject item) => (Geometry?)item.GetValue(IconProperty);
    public static void SetIcon(DependencyObject item, Geometry? value) => item.SetValue(IconProperty, value);

    public static string? GetDetail(DependencyObject item) => (string?)item.GetValue(DetailProperty);
    public static void SetDetail(DependencyObject item, string? value) => item.SetValue(DetailProperty, value);
}
