using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Setup;

namespace CutSight.App;

/// <summary>The tools of the Edit menu.</summary>
public enum EditTool { Number, RemoveNumbers, Spaces, ToCentres, ToRadius, Distances, Units, Percent, Shift, Mirror, Rotate, Scale }

/// <summary>
/// One editing tool: its settings, the lines it would change (as they are, as they would be) and why some stay.
/// Nothing is changed until Apply.
/// </summary>
internal sealed class EditPage : SidePage
{
    private static readonly Brush Plain = PageParts.Brush("#F2F2F2"), Amber = PageParts.Brush("#FFC857");

    private readonly TextBlock _hint = PageParts.Tip(""), _result = PageParts.Text("", 11.5);
    private readonly StackPanel _options = new();
    private readonly ChangedLines _list = new();
    private readonly List<Action> _follow = [];

    private Vec3 _shift; // in the unit of the program
    private double _angle, _factor = 1, _start = 10, _step = 10, _feed = 100, _speed = 100;
    private int? _tool;
    private IReadOnlyList<int> _tools = [];
    private bool _mirrorX = true, _onlyNumbered, _space = true, _blanks = true, _toDistances = true, _inches;

    public EditPage()
    {
        Fixed.Children.Add(_options);
        Fixed.Children.Add(_hint);
        Fixed.Children.Add(_result);
        _result.Margin = new Thickness(0, 4, 0, 6);
        _list.Margin = new Thickness(12, 0, 12, 0);
        _list.LineChosen += line => LineChosen?.Invoke(line);
        Layout.Children.Add(_list);
        SecondPressed += Close;
        MainPressed += () =>
        {
            if (Edit is not null)
                Applied?.Invoke();
        };
    }

    public event Action? SettingsChanged;
    public event Action? Applied;
    /// <summary>A row was clicked: its zero-based line.</summary>
    public event Action<int>? LineChosen;

    public EditTool Tool { get; private set; }

    /// <summary>The edit shown, when it can be applied.</summary>
    public ProgramEdit? Edit { get; private set; }

    /// <summary>The tool changes the path itself, not only how it is written.</summary>
    public bool MovesPath => Tool is EditTool.Shift or EditTool.Mirror or EditTool.Rotate or EditTool.Scale;

    /// <summary>How far the origin is shifted, mm.</summary>
    public Vec3 Shift
    {
        get => _shift * Unit;
        set => Change(() => _shift = value * (1 / Unit));
    }

    private double Unit => _inches ? 25.4 : 1;

    public void Open(EditTool tool)
    {
        Tool = tool;
        // A change of the path is not done twice by mistake.
        (_shift, _angle, _factor) = (default, 0, 1);
        (_feed, _speed, _tool) = (100, 100, null);
        Build();
        Working();
    }

    /// <summary>As if they were written on the page, for the pictures of the interface.</summary>
    public void Set(double angle, double factor, Vec3 shift) => Change(() => (_angle, _factor, _shift) = (angle, factor, shift));

    /// <summary>The tools of the program, to choose one of.</summary>
    public void SetTools(IReadOnlyList<int> tools)
    {
        if (tools.SequenceEqual(_tools))
            return;
        _tools = tools;
        if (_tool is { } tool && !tools.Contains(tool))
            _tool = null;
        if (Tool == EditTool.Percent)
            Build();
    }

    /// <summary>The language was changed: what the tool would change is worked out again by the viewer.</summary>
    public void Rebuild() => Build();

    private void Change(Action change)
    {
        change();
        foreach (var follow in _follow)
            follow();
        Working();
        SettingsChanged?.Invoke();
    }

