using System.Globalization;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>The machine setup: work offsets, compensation, wire. The viewer fills it and takes its values (ViewerControl.Setup.cs).</summary>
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

    /// <summary>Only what a program of this kind takes; all of it when none is open.</summary>
    internal void ShowFor(ToolUse? use)
    {
        bool lathe = use == ToolUse.Turning;
        WirePanel.IsVisible = use is null or ToolUse.Wire;
        HaasDiameterCheck.IsVisible = use is null or ToolUse.Milling;
        WriteCheck.IsVisible = !lathe;
        WrittenText.IsVisible = lathe;
        WorkX.Text = lathe ? "X Ø" : "X";
        WorkY.IsVisible = !lathe;
        foreach (var (_, _, y, _) in WorkFields())
            y.IsVisible = !lathe;
        var columns = ((Grid)WorkY.Parent!).ColumnDefinitions; // Y, and the gap after it
        columns[3].Width = lathe ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        columns[4].Width = new GridLength(lathe ? 0 : 6);
        CornersTitle.Text = lathe ? T("Nose radius compensation (G41 / G42)") : use == ToolUse.Wire ? T("Wire compensation (G41 / G42)") : T("Cutter compensation (G41 / G42)");
    }

    internal IEnumerable<(int Code, TextBox X, TextBox Y, TextBox Z)> WorkFields() =>
        Enumerable.Range(54, 6).Select(code => (code, this.FindControl<TextBox>($"WorkX{code}")!, this.FindControl<TextBox>($"WorkY{code}")!, this.FindControl<TextBox>($"WorkZ{code}")!));

    internal void Fail(string text)
    {
        ErrorText.Text = text;
        ErrorText.IsVisible = true;
    }

    private string Texts() => string.Join("|", WorkFields().SelectMany(f => new[] { f.X.Text, f.Y.Text, f.Z.Text })
        .Concat([WireDiameterBox.Text, WireGapBox.Text, WireFeedBox.Text, WireRatesBox.Text])
        .Concat(new[] { WireAverageCheck.IsChecked, CornersStraightRadio.IsChecked, HaasDiameterCheck.IsChecked }.Select(c => (c == true).ToString(CultureInfo.InvariantCulture))));

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        foreach (var (_, x, y, z) in WorkFields())
            x.Text = y.Text = z.Text = "";
        if (!WirePanel.IsVisible)
            return;
        WireDiameterBox.Text = "";
        WireGapBox.Text = "0";
        WireFeedBox.Text = "3";
        WireAverageCheck.IsChecked = true;
        WireRatesBox.Text = "";
    }

    internal void Apply_Click(object sender, RoutedEventArgs e) => Applied?.Invoke();
}
