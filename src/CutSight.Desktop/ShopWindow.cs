using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CutSight.Desktop;

/// <summary>
/// The window of the tools, the machines and the machine setup. It stays open beside the program, over the window that the viewer is in: that is
/// Notepad++ when the viewer is docked, which is another process, so its owner is given by handle.
/// </summary>
internal sealed class ShopWindow : Window
{
    private const uint GA_ROOTOWNER = 3;
    private const int GWLP_HWNDPARENT = -8;

    private readonly TopLevel? _viewer;
    private double[]? _place;

    /// <param name="place">Left, top, width and height of the last time; null for the middle of the owner.</param>
    /// <param name="scale">The size of the texts.</param>
    public ShopWindow(ShopPanel panel, TopLevel? viewer, double[]? place, double scale)
    {
        _viewer = viewer;
        Content = new LayoutTransformControl { Child = panel, LayoutTransform = new ScaleTransform(scale, scale) };
        ShowInTaskbar = false;
        Background = PageParts.Brush("#202020");
        var screens = viewer?.Screens?.All ?? [];
        var screen = (viewer is null ? null : viewer.Screens?.ScreenFromVisual(viewer)) ?? screens.FirstOrDefault();
        double pixels = screen?.Scaling ?? 1;
        var room = screen is null ? new Size(1280, 800) : screen.WorkingArea.Size.ToSize(pixels);
        MinWidth = Math.Min(820 * scale, room.Width);
        MinHeight = Math.Min(420 * scale, room.Height);
        Width = Math.Min(1010 * scale, room.Width);
        Height = Math.Min(710 * scale, room.Height);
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

    /// <summary>The pages are free for another window.</summary>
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
