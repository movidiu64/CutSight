using System.IO;
using System.Text;
using System.Windows;
using CutSight.Core.Export;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;
using Microsoft.Win32;

namespace CutSight.App;

public partial class ViewerControl
{
    private bool _exportingDxf;

    private void DxfItem_Click(object sender, RoutedEventArgs e) => OpenFromMenu(DxfPopup);

    private void UpdateDxfItem()
    {
        UpdateSheetItem();
        DxfItem.IsEnabled = !_exportingDxf && _parseCancel is null && _toolpath.ProgrammedMoves.Count > 0;
        if (!DxfItem.IsEnabled)
            DxfPopup.IsOpen = false;
    }

    private async void SaveDxf_Click(object sender, RoutedEventArgs e)
    {
        if (!DxfItem.IsEnabled)
            return;

        var toolpath = _toolpath;
        string? source = _path;
        bool centre = DxfCentre.IsChecked == true;
        bool rapids = DxfRapids.IsChecked == true;
        DxfPopup.IsOpen = false;
        var dialog = new SaveFileDialog
        {
            Title = T("Export DXF"),
            FileName = string.IsNullOrEmpty(source) ? T("Untitled") + ".dxf" : Path.ChangeExtension(Path.GetFileName(source), ".dxf"),
            Filter = T("DXF drawing") + " (*.dxf)|*.dxf",
            DefaultExt = ".dxf",
            AddExtension = true,
            OverwritePrompt = true
        };
        var owner = Window.GetWindow(this);
        if ((owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) != true)
            return;

        string path = dialog.FileName;
        _exportingDxf = true;
        UpdateDxfItem();
        try
        {
            if (!string.IsNullOrEmpty(source) && string.Equals(Path.GetFullPath(source), path, StringComparison.OrdinalIgnoreCase))
                throw new IOException(T("Choose a different file from the open program."));

            await Task.Run(() => ExportDxf(path, toolpath, centre, rapids));
            SelectionStatus.Text = T($"DXF saved to {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            SelectionStatus.Text = T($"Could not export DXF. {ex.Message}");
        }
        finally
        {
            SelectionStatus.ToolTip = SelectionStatus.Text;
            _exportingDxf = false;
            UpdateDxfItem();
        }
    }

    private static void ExportDxf(string path, Toolpath toolpath, bool centre, bool rapids) => SaveWhole(path, stream =>
    {
        using var writer = new StreamWriter(stream, Encoding.ASCII);
        WriteDxf(writer, toolpath, centre, rapids);
    });

    internal static void WriteDxf(TextWriter writer, Toolpath toolpath, bool centre, bool rapids)
    {
        // Unthreaded feed moves are travel, not part of the workpiece contour.
        var contour = toolpath.IsWireEdm
            ? toolpath.ProgrammedMoves.Where(m => !m.NotCutting || m.IsRapid).ToArray()
            : toolpath.ProgrammedMoves;
        var layers = new List<DxfLayer> { new("CONTOUR_TP", contour) };
        if (toolpath.IsWireEdm && WireGeometry.OtherFace(toolpath) is { Count: > 0 } other)
            layers.Add(new DxfLayer("CONTOUR_TN", other, 3));
        if (centre)
            layers.Add(new DxfLayer("CENTRE", toolpath.Moves, 4));
        DxfWriter.Write(writer, layers, includeRapids: rapids);
    }
}
