using System.Globalization;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>The machine setup: compensation, and the feeds of the wire. The viewer fills it and takes its values (ViewerControl.Setup.cs).</summary>
public partial class SetupCard : UserControl
{
    private string _shown = "";

    public SetupCard() => InitializeComponent();

    internal event Action? Applied;

    /// <summary>Something was changed since <see cref="Shown"/>.</summary>
    internal bool Edited => Texts() != _shown;

    /// <summary>The fields stand as the viewer has them.</summary>
    internal void Shown()
    {
        _shown = Texts();
        ErrorText.IsVisible = false;
    }

    /// <summary>The wire is to be changed, in Tools.</summary>
    internal event Action? WireWanted;

    /// <summary>The page of the zero points is to be opened.</summary>
    internal event Action? ZeroWanted;

    /// <summary>Only what a program of this kind takes; all of it when none is open.</summary>
    /// <param name="wire">The wire that holds, in words.</param>
    internal void ShowFor(ToolUse? use, string wire)
    {
        bool forWire = use is null or ToolUse.Wire;
        // Only what is about the wire can stand in the program.
        WirePanel.IsVisible = WriteCheck.IsVisible = ClearButton.IsVisible = forWire;
        WireText.Text = wire;
        HaasDiameterCheck.IsVisible = use is null or ToolUse.Milling;
        WireButton.IsEnabled = ZeroButton.IsEnabled = use is not null; // both are set for an open program
        CornersTitle.Text = use == ToolUse.Turning ? T("Nose radius compensation (G41 / G42)") : use == ToolUse.Wire ? T("Wire compensation (G41 / G42)") : T("Cutter compensation (G41 / G42)");
    }

    internal void Fail(string text)
    {
        ErrorText.Text = text;
        ErrorText.IsVisible = true;
    }

    private string Texts() => string.Join("|", new[] { WireFeedBox.Text, WireRatesBox.Text }
        .Concat(new[] { WireAverageCheck.IsChecked, CornersStraightRadio.IsChecked, HaasDiameterCheck.IsChecked }.Select(c => (c == true).ToString(CultureInfo.InvariantCulture))));

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        WireFeedBox.Text = "3";
        WireAverageCheck.IsChecked = true;
        WireRatesBox.Text = "";
    }

    private void Wire_Click(object sender, RoutedEventArgs e) => WireWanted?.Invoke();

    private void Zero_Click(object sender, RoutedEventArgs e) => ZeroWanted?.Invoke();

    internal void Apply_Click(object sender, RoutedEventArgs e) => Applied?.Invoke();
}
