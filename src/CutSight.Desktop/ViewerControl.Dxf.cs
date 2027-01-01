using System.IO;
using System.Text;
using CutSight.Core.Export;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.Desktop;

public partial class ViewerControl
{
    private bool _exportingDxf;

    private void DxfItem_Click(object sender, RoutedEventArgs e) => OpenFromMenu(DxfPopup);

    private void UpdateDxfItem()
    {
        UpdateSheetItem();
        UpdateStockFileItem();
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
        string name = string.IsNullOrEmpty(source) ? T("Untitled") + ".dxf" : Path.ChangeExtension(Path.GetFileName(source), ".dxf");
        if (await Dialogs.Save(this, T("Export DXF"), T("DXF drawing") + " (*.dxf)|*.dxf", name) is not { } path)
            return;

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
            ToolTip.SetTip(SelectionStatus, SelectionStatus.Text);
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
