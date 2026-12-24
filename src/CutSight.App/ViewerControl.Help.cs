using System.Diagnostics;
using System.Windows;
using CutSight.Core.Editing;
using CutSight.Core.Toolpaths;

namespace CutSight.App;

/// <summary>The help, as a page of the panel on the right: the program stays in sight, and an example can be put into it.</summary>
public partial class ViewerControl
{
    private const string Guide = "https://movidiu64.github.io/CutSight/";

    private readonly HelpPage _help = new();

    private void SetUpHelp()
    {
        _help.Copied += text =>
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                SelectionStatus.Text = T("The clipboard is in use by another program. Try again.");
                return false;
            }
        };
        _help.Put += setting =>
        {
            if (CanWrite)
                Write(SettingsComments.Set(_text!, _toolpath.Dialect, [setting]));
        };
        _help.Opened += kind =>
        {
            if (kind is SettingsKind.Stock or SettingsKind.Fixture or SettingsKind.Zeros)
                OpenSetup(kind == SettingsKind.Stock ? SetupStep.Stock : kind == SettingsKind.Fixture ? SetupStep.Fixture : SetupStep.Zero);
            else
                OpenShop(kind == SettingsKind.Tools ? ShopPage.Tools : kind == SettingsKind.Machine ? ShopPage.Machines : ShopPage.Setup);
        };
        _help.WritesAll += () => WriteAllItem_Click(this, new RoutedEventArgs());
        _help.Web += page => Process.Start(new ProcessStartInfo(Guide + (Core.Languages.Language.Current == Core.Languages.Language.Romanian ? "ro/" : "") + page) { UseShellExecute = true })?.Dispose();
    }

    private void Help_Click(object sender, RoutedEventArgs e) => ToggleHelp();

    private void ToggleHelp()
    {
        if (_side == SidePageKind.Help && _page == PanelPage.Properties && InfoPanel.Visibility == Visibility.Visible)
        {
            CloseSide();
        }
        else
        {
            _help.Open(ProgramOfHelp());
            OpenSide(SidePageKind.Help);
        }
        UpdateSideButtons();
        ViewHost.Focus();
    }

    /// <summary>The program changed: its own comments are told beside the examples.</summary>
    private void FollowHelp()
    {
        if (_side == SidePageKind.Help)
            _help.Follow(ProgramOfHelp());
    }

    private HelpProgram ProgramOfHelp() => new(string.IsNullOrWhiteSpace(_text) ? null : SavedTool.UseOf(_toolpath), _toolpath.Dialect, _toolpath.InchUnits,
        CanWrite, _text is { } text ? SettingsComments.Of(text) : []);
}