    /// <summary>The fields and choices of the tool.</summary>
    private void Build()
    {
        ShowTitle();
        _options.Children.Clear();
        _follow.Clear();
        if (MovesPath)
        {
            _options.Children.Add(PageParts.Tiles(
                PageParts.Tile("PartMove", T("Move"), Tool == EditTool.Shift, () => Switch(EditTool.Shift)),
                PageParts.Tile("PartMirror", T("Mirror"), Tool == EditTool.Mirror, () => Switch(EditTool.Mirror)),
                PageParts.Tile("PartRotate", T("Rotate"), Tool == EditTool.Rotate, () => Switch(EditTool.Rotate)),
                PageParts.Tile("PartScale", T("Scale"), Tool == EditTool.Scale, () => Switch(EditTool.Scale))));
        }
        switch (Tool)
        {
            case EditTool.Shift:
                for (int k = 0; k < 3; k++)
                {
                    int axis = k;
                    Field(T($"Add to {"XYZ"[axis].ToString()}"), () => StockEdit.On(_shift, axis), v => _shift = StockEdit.With(_shift, axis, v), _inches ? 0.05 : 1, _inches ? "in" : "mm");
                }
                break;
            case EditTool.Mirror:
                _options.Children.Add(PageParts.Choice((T("Left ↔ right"), _mirrorX, () => Pick(() => _mirrorX = true)), (T("Front ↔ back"), !_mirrorX, () => Pick(() => _mirrorX = false))));
                break;
            case EditTool.Rotate:
                Chips(() => _angle, v => _angle = v, ("90°", 90), ("180°", 180), ("-90°", -90));
                var turn = PageParts.Slider(T("Angle"), -180, 180, 1, v =>
                {
                    if (Math.Round(v) != Math.Round(_angle))
                        Change(() => _angle = Math.Round(v));
                });
                _follow.Add(() => turn.Value = _angle);
                turn.Margin = new Thickness(0, 4, 0, 2);
                _options.Children.Add(turn);
                Field(T("Angle, plus is counter-clockwise"), () => _angle, v => _angle = v, 1, "°");
                break;
            case EditTool.Scale:
                Chips(() => _factor, v => _factor = v, ("× 0.5", 0.5), ("× 1.5", 1.5), ("× 2", 2));
                Field(T("Factor, in X and Y"), () => _factor, v => _factor = v, 0.1, null);
                break;
            case EditTool.Number:
                _options.Children.Add(PageParts.Choice((T("All lines"), !_onlyNumbered, () => Pick(() => _onlyNumbered = false)), (T("Only those with a number"), _onlyNumbered, () => Pick(() => _onlyNumbered = true))));
                Field(T("From"), () => _start, v => _start = v, 10, null);
                Field(T("by"), () => _step, v => _step = v, 5, null);
                _options.Children.Add(PageParts.Check(T("Space after the number"), _space, on => Change(() => _space = on)));
                break;
            case EditTool.Spaces:
                _options.Children.Add(PageParts.Choice((T("One space between words"), _blanks, () => Pick(() => _blanks = true)), (T("No spaces"), !_blanks, () => Pick(() => _blanks = false))));
                break;
            case EditTool.Percent:
                Chips(() => _feed, v => _feed = v, ("80%", 80), ("90%", 90), ("110%", 110), ("120%", 120));
                Field(T("Feed"), () => _feed, v => _feed = v, 5, "%");
                Field(T("Spindle speed"), () => _speed, v => _speed = v, 5, "%");
                if (_tools.Count > 1)
                {
                    _options.Children.Add(PageParts.Chips([PageParts.Chip(T("All tools"), _tool is null, () => Pick(() => _tool = null)),
                        .. _tools.Select(t => PageParts.Chip($"T{t}", _tool == t, () => Pick(() => _tool = t)))]));
                }
                break;
            case EditTool.Distances:
                _options.Children.Add(PageParts.Choice((T("G90 to G91"), _toDistances, () => Pick(() => _toDistances = true)), (T("G91 to G90"), !_toDistances, () => Pick(() => _toDistances = false))));
                break;
        }
        foreach (var follow in _follow)
            follow();

        void Switch(EditTool tool)
        {
            if (tool == Tool)
                return;
            Open(tool);
            SettingsChanged?.Invoke();
        }

        // A choice whose look changes with it.
        void Pick(Action change)
        {
            change();
            Build();
            Change(() => { });
        }

        void Field(string name, Func<double> value, Action<double> set, double step, string? unit)
        {
            var box = new NumberBox(name, 1, step, 74);
            box.Changed += v => Change(() => set(v));
            _follow.Add(() => box.Show(value()));
            _options.Children.Add(unit is null ? PageParts.Row(name, box) : PageParts.Row(name, box, PageParts.Text(unit)));
        }

        void Chips(Func<double> value, Action<double> set, params (string Text, double Value)[] all)
        {
            var chips = all.Select(c => (Chip: PageParts.Chip(c.Text, false, () => Change(() => set(c.Value))), c.Value)).ToList();
            _follow.Add(() => chips.ForEach(c => c.Chip.IsChecked = c.Value == value()));
            _options.Children.Add(PageParts.Chips(chips.Select(c => c.Chip)));
        }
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
            EditTool.Percent => "Feeds and speeds by percent",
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
            EditTool.Percent => "Every F and S written in the program, for one tool or for all. Where the feed belongs to a thread, both stay.",
            EditTool.Mirror => "About the zero of the program. Arcs run the other way and G41 becomes G42: climb milling becomes conventional.",
            EditTool.Rotate => "About the zero of the program, in X and Y. Depths, tools and feeds stay.",
            EditTool.Scale => "From the zero of the program, in X and Y only. Depths, tools and feeds stay.",
            _ => "Added to every absolute coordinate: with Z 5 the program runs 5 higher. Incremental moves and depths stay.",
        };
        (Title, _hint.Text) = (title.Local, hint.Local);
    }

    /// <summary>What Apply does: into Notepad++, or into a file.</summary>
    public void SetTarget(bool editor, bool inches)
    {
        Buttons(T("Cancel"), editor ? T("Apply in Notepad++") : T("Save as…"));
        Main.ToolTip = editor ? T("Changes these lines in Notepad++; one Undo there takes it all back. The file is not saved.")
            : T("Writes the changed program to a file you choose");
        if (inches == _inches)
            return;
        _inches = inches;
        Build();
    }

    /// <summary>The tool with the settings as they are now, to be run in the background; null (and says why) when a box is not a number.</summary>
    public Func<string, InterpreterOptions, ProgramEdit>? Job()
    {
        switch (Tool)
        {
            case EditTool.Number:
                if (_start != Math.Floor(_start) || _step != Math.Floor(_step) || _start < 0 || _step < 1 || _start > 1e6 || _step > 1e6)
                    return Wrong("The first number and the step must be whole numbers.");
                var settings = new RenumberOptions(_onlyNumbered ? NumberedLines.Numbered : NumberedLines.All, (int)_start, (int)_step, _space);
                return (text, options) => Renumber.Run(text, settings, options);
            case EditTool.RemoveNumbers:
                return (text, options) => Renumber.Run(text, new RenumberOptions(NumberedLines.None), options);
            case EditTool.ToCentres:
                return ArcForm.ToCentres;
            case EditTool.ToRadius:
                return ArcForm.ToRadius;
            case EditTool.Spaces:
                bool blanks = _blanks;
                return (text, options) => Spacing.Run(text, blanks, options);
            case EditTool.Distances:
                return _toDistances ? DistanceForm.ToIncremental : DistanceForm.ToAbsolute;
            case EditTool.Units:
                return UnitForm.Swap;
            case EditTool.Percent:
                var (feed, speed, tool) = (_feed, _speed, _tool);
                if (feed == 100 && speed == 100)
                    return Wrong("Write how much of the feed and of the speed is to stay: 100% changes nothing.", Plain);
                return (text, options) => FeedsByPercent.Run(text, feed, speed, tool, options);
            case EditTool.Mirror:
                bool alongX = _mirrorX;
                return (text, options) => PathTransform.Mirror(text, alongX, options);
            case EditTool.Rotate:
                double degrees = _angle;
                if (degrees % 360 == 0)
                    return Wrong("Write the angle, in degrees.", Plain);
                return (text, options) => PathTransform.Rotate(text, degrees, options);
            case EditTool.Scale:
                double factor = _factor;
                if (factor <= 0)
                    return Wrong("The factor must be a number above 0.");
                if (factor == 1)
                    return Wrong("Write the factor: 1 changes nothing.", Plain);
                return (text, options) => PathTransform.Scale(text, factor, options);
            default:
                var shift = _shift;
                if (shift == default)
                    return Wrong("Write how far to shift, in X, Y or Z.", Plain);
                return (text, options) => OriginShift.Run(text, shift, options);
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
        Main.IsEnabled = false;
        Say("Working it out…", Plain);
    }

    public void Fail(LocalText why)
    {
        Clear();
        Say(why, Amber);
    }

    public void Show(ProgramEdit edit, IReadOnlyList<EditRow> rows)
    {
        _list.List.ItemsSource = rows;
        _list.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool any = edit.Refusal is null && edit.Lines.Count > 0;
        Edit = any ? edit : null;
        Main.IsEnabled = any;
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
        Main.IsEnabled = false;
        _list.List.ItemsSource = null;
        _list.Visibility = Visibility.Collapsed;
    }

    private void Say(LocalText text, Brush colour)
    {
        _result.Text = text.Local;
        _result.Foreground = colour;
    }
}

/// <summary>A line in the preview: changed, or left as it is for the reason in the note.</summary>
public sealed record EditRow(int Line, string Old, string? New, string? Note)
{
    private static readonly Brush Gone = PageParts.Brush("#E89A96");

    public string Number => (Line + 1).ToString(CultureInfo.InvariantCulture);
    public Brush OldColour => New is null ? Brushes.White : Gone;
    public Visibility NewVisibility => New is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility NoteVisibility => Note is null ? Visibility.Collapsed : Visibility.Visible;

    public static IReadOnlyList<EditRow> For(ProgramEdit edit)
    {
        var text = edit.Source.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
        var notes = edit.Notes.GroupBy(n => n.Line).ToDictionary(g => g.Key, g => string.Join(" ", g.Select(n => n.Text.Local)));
        return [.. edit.Lines.Keys.Union(notes.Keys).Where(l => l >= 0 && l < text.Length).Order()
            .Select(l => new EditRow(l, text[l].Trim(), edit.Lines.TryGetValue(l, out var changed) ? changed.Trim() : null, notes.GetValueOrDefault(l)))];
    }
}
