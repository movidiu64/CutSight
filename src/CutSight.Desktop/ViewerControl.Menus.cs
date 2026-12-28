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
            BarMenu.CloseByButton(button, () => menu.IsOpen);
        }
        _compareMenu.OverlayDismissEventPassThrough = true;
        BarMenu.CloseByButton(CompareButton, () => _compareMenu.IsOpen);
        DxfPopup.OverlayDismissEventPassThrough = true;
        BarMenu.CloseByButton(FileMenuButton, () => DxfPopup.IsOpen);
    }

    private bool CloseCard()
    {
        if (!DxfPopup.IsOpen)
            return false;
        DxfPopup.IsOpen = false;
        return true;
    }
}
