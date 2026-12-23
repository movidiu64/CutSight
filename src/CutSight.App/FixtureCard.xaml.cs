using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using CutSight.Core;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.App;

/// <summary>The vise and the clamps from a few sizes, and the STL of a fixture.</summary>
public partial class FixtureCard : UserControl
{
    /// <summary>A clamp as it is typed.</summary>
    internal sealed class ClampRow
    {
        public string X1 { get; set; } = "";
        public string X2 { get; set; } = "";
        public string Y1 { get; set; } = "";
        public string Y2 { get; set; } = "";
        public string Z1 { get; set; } = "";
        public string Z2 { get; set; } = "";

        public static ClampRow From(StockBox clamp) => new()
        {
            X1 = N(clamp.Min.X), X2 = N(clamp.Max.X), Y1 = N(clamp.Min.Y), Y2 = N(clamp.Max.Y), Z1 = N(clamp.Min.Z), Z2 = N(clamp.Max.Z),
        };

        /// <summary>The clamp, its corners in any order; null when a number is missing or it has no size.</summary>
        public StockBox? Clamp()
        {
            if (Number(X1) is not { } x1 || Number(X2) is not { } x2 || Number(Y1) is not { } y1 || Number(Y2) is not { } y2
                || Number(Z1) is not { } z1 || Number(Z2) is not { } z2)
                return null;
            var clamp = new StockBox(new Vec3(Math.Min(x1, x2), Math.Min(y1, y2), Math.Min(z1, z2)), new Vec3(Math.Max(x1, x2), Math.Max(y1, y2), Math.Max(z1, z2)));
            return clamp.IsValid ? clamp : null;
        }
    }

    private readonly ObservableCollection<ClampRow> _clamps = [];
    private StockBox? _stock;

    public FixtureCard()
    {
        InitializeComponent();
        ClampList.ItemsSource = _clamps;
        _clamps.CollectionChanged += (_, _) => ClampHeads.Visibility = _clamps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The vise and the clamps to use from now on.</summary>
    public event Action<SimpleFixture>? Applied;

    /// <summary>Copy these as comments; the answer is why it did not work, or null.</summary>
    public event Func<SimpleFixture, string?>? Copied;

    /// <summary>The STL is to be chosen (true) or taken away.</summary>
    public event Action<bool>? StlChanged;

    /// <param name="fixture">The vise and the clamps set in the viewer.</param>
    /// <param name="stl">The STL set in the viewer.</param>
    /// <param name="stock">The stock shown, for the first numbers of a vise and of a new clamp.</param>
    /// <param name="fromProgram">The program has a fixture of its own, which wins.</param>
    public void Show(SimpleFixture fixture, string? stl, StockBox? stock, bool fromProgram)
    {
        _stock = stock;
        FromProgramText.Visibility = fromProgram ? Visibility.Visible : Visibility.Collapsed;
        var vise = fixture.Vise;
        ViseCheck.IsChecked = vise is not null;
        AlongXRadio.IsChecked = vise?.AlongX == true;
        AlongYRadio.IsChecked = vise?.AlongX != true;
        TopBox.Text = vise is null ? "" : N(vise.Top);
        WidthBox.Text = vise is null ? "" : N(vise.Width);
        ThicknessBox.Text = vise is null ? "" : N(vise.Thickness);
        CentreBox.Text = vise?.Centre is double centre ? N(centre) : "";
        _clamps.Clear();
        foreach (var clamp in fixture.Clamps)
            _clamps.Add(ClampRow.From(clamp));
        ShowStl(stl);
        ErrorText.Visibility = Visibility.Collapsed;
    }

    public void ShowStl(string? path) => StlPath.Text = path ?? "";

    private void AddClamp_Click(object sender, RoutedEventArgs e)
    {
        // On the left edge: 10 mm on the stock, 15 mm above it, each further one behind the last.
        var stock = _stock ?? new StockBox(new Vec3(0, 0, -20), new Vec3(100, 100, 0));
        double x = Math.Round(stock.Min.X), y = Math.Round(stock.Min.Y) + 10 + 40 * _clamps.Count;
        _clamps.Add(ClampRow.From(new StockBox(new Vec3(x - 30, y, Math.Floor(stock.Min.Z)), new Vec3(x + 10, y + 25, Math.Ceiling(stock.Max.Z) + 15))));
    }

    private void RemoveClamp_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ClampRow row)
            _clamps.Remove(row);
    }

    private void BrowseStl_Click(object sender, RoutedEventArgs e) => StlChanged?.Invoke(true);

    private void ClearStl_Click(object sender, RoutedEventArgs e) => StlChanged?.Invoke(false);

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Typed() is { } fixture)
            Applied?.Invoke(fixture);
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (Typed() is not { } fixture)
            return;
        if (fixture.IsEmpty)
            Fail(T("There is no vise and no clamp here to copy."));
        else if (Copied?.Invoke(fixture) is { } why)
            Fail(why);
    }

    /// <summary>What is typed, or null (and a message) when something is missing.</summary>
    private SimpleFixture? Typed()
    {
        ErrorText.Visibility = Visibility.Collapsed;
        Vise? vise = null;
        if (ViseCheck.IsChecked == true)
        {
            double? centre = Number(CentreBox.Text);
            vise = Number(TopBox.Text) is { } top && Number(WidthBox.Text) is { } width && Number(ThicknessBox.Text) is { } thickness
                ? new Vise(AlongXRadio.IsChecked == true, top, width, thickness, centre) : null;
            if (vise is not { IsValid: true } || (centre is null && !string.IsNullOrWhiteSpace(CentreBox.Text)))
            {
                Fail(T("The vise needs the top of its jaws, their width and their thickness; the middle may be empty."));
                return null;
            }
        }
        var clamps = _clamps.Select(c => c.Clamp()).ToList();
        if (clamps.IndexOf(null) is >= 0 and var wrong)
        {
            Fail(T($"Clamp {wrong + 1} needs six numbers, two different ones for each axis."));
            return null;
        }
        return new SimpleFixture(vise, [.. clamps.OfType<StockBox>()]);
    }

    private void Fail(string text)
    {
        ErrorText.Text = text;
        ErrorText.Visibility = Visibility.Visible;
    }

    private static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static double? Number(string text) =>
        double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : null;
}
