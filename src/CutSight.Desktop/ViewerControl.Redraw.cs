namespace CutSight.Desktop;

/// <summary>
/// The 3D view is drawn only when something changes. When the window comes back (from minimised, or in Notepad++ from another tab of its
/// panels) it is drawn again, as its picture may be lost meanwhile.
/// </summary>
public partial class ViewerControl
{
    private void KeepPicture()
    {
        AttachedToVisualTree += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not Window window)
                return;
            window.Activated += (_, _) => Redraw();
            window.PropertyChanged += (_, e) =>
            {
                if (e.Property == Window.WindowStateProperty)
                    Redraw();
            };
        };
    }

    /// <summary>The window or the panel came back or was moved.</summary>
    internal void Redraw()
    {
        if (!_settings.Temporary)
            View.Draw();
    }
}
