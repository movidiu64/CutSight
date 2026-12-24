using System.Windows;
using System.Windows.Controls;

namespace CutSight.App;

/// <summary>
/// The panel on the right follows what you do: the operation that is chosen, the program's summary, its messages, measuring, the wire.
/// Starting a tool (measuring, the wire panel) brings its page; leaving it goes back to the page before.
/// The tabs on top go to any page that is there.
/// </summary>
public partial class ViewerControl
{
    private enum PanelPage { Properties, Info, Messages, Measure, Wire }

    private PanelPage _page = PanelPage.Properties;
    private PanelPage _pageBeforeTool = PanelPage.Properties;

    private void ShowPage(PanelPage page)
    {
        _page = page;
        PropertiesPage.Visibility = page == PanelPage.Properties && _side == SidePageKind.None ? Visibility.Visible : Visibility.Collapsed;
        SideHost.Visibility = page == PanelPage.Properties && _side != SidePageKind.None ? Visibility.Visible : Visibility.Collapsed;
        InfoPage.Visibility = page == PanelPage.Info ? Visibility.Visible : Visibility.Collapsed;
        MessagesPage.Visibility = page == PanelPage.Messages ? Visibility.Visible : Visibility.Collapsed;
        MeasurePage.Visibility = page == PanelPage.Measure ? Visibility.Visible : Visibility.Collapsed;
        WirePage.Visibility = page == PanelPage.Wire ? Visibility.Visible : Visibility.Collapsed;
        PropertiesTab.IsChecked = page == PanelPage.Properties;
        InfoTab.IsChecked = page == PanelPage.Info;
        MessagesTab.IsChecked = page == PanelPage.Messages;
        MeasureTab.IsChecked = page == PanelPage.Measure;
        WireTab.IsChecked = page == PanelPage.Wire;
        WireToggle.IsChecked = page == PanelPage.Wire;
        if (InfoPanel.Visibility != Visibility.Visible)
            SetInfoFolded(false);
        UpdateNextStep();
        UpdateInfoSize();
    }

    /// <summary>A tool's page comes up; the page shown before is remembered for when the tool ends.</summary>
    private void OpenToolPage(PanelPage page)
    {
        if (_page is not (PanelPage.Measure or PanelPage.Wire))
            _pageBeforeTool = _page;
        ShowPage(page);
    }

    /// <summary>A tool ended: back to the page before it, if its page is still the one shown.</summary>
    private void CloseToolPage(PanelPage page)
    {
        if (_page == page)
            ShowPage(_pageBeforeTool);
    }

    /// <summary>The error / warning count in the bar: shows the messages, and hides the panel if they are shown.</summary>
    private void Pill_Click(object sender, RoutedEventArgs e)
    {
        if (InfoPanel.Visibility == Visibility.Visible && _page == PanelPage.Messages)
        {
            SetInfoFolded(true);
        }
        else
        {
            ShowPage(PanelPage.Messages);
            InfoToggle.IsChecked = true;
        }
        SaveSettings();
        ViewHost.Focus();
    }

    private void PanelTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<PanelPage>(tag, out var page))
        {
            // The page of measuring is there to measure: it turns the tool on.
            if (page == PanelPage.Measure && MeasureButton.IsChecked != true)
            {
                MeasureButton.IsChecked = true;
                MeasureButton_Click(this, e);
            }
            else
            {
                ShowPage(page);
            }
        }
        ViewHost.Focus();
    }

    /// <summary>The Messages tab tells how many errors and warnings there are.</summary>
    private void UpdateMessagesTab(int errors, int warnings)
    {
        MessagesTab.Content = T("Messages") + (errors > 0 ? $"  ⛔ {errors}" : "") + (warnings > 0 ? $"  ⚠ {warnings}" : "");
    }
}
