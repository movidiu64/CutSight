using Avalonia.Controls.Primitives;

namespace CutSight.Desktop;

/// <summary>The menus and cards that open from the bar: a click beside them closes them and does what it is on, as everywhere in Windows.</summary>
public partial class ViewerControl
{
    private void SetUpMenus()
    {
        foreach (var button in new[] { FileMenuButton, EditMenuButton, ControlMenuButton })
        {
            var menu = (MenuFlyout)button.Flyout!;
            menu.OverlayDismissEventPassThrough = true;
            CloseOnly(button, () => menu.IsOpen);
        }
        _compareMenu.OverlayDismissEventPassThrough = true;
        CloseOnly(CompareButton, () => _compareMenu.IsOpen);
        SettingsPopup.OverlayDismissEventPassThrough = true;
        CloseOnly(SettingsButton, () => SettingsPopup.IsOpen);
        DxfPopup.OverlayDismissEventPassThrough = true;
        CloseOnly(FileMenuButton, () => DxfPopup.IsOpen);

        // On its own button the click only closes; it would open it again at once.
        static void CloseOnly(Control button, Func<bool> isOpen) => button.AddHandler(PointerPressedEvent, (_, press) => press.Handled |= isOpen(), RoutingStrategies.Tunnel);
    }

    private bool CloseCard()
    {
        if (!SettingsPopup.IsOpen && !DxfPopup.IsOpen)
            return false;
        SettingsPopup.IsOpen = DxfPopup.IsOpen = false;
        return true;
    }
}
