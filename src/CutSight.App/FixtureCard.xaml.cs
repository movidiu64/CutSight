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

        /// <summary>A round clamp, as only a comment gives it: it stays one while it is as wide in X as in Y.</summary>
        private bool Round { get; init; }

        public static ClampRow From(StockBox clamp) => new()
        {
            X1 = N(clamp.Min.X), X2 = N(clamp.Max.X), Y1 = N(clamp.Min.Y), Y2 = N(clamp.Max.Y), Z1 = N(clamp.Min.Z), Z2 = N(clamp.Max.Z),
            Round = clamp.Shape == StockShape.Cylinder,
        };

        /// <summary>The clamp, its corners in any order; null when a number is missing or it has no size.</summary>
        public StockBox? Clamp()
        {
            if (Number(X1) is not { } x1 || Number(X2) is not { } x2 || Number(Y1) is not { } y1 || Number(Y2) is not { } y2
                || Number(Z1) is not { } z1 || Number(Z2) is not { } z2)
                return null;
            var clamp = new StockBox(new Vec3(Math.Min(x1, x2), Math.Min(y1, y2), Math.Min(z1, z2)), new Vec3(Math.Max(x1, x2), Math.Max(y1, y2), Math.Max(z1, z2)));
            if (Round && Math.Abs(clamp.Size.X - clamp.Size.Y) < 0.002)
                clamp = StockBox.Cylinder(Math.Round((x1 + x2) / 2, 4), Math.Round((y1 + y2) / 2, 4), clamp.Size.X, clamp.Min.Z, clamp.Max.Z);
            return clamp.IsValid ? clamp : null;
        }
    }

    private readonly ObservableCollection<ClampRow> _clamps = [];
    private StockBox? _stock;
    private bool _lathe;

    public FixtureCard()
    {
        InitializeComponent();
        ClampList.ItemsSource = _clamps;
        _clamps.CollectionChanged += (_, _) => ClampHeads.Visibility = _clamps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The vise and the clamps to use from now on.</summary>
    public event Action<SimpleFixture>? Applied;

    /// <summary>The STL is to be chosen (true) or taken away.</summary>
    public event Action<bool>? StlChanged;

    /// <param name="lathe">A chuck and a tailstock instead of the vise, the clamps and the STL.</param>
    /// <param name="fixture">The vise and the clamps to show: those of the program or those set in the viewer.</param>
    /// <param name="stl">The STL set in the viewer.</param>
    /// <param name="stock">The stock shown, for the first numbers of a vise and of a new clamp.</param>
    public void Show(SimpleFixture fixture, string? stl, StockBox? stock, bool lathe)
    {
        (_stock, _lathe) = (stock, lathe);
        LatheFields.Visibility = lathe ? Visibility.Visible : Visibility.Collapsed;
        MillFields.Visibility = lathe ? Visibility.Collapsed : Visibility.Visible;
        CardTitle.Text = lathe ? T("Chuck and tailstock") : T("Vise and clamps");
        ShowLathe(fixture, stock);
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

    /// <summary>Those of the program; for a new one sizes to begin with, which are to be put right.</summary>
    private void ShowLathe(SimpleFixture fixture, StockBox? bar)
    {
        var (chuck, tail) = (fixture.Chuck, fixture.Tailstock);
        (ChuckCheck.IsChecked, TailCheck.IsChecked) = (chuck is not null, tail is not null);
        double back = bar is null ? -100 : Math.Ceiling(bar.Min.Z);
        chuck ??= new Chuck(160, back + 5, 30, 110);
        tail ??= new Tailstock(0, 60, 35);
        (ChuckDiameterBox.Text, ChuckFaceBox.Text) = (N(chuck.Diameter), N(chuck.Face));
        JawLengthBox.Text = chuck.JawLength is double length ? N(length) : "";
        JawDiameterBox.Text = chuck.JawDiameter is double jaws ? N(jaws) : "";
        (TailFaceBox.Text, TailDiameterBox.Text, TailLengthBox.Text) = (N(tail.Rest), N(tail.Diameter), N(tail.Length));
    }

    private SimpleFixture? TypedLathe()
    {
        Chuck? chuck = null;
        Tailstock? tail = null;
        if (ChuckCheck.IsChecked == true)
        {
            var (length, jaws) = (Number(JawLengthBox.Text), Number(JawDiameterBox.Text));
            chuck = Number(ChuckDiameterBox.Text) is { } diameter && Number(ChuckFaceBox.Text) is { } face ? new Chuck(diameter, face, length, jaws) : null;
            if (chuck is not { IsValid: true } || (length is null && !string.IsNullOrWhiteSpace(JawLengthBox.Text)) || (jaws is null && !string.IsNullOrWhiteSpace(JawDiameterBox.Text)))
            {
                Fail(T("The chuck needs its diameter and the end of its jaws; jaws with a diameter of their own also how far they stand out."));
                return null;
            }
        }
        if (TailCheck.IsChecked == true)
        {
            tail = Number(TailFaceBox.Text) is { } rest && Number(TailDiameterBox.Text) is { } body && Number(TailLengthBox.Text) is { } point ? new Tailstock(rest, body, point) : null;
            if (tail is not { IsValid: true })
            {
                Fail(T("The tailstock needs the face of the part, the diameter of its body and the way from that face to the body."));
                return null;
            }
        }
        return SimpleFixture.None with { Chuck = chuck, Tailstock = tail };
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

    internal void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Typed() is { } fixture)
            Applied?.Invoke(fixture);
    }

    /// <summary>What is typed, or null (and a message) when something is missing.</summary>
    private SimpleFixture? Typed()
    {
        ErrorText.Visibility = Visibility.Collapsed;
        if (_lathe)
            return TypedLathe();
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
