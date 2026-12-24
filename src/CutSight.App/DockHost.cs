using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace CutSight.App;

/// <summary>
/// Hosts the viewer as a child window of the Notepad++ panel whose handle came with --dock.
/// The plugin resizes the child when the panel changes size; a timer also follows the
/// panel's size and closes the viewer when the panel (or Notepad++) is gone.
/// </summary>
internal sealed class DockHost
{
    private const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPCHILDREN = 0x02000000, WS_CLIPSIBLINGS = 0x04000000;
    private const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;

    private readonly IntPtr _parent;
    private readonly HwndSource _source;
    private readonly ViewerControl _viewer;
    private readonly DispatcherTimer _watch;

    public DockHost(IntPtr parent, ViewerControl viewer)
    {
        _parent = parent;
        _viewer = viewer;
        GetClientRect(parent, out var rc);
        bool room = rc.Right > rc.Left && rc.Bottom > rc.Top; // none while Notepad++ is minimised

        var parameters = new HwndSourceParameters("CutSight")
        {
            ParentWindow = parent,
            WindowStyle = WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
            PositionX = 0,
            PositionY = 0,
            Width = room ? rc.Right - rc.Left : 1000,
            Height = room ? rc.Bottom - rc.Top : 700,
        };
        _source = new HwndSource(parameters)
        {
            SizeToContent = SizeToContent.Manual,
            RootVisual = viewer,
        };
        if (_source.CompositionTarget is not null)
            _source.CompositionTarget.BackgroundColor = Color.FromRgb(0x20, 0x20, 0x20);

        // A child window does not take the keyboard focus by itself.
        viewer.PreviewMouseDown += (_, _) => SetFocus(_source.Handle);
        _source.Disposed += (_, _) => Shutdown();
        _source.AddHook(RepaintHook);

        _watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _watch.Tick += (_, _) =>
        {
            FollowParent();
            // Notepad++ may paint over this window without telling it (another process): repaint
            // from WPF's own buffer. Cheap, and it repairs whatever the editor drew over.
            InvalidateRect(_source.Handle, IntPtr.Zero, false);
        };
        _watch.Start();
    }

    private const int WM_SHOWWINDOW = 0x0018, WM_WINDOWPOSCHANGING = 0x0046, WM_WINDOWPOSCHANGED = 0x0047;

    /// <summary>
    /// Shown again or moved by the panel: repaint everything, not only what WPF thinks changed. Minimised, Notepad++ gives
    /// its panels no size; the viewer keeps its own then, so that it can still be drawn for a picture.
    /// </summary>
    private IntPtr RepaintHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message is WM_SHOWWINDOW or WM_WINDOWPOSCHANGED)
        {
            InvalidateRect(hwnd, IntPtr.Zero, false);
            _viewer.Redraw();
        }
        if (message == WM_WINDOWPOSCHANGING)
        {
            var asked = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            if ((asked.Flags & SWP_NOSIZE) == 0 && (asked.Width <= 0 || asked.Height <= 0))
            {
                asked.Flags |= SWP_NOSIZE;
                Marshal.StructureToPtr(asked, lParam, false);
            }
        }
        return IntPtr.Zero;
    }

    public static bool IsUsableParent(IntPtr hwnd) => hwnd != IntPtr.Zero && IsWindow(hwnd);

    private void FollowParent()
    {
        if (!IsWindow(_parent))
        {
            Shutdown();
            return;
        }
        GetClientRect(_parent, out var parent);
        GetWindowRect(_source.Handle, out var child);
        int w = parent.Right - parent.Left, h = parent.Bottom - parent.Top;
        if (w > 0 && h > 0 && (w != child.Right - child.Left || h != child.Bottom - child.Top))
            SetWindowPos(_source.Handle, IntPtr.Zero, 0, 0, w, h, SWP_NOZORDER | SWP_NOACTIVATE);
    }

    private async void Shutdown()
    {
        _watch?.Stop(); // the panel can go while the constructor still runs
        try
        {
            await _viewer.DisposeAsync();
        }
        finally
        {
            Application.Current.Shutdown(); // even if closing the link failed: no process left behind
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr Window, After;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, [MarshalAs(UnmanagedType.Bool)] bool erase);
}
