using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CutSight.Desktop;

/// <summary>
/// A window with one of the large cards: the tools and machines, or the settings. It stays open beside the program, over the window that the
/// viewer is in: that is Notepad++ when the viewer is docked, which is another process, so its owner is given by handle.
/// </summary>
internal sealed class CardWindow : Window
{
    private const uint GA_ROOTOWNER = 3;
    private const int GWLP_HWNDPARENT = -8;

    private readonly TopLevel? _viewer;
    private readonly Size _least;
    private double _scale;
    private double[]? _place;

    /// <param name="usual">The size that it opens with, and <paramref name="least"/> the smallest one, both for texts of the usual size.</param>
    /// <param name="place">Left, top, width and height of the last time; null for the middle of the owner.</param>
    /// <param name="scale">The size of the texts.</param>
    public CardWindow(Control card, TopLevel? viewer, Size usual, Size least, double[]? place, double scale)
    {
        (_viewer, _least, _scale) = (viewer, least, scale);
        Content = new LayoutTransformControl { Child = card, LayoutTransform = new ScaleTransform(scale, scale) };
        ShowInTaskbar = false;
        Background = PageParts.Brush("#202020");
        var screens = viewer?.Screens?.All ?? [];
        var screen = (viewer is null ? null : viewer.Screens?.ScreenFromVisual(viewer)) ?? screens.FirstOrDefault();
        double pixels = screen?.Scaling ?? 1;
        var room = screen is null ? new Size(1280, 800) : screen.WorkingArea.Size.ToSize(pixels);
        MinWidth = Math.Min(least.Width * scale, room.Width);
        MinHeight = Math.Min(least.Height * scale, room.Height);
        Width = Math.Min(usual.Width * scale, room.Width);
        Height = Math.Min(usual.Height * scale, room.Height);
        if (place is [var left, var top, var width, var height] && place.All(double.IsFinite) && width >= 200 && height >= 200
            && OnScreen(left + 60, top + 15) && OnScreen(left + width / 2, top + 15)) // its title can be taken hold of
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint((int)(left * pixels), (int)(top * pixels));
            (Width, Height) = (Math.Max(width, MinWidth), Math.Max(height, MinHeight));
        }
        else if (viewer is not null)
        {
            // Over the middle of the viewer, but whole on the screen.
            WindowStartupLocation = WindowStartupLocation.Manual;
            var middle = viewer.PointToScreen(new Point(viewer.Bounds.Width / 2, viewer.Bounds.Height / 2));
            var area = screen?.WorkingArea ?? new PixelRect(0, 0, int.MaxValue, int.MaxValue);
            int wide = (int)(Width * pixels), high = (int)((Height + 32) * pixels);
            Position = new PixelPoint(Math.Clamp(middle.X - wide / 2, area.X, Math.Max(area.X, area.Right - wide)), Math.Clamp(middle.Y - high / 2, area.Y, Math.Max(area.Y, area.Bottom - high)));
        }
        PositionChanged += (_, _) => Remember();
        SizeChanged += (_, _) => Remember();
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape)
                return;
            e.Handled = true;
            Close();
        };

        bool OnScreen(double x, double y) => screens.Any(s => s.Bounds.Contains(new PixelPoint((int)(x * pixels), (int)(y * pixels))));
    }

    /// <summary>Where it is, or was before it was made as large as the screen.</summary>
    public double[]? Place => _place;

    private void Remember()
    {
        if (WindowState == WindowState.Normal && IsVisible)
            _place = [Position.X / DesktopScaling, Position.Y / DesktopScaling, Bounds.Width, Bounds.Height];
    }

    /// <summary>Another size of the texts was chosen: the window grows or shrinks with them, as far as the screen lets it.</summary>
    public void Scale(double scale)
    {
        if (scale == _scale)
            return;
        double by = scale / _scale;
        _scale = scale;
        ((LayoutTransformControl)Content!).LayoutTransform = new ScaleTransform(scale, scale);
        var screen = Screens.ScreenFromWindow(this);
        var room = screen is null ? new Size(1280, 800) : screen.WorkingArea.Size.ToSize(screen.Scaling);
        // The title bar needs its place too.
        var (width, height) = (Math.Min(Bounds.Width * by, room.Width), Math.Min(Bounds.Height * by, room.Height - 32));
        MinWidth = Math.Min(_least.Width * scale, room.Width);
        MinHeight = Math.Min(_least.Height * scale, room.Height - 32);
        if (WindowState != WindowState.Normal)
            return;
        (Width, Height) = (width, height);
        if (screen is null)
            return;
        var area = screen.WorkingArea;
        int wide = (int)(width * screen.Scaling), high = (int)((height + 32) * screen.Scaling);
        Position = new PixelPoint(Math.Clamp(Position.X, area.X, Math.Max(area.X, area.Right - wide)), Math.Clamp(Position.Y, area.Y, Math.Max(area.Y, area.Bottom - high)));
    }

    /// <summary>The card is free for another window.</summary>
    public void Release() => ((LayoutTransformControl)Content!).Child = null;

    /// <summary>Opens it over the viewer.</summary>
    public void Open()
    {
        if (_viewer is Window window)
        {
            Show(window);
            Activate(); // not every Linux desktop gives a new window the keys by itself
            return;
        }
        Show();
        if (OperatingSystem.IsWindows() && _viewer?.TryGetPlatformHandle() is { } own && TryGetPlatformHandle() is { } handle)
            SetWindowLongPtrW(handle.Handle, GWLP_HWNDPARENT, GetAncestor(own.Handle, GA_ROOTOWNER));
    }

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint hwnd, uint flags);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    private static extern nint SetWindowLongPtrW(nint hwnd, int index, nint value);
}
