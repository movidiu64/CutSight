using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace CutSight.App;

/// <summary>
/// The window of the tools, the machines and the machine setup. It stays open beside the program, over the window that the viewer is in: that is
/// Notepad++ when the viewer is docked, which is another process, so its owner is given by handle.
/// </summary>
internal sealed class ShopWindow : Window
{
    private const uint GA_ROOTOWNER = 3;

    /// <param name="place">Left, top, width and height of the last time; null for the middle of the owner.</param>
    /// <param name="scale">The size of the texts.</param>
    public ShopWindow(ShopPanel panel, IntPtr viewer, double[]? place, double scale)
    {
        Content = panel;
        ShowInTaskbar = false;
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        MinWidth = Math.Min(820 * scale, SystemParameters.WorkArea.Width);
        MinHeight = Math.Min(420 * scale, SystemParameters.WorkArea.Height);
        Width = Math.Min(1010 * scale, SystemParameters.WorkArea.Width);
        Height = Math.Min(710 * scale, SystemParameters.WorkArea.Height);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (place is [var left, var top, var width, var height] && place.All(double.IsFinite) && width >= 200 && height >= 200
            && screen.Contains(new Point(left + 60, top + 15)) && screen.Contains(new Point(left + width / 2, top + 15))) // its title can be taken hold of
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            (Left, Top, Width, Height) = (left, top, Math.Min(width, screen.Width), Math.Min(height, screen.Height));
        }
        if (viewer != IntPtr.Zero)
            new WindowInteropHelper(this).Owner = GetAncestor(viewer, GA_ROOTOWNER);
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape)
                return;
            e.Handled = true;
            Close();
        };
    }

    public double[] Place => [RestoreBounds.Left, RestoreBounds.Top, RestoreBounds.Width, RestoreBounds.Height];

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
}
