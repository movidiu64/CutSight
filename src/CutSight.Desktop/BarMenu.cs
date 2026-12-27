namespace CutSight.Desktop;

/// <summary>What the menus of the bar show besides the text of an item (drawn by the styles in MenuStyles.axaml).</summary>
public sealed class BarMenu
{
    /// <summary>Outline drawn in front of the item, on a 16 × 16 field.</summary>
    public static readonly AttachedProperty<Geometry?> IconProperty = AvaloniaProperty.RegisterAttached<BarMenu, Control, Geometry?>("Icon");

    /// <summary>A few words under the item: what it does.</summary>
    public static readonly AttachedProperty<string?> DetailProperty = AvaloniaProperty.RegisterAttached<BarMenu, Control, string?>("Detail");

    /// <summary>The keys that do the same, or another short text at the end of the item.</summary>
    public static readonly AttachedProperty<string?> KeysProperty = AvaloniaProperty.RegisterAttached<BarMenu, Control, string?>("Keys");

    public static Geometry? GetIcon(Control item) => item.GetValue(IconProperty);
    public static void SetIcon(Control item, Geometry? value) => item.SetValue(IconProperty, value);

    public static string? GetDetail(Control item) => item.GetValue(DetailProperty);
    public static void SetDetail(Control item, string? value) => item.SetValue(DetailProperty, value);

    public static string? GetKeys(Control item) => item.GetValue(KeysProperty);
    public static void SetKeys(Control item, string? value) => item.SetValue(KeysProperty, value);

    /// <summary>A click on the button of an open menu only closes it; it would open it again at once.</summary>
    internal static void CloseByButton(Control button, Func<bool> isOpen) =>
        button.AddHandler(InputElement.PointerPressedEvent, (_, press) => press.Handled |= isOpen(), RoutingStrategies.Tunnel);
}
