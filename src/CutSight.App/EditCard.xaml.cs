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
public enum EditTool { Number, RemoveNumbers, ToCentres, ToRadius, Shift }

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
            _ => "IconShift",
        });
        NumberOptions.Visibility = tool == EditTool.Number ? Visibility.Visible : Visibility.Collapsed;
        ShiftOptions.Visibility = tool == EditTool.Shift ? Visibility.Visible : Visibility.Collapsed;
        if (tool == EditTool.Shift)
            ShiftX.Text = ShiftY.Text = ShiftZ.Text = "0"; // a shift is not done twice by mistake
        _loading = false;
        Working();
        Visibility = Visibility.Visible;
        var first = tool switch { EditTool.Number => NumberStart, EditTool.Shift => ShiftX, _ => null };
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
            _ => "Shift the origin",
        };
        LocalText hint = Tool switch
        {
            EditTool.Number => "Jumps to a line (GOTO, M99 P…) follow the new numbers. Comments and program numbers are left as they are.",
            EditTool.RemoveNumbers => "A number that something jumps to stays.",
            EditTool.ToCentres => "The radius is replaced by the centre of the arc.",
            EditTool.ToRadius => "The centre is replaced by the radius. Half and full circles keep their centre: a radius does not hold them safely.",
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
            LocalText path = Tool == EditTool.Shift ? "the path was compared move by move: the same, only shifted" : "the path was compared move by move: the same";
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
        if (e.Key == Key.Escape && !NumberLines.IsDropDownOpen)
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
