namespace CutSight.Desktop;

internal enum ShopPage
{
    Tools,
    Machines,
    Setup,
}

/// <summary>What the shop has, in one window with a page for each: the tools, the machines, the setup of the machine.</summary>
public partial class ShopPanel : UserControl
{
    public ShopPanel() => InitializeComponent();

    internal ShopPage Page { get; private set; }

    /// <summary>Another page is wanted.</summary>
    internal event Action<ShopPage>? Turned;

    internal void Open(ShopPage page)
    {
        if (page != Page)
            Say("");
        Page = page;
        (ToolsTab.IsChecked, MachinesTab.IsChecked, SetupTab.IsChecked) = (page == ShopPage.Tools, page == ShopPage.Machines, page == ShopPage.Setup);
        ToolCard.IsVisible = page == ShopPage.Tools;
        MachineCard.IsVisible = page == ShopPage.Machines;
        SetupCard.IsVisible = page == ShopPage.Setup;
    }

    /// <summary>What a button did, under the page.</summary>
    internal void Say(string text) => ToolTip.SetTip(SaidText, SaidText.Text = text);

    private void Tab_Click(object sender, RoutedEventArgs e) =>
        Turned?.Invoke(MachinesTab.IsChecked == true ? ShopPage.Machines : SetupTab.IsChecked == true ? ShopPage.Setup : ShopPage.Tools);
}
