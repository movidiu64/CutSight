using System.IO;
using System.Windows;
using CutSight.Core.Parts;

namespace CutSight.App;

/// <summary>Models from files, for the part, the stock and the fixture. A STEP file takes a while the first time: it is read in the background, and a line over the view says so.</summary>
public partial class ViewerControl
{
    /// <summary>What is being read, the last at the end.</summary>
    private readonly List<(string Path, CancellationTokenSource Cancel)> _modelsRead = [];

    private CancellationTokenSource? _modelChosen;

    /// <summary>The STEP files of the settings that are being read, and why one could not be.</summary>
    private readonly Dictionary<(string Path, DateTime Written), LocalText?> _modelsAsked = [];

    private static string ModelFilter => $"{T("Models")} (*.stl, *.step, *.stp)|*.stl;*.step;*.stp|{T("All files")} (*.*)|*.*";

    private static bool IsReadError(Exception ex) => ex is IOException or FormatException or UnauthorizedAccessException or ArgumentException;

    /// <summary>Reads a file that was just chosen, so that <see cref="ModelFile.Load"/> has it at once.</summary>
    /// <returns>What is to be known of it: faces that are missing, a unit that was assumed. Null when it was stopped.</returns>
    private Task<IReadOnlyList<LocalText>?> PrepareModel(string path)
    {
        _modelChosen?.Cancel(); // another file was chosen meanwhile
        return ReadModel(path, _modelChosen = new CancellationTokenSource());
    }

    private async Task<IReadOnlyList<LocalText>?> ReadModel(string path, CancellationTokenSource cancel)
    {
        if (!StepFile.IsStep(path))
            return [];
        _modelsRead.Add((path, cancel));
        ShowModelsRead();
        try
        {
            return (await Task.Run(() => StepFile.Load(path, cancel.Token), cancel.Token)).Problems;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            _modelsRead.RemoveAll(m => ReferenceEquals(m.Cancel, cancel));
            ShowModelsRead();
        }
    }

    private void ShowModelsRead()
    {
        ModelBusy.Visibility = _modelsRead.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_modelsRead.Count > 0)
            ModelBusyText.Text = T($"Reading {Path.GetFileName(_modelsRead[^1].Path)}…");
    }

    private void StopModel_Click(object sender, RoutedEventArgs e)
    {
        foreach (var (_, cancel) in _modelsRead.ToList())
            cancel.Cancel();
    }

    /// <summary>
    /// For the stock and the fixture of the settings, which are looked at often: true when the file can be read at once. Otherwise it is
    /// read in the background, and both are looked at again when it is there.
    /// </summary>
    /// <param name="why">Why there is nothing yet.</param>
    private bool ModelIsReady(string path, out LocalText? why)
    {
        why = null;
        if (!StepFile.IsStep(path) || StepFile.IsKept(path))
            return true;
        var file = (path, WrittenAt(path));
        if (!_modelsAsked.TryGetValue(file, out why))
        {
            _modelsAsked[file] = null;
            ReadForSettings(file);
        }
        why ??= "It is still being read.";
        return false;
    }

    private async void ReadForSettings((string Path, DateTime Written) file)
    {
        try
        {
            if (await ReadModel(file.Path, new CancellationTokenSource()) is null)
                _modelsAsked[file] = "Reading it was stopped.";
            else
                _modelsAsked.Remove(file);
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            _modelsAsked[file] = ex.Reason();
        }
        RecomputeStock();
        CheckFixture();
    }

    /// <summary>What of a model is missing, for one that was just chosen.</summary>
    private static void TellProblems(string path, IReadOnlyList<LocalText> problems)
    {
        if (problems.Count > 0)
            MessageBox.Show($"{Path.GetFileName(path)}\n\n{string.Join("\n", problems.Select(p => p.Local))}", "CutSight", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
