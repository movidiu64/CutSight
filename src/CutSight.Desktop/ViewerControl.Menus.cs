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
        StockFilePopup.OverlayDismissEventPassThrough = true;
        BarMenu.CloseByButton(FileMenuButton, () => DxfPopup.IsOpen || StockFilePopup.IsOpen);
        SetUpStockFile();
    }

    private bool CloseCard()
    {
        if (!DxfPopup.IsOpen && !StockFilePopup.IsOpen)
            return false;
        DxfPopup.IsOpen = StockFilePopup.IsOpen = false;
        return true;
    }
}
