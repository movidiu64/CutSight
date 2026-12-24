using System.IO;
using System.Windows;
using System.Windows.Interop;
using CutSight.Core.Toolpaths;

namespace CutSight.App;

/// <summary>
/// The window with the tools, the machines and the machine setup. It stays open while the program changes: what is shown follows, except what
/// is being typed. Another program shows its own.
/// </summary>
public partial class ViewerControl
{
    private readonly ShopPanel _shop = new();

    /// <summary>The pages to fill again before they are looked at.</summary>
    private readonly HashSet<ShopPage> _shopStale = [];

    private ShopWindow? _shopWindow;
    private (string? Path, ToolUse Use) _shopFor;

    private ToolCard ToolCard => _shop.ToolCard;

    private MachineCard MachineCard => _shop.MachineCard;

    private SetupCard SetupCard => _shop.SetupCard;

    private void SetUpShop()
    {
        _shop.Turned += page => OpenShop(page);
        SetupCard.Applied += ApplySetup;
    }

    private void ToolsButton_Click(object sender, RoutedEventArgs e) => ShopButton(ShopPage.Tools);

    private void MachinesButton_Click(object sender, RoutedEventArgs e) => ShopButton(_shop.Page == ShopPage.Setup && _shopWindow is not null ? ShopPage.Setup : ShopPage.Machines);

    /// <summary>A button of the bar opens its page, and closes the window when that page is there already.</summary>
    private void ShopButton(ShopPage page)
    {
        if (_shopWindow is not null && _shop.Page == page)
            _shopWindow.Close();
        else
            OpenShop(page);
        UpdateShopButtons();
    }

    /// <param name="tool">The tool of the program to show.</param>
    private void OpenShop(ShopPage page, int? tool = null)
    {
        if (tool is not null)
        {
            _editedTool = tool;
            _shopStale.Add(ShopPage.Tools);
        }
        _shop.Open(page);
        if (_shopWindow is null)
        {
            _editedTool = tool;
            foreach (var each in Enum.GetValues<ShopPage>())
                _shopStale.Add(each);
            _shop.Say("");
            var window = new ShopWindow(_shop, (PresentationSource.FromVisual(this) as HwndSource)?.Handle ?? IntPtr.Zero, _settings.ShopPlace, InterfaceScale)
            {
                Topmost = _settings.AlwaysOnTop && Window.GetWindow(this) is { Topmost: true },
            };
            window.Closing += (_, _) =>
            {
                _settings.ShopPlace = window.Place;
                SaveSettings();
            };
            window.Closed += (_, _) =>
            {
                window.Content = null; // the pages are kept for the next time
                _shopWindow = null;
                UpdateShopButtons();
            };
            _shopWindow = window;
            FillShop();
            window.Show();
        }
        else
        {
            FillShop();
            if (_shopWindow.WindowState == WindowState.Minimized)
                _shopWindow.WindowState = WindowState.Normal;
            _shopWindow.Activate();
        }
        UpdateShopButtons();
    }

    private void UpdateShopButtons()
    {
        ToolsButton.IsChecked = _shopWindow is not null && _shop.Page == ShopPage.Tools;
        MachinesButton.IsChecked = _shopWindow is not null && _shop.Page != ShopPage.Tools;
    }

    /// <summary>The program was read again, or it is another one.</summary>
    private void RefreshShop()
    {
        if (_shopWindow is null)
            return;
        bool other = _shopFor != (_textPath, SavedTool.UseOf(_toolpath));
        if (other)
        {
            _editedTool = null;
            _shop.Say("");
        }
        else if (!_shopStale.Contains(ShopPage.Tools))
        {
            ToolCard.Refresh(ToolsOfProgram(), !string.IsNullOrWhiteSpace(_text), _toolpath.InchUnits);
        }
        if (other)
            _shopStale.Add(ShopPage.Tools);
        if (other)
            _shopStale.Add(ShopPage.Machines);
        else if (!MachineCard.Edited && !_shopStale.Contains(ShopPage.Machines))
            ShowMachines(MachineCard.Use);
        if (other || !SetupCard.Edited)
            _shopStale.Add(ShopPage.Setup);
        FillShop();
    }

    /// <summary>Fills the page that is open, if it does not show the program as it is now.</summary>
    private void FillShop()
    {
        _shopFor = (_textPath, SavedTool.UseOf(_toolpath));
        _shop.ProgramText.Text = string.IsNullOrWhiteSpace(_text) ? "" : _textPath is null ? T("Untitled") : Path.GetFileName(_textPath);
        if (_shopWindow is not null)
            _shopWindow.Title = "CutSight – " + (_shop.Page switch { ShopPage.Tools => T("Tools"), ShopPage.Machines => T("Machines"), _ => T("Machine setup") });
        if (_shopStale.Remove(_shop.Page))
        {
            switch (_shop.Page)
            {
                case ShopPage.Tools: ShowTools(_editedTool); break;
                case ShopPage.Machines: ShowMachines(SavedTool.UseOf(_toolpath)); break;
                default: ShowSetup(); break;
            }
        }
        UpdateWriteChecks();
    }
}
