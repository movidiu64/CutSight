using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace CutSight.App;

/// <summary>
/// The 3D view is drawn only when something changes. Windows can drop its picture meanwhile: the window minimised for long,
/// the screen off, the session locked. WPF then shows black there until the next drawing, so the view is drawn again when the
/// window is back.
/// </summary>
public partial class ViewerControl
{
    private readonly DispatcherTimer _redrawTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
    private (bool Shown, bool Used, bool Kept) _picture = (true, true, true);
    private int _redraws;

    private void KeepPicture()
    {
        _redrawTimer.Tick += (_, _) =>
        {
            var (shown, used) = LookAtWindow();
            var now = (Shown: shown, Used: used, Kept: PictureKept());
            if ((now.Shown && !_picture.Shown) || (now.Used && !_picture.Used) || (now.Kept && !_picture.Kept))
                _redraws = 3; // the graphics card may take a moment to be ready again
            _picture = now;
            if (now.Shown && now.Kept && _redraws > 0)
            {
                _redraws--;
                View.InvalidateVisual();
            }
        };
        _redrawTimer.Start();
    }

    /// <summary>The panel came back or was moved: its picture is drawn at once, without waiting for the next look.</summary>
    internal void Redraw()
    {
        if (!_settings.Temporary)
            View.InvalidateVisual();
    }

    /// <summary>Whether the window the viewer is in (that of Notepad++, or its own) is not minimised, and whether it is the one in use.</summary>
    private (bool Shown, bool Used) LookAtWindow()
    {
        if (PresentationSource.FromVisual(this) is not HwndSource { IsDisposed: false } source)
            return (false, false);
        const uint root = 2, rootOwner = 3;
        IntPtr window = GetAncestor(source.Handle, root), used = GetForegroundWindow();
        return (!IsIconic(window), window == used || (used != IntPtr.Zero && GetAncestor(used, rootOwner) == window));
    }

    /// <summary>False while Windows has taken away what WPF shows of the 3D view.</summary>
    private bool PictureKept()
    {
        return ImageIn(VisualTreeHelper.GetDrawing(View)) is not { IsFrontBufferAvailable: false };

        static D3DImage? ImageIn(Drawing? drawing) => drawing switch
        {
            ImageDrawing image => image.ImageSource as D3DImage,
            DrawingGroup group => group.Children.Select(ImageIn).FirstOrDefault(i => i is not null),
            _ => null,
        };
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint which);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hwnd);
}
