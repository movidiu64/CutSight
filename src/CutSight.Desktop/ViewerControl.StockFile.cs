using System.IO;
using CutSight.Core.Export;
using CutSight.Core.Machining;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>File → Export stock: the part as it is cut, for CAD, for a CAM program or for a printer.</summary>
public partial class ViewerControl
{
    private CancellationTokenSource? _stockFileCancel; // while one is written

    private static (StockFormat Format, string Name, string Detail, string Filter)[] StockFormats =>
    [
        (StockFormat.Step, "STEP", T("A solid with real faces, for CAD and CAM"), "STEP (*.step)|*.step;*.stp"),
        (StockFormat.Iges, "IGES", T("The same faces, for programs without STEP"), "IGES (*.igs)|*.igs;*.iges"),
        (StockFormat.Stl, "STL", T("Triangles: stock in another program, printing"), "STL (*.stl)|*.stl"),
        (StockFormat.ThreeMf, "3MF", T("Triangles with their unit, for printing"), "3MF (*.3mf)|*.3mf"),
        (StockFormat.Obj, "OBJ", T("Triangles, for pictures"), "OBJ (*.obj)|*.obj"),
    ];

    private void SetUpStockFile()
    {
        foreach (var (format, name, detail, _) in StockFormats)
        {
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = name, FontWeight = FontWeight.SemiBold });
            text.Children.Add(new TextBlock { Text = detail, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
            StockFileFormats.Children.Add(new RadioButton { Content = text, GroupName = "stock-file", Tag = format, Margin = new Thickness(0, 2) });
        }
    }

    private void UpdateStockFileItem()
    {
        StockFileItem.IsEnabled = _stockFileCancel is null && !_stockBehind && _parseCancel is null && _stock is not null && _toolpath.Moves.Count > 0;
        if (!StockFileItem.IsEnabled)
            StockFilePopup.IsOpen = false;
    }

    private void StockFileItem_Click(object sender, RoutedEventArgs e)
    {
        OpenFromMenu(StockFilePopup);
        FillStockFileCard();
    }

    private void OpenStockFileCard()
    {
        FillStockFileCard();
        StockFilePopup.IsOpen = true;
    }

    private void FillStockFileCard()
    {
        bool isNow = _simActive && StockCheck.IsChecked == true && _simTime < _timeline.TotalSeconds - 1e-6;
        var (moves, partial, _) = isNow ? Moment() : (_toolpath.Moves.Count, 0, 1);
        StockFileWhich.Text = (isNow ? T($"The stock as the simulation shows it now, at {ClockText(_simTime)} of {ClockText(_timeline.TotalSeconds)}: not the finished part.")
            : T("The stock after the whole program."))
            + (_toolpath.IsTurning && StockExport.HasDrivenCuts(_toolpath, moves, partial) ? Environment.NewLine + StockExport.OnlyTurned.Local : "");
        foreach (var choice in StockFileFormats.Children.OfType<RadioButton>())
            choice.IsChecked = choice.Tag is StockFormat format && format == _settings.StockFormat;
    }

    private void StopStockFile_Click(object sender, RoutedEventArgs e) => _stockFileCancel?.Cancel();

    private async void SaveStockFile_Click(object sender, RoutedEventArgs e)
    {
        if (!StockFileItem.IsEnabled || _stock is not { } stock)
            return;
        var chosen = StockFileFormats.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as StockFormat? ?? StockFormat.Step;
        var (format, kind, _, filter) = StockFormats.First(f => f.Format == chosen);
        _settings.StockFormat = format;
        _settings.Save();
        StockFilePopup.IsOpen = false;

        var now = StockOfNow(stock);
        string part = string.IsNullOrEmpty(_path) ? T("Untitled") : Path.GetFileNameWithoutExtension(_path);
        string ending = filter[(filter.IndexOf('*') + 1)..filter.IndexOf(')')];
        // Not the name of the program alone: the model that it was made from may stand beside it.
        if (await Dialogs.Save(this, T("Export stock"), filter, part + "-stock" + ending) is not { } path || _stockFileCancel is not null)
            return;
        if (StockExport.FormatOf(path) != format)
            path += ending;
        await ExportStock(path, format, kind, part, now);
    }

    private sealed record StockToExport(Toolpath Path, StockBox Stock, Heightmap? Map, int Cells, int Moves, double Partial, double Swing);

    /// <summary>The program or the simulation may go on while a name is chosen and the file is written.</summary>
    private StockToExport StockOfNow(StockBox stock)
    {
        var map = _toolpath.IsTurning || StockCheck.IsChecked != true ? null : ReadyStock;
        var at = map is not null ? MomentOf(map)
            : _toolpath.IsTurning && _simActive && StockCheck.IsChecked == true ? Moment() : (Moves: _toolpath.Moves.Count, Partial: 0, Swing: 1);
        return new(_toolpath, stock, map?.Clone(), StockCells, at.Moves, at.Partial, at.Swing);
    }

    private async Task ExportStock(string path, StockFormat format, string kind, string part, StockToExport now)
    {
        using var cancel = new CancellationTokenSource();
        _stockFileCancel = cancel;
        UpdateStockFileItem();
        StockFileBusyText.Text = T($"Exporting the stock as {kind}…");
        StockFileProgress.Value = 0;
        StockFileBusy.IsVisible = true;
        var progress = new Progress<double>(done => StockFileProgress.Value = done);
        try
        {
            StockExportResult? result = null;
            await Task.Run(() => SaveWhole(path, file =>
            {
                Action<double> report = ((IProgress<double>)progress).Report;
                if (now.Path.IsTurning)
                {
                    result = StockExport.Write(file, format, now.Path, now.Stock, now.Moves, now.Partial, part, report, cancel.Token);
                    return;
                }
                var map = now.Map ?? MaterialSimulation.Run(now.Path, now.Stock, now.Cells, cancel.Token).Result;
                result = StockExport.Write(file, format, new StockProbe(now.Path, map, now.Moves, now.Partial, now.Swing), part, report, cancel.Token);
            }), cancel.Token);
            SelectionStatus.Text = string.Join(" ", result!.Notes.Select(n => n.Local).Prepend(
                result.Triangles > 0 ? T($"Stock saved to {path}: {result.Triangles} triangles.")
                : result.Bodies > 1 ? T($"Stock saved to {path}: {result.Bodies} solids, {result.Faces} faces.") : T($"Stock saved to {path}: a solid with {result.Faces} faces.")));
        }
        catch (OperationCanceledException)
        {
            SelectionStatus.Text = T("Export of the stock stopped.");
        }
        catch (Exception ex)
        {
            Log.Error("while exporting the stock", ex);
            SelectionStatus.Text = T($"Could not export the stock. {ex.Reason()}");
        }
        finally
        {
            ToolTip.SetTip(SelectionStatus, SelectionStatus.Text);
            _stockFileCancel = null;
            StockFileBusy.IsVisible = false;
            UpdateStockFileItem();
            TidyMemory(); // a large part takes gigabytes on the way
        }
    }

    /// <summary>How far the simulation is.</summary>
    private (int Moves, double Partial, double Swing) Moment()
    {
        var position = _timeline.Locate(_simTime);
        return position.IsDone ? (position.MoveIndex + 1, 0, 1) : (position.MoveIndex, position.Fraction, position.Swing);
    }
}
