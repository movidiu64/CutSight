using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;

namespace CutSight.App;

/// <summary>The tools of the Edit menu.</summary>
public enum EditTool { Number, RemoveNumbers, Spaces, ToCentres, ToRadius, Distances, Units, Shift, Mirror, Rotate, Scale }

/// <summary>
/// One editing tool: its settings, the lines it would change (as they are, as they would be) and why some stay.
/// Nothing is changed until Apply.
/// </summary>
public partial class EditCard : UserControl
{
    private static readonly Brush Plain = new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2));
    private static readonly Brush Amber = new SolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x57));

    private bool _loading = true;

    public EditCard()
    {
        InitializeComponent();
        _loading = false;
    }

    public event Action? SettingsChanged;
    public event Action? Applied;
    public event Action? Closed;
    /// <summary>A row was clicked: its zero-based line.</summary>
    public event Action<int>? LineChosen;

    public EditTool Tool { get; private set; }

    public bool IsOpen => Visibility == Visibility.Visible;

    /// <summary>The edit shown, when it can be applied.</summary>
    public ProgramEdit? Edit { get; private set; }

    public void Open(EditTool tool)
    {
        _loading = true;
        Tool = tool;
        ShowTitle();
        TitleIcon.Data = (Geometry)FindResource(tool switch
        {
            EditTool.Number => "IconNumber",
            EditTool.RemoveNumbers => "IconUnnumber",
            EditTool.ToCentres => "IconArcCentre",
            EditTool.ToRadius => "IconArcRadius",
            EditTool.Spaces => "IconSpaces",
            EditTool.Distances => "IconDistances",
            EditTool.Units => "IconUnits",
            EditTool.Mirror => "IconMirror",
            EditTool.Rotate => "IconRotate",
            EditTool.Scale => "IconScale",
            _ => "IconShift",
        });
        foreach (var (panel, of) in new (WrapPanel, EditTool)[] { (NumberOptions, EditTool.Number), (SpaceOptions, EditTool.Spaces), (DistanceOptions, EditTool.Distances), (ShiftOptions, EditTool.Shift),
                     (MirrorOptions, EditTool.Mirror), (RotateOptions, EditTool.Rotate), (ScaleOptions, EditTool.Scale) })
            panel.Visibility = tool == of ? Visibility.Visible : Visibility.Collapsed;
        // A change of the path is not done twice by mistake.
        ShiftX.Text = ShiftY.Text = ShiftZ.Text = RotateAngle.Text = "0";
        ScaleFactor.Text = "1";
        _loading = false;
        Working();
        Visibility = Visibility.Visible;
        var first = tool switch { EditTool.Number => NumberStart, EditTool.Shift => ShiftX, EditTool.Rotate => RotateAngle, EditTool.Scale => ScaleFactor, _ => null };
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            if (first is null)
                ApplyButton.Focus();
            else
            {
                first.Focus();
                first.SelectAll();
            }
        });
    }

    /// <summary>The language was changed: the texts that are not in the XAML; what the tool would change is worked out again by the viewer.</summary>
    public void RefreshTexts(bool editor, bool inches)
    {
        ShowTitle();
        SetTarget(editor, inches);
    }

    private void ShowTitle()
    {
        LocalText title = Tool switch
        {
            EditTool.Number => "Number the lines",
            EditTool.RemoveNumbers => "Remove the line numbers",
            EditTool.ToCentres => "Arcs with R to I J K",
            EditTool.ToRadius => "Arcs with I J K to R",
            EditTool.Spaces => "Tidy the spaces",
            EditTool.Distances => "Places and distances (G90 / G91)",
            EditTool.Units => "Millimetres and inches",
            EditTool.Mirror => "Mirror the program",
            EditTool.Rotate => "Rotate the program",
            EditTool.Scale => "Scale the program",
            _ => "Shift the origin",
        };
        LocalText hint = Tool switch
        {
            EditTool.Number => "Jumps to a line (GOTO, M99 P…) follow the new numbers. Comments and program numbers are left as they are.",
            EditTool.RemoveNumbers => "A number that something jumps to stays.",
            EditTool.ToCentres => "The radius is replaced by the centre of the arc.",
            EditTool.ToRadius => "The centre is replaced by the radius. Half and full circles keep their centre: a radius does not hold them safely.",
            EditTool.Spaces => "Comments, macros and lines with a formula are left as they are.",
            EditTool.Distances => "Drilling cycles and lines after a tool change stay as they are; G90 and G91 are written where the way changes.",
            EditTool.Units => "G21 becomes G20, or back. Lengths, feeds and the tool sizes in comments follow. The offsets on the control are not touched.",
            EditTool.Mirror => "About the zero of the program. Arcs run the other way and G41 becomes G42: climb milling becomes conventional.",
            EditTool.Rotate => "About the zero of the program, in X and Y. Depths, tools and feeds stay.",
            EditTool.Scale => "From the zero of the program, in X and Y only. Depths, tools and feeds stay.",
            _ => "Added to every absolute coordinate: with Z 5 the program runs 5 higher. Incremental moves and depths stay.",
        };
        (TitleText.Text, HintText.Text) = (title.Local, hint.Local);
    }

    public void Close()
    {
        if (!IsOpen)
            return;
        Visibility = Visibility.Collapsed;
        Clear();
        Closed?.Invoke();
    }

    /// <summary>What Apply does: into Notepad++, or into a file.</summary>
    public void SetTarget(bool editor, bool inches)
    {
        ApplyButton.Content = editor ? T("Apply in Notepad++") : T("Save as…");
        ApplyButton.ToolTip = editor ? T("Changes these lines in Notepad++; one Undo there takes it all back. The file is not saved.")
            : T("Writes the changed program to a file you choose");
        ShiftUnit.Text = inches ? "inch" : "mm";
    }

    /// <summary>The tool with the settings as they are now, to be run in the background; null (and says why) when a box is not a number.</summary>
    public Func<string, InterpreterOptions, ProgramEdit>? Job()
    {
        switch (Tool)
        {
            case EditTool.Number:
                if (!int.TryParse(NumberStart.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int start)
                    || !int.TryParse(NumberStep.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int step))
                    return Wrong("The first number and the step must be whole numbers.");
                var settings = new RenumberOptions(NumberLines.SelectedIndex == 1 ? NumberedLines.Numbered : NumberedLines.All, start, step, NumberSpace.IsChecked == true);
                return (text, options) => Renumber.Run(text, settings, options);
            case EditTool.RemoveNumbers:
                return (text, options) => Renumber.Run(text, new RenumberOptions(NumberedLines.None), options);
            case EditTool.ToCentres:
                return ArcForm.ToCentres;
            case EditTool.ToRadius:
                return ArcForm.ToRadius;
            case EditTool.Spaces:
                bool blanks = SpaceKind.SelectedIndex == 0;
                return (text, options) => Spacing.Run(text, blanks, options);
            case EditTool.Distances:
                return DistanceKind.SelectedIndex == 0 ? DistanceForm.ToIncremental : DistanceForm.ToAbsolute;
            case EditTool.Units:
                return UnitForm.Swap;
            case EditTool.Mirror:
                bool alongX = MirrorAxis.SelectedIndex == 0;
                return (text, options) => PathTransform.Mirror(text, alongX, options);
            case EditTool.Rotate:
                if (!Read(RotateAngle, out double degrees))
                    return Wrong("The angle must be a number.");
                if (degrees % 360 == 0)
                    return Wrong("Write the angle, in degrees.", Plain);
                return (text, options) => PathTransform.Rotate(text, degrees, options);
            case EditTool.Scale:
                if (!Read(ScaleFactor, out double factor) || factor <= 0)
                    return Wrong("The factor must be a number above 0.");
                if (factor == 1)
                    return Wrong("Write the factor: 1 changes nothing.", Plain);
                return (text, options) => PathTransform.Scale(text, factor, options);
            default:
                if (!Read(ShiftX, out double x) || !Read(ShiftY, out double y) || !Read(ShiftZ, out double z))
                    return Wrong("X, Y and Z must be numbers.");
                if (x == 0 && y == 0 && z == 0)
                    return Wrong("Write how far to shift, in X, Y or Z.", Plain);
                return (text, options) => OriginShift.Run(text, new Vec3(x, y, z), options);
        }

        static bool Read(TextBox box, out double value)
        {
            string text = box.Text.Trim().Replace(',', '.');
            value = 0;
            return text.Length == 0
                || (double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && Math.Abs(value) < 1e5);
        }

        Func<string, InterpreterOptions, ProgramEdit>? Wrong(LocalText why, Brush? colour = null)
        {
            Clear();
            Say(why, colour ?? Amber);
            return null;
        }
    }

    /// <summary>The settings or the program changed: what is shown no longer holds.</summary>
    public void Working()
    {
        Edit = null;
        ApplyButton.IsEnabled = false;
        Say("Working it out…", Plain);
    }

    public void Fail(LocalText why)
    {
        Clear();
        Say(why, Amber);
    }

    public void Show(ProgramEdit edit, IReadOnlyList<EditRow> rows)
    {
        LineList.ItemsSource = rows;
        ListFrame.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool any = edit.Refusal is null && edit.Lines.Count > 0;
        Edit = any ? edit : null;
        ApplyButton.IsEnabled = any;
        if (edit.Refusal is { } why)
            Say(why, Amber);
        else if (!any)
            Say("There is nothing to change.", Plain);
        else
        {
            LocalText lines = $"{edit.Lines.Count} {edit.Lines.Count:line changes|lines change}";
            LocalText path = Tool switch
            {
                EditTool.Shift => "the path was compared move by move: the same, only shifted",
                EditTool.Units => "the path was compared move by move: the same, but for the rounding",
                EditTool.Mirror => "the path was compared move by move: the same, only mirrored",
                EditTool.Rotate => "the path was compared move by move: the same, only turned",
                EditTool.Scale => "the path was compared move by move: the same, only scaled",
                _ => "the path was compared move by move: the same",
            };
            Say($"{lines} · {path}", Plain);
        }
    }

    private void Clear()
    {
        Edit = null;
        ApplyButton.IsEnabled = false;
        LineList.ItemsSource = null;
        ListFrame.Visibility = Visibility.Collapsed;
    }

    private void Say(LocalText text, Brush colour)
    {
        ResultText.Text = text.Local;
        ResultText.Foreground = colour;
    }

    private void Setting_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        Working();
        SettingsChanged?.Invoke();
    }

    private void Line_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: EditRow row })
            LineChosen?.Invoke(row.Line);
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Edit is not null)
            Applied?.Invoke();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Card_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !NumberLines.IsDropDownOpen && !SpaceKind.IsDropDownOpen && !MirrorAxis.IsDropDownOpen && !DistanceKind.IsDropDownOpen)
        {
            e.Handled = true;
            Close();
        }
    }
}

/// <summary>A line in the preview: changed, or left as it is for the reason in the note.</summary>
public sealed record EditRow(int Line, string Old, string? New, string? Note)
{
    public string Number => (Line + 1).ToString(CultureInfo.InvariantCulture);
    public string Arrow => New is null ? "" : "→";
    public Visibility NoteVisibility => Note is null ? Visibility.Collapsed : Visibility.Visible;

    public static IReadOnlyList<EditRow> For(ProgramEdit edit)
    {
        var text = edit.Source.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
        var notes = edit.Notes.GroupBy(n => n.Line).ToDictionary(g => g.Key, g => string.Join(" ", g.Select(n => n.Text.Local)));
        return [.. edit.Lines.Keys.Union(notes.Keys).Where(l => l >= 0 && l < text.Length).Order()
            .Select(l => new EditRow(l, text[l].Trim(), edit.Lines.TryGetValue(l, out var changed) ? changed.Trim() : null, notes.GetValueOrDefault(l)))];
    }
}
