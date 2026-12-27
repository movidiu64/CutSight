using CutSight.Desktop.Rendering;

namespace CutSight.Desktop;

/// <summary>
/// The dark and the white look of the window. Everywhere a colour is written as it is in the dark one, in the XAML with
/// <c>{l:Ink '#20252E'}</c> and in code with <see cref="PageParts.Brush(string)"/>. There is one brush for each, which takes the other
/// colour when the theme is changed: whatever is painted with it follows by itself.
/// </summary>
internal static class Palette
{
    private static readonly Dictionary<(Color Dark, bool Path), SolidColorBrush> Brushes = [];

    /// <summary>Those that the rules of <see cref="OnWhite"/> do not meet: the surfaces, one lighter than the other, and words on a strong colour.</summary>
    private static readonly Dictionary<Color, Color> Chosen = new (string Dark, string White)[]
    {
        ("#20252E", "#FFFFFF"), ("#262A33", "#F7F8FA"), ("#1E222A", "#ECEFF3"), ("#1B1F26", "#E6E9EE"), ("#202020", "#F3F4F6"), ("#1A1D23", "#D5D9DF"),
        ("#14181F", "#EDF0F4"), ("#1B212B", "#FFFFFF"), ("#99101319", "#0F1B2A3A"), ("#4A515E", "#C6CCD6"), ("#8A919C", "#A3AAB5"),
        ("#0B5A9B", "#CFE4FA"), ("#0F66AE", "#BBD9F7"),
        ("#000000", "#FFFFFF"), ("#1B1405", "#FFFFFF"), ("#1B0B0A", "#FFFFFF"), ("#0C1622", "#FFFFFF"),
        ("#0FFFFFFF", "#FFFFFF"), ("#15FFFFFF", "#FFFFFF"), ("#33FFFFFF", "#40000000"), ("#4DFFFFFF", "#66000000"), // fields to write in
        ("#4CC2FF", "#0067C0"), ("#47B1E8", "#1A76C6"), ("#42A1D2", "#3183CA"), ("#4FC3F7", "#0078D4"), ("#804FC3F7", "#A00078D4"),
        ("#B31E1E1E", "#FFFFFF"), ("#3A8EE6", "#0067C0"),
    }.ToDictionary(c => Color.Parse(c.Dark), c => Color.Parse(c.White));

    public static bool White { get; private set; }

    /// <summary>After the brushes have their new colours: for what is painted in another way.</summary>
    public static event Action? Changed;

    /// <summary>The brush for a colour of the dark look.</summary>
    public static SolidColorBrush Brush(Color dark) => Brush(dark, path: false);

    /// <summary>The brush for a colour of the 3D view, which looks there as it does in a list.</summary>
    public static SolidColorBrush Brush(Rgb path) => Brush(ColourOf(path), path: true);

    private static SolidColorBrush Brush(Color dark, bool path)
    {
        if (!Brushes.TryGetValue((dark, path), out var brush))
            Brushes[(dark, path)] = brush = new SolidColorBrush(Shown(dark, path));
        return brush;
    }

    public static void Use(bool white)
    {
        if (Application.Current is { } app)
            app.RequestedThemeVariant = white ? Avalonia.Styling.ThemeVariant.Light : Avalonia.Styling.ThemeVariant.Dark; // the controls of the theme
        if (White == white)
            return;
        White = white;
        foreach (var ((dark, path), brush) in Brushes)
            brush.Color = Shown(dark, path);
        Changed?.Invoke();
    }

    private static Color Shown(Color dark, bool path) => !White ? dark : path ? PathOnWhite(dark) : OnWhite(dark);

    private static Color PathOnWhite(Color c) => ColourOf(PaperColours.OnLight(new Rgb(c.R / 255f, c.G / 255f, c.B / 255f)), c.A);

    private static Color ColourOf(Rgb c, byte alpha = 255) => Color.FromArgb(alpha, Part(c.R * 255), Part(c.G * 255), Part(c.B * 255));

    private static byte Part(double value) => (byte)Math.Round(Math.Clamp(value, 0, 255));

    /// <summary>What a colour of the dark look becomes on white.</summary>
    internal static Color OnWhite(Color c)
    {
        if (Chosen.TryGetValue(c, out var chosen))
            return chosen;
        double most = Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0, least = Math.Min(c.R, Math.Min(c.G, c.B)) / 255.0;
        double light = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
        // White laid over dark, for a button or an edge, becomes black laid over white, and a shadow gets weaker.
        if (least == 1 && c.A < 255)
            return Color.FromArgb((byte)(c.A * 0.8), 0, 0, 0);
        if (most == 0)
            return Color.FromArgb((byte)(c.A * 0.35), 0, 0, 0);
        if (most - least < 0.17)
        {
            if (light < 0.3)
                return Color.FromArgb(c.A, 255, 255, 255); // a surface
            if (light < 0.5)
                return c;
            // Words, icons and lines in grey: the lightest becomes the darkest.
            double turned = Math.Max(0.1, 0.12 + (0.95 - light) * 0.85), k = turned / light;
            return Color.FromArgb(c.A, Part(c.R * k - 4), Part(c.G * k), Part(c.B * k + 6));
        }
        // A tint over the surface suits both, and so does a strong colour with white words on it.
        return c.A <= 0xAA || light < 0.45 ? c : PathOnWhite(c);
    }
}

/// <summary>A colour in the XAML, written as it is in the dark look: see <see cref="Palette"/>.</summary>
public sealed class InkExtension
{
    public InkExtension()
    {
    }

    public InkExtension(string colour) => Colour = colour;

    public string Colour { get; set; } = "#FFFFFF";

    public SolidColorBrush ProvideValue() => Palette.Brush(Color.Parse(Colour));
}
