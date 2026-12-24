using System.Windows;
using CutSight.App.Rendering;

namespace CutSight.App;

/// <summary>The page with what the view shows.</summary>
public partial class ViewerControl
{
    private readonly DisplayPage _display = new();

    private void Display_Click(object sender, RoutedEventArgs e)
    {
        if (_side == SidePageKind.Display)
        {
            CloseSide();
        }
        else
        {
            OpenSide(SidePageKind.Display);
            UpdateDisplay();
        }
        ViewHost.Focus();
    }

    private DisplayView DisplayNow() => new(StockCheck.IsChecked == true, Math.Round(_renderer.StockOpacity * 100), _fixture is null ? null : _renderer.ShowFixture, _renderer.ShowHolder,
        _renderer.SeeThroughTool, _renderer.ShowCuts, _renderer.ShowRapids, _renderer.Mode, !MeasuringProgram, _renderer.HasFaces ? _renderer.Faces : null, _renderer.Colouring,
        _renderer.ShowAxes, _renderer.ShowGrid, _toolpath.IsWireEdm);

    /// <summary>Something that the page shows was changed, there or with a key.</summary>
    private void UpdateDisplay()
    {
        if (_side == SidePageKind.Display)
            _display.Show(DisplayNow());
    }

    private void UseDisplay(DisplayView view)
    {
        var before = DisplayNow();
        if (view.Stock != before.Stock)
        {
            StockCheck.IsChecked = view.Stock;
            StockCheck_Click(this, new RoutedEventArgs());
        }
        if (view.Opacity != before.Opacity)
            _setup.Opacity.Value = view.Opacity;
        _renderer.ShowFixture = view.Fixture ?? _renderer.ShowFixture;
        (_renderer.ShowAxes, _renderer.ShowGrid) = (view.Axes, view.Grid);
        if ((view.Holder, view.SeeThrough) != (before.Holder, before.SeeThrough))
        {
            (_renderer.ShowHolder, _renderer.SeeThroughTool) = (view.Holder, view.SeeThrough);
            if (_simActive)
                ApplySimulation();
        }
        if ((view.Cuts, view.Rapids, view.Path, view.Faces, view.Colours) != (before.Cuts, before.Rapids, before.Path, before.Faces, before.Colours))
        {
            (_renderer.ShowCuts, _renderer.ShowRapids, _renderer.Mode, _renderer.Colouring) = (view.Cuts, view.Rapids, view.Path, view.Colours);
            _renderer.Faces = view.Faces ?? _renderer.Faces;
            UpdateFaces();
            RebuildPath();
        }
        SaveSettings();
        UpdateDisplay();
        View.InvalidateVisual();
    }
}
