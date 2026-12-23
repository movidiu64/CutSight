using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CutSight.App.Rendering;
using CutSight.Core.Wire;

namespace CutSight.App;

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
        WireToggle.Visibility = WireTab.Visibility = wire ? Visibility.Visible : Visibility.Collapsed;
        if (!wire)
            CloseToolPage(PanelPage.Wire);
        UpdateFaces();
        if (!wire || _toolpath.Wire is not { } setup)
        {
            WireOffsets.ItemsSource = null;
            WireContours.ItemsSource = null;
            WirePassList.ItemsSource = null;
            return;
        }

        // Wire headers commonly carry five or more decimal places.
        string Offset(double mm) => (_toolpath.InchUnits ? mm / 25.4 : mm)
            .ToString("0.000##", CultureInfo.InvariantCulture);
        var offsets = WireGeometry.OffsetTable(setup);
        WireOffsetsTab.Content = T($"Offsets ({offsets.Count})");
        WireOffsets.ItemsSource = offsets.Select(row => new
        {
            Register = _toolpath.WireRegister(row.Number),
            Value = Offset(row.Value),
            Difference = row.FromPrevious is double delta ? Offset(delta) : "—",
            row.Comment
        }).ToArray();

        UpdatePassList();

        var contours = WireGeometry.Contours(_toolpath);
        WireTotal.Text = T($"Total cut  {L(contours.Sum(c => c.Length))} {UnitName}");
        // A tapered cut has a length on each face.
        var profiles = WireGeometry.Profiles(_toolpath);
        WireLengthColumn.Header = profiles is null ? T("Length") : T("Upper");
        var columns = ((GridView)WireContours.View).Columns;
        if (profiles is null)
            columns.Remove(WireLowerColumn);
        else if (!columns.Contains(WireLowerColumn))
            columns.Insert(columns.IndexOf(WireLengthColumn) + 1, WireLowerColumn);
        if (profiles is { } p)
        {
            string Face(string name, WireProfile face) =>
                ReferenceEquals(face, p.Program) ? T($"{name}  Z{L(face.Z)} (program plane) · cut {L(face.Length)}")
                    : T($"{name}  Z{L(face.Z)} (other face) · cut {L(face.Length)}");
            FacesText.Text = Face(T("Upper"), p.Upper) + Environment.NewLine + Face(T("Lower"), p.Lower);
        }
        var lean = WireLean.Find(_toolpath);
        WireLeanText.Visibility = lean is null ? Visibility.Collapsed : Visibility.Visible;
        if (lean is not null)
        {
            string largest = T($"Largest angle {lean.Angle.Value:0.##}° (line {lean.Angle.Line + 1})");
            string travel = $"U {L(lean.U.Value)} · V {L(lean.V.Value)} {UnitName}";
            WireLeanText.Text = largest + Environment.NewLine + (lean.Estimated
                ? T($"{travel}, estimated: set the guides in Machine setup")
                : T($"{travel}, with {L(lean.Span)} {UnitName} between the guides"));
        }
        WireContours.ItemsSource = contours.Select(c => new
        {
            c.Number,
            c.FirstLine,
            Lines = c.FirstLine == c.LastLine ? $"{c.FirstLine + 1}" : $"{c.FirstLine + 1}–{c.LastLine + 1}",
            X = L(c.StartHole.X),
            Y = L(c.StartHole.Y),
            Length = L((profiles?.Upper.Contours[c.Number - 1] ?? c).Length),
            Lower = profiles is null ? "" : L(profiles.Lower.Contours[c.Number - 1].Length),
            Closed = c.Closed ? T("Yes") : T("No")
        }).ToArray();
    }

    /// <summary>Which profile of a tapered cut is drawn and measured.</summary>
    private void Faces_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag } || !Enum.TryParse<WireFaces>(tag, out var faces))
            return;
        _renderer.Faces = faces;
        UpdateFaces();
        RebuildPath();
        ViewHost.Focus();
    }

    private void UpdateFaces()
    {
        var visible = _renderer.HasFaces ? Visibility.Visible : Visibility.Collapsed;
        FacesSeparator.Visibility = FacesBothItem.Visibility = FacesUpperItem.Visibility = FacesLowerItem.Visibility = visible;
        FacesPanel.Visibility = visible;
        FacesBothItem.IsChecked = _renderer.Faces == WireFaces.Both;
        FacesUpperItem.IsChecked = _renderer.Faces == WireFaces.Upper;
        FacesLowerItem.IsChecked = _renderer.Faces == WireFaces.Lower;
        FacesBothRadio.IsChecked = _renderer.Faces == WireFaces.Both;
        FacesUpperRadio.IsChecked = _renderer.Faces == WireFaces.Upper;
        FacesLowerRadio.IsChecked = _renderer.Faces == WireFaces.Lower;
    }

    private void WireContour_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListViewItem { Tag: int line })
            SelectWireLine(line);
    }

    private void WireContour_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is ListViewItem { Tag: int line })
        {
            e.Handled = true;
            SelectWireLine(line);
        }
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
