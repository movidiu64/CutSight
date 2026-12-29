using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;

namespace CutSight.Desktop;

/// <summary>The page of the comparison: its figures, and the places out of tolerance, listed once the simulation rests and marked in the view.</summary>
public partial class ViewerControl
{
    private readonly ComparePage _compare = new();
    private readonly DispatcherTimer _placesTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
    private IReadOnlyList<ComparedPlace> _places = [];
    private readonly Dictionary<ComparedPlace, int> _placeLines = [];
    private int _placeAt = -1;
    private (object? Stock, object? With, double Tolerance, double Time) _placesOf;
    private CancellationTokenSource? _placeCancel;

    // The fields that the comparison writes.
    private TextBlock CompareTitle => _compare.With;
    private TextBlock CompareOk => _compare.Same;
    private TextBlock CompareGouge => _compare.Deep;
    private TextBlock CompareLeft => _compare.Left;
    private TextBlock CompareNote => _compare.Note;
    private Panel CompareFigures => _compare.Figures;

    private void SetUpComparePage()
    {
        _placesTimer.Tick += (_, _) =>
        {
            if (_playing)
                return; // when it rests
            _placesTimer.Stop();
            ListPlaces();
        };
        _compare.ToleranceChanged += UpdateStockView; // coloured again
        _compare.AnotherWanted += () => OpenCompareMenu(_compare);
        _compare.PlaceChosen += ShowPlace;
        _compare.ModelPlaced += place => PlaceModel(place);
        _compare.FitWanted += () => FitModel();
        _compare.PlacingChanged += () =>
        {
            ShowModelPlace();
            UpdateViewCursor();
            View.Draw();
        };
        _compare.LineChosen += line =>
        {
            if (_parseCancel is null)
                HighlightLine(line, fromEditor: false);
        };
    }

    /// <summary>The comparison was made again, or ended.</summary>
    private void FollowPlaces()
    {
        _compare.Use(_toolpath.InchUnits);
        ShowModelPlace();
        if (!_placesTimer.IsEnabled)
            _placesTimer.Start();
    }

    private void ListPlaces()
    {
        double tolerance = CompareToleranceMm();
        bool on = CompareButton.IsChecked == true && CompareFigures.IsVisible;
        (object? stock, object? with) = !on ? (null, null) : _toolpath.IsTurning ? ((object?)_renderer.Turned, (object?)_renderer.TurnedComparison) : (_renderer.StockMap, _renderer.Comparison);
        var now = (stock, with, tolerance, _simActive ? _simTime : -1);
        if (now == _placesOf)
            return;
        _placesOf = now;
        _placeCancel?.Cancel();
        _placeLines.Clear();
        _places = with switch
        {
            TurnedComparison turned => ComparedPlace.Of(turned),
            StockReference reference when stock is Heightmap map && map.Nx == reference.Nx && map.Ny == reference.Ny => ComparedPlace.Of(reference, map, tolerance),
            _ => [],
        };
        foreach (var place in _places.Where(p => p.Move >= 0 && p.Move < _toolpath.Moves.Count))
            _placeLines[place] = _toolpath.Moves[place.Move].Line;
        _placeAt = -1;
        WritePlaces();
        View.Draw();
    }

    private void WritePlaces() => _compare.ShowPlaces(_places, _placeAt, _placesOf.With is null ? null : place =>
    {
        double unit = _toolpath.InchUnits ? 25.4 : 1;
        string At(double v) => (v / unit).ToString("0.##", CultureInfo.InvariantCulture);
        string text = _toolpath.IsTurning ? $"Ø{At(2 * Math.Sqrt(place.At.X * place.At.X + place.At.Y * place.At.Y))} Z{At(place.At.Z)}" + (place.C is double c ? $" C{c.ToString("0.#", CultureInfo.InvariantCulture)}°" : "") : $"X{At(place.At.X)} Y{At(place.At.Y)} Z{At(place.At.Z)}";
        bool part = _part is not null;
        string how = place.Off < 0 ? part ? T("cut too deep") : T("cut deeper here") : part ? T("material left") : T("left higher here");
        return (text, _placeLines.TryGetValue(place, out int line) ? T($"line {line + 1}") + ", " + how : how);
    });

    /// <summary>One of the places: in the middle of the view if it is not in it, with the line that cut it.</summary>
    private async void ShowPlace(int index)
    {
        if (index >= _places.Count)
            return;
        var place = _places[index];
        _placeAt = index;
        WritePlaces();
        BringIntoView(place.At);
        _placeCancel?.Cancel();
        if (!_placeLines.TryGetValue(place, out int line))
        {
            if (place.Cell is not var (i, j) || _renderer.StockMap is not { } map || _lastStockRun is not { } run || !run.IsOf(_toolpath))
                return;
            var cancel = _placeCancel = new CancellationTokenSource();
            var toolpath = _toolpath;
            SurfaceOrigin? origin;
            try
            {
                origin = await Task.Run(() => SurfaceOrigin.Find(run, map, new StockHit(place.At, i, j, false), new Vec3(0, 0, -1), cancel.Token));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (cancel.IsCancellationRequested || origin is null || !ReferenceEquals(toolpath, _toolpath))
                return; // of the blank: no line cut it
            line = _placeLines[place] = toolpath.Moves[origin.MoveIndex].Line;
            WritePlaces();
        }
        HighlightLine(line, fromEditor: false);
    }

    private void BringIntoView(Vec3 at)
    {
        var (vp, w, h) = Screen();
        double right = InfoPanel.IsVisible ? InfoPanel.Bounds.Width * InterfaceScale + 20 : 0, left = OpsPanel.IsVisible ? OpsPanel.Bounds.Width * InterfaceScale + 20 : 0;
        if (OnScreen(at, vp, w, h) is not Point p || p.X < left || p.X > w - right || p.Y < 90 || p.Y > h - 30)
            _camera.Target = _renderer.ToLocal(at);
        View.Draw();
    }
}
