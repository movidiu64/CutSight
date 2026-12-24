using System.Diagnostics;
using System.IO;
using System.Windows;
using CutSight.Core.Analysis;
using CutSight.Core.Export;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using Microsoft.Win32;
using Diagnostic = CutSight.Core.GCode.Diagnostic;

namespace CutSight.App;

/// <summary>File → Setup sheet: the program's sheet for the machine, as a PDF.</summary>
public partial class ViewerControl
{
    private bool _makingSheet;

    private void UpdateSheetItem() =>
        SheetItem.IsEnabled = !_makingSheet && _parseCancel is null && _toolpath.ProgrammedMoves.Count > 0;

    private async void SheetItem_Click(object sender, RoutedEventArgs e)
    {
        if (!SheetItem.IsEnabled)
            return;
        var toolpath = _toolpath;
        string? program = _path;
        var dialog = new SaveFileDialog
        {
            Title = T("Setup sheet"),
            FileName = string.IsNullOrEmpty(program) ? T("Setup sheet") + ".pdf" : Path.GetFileNameWithoutExtension(program) + ".pdf",
            Filter = "PDF (*.pdf)|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            OverwritePrompt = true,
        };
        var owner = Window.GetWindow(this);
        if ((owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) != true || !ReferenceEquals(toolpath, _toolpath))
            return;

        string path = dialog.FileName;
        _makingSheet = true;
        UpdateSheetItem();
        SelectionStatus.Text = T("Making the setup sheet…");
        try
        {
            var messages = toolpath.Diagnostics.Concat(_stockMessages).Concat(_fixtureMessages).ToList();
            var source = new SetupSheetSource(string.IsNullOrEmpty(program) ? T("Untitled") : Path.GetFileName(program), toolpath, _timeline)
            {
                Title = _text is null ? null : SetupSheet.TitleOf(_text),
                Control = ControlChoice.ReadAs(toolpath),
                StockEstimated = StockIsEstimated(toolpath),
                Fixture = _fixture is null ? null : FixtureText(),
                WireDiameter = toolpath.Settings?.WireDiameter ?? _settings.WireDiameter
                    ?? (toolpath.Dialect.CharmillesWire || toolpath.Dialect.FanucWire ? toolpath.Tools.Values.FirstOrDefault()?.Diameter : null),
                Dimensions = [.. _kept],
                // From above the large picture would be the small one again.
                View = _camera.Pitch > 1.3f ? SetupSheetSource.Isometric : (_camera.Yaw, _camera.Pitch),
                Version = typeof(ViewerControl).Assembly.GetName().Version?.ToString(3) ?? "",
            };
            // The finished part as shown (pieces may be taken out of it), or cut now when the stock is not shown.
            var (part, clamping) = (_finalStock?.Clone(), Clamping);
            var checks = ChecksInput();
            var turned = toolpath.IsTurning ? _turnedRun : null;
            if (toolpath.IsTurning && turned is null && _stock is { } bar)
            {
                turned = await Task.Run(() => TurnedSimulation.Run(toolpath, bar));
                checks = checks with { Turned = turned, StockRunning = false };
                if (_stockMessages.Count == 0)
                    messages.AddRange([.. turned.Collisions.Select(DescribeCollision), .. TurningCheck.Find(turned)]);
            }
            if (part is null && !toolpath.IsTurning && _stock is { } stock)
            {
                int cells = StockCells;
                var run = await Task.Run(() => MaterialSimulation.Run(toolpath, stock, cells));
                part = run.Result;
                checks = checks with { Stock = run, StockRunning = false };
                if (_stockMessages.Count == 0)
                    messages.AddRange([.. run.Collisions.Select(DescribeCollision), .. run.RapidCollisions.Select(DescribeCollision), .. CutCheck.Find(run, StockIsEstimated(toolpath))]);
            }
            await Task.Run(() => SaveWhole(path, SetupSheet.Create(source with { Part = part, Turned = turned?.Result, Clamping = clamping, Messages = messages, Checks = ProgramChecks.Find(toolpath, checks) }).Save));
            SelectionStatus.Text = T($"Setup sheet saved to {path}");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            SelectionStatus.Text = T($"Could not save the setup sheet. {ex.Reason()}");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception)
        {
            // Saved, but Windows has no program for PDF files.
        }
        finally
        {
            SelectionStatus.ToolTip = SelectionStatus.Text;
            _makingSheet = false;
            UpdateSheetItem();
        }
    }

    /// <summary>Writes alongside the destination first, so a failed export leaves the file that was there as it is.</summary>
    private static void SaveWhole(string path, Action<Stream> write)
    {
        string temp = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (file)
                write(file);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }
}
