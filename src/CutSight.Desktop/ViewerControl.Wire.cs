using System.Globalization;
using CutSight.Desktop.Rendering;
using CutSight.Core.Wire;

namespace CutSight.Desktop;

public partial class ViewerControl
{
    /// <summary>The Wire button brings the wire page into the panel on the right, or goes back from it.</summary>
    private void Wire_Click(object sender, RoutedEventArgs e)
    {
        if (_page == PanelPage.Wire || !_toolpath.IsWireEdm)
            CloseToolPage(PanelPage.Wire);
        else
            OpenToolPage(PanelPage.Wire);
        UpdateWirePanel();
        ViewHost.Focus();
    }

    private void UpdateWirePanel()
    {
        // A wire program has the Wire page; any other program does not (and leaves it if it was shown).
        bool wire = _toolpath.IsWireEdm;
        WireToggle.IsVisible = WireTab.IsVisible = wire;
        if (!wire)
            CloseToolPage(PanelPage.Wire);
        UpdateFaces();
        if (!wire || _toolpath.Wire is not { } setup)
        {
            WireOffsets.Clear();
            WireContours.Clear();
            WirePassList.ItemsSource = null;
            return;
        }

        // Wire headers commonly carry five or more decimal places.
        string Offset(double mm) => (_toolpath.InchUnits ? mm / 25.4 : mm)
            .ToString("0.000##", CultureInfo.InvariantCulture);
        var offsets = WireGeometry.OffsetTable(setup);
        WireOffsetsTab.Content = T($"Offsets ({offsets.Count})");
        WireOffsets.Show([T("Register"), T("Value"), T("Δ previous"), T("Comment")],
            [.. offsets.Select(row => new[] { _toolpath.WireRegister(row.Number), Offset(row.Value), row.FromPrevious is double delta ? Offset(delta) : "—", row.Comment ?? "" })]);

        UpdatePassList();

        var contours = WireGeometry.Contours(_toolpath);
        WireTotal.Text = T($"Total cut  {L(contours.Sum(c => c.Length))} {UnitName}");
        // A tapered cut has a length on each face.
        var profiles = WireGeometry.Profiles(_toolpath);
        if (profiles is { } p)
        {
            string Face(string name, WireProfile face) =>
                ReferenceEquals(face, p.Program) ? T($"{name}  Z{L(face.Z)} (program plane) · cut {L(face.Length)}")
                    : T($"{name}  Z{L(face.Z)} (other face) · cut {L(face.Length)}");
            FacesText.Text = Face(T("Upper"), p.Upper) + Environment.NewLine + Face(T("Lower"), p.Lower);
        }
        var lean = WireLean.Find(_toolpath);
        WireLeanText.IsVisible = lean is not null;
        if (lean is not null)
        {
            string largest = T($"Largest angle {lean.Angle.Value:0.##}° (line {lean.Angle.Line + 1})");
            string travel = $"U {L(lean.U.Value)} · V {L(lean.V.Value)} {UnitName}";
            WireLeanText.Text = largest + Environment.NewLine + (lean.Estimated
                ? T($"{travel}, estimated: set the guides in Machines")
                : T($"{travel}, with {L(lean.Span)} {UnitName} between the guides"));
        }
        string[] headers = profiles is null ? ["#", T("Lines"), T("Hole X"), T("Hole Y"), T("Length"), T("Closed")]
            : ["#", T("Lines"), T("Hole X"), T("Hole Y"), T("Upper"), T("Lower"), T("Closed")];
        WireContours.Show(headers, [.. contours.Select(c => (IReadOnlyList<string>)
        [
            $"{c.Number}", c.FirstLine == c.LastLine ? $"{c.FirstLine + 1}" : $"{c.FirstLine + 1}–{c.LastLine + 1}", L(c.StartHole.X), L(c.StartHole.Y),
            L((profiles?.Upper.Contours[c.Number - 1] ?? c).Length), .. profiles is null ? [] : new[] { L(profiles.Lower.Contours[c.Number - 1].Length) },
            c.Closed ? T("Yes") : T("No"),
        ])], row => SelectWireLine(contours[row].FirstLine), T("Go to the first line in Notepad++"));
    }

    /// <summary>Which profile of a tapered cut is drawn and measured.</summary>
    private void Faces_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: string tag } || !Enum.TryParse<WireFaces>(tag, out var faces))
            return;
        _renderer.Faces = faces;
        UpdateFaces();
        RebuildPath();
        ViewHost.Focus();
    }

    private void UpdateFaces()
    {
        FacesPanel.IsVisible = _renderer.HasFaces;
        FacesBothRadio.IsChecked = _renderer.Faces == WireFaces.Both;
        FacesUpperRadio.IsChecked = _renderer.Faces == WireFaces.Upper;
        FacesLowerRadio.IsChecked = _renderer.Faces == WireFaces.Lower;
    }

    private void SelectWireLine(int line)
    {
        if (_parseCancel is not null)
            return;
        Pause();
        HighlightLine(line, fromEditor: false);
        ViewHost.Focus();
    }
}
