using System.IO;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Setup;

namespace CutSight.Desktop;

/// <summary>
/// The model to compare with, when its zero is another one than that of the program: put in its place by points, or where it fits best on what
/// is cut. The place is kept for the program, and goes along into the clampings after it.
/// </summary>
public partial class ViewerControl
{
    /// <summary>The model as it is in its file; <see cref="_part"/> is the same where it lies in the program.</summary>
    private StlMesh? _model;

    /// <summary>Its file, or the folder of CAM that it is from.</summary>
    private string? _modelFile;

    /// <summary>Null when it has the zero of the program.</summary>
    private PartPlace? _modelPlace;

    private CancellationTokenSource? _fitCancel;
    private (NoteState State, string Text)? _placeSaid;
    private (StlMesh? Of, IReadOnlyList<(Vec3 A, Vec3 B)> Edges) _modelEdges = (null, []);
    private (Core.Toolpaths.Toolpath? Of, Geometry? Drawn) _pathAbove;

    private bool PlacesModel => _compare.Placing && _model is not null && CompareButton.IsChecked == true;

    // ---------------------------------------------------------------- where it was before

    /// <summary>What is kept of a model in a program; null when that one was not compared with it.</summary>
    private ModelOfFile? KeptModel(string? program, string? file) =>
        program is not null && file is not null && _settings.ModelByFile?.GetValueOrDefault(ControlChoice.Key(program)) is { } kept && SamePath(kept.Model, file) ? kept : null;

    /// <summary>Where a model was put in a program; null when it has the same zero there, or was never compared with it.</summary>
    private PartPlace? KeptPlace(string? program, string? file) => KeptModel(program, file)?.Place is { } text ? PartPlace.Read(text) : null;

    /// <summary>Where a model lies that was just chosen: as before in this program, or on the part as in the clampings before. Else it has its own zero.</summary>
    private PartPlace? PlaceFor(StlMesh model, string file)
    {
        _placeSaid = null;
        if (KeptPlace(_path, file) is { } own)
            return own;
        if (CarriedPlace(model, file) is not var (place, from))
            return null;
        _placeSaid = (NoteState.Good, T($"It lies on the part as in {from}."));
        return place;
    }

    /// <summary>Where the model lies here when it goes along with the part from a program before; one that it was put into by points comes first.</summary>
    private (PartPlace Place, string From)? CarriedPlace(StlMesh model, string? file)
    {
        return Before(_toolpath.Settings, true) ?? Before(_toolpath.Settings, false);

        (PartPlace Place, string From)? Before(Core.GCode.ProgramSettings? settings, bool byPoints)
        {
            if (settings is not { StockFrom: { } next, Before: { Box: { } left } before })
                return null;
            var place = KeptPlace(FileBefore(before), file);
            if (place is not null || (!byPoints && KeptModel(FileBefore(before), file) is not null))
                return (ModelPlace.Carried(model, place, next, left), before.Name);
            return Before(before.Path.Settings, byPoints) is var (earlier, name) ? (ModelPlace.Carried(model, earlier, next, left), name) : null;
        }
    }

    /// <summary>The programs of a part stand beside each other.</summary>
    private string? FileBefore(EarlierProgram before) => Path.GetDirectoryName(_path) is { } folder ? Path.Combine(folder, before.Name) : null;

    /// <summary>The models that this program was compared with, or the ones before it, for the menu: a file and the program it was placed in, null for this one.</summary>
    private List<(string File, string? From)> ModelsOfPart()
    {
        var found = new List<(string File, string? From)>();
        Add(_path, null);
        for (var settings = _toolpath.Settings; settings is { StockFrom: not null, Before: { } before }; settings = before.Path.Settings)
            Add(FileBefore(before), before.Name);
        return found;

        void Add(string? program, string? name)
        {
            if (program is not null && _settings.ModelByFile?.GetValueOrDefault(ControlChoice.Key(program)) is { } kept && File.Exists(kept.Model) && !found.Exists(f => SamePath(f.File, kept.Model)))
                found.Add((kept.Model, name));
        }
    }

