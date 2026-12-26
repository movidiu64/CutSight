using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls.Embedding;

namespace CutSight.Desktop;

/// <summary>
/// The view as a child window of the Notepad++ panel whose handle came with --dock (DockHost does this for the WPF viewer). The plugin
/// gives the child its new size when the panel gets one; a timer also follows the panel, and ends the process once the panel is gone.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class DockedWindow
{
    private const uint WM_KILLFOCUS = 0x0008, WM_SHOWWINDOW = 0x0018, WM_WINDOWPOSCHANGING = 0x0046, WM_WINDOWPOSCHANGED = 0x0047, WM_DPICHANGED = 0x02E0;
    private const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_FRAMECHANGED = 0x0020, SWP_SHOWWINDOW = 0x0040;
    private const int GWL_STYLE = -16;
    private const nint WS_CHILD = 0x40000000, WS_CLIPCHILDREN = 0x02000000, WS_CLIPSIBLINGS = 0x04000000;

    private readonly nint _panel, _handle;
    private readonly EmbeddableControlRoot _root;
    private readonly ViewerControl _view;
    private readonly Action _ended;
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly HashSet<Popup> _popups = [];
    private bool _over;

    public DockedWindow(nint panel, ViewerControl view, Action ended)
    {
        (_panel, _view, _ended) = (panel, view, ended);
        _root = new EmbeddableControlRoot { Content = view };
        _handle = _root.TryGetPlatformHandle()!.Handle;
        SetWindowLongPtrW(_handle, GWL_STYLE, WS_CHILD | WS_CLIPCHILDREN | WS_CLIPSIBLINGS);
        SetParent(_handle, panel);
        Win32Properties.AddWndProcHookCallback(_root, Hook);
        Popup.IsOpenProperty.Changed.AddClassHandler<Popup>((popup, _) =>
        {
            if (popup.IsOpen)
                _popups.Add(popup);
            else
                _popups.Remove(popup);
        });
        _root.Closed += (_, _) => End();

        GetClientRect(panel, out var room);
        bool shown = room.Right > 0 && room.Bottom > 0; // no size while Notepad++ is minimised
        SetWindowPos(_handle, 0, 0, 0, shown ? room.Right : 1000, shown ? room.Bottom : 700, SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
        FollowDpi();
        _root.Prepare();
        _root.StartRendering();

        _watch.Tick += (_, _) =>
        {
            if (!IsWindow(_panel))
            {
                End();
                return;
            }
            FollowPanel();
            FollowDpi();
            InvalidateRect(_handle, 0, false); // Notepad++ may have painted over this window without telling it
        };
        _watch.Start();
    }

    public static bool IsUsableParent(nint window) => window != 0 && IsWindow(window);

    private void FollowPanel()
    {
        GetClientRect(_panel, out var room);
        GetClientRect(_handle, out var own);
        if (room.Right > 0 && room.Bottom > 0 && (room.Right != own.Right || room.Bottom != own.Bottom))
            SetWindowPos(_handle, 0, 0, 0, room.Right, room.Bottom, SWP_NOZORDER | SWP_NOACTIVATE);
    }

    /// <summary>
    /// Windows tells only top-level windows that they are on a screen of another scale. This one starts with that of the main screen,
    /// so it is told here, in the way Avalonia expects it.
    /// </summary>
    private void FollowDpi()
    {
        uint dpi = GetDpiForWindow(_handle);
        if (dpi == 0 || Math.Abs(_root.RenderScaling - dpi / 96.0) < 0.001)
            return;
        GetClientRect(_handle, out var place); // at 0, 0 of the panel
        SendMessageW(_handle, WM_DPICHANGED, (nint)(dpi | dpi << 16), ref place);
    }

    private nint Hook(nint window, uint message, nint wParam, nint lParam, ref bool handled)
    {
        switch (message)
        {
            case WM_KILLFOCUS when !IsOwn(wParam):
                // Menus close by themselves when their window is no longer the active one. Here that window is Notepad++, which stays active.
                foreach (var popup in _popups.ToArray())
                    popup.SetCurrentValue(Popup.IsOpenProperty, false);
                break;
            case WM_WINDOWPOSCHANGING:
                // Minimised, Notepad++ gives its panels no size: the view keeps its own.
                var asked = Marshal.PtrToStructure<WINDOWPOS>(lParam);
                if ((asked.Flags & SWP_NOSIZE) == 0 && (asked.Width <= 0 || asked.Height <= 0))
                {
                    asked.Flags |= SWP_NOSIZE;
                    Marshal.StructureToPtr(asked, lParam, false);
                }
                break;
            case WM_SHOWWINDOW or WM_WINDOWPOSCHANGED:
                _view.Redraw(); // shown again or moved by the panel
                break;
        }
        return 0;
    }

    private static bool IsOwn(nint window)
    {
        if (window == 0)
            return false;
        _ = GetWindowThreadProcessId(window, out uint process);
        return process == Environment.ProcessId;
    }

    private async void End()
    {
        if (_over)
            return;
        _over = true;
        _watch.Stop();
        try
        {
            await _view.DisposeAsync();
        }
        finally
        {
            _ended(); // even if closing the link failed: no process stays behind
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
        public nint Window, After;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);

    [DllImport("user32.dll")]
    private static extern nint SetParent(nint window, nint parent);

    [DllImport("user32.dll")]
    private static extern nint SetWindowLongPtrW(nint window, int index, nint value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint window, out RECT rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InvalidateRect(nint window, nint rect, [MarshalAs(UnmanagedType.Bool)] bool erase);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll")]
    private static extern nint SendMessageW(nint window, uint message, nint wParam, ref RECT lParam);
}
