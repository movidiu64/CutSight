using System.Windows;
using System.Windows.Controls;

namespace CutSight.App;

/// <summary>
/// The pages with something to set, in place of the properties: the setup, the section, an edit, the templates, the display, the comparison, the help. One is
/// open at a time, and it stays while other pages of the panel are looked at.
/// </summary>
public partial class ViewerControl
{
    private enum SidePageKind { None, Setup, Section, Edit, Templates, Display, Compare, Help }

    private SidePageKind _side;

    private FrameworkElement? PageOf(SidePageKind kind) => kind switch
    {
        SidePageKind.Setup => _setup,
        SidePageKind.Section => _sectionPage,
        SidePageKind.Edit => _edit,
        SidePageKind.Templates => _templates,
        SidePageKind.Display => _display,
        SidePageKind.Compare => _compare,
        SidePageKind.Help => _help,
        _ => null,
    };

    private void SetUpSidePages()
    {
        SetUpSectionPage();
        SetUpEditPage();
        SetUpComparePage();
        SetUpHelp();
        _display.Changed += UseDisplay;
        foreach (var page in new SidePage[] { _sectionPage, _edit, _templates, _display, _help })
            page.Closed += CloseSide;
        _compare.Closed += StopComparing;
    }

    private void OpenSide(SidePageKind kind)
    {
        if (_side != kind)
            LeaveSide();
        _side = kind;
        if (kind == SidePageKind.Compare)
            _compare.Use(_toolpath.InchUnits);
        SideHost.Content = PageOf(kind);
        ShowPage(PanelPage.Properties);
        UpdateSideButtons();
        UpdateViewCursor();
        View.InvalidateVisual();
    }

    private void CloseSide()
    {
        if (_side == SidePageKind.None)
            return;
        LeaveSide();
        SideHost.Content = null;
        if (_page == PanelPage.Properties)
            ShowPage(PanelPage.Properties);
        UpdateSideButtons();
        UpdateViewCursor();
        View.InvalidateVisual();
    }

    private void LeaveSide()
    {
        var left = _side;
        _side = SidePageKind.None;
        if (left == SidePageKind.Setup)
            CloseSetup();
        else if (left == SidePageKind.Edit)
            CloseEdit();
    }

    private void UpdateSideButtons()
    {
        StockSetupButton.IsChecked = _side == SidePageKind.Setup;
        DisplayButton.IsChecked = _side == SidePageKind.Display;
        HelpButton.IsChecked = _side == SidePageKind.Help;
    }
}