    private void KeepModelPlace()
    {
        if (_path is null || _modelFile is null || !File.Exists(_modelFile))
            return; // the part of a CAM folder comes from there
        // Where it goes along from the program before, only the model is kept: it follows when it is put elsewhere there.
        bool follows = _model is not null && _modelPlace is not null && CarriedPlace(_model, _modelFile)?.Place is { } carried && carried with { File = _modelPlace.File } == _modelPlace;
        var kept = new ModelOfFile(_modelFile, _modelPlace is null || follows ? null : (_modelPlace with { File = "MODEL" }).Write(false));
        if (_settings.ModelByFile?.GetValueOrDefault(ControlChoice.Key(_path)) == kept)
            return;
        KeepOfFile(_settings.ModelByFile ??= [], kept);
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    // ---------------------------------------------------------------- put somewhere else

    private void PlaceModel(PartPlace? place, (NoteState State, string Text)? said = null)
    {
        if (_model is null)
            return;
        _fitCancel?.Cancel();
        _fitCancel = null;
        _placeSaid = said;
        _modelPlace = place;
        _part = ModelPlace.Placed(_model, place);
        (_partTop, _turnedReference) = (null, null);
        KeepModelPlace();
        UpdateStockView();
        ShowModelPlace();
        View.Draw();
    }

    /// <summary>Looks for the place where the model fits best on the finished part, in the background.</summary>
    private async void FitModel() => await FindModelPlace();

    private async Task FindModelPlace()
    {
        _fitCancel?.Cancel();
        if (_model is not { } model)
            return;
        if (_toolpath.IsTurning || _finalStock is not { } map)
        {
            _placeSaid = (NoteState.Warning, T("The stock is not cut yet. Try again in a moment."));
            ShowModelPlace();
            return;
        }
        var cancel = _fitCancel = new CancellationTokenSource();
        var (toolpath, now, unit) = (_toolpath, _modelPlace, _toolpath.InchUnits ? 25.4 : 1);
        var cut = map.Clone(); // a piece may be taken out of it meanwhile
        _placeSaid = null;
        ShowModelPlace();
        ModelFit? fit = null;
        try
        {
            fit = await Task.Run(() => ModelFit.Find(model, cut, now, unit, cancel.Token), cancel.Token);
        }
        catch (OperationCanceledException)
        {
        }
        if (cancel.IsCancellationRequested || !ReferenceEquals(model, _model) || !ReferenceEquals(toolpath, _toolpath))
        {
            if (ReferenceEquals(_fitCancel, cancel))
                _fitCancel = null;
            ShowModelPlace();
            return;
        }
        PlaceModel(fit?.Place ?? now, fit is null ? (NoteState.Warning, T("The model fits nowhere on what this program cuts. It may be in another unit, or of another part. Or put it there by its points."))
            : fit.IsOnlyOne ? (NoteState.Good, T("Found where it fits best. Look at the numbers below: a zero that is wrong in the program shows only there, not in the colours."))
            : (NoteState.Warning, T("It fits as well with another side up, or turned: check both. And look at the numbers below: a zero that is wrong in the program shows only there, not in the colours.")));
    }

    private void StopPlacing()
    {
        _fitCancel?.Cancel();
        _fitCancel = null;
        _compare.SetPlacing(false);
    }

    // ---------------------------------------------------------------- on the page and in the view

    private void ShowModelPlace()
    {
        _compare.FirstPlace ??= () => (_model is null ? null : CarriedPlace(_model, _modelFile)?.Place) ?? ModelPlace.Usual(_stock, _toolpath.IsTurning, _model?.Bounds);
        if (_model is null || _part is null)
        {
            _compare.ShowModel(null);
            return;
        }
        if (_compare.Placing && !ReferenceEquals(_pathAbove.Of, _toolpath))
            _pathAbove = (_toolpath, _toolpath.IsTurning ? null : SetupSketch.Path(_toolpath));
        _compare.ShowModel(new(_modelPlace, new StockBox(_part.Bounds.Min, _part.Bounds.Max), _compare.Placing ? _pathAbove.Drawn : null, _toolpath.IsTurning, _modelPlace is null && IsBesideStock(_part.Bounds),
            _fitCancel is { IsCancellationRequested: false }, _placeSaid));
    }

    /// <summary>The model stands out of the stock: with the same zero it could not be cut from it.</summary>
    private bool IsBesideStock(Bounds3 model)
    {
        if (_stock is not { } stock)
            return false;
        // A stock that is only estimated round the cuts can be smaller than the part.
        double most = StockIsEstimated(_toolpath) ? 0.3 : 0.002;
        double Hair(double size) => 0.1 + most * size;
        var (low, high) = (model.Min - stock.Min, model.Max - stock.Max);
        bool sides = low.X < -Hair(stock.Size.X) || low.Y < -Hair(stock.Size.Y) || high.X > Hair(stock.Size.X) || high.Y > Hair(stock.Size.Y);
        return sides || high.Z > Hair(stock.Size.Z) || model.Max.Z < stock.Min.Z;
    }

    /// <summary>The edges of the model, as it is in its file. They are looked for once, in the background; until then there are none.</summary>
    private IReadOnlyList<(Vec3 A, Vec3 B)> ModelEdges()
    {
        if (!ReferenceEquals(_modelEdges.Of, _model))
        {
            _modelEdges = (_model, []);
            if (_model is { } model)
                Find(model);
        }
        return _modelEdges.Edges;

        async void Find(StlMesh model)
        {
            var edges = await Task.Run(() => MeshEdges.Of(model));
            if (!ReferenceEquals(model, _model))
                return;
            _modelEdges = (model, edges);
            View.Draw();
        }
    }

    /// <summary>A click in the view while the model is put in its place: on a point the zero goes there, on a side that side comes up.</summary>
    private bool ClickModel(Avalonia.Point mouse)
    {
        if (_side != SidePageKind.Compare || !PlacesModel || _part is null || _modelPlace is null)
            return false;
        return ClickPart(mouse, new StockBox(_part.Bounds.Min, _part.Bounds.Max), _compare.PutZero, _compare.TurnUp);
    }
}
