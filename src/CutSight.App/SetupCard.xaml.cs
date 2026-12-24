using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace CutSight.App;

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
        ErrorText.Visibility = Visibility.Collapsed;
    }

    internal IEnumerable<(int Code, TextBox X, TextBox Y, TextBox Z)> WorkFields() =>
        Enumerable.Range(54, 6).Select(code => (code, (TextBox)FindName($"WorkX{code}"), (TextBox)FindName($"WorkY{code}"), (TextBox)FindName($"WorkZ{code}")));

    internal void Fail(string text)
    {
        ErrorText.Text = text;
        ErrorText.Visibility = Visibility.Visible;
    }

    private string Texts() => string.Join("|", WorkFields().SelectMany(f => new[] { f.X.Text, f.Y.Text, f.Z.Text })
        .Concat([WireDiameterBox.Text, WireGapBox.Text, WireFeedBox.Text, WireRatesBox.Text])
        .Concat(new[] { WireAverageCheck.IsChecked, CornersStraightRadio.IsChecked, HaasDiameterCheck.IsChecked }.Select(c => (c == true).ToString(CultureInfo.InvariantCulture))));

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        foreach (var (_, x, y, z) in WorkFields())
            x.Text = y.Text = z.Text = "";
        WireDiameterBox.Text = "";
        WireGapBox.Text = "0";
        WireFeedBox.Text = "3";
        WireAverageCheck.IsChecked = true;
        WireRatesBox.Text = "";
    }

    internal void Apply_Click(object sender, RoutedEventArgs e) => Applied?.Invoke();
}
