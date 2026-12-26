using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CutSight.Core;
using CutSight.Core.Languages;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.App;

/// <summary>A tool of the open program, and where it is from.</summary>
/// <param name="Source">Where the program or the viewer has it from, in a sentence.</param>
/// <param name="Reset">What takes it back to what the program says otherwise; null when there is nothing to take back.</param>
internal sealed record ProgramTool(int Number, ToolDefinition Tool, string Source, string? Reset = null, string? ResetTip = null)
{
    public bool Assumed => Tool.Description is "assumed";

    /// <summary>The program says what it is, so another one set in the viewer is for this program alone.</summary>
    public bool IsSaid { get; init; }

    /// <summary>A comment of the program or its CAM folder says what it is, and only a comment wins over that.</summary>
    public bool OnlyInProgram { get; init; }
}

/// <summary>
/// The tools: those of the program, those saved by name and common ones to start from, for milling, turning and wire EDM. The fields, the line
/// of text and the drawing are three views of one tool; whichever is changed, the others follow.
/// </summary>
public partial class ToolCard : UserControl
{
    /// <summary>A line of the list: a tool, or the title of a group.</summary>
    internal sealed record Item(string Name, string? Detail = null, string? Text = null, ToolDefinition? Tool = null)
    {
        public Geometry? Image { get; } = Tool is null ? null : PictureOf(Tool);

        public bool IsTool => Tool is not null;

        public double NameSize => IsTool ? 12.5 : 11;

        public Visibility ImageShown => IsTool ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>Of a title that opens and closes: which group, and whether it is open.</summary>
        public string? Group { get; init; }

        public bool Open { get; init; }

        public string Chevron => Open ? "\uE70D" : "\uE76C";

        public Visibility ChevronShown => Group is null ? Visibility.Collapsed : Visibility.Visible;

        /// <summary>A tool can be chosen and a group can be opened; other lines only say something.</summary>
        public bool Clickable => IsTool || Group is not null;

        public double NameOpacity => IsTool ? 1 : 0.8;

        public ProgramTool? InProgram { get; init; }

        public SavedTool? Saved { get; init; }

        public int? InTable { get; init; }
    }

    private sealed record ToolType(string Name, ToolDefinition Start, bool Chosen)
    {
        public Geometry Image { get; } = PictureOf(Start);
    }

    /// <summary>An entry of a drop-down list and what it stands for.</summary>
    private sealed record Choice(object? Value, string Text)
    {
        public override string ToString() => Text;
    }

    private static readonly Brush CutterFill = Frozen("#E6BD52"), ShankFill = Frozen("#5E6B7D"), HolderFill = Frozen("#3C4757"), Edge = Frozen("#14181F"),
        Grid = Frozen("#1AFFFFFF"), Mark = Frozen("#FF6B6B"), Way = Frozen("#6DB8FF"), Mill = Frozen("#9EB7EA");

    private readonly Dictionary<Control, string> _shown = [];
    private readonly HashSet<Control> _wrong = [];
    private IReadOnlyList<ProgramTool> _program = [];
    private IReadOnlyList<SavedTool> _saved = [];
    private IReadOnlyDictionary<int, ToolDefinition> _table = new Dictionary<int, ToolDefinition>();
    private ToolUse _use, _programUse;
    private ToolDefinition _tool = ToolDefinition.Default(0, 10);
    private Control? _typing;
    private bool _loading, _inch, _open, _edited;

    /// <summary>The line whose tool is in the fields: it stays the same when a search or a closed group hides it.</summary>
    private Item? _item;

    /// <summary>Every tool of the kind that is looked at, also those that the list does not show now.</summary>
    private IReadOnlyList<Item> _all = [];

    /// <summary>The groups that the user closed.</summary>
    private readonly HashSet<string> _closed = [];

    public ToolCard() => InitializeComponent();

    /// <summary>The tool is to be used in the program under this number.</summary>
    internal event Action<ToolDefinition, int>? Used;

    /// <summary>What was set for the tool of this number is to be taken back.</summary>
    internal event Action<int>? Reset;

    /// <summary>A tool is to be kept by its name, in the place of one that has it.</summary>
    internal event Action<SavedTool>? Saved;

    internal event Action<SavedTool>? Forgotten;

    /// <summary>A tool is to be taken out of the tool table.</summary>
    internal event Action<int>? TableForgotten;

    /// <summary>The model of a tool is to be chosen, for a shape of its own.</summary>
    internal event Action? ModelAsked;

    private double Unit => _inch ? 25.4 : 1;

    private static Brush Frozen(string colour)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour));
        brush.Freeze();
        return brush;
    }

    // ---------------------------------------------------------------- list

    /// <param name="program">The tools of the open program; empty when there is none.</param>
    /// <param name="use">What the program is for.</param>
    /// <param name="open">There is a program to put a tool into.</param>
    /// <param name="inch">The program is in inches: so are the fields.</param>
    /// <param name="table">The tool table of the viewer, by T number.</param>
    /// <param name="number">The tool of the program to show first.</param>
    internal void Show(IReadOnlyList<ProgramTool> program, ToolUse use, bool open, bool inch, IReadOnlyList<SavedTool> saved, IReadOnlyDictionary<int, ToolDefinition> table, int? number = null)
    {
        (_program, _use, _programUse, _open, _inch, _saved, _table) = (program, use, use, open, inch, saved, table);
        ShowUse();
        _loading = true;
        TargetList.ItemsSource = program.Select(t => new Choice(t.Number, $"T{t.Number}")).ToList();
        TargetList.SelectedIndex = program.Count > 0 ? 0 : -1;
        SearchBox.Text = "";
        _loading = false;
        FillList();
        ChooseFirst(_all.FirstOrDefault(i => i.InProgram is { } t && t.Number == (number ?? t.Number)) ?? _all[0]);
    }

    /// <summary>Chooses a tool, with its group open so that it is seen in the list.</summary>
    private void ChooseFirst(Item item)
    {
        if (ToolList.Items.OfType<Item>().All(i => !ReferenceEquals(i, item)))
        {
            _closed.Remove(GroupOf(item));
            FillList();
            item = _all.First(i => i.InProgram?.Number == item.InProgram?.Number && i.Saved == item.Saved && i.InTable == item.InTable && i.Text == item.Text);
        }
        ToolList.SelectedItem = item;
        ToolList.ScrollIntoView(item);
    }

    /// <summary>The same program was read again: its tools are those of now. What is being edited stays, and so does the kind that is looked at.</summary>
    internal void Refresh(IReadOnlyList<ProgramTool> program, bool open, bool inch)
    {
        if (inch != _inch)
        {
            Show(program, _programUse, open, inch, _saved, _table);
            return;
        }
        var chosen = _item;
        int? target = Target;
        (_program, _open) = (program, open);
        _loading = true;
        TargetList.ItemsSource = program.Select(t => new Choice(t.Number, $"T{t.Number}")).ToList();
        TargetList.SelectedItem = TargetList.Items.OfType<Choice>().FirstOrDefault(c => Equals(c.Value, target));
        if (TargetList.SelectedItem is null && program.Count > 0)
            TargetList.SelectedIndex = 0;
        FillList();
        var same = chosen is null ? null : _all.FirstOrDefault(i => i.InProgram?.Number == chosen.InProgram?.Number && i.Saved == chosen.Saved
            && i.InTable == chosen.InTable && (chosen.InProgram is not null || i.Text == chosen.Text));
        ToolList.SelectedItem = same;
        _loading = false;
        _item = same;
        // What the program says now, unless something is being changed here.
        if (!_edited && same?.InProgram is not null)
            Choose(same);
        ShowUsable();
    }

    /// <summary>The saved tools changed; the one that is being edited stays.</summary>
    internal void ShowSaved(IReadOnlyList<SavedTool> saved, IReadOnlyDictionary<int, ToolDefinition> table, SavedTool? chosen)
    {
        (_saved, _table) = (saved, table);
        _loading = true;
        if (chosen is not null)
        {
            // The one just saved is to be seen.
            SearchBox.Text = "";
            _closed.Remove(T("Your tools"));
        }
        FillList();
        _item = chosen is null ? null : _all.FirstOrDefault(i => i.Saved == chosen);
        ToolList.SelectedItem = _item;
        _loading = false;
        DeleteButton.Visibility = Shown(chosen is not null);
        if (ToolList.SelectedItem is { } item)
            ToolList.ScrollIntoView(item);
    }

    private void ShowUse()
    {
        MillRadio.IsChecked = _use == ToolUse.Milling;
        TurnRadio.IsChecked = _use == ToolUse.Turning;
        WireRadio.IsChecked = _use == ToolUse.Wire;
    }

    internal void Use_Chosen(object sender, RoutedEventArgs e)
    {
        _use = TurnRadio.IsChecked == true ? ToolUse.Turning : WireRadio.IsChecked == true ? ToolUse.Wire : ToolUse.Milling;
        _loading = true;
        SearchBox.Text = "";
        _loading = false;
        FillList();
        ChooseFirst(_all[0]);
    }

    private void FillList()
    {
        var items = new List<Item>();
        var all = new List<Item>();
        string search = SearchBox.Text.Trim();
        bool Found(Item i) => new[] { i.Name, i.Detail, i.Text }.Any(t => t?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true);
        void Group(string title, IEnumerable<Item> tools)
        {
            var list = tools.ToList();
            all.AddRange(list);
            var found = search.Length == 0 ? list : list.Where(Found).ToList();
            if (found.Count == 0)
                return;
            // While searching every group is open.
            bool open = search.Length > 0 || !_closed.Contains(title);
            items.Add(new Item(title) { Group = title, Open = open });
            if (open)
                items.AddRange(found);
        }

        if (_use == _programUse)
        {
            Group(T("In this program"), _program.Select(t => new Item(_use == ToolUse.Wire ? T("Wire") : $"T{t.Number}",
                t.Assumed ? T("not known") : DetailOf(t.Tool), t.Assumed ? t.Source : SavedTool.Write(t.Tool, _inch), t.Tool) { InProgram = t }));
        }
        Group(T("Your tools"), _saved.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Select(s => (Tool: s, Read: s.Read())).Where(s => s.Read is not null && SavedTool.Fits(s.Read, s.Tool.Use, _use))
            .Select(s => new Item(s.Tool.Name, DetailOf(s.Read!), s.Tool.Text, s.Read) { Saved = s.Tool }));
        if (_use == ToolUse.Milling)
            Group(T("Tool table, for every program"), _table.Values.OrderBy(t => t.Number).Select(t => new Item($"T{t.Number}", DetailOf(t), SavedTool.Write(t, _inch), t) { InTable = t.Number }));
        Group(T("To start from"), SavedTool.Common.Where(c => c.Use == _use).Select(c => (Tool: c, Read: c.Read()!))
            .Select(c => new Item(c.Read.Turning?.Code ?? DetailOf(c.Read), c.Read.Turning is null ? "" : DetailOf(c.Read), c.Tool.Text, c.Read)));
        if (items.Count == 0)
            items.Add(new Item(T("Nothing found")));
        _all = all;
        ToolList.ItemsSource = items;
    }

    private string GroupOf(Item item) => item.InProgram is not null ? T("In this program") : item.Saved is not null ? T("Your tools")
        : item.InTable is not null ? T("Tool table, for every program") : T("To start from");

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        // Before the card is shown there is nothing to search.
        if (_loading || ToolList.ItemsSource is null)
            return;
        ShowList();
    }

    /// <summary>The list again, after a search or a group was opened: the fields stay as they are.</summary>
    private void ShowList()
    {
        var chosen = _item;
        _loading = true;
        FillList();
        ToolList.SelectedItem = chosen is null ? null : ToolList.Items.OfType<Item>().FirstOrDefault(i => i.IsTool && i.InProgram?.Number == chosen.InProgram?.Number
            && i.Saved == chosen.Saved && i.InTable == chosen.InTable && i.Text == chosen.Text);
        _loading = false;
    }

    private void Search_KeyDown(object sender, KeyEventArgs e)
    {
        // Enter in the search is not "Use in the program".
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (ToolList.Items.OfType<Item>().FirstOrDefault(i => i.IsTool) is { } first)
                ToolList.SelectedItem = first;
        }
        else if (e.Key == Key.Escape && SearchBox.Text.Length > 0)
        {
            e.Handled = true;
            SearchBox.Text = "";
        }
    }

    private void Title_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: Item { Group: not null } title })
        {
            e.Handled = true;
            Toggle(title);
        }
    }

    private void Title_Key(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space && sender is ListBoxItem { DataContext: Item { Group: not null } title })
        {
            e.Handled = true;
            Toggle(title);
        }
    }

    private void Toggle(Item title)
    {
        if (title.Group is null || SearchBox.Text.Trim().Length > 0)
            return;
        if (!_closed.Remove(title.Group))
            _closed.Add(title.Group);
        ShowList();
    }

    private string DetailOf(ToolDefinition tool)
    {
        if (tool.Turning is not { } insert)
            return $"Ø{N(tool.Diameter)}" + (tool.Shape == ToolShape.Wire ? "" : $" {(tool.Shape == ToolShape.Drill && !tool.IsTwistDrill ? T("spot drill") : tool.ShapeName.Local)}")
                + (tool.Shape == ToolShape.Bull ? $" R{N(tool.CornerRadius)}" : "") + (tool.Radial is bool radial ? " · " + T("driven") + (radial ? " X" : " Z") : "");
        string text = insert.Holder is { } holder ? $"{holder} · {TurningOutline.ApproachAngle(insert):0.#}°".Replace(" · °", "", StringComparison.Ordinal) : insert.Describe(_inch).Local;
        return insert is { Inside: true, Holder: null } ? text + " · " + T("inside") : insert.Face ? text + " · " + T("in the face") : text;
    }

    private void Tool_Chosen(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && ToolList.SelectedItem is Item { IsTool: true } item)
            Choose(item);
    }

    /// <summary>Puts the tool of a line into the fields.</summary>
    private void Choose(Item item)
    {
        if (item.Tool is not { } tool)
            return;
        _item = item;
        _loading = true;
        NameBox.Text = item.Saved?.Name ?? "";
        if (item.InProgram is { } own)
            TargetList.SelectedItem = TargetList.Items.OfType<Choice>().FirstOrDefault(c => Equals(c.Value, own.Number));
        _loading = false;
        SourceText.Text = item.InProgram?.Source ?? "";
        SourceText.Visibility = Shown(SourceText.Text.Length > 0);
        DeleteButton.Visibility = Shown(item.Saved is not null || item.InTable is not null);
        DropModel();
        // Of a lathe tool that nobody describes there is nothing to draw.
        if (tool is { Description: "assumed", Turning: { } unknown })
            tool = Lathe(TurningToolEdit.New(unknown.Kind, unknown.Inside, unknown.Face));
        Take(tool, null);
        _edited = false;
    }

    // ---------------------------------------------------------------- types

    private static ToolDefinition Lathe(TurningTool tool) => new(0, ToolShape.Turning, 2 * (tool.NoseRadius ?? 0)) { Turning = tool };

    /// <summary>Stands for the tools of a shape of their own: a T-slot cutter.</summary>
    private static readonly ToolDefinition OwnShape = new ToolDefinition(0, ToolShape.Form, 0).WithForm(ToolForm.Parse("D25 L8 D11 L16 D16 L16")!, 8, 40);

    private List<ToolType> Types()
    {
        var turning = _tool.Turning;
        bool drill = _tool.Shape == ToolShape.Drill;
        return _use switch
        {
            ToolUse.Turning =>
            [
                new(T("Outside"), Lathe(TurningToolEdit.New(TurningToolKind.Insert, false)), turning is { Kind: TurningToolKind.Insert, Inside: false }),
                new(T("Boring bar"), Lathe(TurningToolEdit.New(TurningToolKind.Insert, true)), turning is { Kind: TurningToolKind.Insert, Inside: true }),
                new(T("Groove"), Lathe(TurningToolEdit.New(TurningToolKind.Groove, false)), turning is { Kind: TurningToolKind.Groove }),
                new(T("Thread"), Lathe(TurningToolEdit.New(TurningToolKind.Thread, false)), turning is { Kind: TurningToolKind.Thread }),
                new(T("Drill"), new ToolDefinition(0, ToolShape.Drill, 10), drill),
                // Driven tools: what a mill has.
                new(T("Flat"), new ToolDefinition(0, ToolShape.Flat, 10), _tool.Shape == ToolShape.Flat),
                new(T("Ball"), new ToolDefinition(0, ToolShape.Ball, 10), _tool.Shape == ToolShape.Ball),
                new(T("Corner radius"), new ToolDefinition(0, ToolShape.Bull, 10, 1), _tool.Shape == ToolShape.Bull),
                new(T("Custom"), OwnShape, _tool.Shape == ToolShape.Form),
            ],
            ToolUse.Wire => [],
            _ =>
            [
                new(T("Flat"), new ToolDefinition(0, ToolShape.Flat, 10), _tool.Shape == ToolShape.Flat),
                new(T("Ball"), new ToolDefinition(0, ToolShape.Ball, 10), _tool.Shape == ToolShape.Ball),
                new(T("Corner radius"), new ToolDefinition(0, ToolShape.Bull, 10, 1), _tool.Shape == ToolShape.Bull),
                new(T("Drill"), new ToolDefinition(0, ToolShape.Drill, 10), drill && _tool.EffectivePointAngle > 100),
                new(T("Spot, chamfer"), new ToolDefinition(0, ToolShape.Drill, 10, PointAngle: 90), drill && _tool.EffectivePointAngle <= 100),
                new(T("Custom"), OwnShape, _tool.Shape == ToolShape.Form),
            ],
        };
    }

    /// <summary>Only when another one is chosen: they would flicker at every key.</summary>
    private void ShowTypes()
    {
        var types = Types();
        if (TypeList.ItemsSource is not List<ToolType> shown || !shown.Select(t => (t.Name, t.Chosen)).SequenceEqual(types.Select(t => (t.Name, t.Chosen))))
            TypeList.ItemsSource = types;
    }

    private void Type_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { DataContext: ToolType type })
            return;
        if (type.Start.Form is not null)
        {
            // Its shape comes from a model; until there is one the tool stays what it is.
            if (_tool.Form is null)
            {
                ModelAsked?.Invoke();
                TypeList.ItemsSource = null;
                ShowTypes();
            }
            return;
        }
        DropModel();
        var start = type.Start;
        if (start.Turning is null && _tool.Turning is null)
        {
            // Another end on the same mill: its sizes stay.
            start = start with { Diameter = _tool.Diameter, CornerRadius = start.Shape == ToolShape.Bull ? Math.Min(start.CornerRadius, _tool.Diameter / 4) : 0,
                FluteLength = _tool.FluteLength, StickOut = _tool.StickOut, ShankDiameter = _tool.ShankDiameter, Holder = _tool.Holder, Radial = _tool.Radial };
        }
        Take(start, null);
    }

    // ---------------------------------------------------------------- a tool from its model

    private ToolModel? _model;
    private bool _over;
    private IReadOnlyList<LocalText> _modelNotes = [];
    private string? _modelName, _reading;

    /// <summary>What is shown is no longer the tool of the model that was read.</summary>
    private void DropModel()
    {
        (_model, _over, _modelNotes, _modelName, _reading) = (null, false, [], null, null);
        ShowModelPanel();
    }

    /// <summary>A model is being read; null when it was stopped or could not be read.</summary>
    internal void ReadingModel(string? name)
    {
        _reading = name;
        ErrorText.Visibility = Visibility.Collapsed;
        ShowModelPanel();
    }

    /// <summary>Puts the tool of a model into the fields, unless another one was chosen while it was read.</summary>
    internal void ShowModel(ToolModel model, string name, IReadOnlyList<LocalText> problems)
    {
        if (_reading != name)
            return;
        var tool = model.Tool(false, out var notes) with { Radial = _tool.Radial };
        (_model, _over, _modelNotes, _modelName, _reading) = (model, false, [.. problems, .. notes], name, null);
        NameBox.Text = System.IO.Path.GetFileNameWithoutExtension(name);
        Take(tool, null);
    }

    private void Model_Click(object sender, RoutedEventArgs e) => ModelAsked?.Invoke();

    internal void TurnOver_Click(object sender, RoutedEventArgs e)
    {
        if (_model is null)
            return;
        try
        {
            var tool = _model.Tool(!_over, out _) with { Holder = _tool.Holder, Radial = _tool.Radial };
            // Who turns it over knows where the tip is.
            (_over, _modelNotes) = (!_over, []);
            Take(tool, null);
        }
        catch (ToolModelException ex)
        {
            Fail(ex.Reason().Local);
        }
    }

    private void ShowModelPanel()
    {
        ModelPanel.Visibility = Shown(_tool.Form is not null || _reading is not null);
        ModelText.Text = _reading is not null ? T($"Reading {_reading}…") : _modelName is not null ? T($"The shape comes from {_modelName}. It is kept with the tool, so the file is not needed any more.")
            : T("The shape is in the line of text below. Another one can be taken from a model.");
        ModelNotes.Text = string.Join("\n", _modelNotes.Select(n => n.Local));
        ModelNotes.Visibility = Shown(_modelNotes.Count > 0 && _reading is null);
        ModelButtons.IsEnabled = _reading is null;
        TurnOverButton.Visibility = Shown(_model is not null);
    }

    // ---------------------------------------------------------------- fields

    /// <summary>Shows a tool everywhere but in the field that is being typed in.</summary>
    private void Take(ToolDefinition tool, Control? typing)
    {
        (_tool, _typing, _loading, _edited) = (tool, typing, true, true);
        if (typing is null)
        {
            _wrong.Clear();
            ErrorText.Visibility = Visibility.Collapsed;
        }
        ShowTypes();
        var turning = tool.Turning;
        bool insert = turning?.Kind == TurningToolKind.Insert, groove = turning?.Kind == TurningToolKind.Groove, thread = turning?.Kind == TurningToolKind.Thread;
        bool wire = tool.Shape == ToolShape.Wire, mill = turning is null && !wire, bar = turning is not null && TurningOutline.IsBar(turning);

        Only((ShapeField, insert), (ClearanceField, turning?.Insert is not null), (SizeField, turning?.Insert is not null), (CornerAngleField, insert && turning!.Insert is null),
            (WidthField, groove), (DiameterField, mill && tool.Form is null), (WireField, wire), (GapField, wire), (CornerField, tool.Shape == ToolShape.Bull), (PointField, tool.Shape == ToolShape.Drill),
            (ThreadField, thread), (NoseField, turning is not null && turning.Insert is not { Shape: 'R' }), (WhereField, groove || thread), (StyleField, turning?.Insert is not null),
            (HandField, turning?.Holder is not null), (ShankField, !wire && tool.Form is null), (FluteField, mill), (StickOutField, mill || bar || groove), (ApproachField, insert),
            (HeadOffsetField, insert), (HeadLengthField, insert), (HolderField, mill), (TipPanel, insert || groove), (TypeList, !wire), (StandsField, mill && _use == ToolUse.Turning));
        CuttingHead.Header = insert ? T("Insert") : wire ? T("Wire") : T("Tool");
        HoldingHead.Visibility = Shown(!wire);
        Fill(StandsList, [new Choice(null, T("Not given")), new Choice(true, T("X, from the side")), new Choice(false, T("Z, on the face"))], tool.Radial);

        if (insert)
        {
            var code = turning!.Insert;
            Fill(ShapeList, InsertCode.CommonShapes.Append(code?.Shape ?? 'C').Distinct().Select(s => new Choice(s, ShapeName(s))).Append(new Choice(null, T("By its angle"))), code?.Shape);
            if (code is not null)
            {
                Fill(ClearanceList, InsertCode.CommonClearances.Select(c => c.Letter).Append(code.Clearance).Distinct().Select(c => new Choice(c, $"{c} · {(code with { Clearance = c }).ClearanceAngle:0}°")), code.Clearance);
                Fill(SizeList, InsertCode.Sizes(code.Shape).Append(code.Size).Distinct().Order(StringComparer.Ordinal)
                    .Select(s => new Choice(s, $"{s} · {(code.Shape == 'R' ? "Ø" : "")}{N(code.WithSize(s).Edge, _inch ? "0.###" : "0.#")}")), code.Size);
                Fill(StyleList, TurningToolEdit.StylesFor(turning).Append(turning.Holder?.Style).OfType<HolderStyle>().Distinct()
                    .Select(s => new Choice(s, $"{s.Letter} · {s.Angle:0.#}°" + (s.End && !bar ? " · " + T("facing") : s.Offset || bar ? "" : " · " + T("straight")))).Prepend(new Choice(null, T("Not given"))), turning.Holder?.Style);
                Fill(HandList, [new Choice('R', T("R, right")), new Choice('L', T("L, left")), new Choice('N', T("N, neutral"))], turning.Holder?.Hand);
            }
            Put(CornerAngleBox, turning.Angle);
            Put(ApproachBox, turning.Approach);
            Put(HeadOffsetBox, turning.HeadOffset / Unit);
            Put(HeadLengthBox, turning.HeadLength / Unit);
        }
        if (turning is not null)
        {
            Fill(NoseBox, _inch ? [0.0079, 0.0157, 0.0313, 0.0469, 0.0625] : InsertCode.CommonRadii, turning.NoseRadius / Unit);
            Fill(ThreadBox, [60, 55, 30, 29], turning.Angle);
            Put(WidthBox, turning.Width / Unit);
            Fill(WhereList, new[] { new Choice("OD", T("outside")), new Choice("ID", T("inside")) }.Concat(groove ? [new Choice("FACE", T("in the face"))] : []), turning.Face ? "FACE" : turning.Inside ? "ID" : "OD");
            TipLabel.Text = T("Direction of the tip");
            FillTips(turning.Tip ?? TurningOutline.DefaultTip(turning));
        }
        Fill(ShankBox, turning is null ? _inch ? [0.125, 0.25, 0.375, 0.5, 0.625, 0.75, 1] : [3, 4, 6, 8, 10, 12, 16, 20, 25, 32]
            : _inch ? [0.375, 0.5, 0.625, 0.75, 1, 1.25] : [8, 10, 12, 16, 20, 25, 32, 40], (turning is not null ? turning.Shank : tool.ShankDiameter > 0 ? tool.ShankDiameter : null) / Unit);
        ShankLabel.Text = turning is null ? T("Shank Ø") : bar ? T("Bar Ø") : T("Shank");
        ShankBox.ToolTip = turning is null ? T("Empty: as the holder takes it, otherwise as thick as the tool cuts") : null;
        Put(DiameterBox, tool.Diameter / Unit);
        Put(CornerBox, tool.CornerRadius / Unit);
        Put(PointBox, tool.EffectivePointAngle);
        Put(FluteBox, tool.FluteLength / Unit);
        FluteBox.ToolTip = tool.Form is not null ? T("What cuts, from the tip up. 0 = up to the end of its widest part") : T("0 = 2.5 × diameter; for a drill the usual length of its size (DIN 338 / 345)");
        Put(StickOutBox, turning is null ? tool.StickOut / Unit : turning.StickOut / Unit);
        StickOutBox.ToolTip = tool.Form is not null ? T("From the tip to the holder. 0 = the whole shape") : turning is null ? T("From the tip to the holder. 0 = 4 × diameter; for a face mill on an arbor its usual height") : bar ? T("How far the bar stands out of what holds it, from the tip") : T("How far the blade stands out of its shank");
        if (mill)
            ShowHolder(tool, typing);
        Fill(WireBox, _inch ? [0.004, 0.006, 0.008, 0.01, 0.012] : [0.1, 0.15, 0.2, 0.25, 0.3, 0.35], tool.Diameter / Unit);
        Put(GapBox, tool.WireGap / Unit);
        PutText(CodeBox, SavedTool.Write(tool, _inch));
        AbilitiesText.Text = turning is null ? wire ? T($"The cut is {N(2 * tool.CuttingRadius)} {(_inch ? "in" : "mm")} wide.") : "" : TurningOutline.Abilities(turning)?.Local ?? "";
        if (turning?.HolderDoesNotFit == true)
            AbilitiesText.Text = T($"A {turning.Code} insert does not go into the holder {turning.Holder}.") + " " + AbilitiesText.Text;
        if (tool.Form is not null)
            AbilitiesText.Text = T($"It cuts Ø{N(tool.Diameter)} at its widest place.") + (tool.Holder is null && tool.HeldBy is not null ? " " + T("What is above the stick-out is its holder.") : "");
        if (mill && tool.Holder?.Standard is { } standard)
            AbilitiesText.Text = T($"From the nose of the spindle to the tip: {N(standard.Length + tool.EffectiveStickOut)} {(_inch ? "in" : "mm")}.");
        if (tool.ShankDoesNotFit)
            AbilitiesText.Text = T($"A shank of Ø{N(tool.EffectiveShankDiameter)} does not go into this holder.") + " " + AbilitiesText.Text;
        AbilitiesText.Visibility = Shown(AbilitiesText.Text.Length > 0);
        ShowModelPanel();
        (_loading, _typing) = (false, null);
        Draw();
        ShowUsable();

        static void Only(params (FrameworkElement Field, bool Shown)[] fields)
        {
            foreach (var (field, shown) in fields)
                field.Visibility = Shown(shown);
        }
    }

    /// <summary>Stands in the list of tapers for a holder of one's own.</summary>
    private const string OwnSteps = "steps";

    private void ShowHolder(ToolDefinition tool, Control? typing)
    {
        var standard = tool.Holder?.Standard;
        bool steps = tool.Holder is not null && standard is null || ReferenceEquals(typing, HolderBox);
        Fill(TaperList, [new Choice(null, T("Not given")), new Choice(OwnSteps, T("Own steps")), .. SpindleTaper.All.Select(t => new Choice(t, t.Name))], (object?)standard?.Taper ?? (steps ? OwnSteps : null));
        (KindField.Visibility, StepsField.Visibility) = (Shown(standard is not null), Shown(steps));
        (HolderSizeField.Visibility, GaugeField.Visibility) = (KindField.Visibility, KindField.Visibility);
        PutText(HolderBox, steps ? tool.Holder?.WriteSteps(_inch) ?? "" : "");
        if (standard is null)
            return;
        Fill(KindList,
        [
            new Choice(HolderKind.Collet, T("ER collet")), new Choice(HolderKind.Weldon, T("Weldon, screw")), new Choice(HolderKind.Hydraulic, T("Hydraulic")),
            new Choice(HolderKind.Shrink, T("Shrink fit")), new Choice(HolderKind.Arbor, T("Face mill arbor")),
        ], standard.Kind);
        bool collet = standard.Kind == HolderKind.Collet;
        var sizes = _inch && !collet ? (standard.Kind == HolderKind.Arbor ? new[] { 0.75, 1, 1.25, 1.5 } : [0.25, 0.375, 0.5, 0.625, 0.75, 1, 1.25]).Select(s => s * 25.4) : StandardHolder.Sizes(standard.Kind);
        Fill(HolderSizeList, sizes.Append(standard.Size).Distinct().Order().Select(s => new Choice(s, collet ? FormattableString.Invariant($"ER{s}") : $"Ø{N(s)}")), standard.Size);
        Put(GaugeBox, standard.Length / Unit);
    }

    private void Holder_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || sender is not ComboBox { SelectedItem: Choice { Value: var value } })
            return;
        var standard = _tool.Holder?.Standard;
        // What the holder has to take: the shank where it is known, otherwise the tool itself.
        double Held(HolderKind kind) => kind != HolderKind.Arbor && _tool.ShankDiameter > 0 ? _tool.ShankDiameter : _tool.Diameter;
        double generic = Math.Max(1.8 * _tool.Diameter, 16);
        var holder = value switch
        {
            SpindleTaper taper when standard is null => ToolHolder.Of(StandardHolder.Usual(taper, HolderKind.Collet, Held(HolderKind.Collet))),
            SpindleTaper taper => ToolHolder.Of(standard with { Taper = taper, Length = Math.Max(standard.Length, taper.FlangeEnd + 15) }),
            OwnSteps => ToolHolder.Of(_tool.Holder?.Steps ?? [new HolderStep(generic, 30), new HolderStep(generic, 10, 1.6 * generic), new HolderStep(1.6 * generic, 30)]),
            HolderKind kind when standard is not null => ToolHolder.Of(StandardHolder.Usual(standard.Taper, kind, Held(kind))),
            double size when standard is not null => ToolHolder.Of(standard with { Size = size }),
            _ => null,
        };
        Take(Known(_tool with { Holder = holder }), null);
    }

    private static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    private static string ShapeName(char shape) => shape switch
    {
        'W' => T("W · 80° trigon"),
        'T' => T("T · 60° triangle"),
        'S' => T("S · 90° square"),
        'R' => T("R · round"),
        'C' or 'D' or 'V' or 'E' or 'M' => T($"{shape} · {InsertCode.AngleOf(shape):0}° rhombus"),
        _ => $"{shape} · {InsertCode.AngleOf(shape):0}°",
    };

    private string N(double value, string? format = null) => (value / Unit).ToString(format ?? (_inch ? "0.####" : "0.###"), CultureInfo.InvariantCulture);

    private void Put(Control box, double? value) => PutText(box, value?.ToString(_inch ? "0.####" : "0.###", CultureInfo.InvariantCulture) ?? "");

    private void PutText(Control box, string text)
    {
        if (ReferenceEquals(box, _typing))
            return;
        _shown[box] = text;
        _wrong.Remove(box);
        if (box is TextBox t)
            t.Text = text;
        else if (box is ComboBox c)
            c.Text = text;
    }

    /// <summary>A list whose entries can be typed over.</summary>
    private void Fill(ComboBox box, IEnumerable<double> values, double? value)
    {
        if (ReferenceEquals(box, _typing))
            return;
        box.ItemsSource = values.Select(v => v.ToString("0.####", CultureInfo.InvariantCulture)).ToList();
        Put(box, value);
    }

    private static void Fill(ComboBox list, IEnumerable<Choice> choices, object? value)
    {
        var items = choices.ToList();
        list.ItemsSource = items;
        list.SelectedItem = items.FirstOrDefault(c => Equals(c.Value, value));
    }

    private void FillTips(int tip)
    {
        // As the control draws them: X up, Z to the right.
        TipGrid.Children.Clear();
        foreach (int number in new[] { 2, 6, 1, 7, 0, 5, 3, 8, 4 })
        {
            var cell = new RadioButton { Style = (Style)FindResource("TipButton"), Content = number.ToString(CultureInfo.InvariantCulture), GroupName = "ToolTip", IsChecked = number == (tip == 9 ? 0 : tip) };
            cell.Click += (_, _) =>
            {
                if (_tool.Turning is { } turning)
                    Take(_tool with { Turning = turning with { Tip = number } }, null);
            };
            TipGrid.Children.Add(cell);
        }
    }

    private void Choice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || sender is not ComboBox { SelectedItem: Choice { Value: var value } } || _tool.Turning is not { } turning)
            return;
        var insert = turning.Insert;
        char hand = turning.Holder?.Hand ?? 'R';
        var changed = turning;
        if (ReferenceEquals(sender, ShapeList))
        {
            changed = value is char shape ? turning.WithInsert(insert is null ? InsertCode.Usual(shape, turning.Inside) with { Radius = InsertCode.Usual(shape).Radius }
                    : InsertCode.Usual(shape, insert.Clearance != 'N') is var usual && shape != 'R' && insert.Shape != 'R' ? usual.WithRadius(insert.NoseRadius) : usual)
                : turning.WithHolder(null, hand, turning.Shank) with { Insert = null, Edge = null };
        }
        else if (ReferenceEquals(sender, ClearanceList) && insert is not null && value is char clearance)
        {
            changed = turning.WithInsert(insert.WithClearance(clearance));
        }
        else if (ReferenceEquals(sender, SizeList) && insert is not null && value is string size)
        {
            changed = turning.WithInsert(insert.WithSize(size));
        }
        else if (ReferenceEquals(sender, StyleList))
        {
            changed = turning.WithHolder(value as HolderStyle, hand, turning.Shank);
        }
        else if (ReferenceEquals(sender, HandList) && value is char side && turning.Holder is { } holder)
        {
            changed = turning with { Holder = holder.Changed(hand: side) };
        }
        else if (ReferenceEquals(sender, WhereList))
        {
            var start = TurningToolEdit.New(turning.Kind, value is "ID", value is "FACE");
            changed = turning with { Inside = start.Inside, Face = start.Face, Tip = null, Shank = start.Shank, StickOut = start.StickOut };
        }
        TakeLathe(changed, null);
    }

    private void Stands_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && StandsList.SelectedItem is Choice stands)
            Take(Known(_tool with { Radial = stands.Value as bool? }), null);
    }

    private void TakeLathe(TurningTool turning, Control? typing) => Take(_tool with { Diameter = 2 * (turning.NoseRadius ?? 0), Turning = turning, Description = null }, typing);

    private static ToolDefinition Known(ToolDefinition tool) => tool.Description is "assumed" ? tool with { Description = null } : tool;

    private void Number_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading || sender is not Control box)
            return;
        string text = (e.OriginalSource as TextBox)?.Text ?? "";
        if (_shown.GetValueOrDefault(box) == text)
            return; // only shown again
        _shown[box] = text;
        double? value = null;
        bool empty = string.IsNullOrWhiteSpace(text), good = empty;
        if (!empty && double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && number is >= 0 and < 1e5)
            (value, good) = (number, true);
        var tool = _tool;
        if (tool.Turning is { } turning)
        {
            var changed = turning;
            if (ReferenceEquals(box, NoseBox))
                (good, changed) = (good && value is null or < 50, good ? turning.WithNose(value * Unit) : turning);
            else if (ReferenceEquals(box, CornerAngleBox))
                (good, changed) = (value is null or > 0 and <= 360, turning with { Angle = value });
            else if (ReferenceEquals(box, ThreadBox))
                (good, changed) = (value is > 0 and < 180, turning with { Angle = value });
            else if (ReferenceEquals(box, WidthBox))
                (good, changed) = (value > 0, turning with { Width = value * Unit });
            else if (ReferenceEquals(box, ShankBox))
                (good, changed) = (good && value is null or > 0, turning.Holder is null ? turning with { Shank = value * Unit } : value > 0 ? turning.WithHolder(turning.Holder.Style, turning.Holder.Hand, value * Unit) : turning);
            else if (ReferenceEquals(box, StickOutBox))
                (good, changed) = (good && value is null or > 0, turning with { StickOut = value * Unit });
            else if (ReferenceEquals(box, ApproachBox))
                (good, changed) = (good && value is null or (> 20 and < 160), turning with { Approach = value });
            else if (ReferenceEquals(box, HeadOffsetBox))
                (good, changed) = (good && value is null or > 0, turning with { HeadOffset = value * Unit });
            else if (ReferenceEquals(box, HeadLengthBox))
                (good, changed) = (good && value is null or > 0, turning with { HeadLength = value * Unit });
            tool = tool with { Diameter = 2 * (changed.NoseRadius ?? 0), Turning = changed };
        }
        else if (ReferenceEquals(box, DiameterBox))
        {
            (good, tool) = (value > 0, tool with { Diameter = (value ?? 0) * Unit });
        }
        else if (ReferenceEquals(box, WireBox))
        {
            (good, tool) = (value * Unit is > 0 and < 5, tool with { Diameter = (value ?? 0) * Unit });
        }
        else if (ReferenceEquals(box, GapBox))
        {
            tool = tool with { WireGap = (value ?? 0) * Unit };
        }
        else if (ReferenceEquals(box, CornerBox))
        {
            (good, tool) = (value > 0 && value * Unit <= tool.Diameter / 2, tool with { CornerRadius = (value ?? 0) * Unit });
        }
        else if (ReferenceEquals(box, PointBox))
        {
            (good, tool) = (value is > 0 and < 180, tool with { PointAngle = value ?? 0 });
        }
        else if (ReferenceEquals(box, FluteBox))
        {
            tool = tool.WithLengths((value ?? 0) * Unit, tool.StickOut);
        }
        else if (ReferenceEquals(box, StickOutBox))
        {
            tool = tool.WithLengths(tool.FluteLength, (value ?? 0) * Unit);
        }
        else if (ReferenceEquals(box, ShankBox))
        {
            (good, tool) = (good && value is null or > 0, tool with { ShankDiameter = (value ?? 0) * Unit });
        }
        else if (ReferenceEquals(box, GaugeBox) && tool.Holder?.Standard is { } standard)
        {
            good = value * Unit > standard.Taper.FlangeEnd && value * Unit < 1000;
            if (good)
                tool = tool with { Holder = ToolHolder.Of(standard with { Length = value!.Value * Unit }) };
        }
        else if (ReferenceEquals(box, HolderBox))
        {
            var holder = empty ? null : ToolHolder.Parse(text, Unit);
            (good, tool) = (empty || holder is not null, tool with { Holder = holder });
        }

        if (!good)
        {
            _wrong.Add(box);
            Fail(ReferenceEquals(box, HolderBox) ? T("A holder is written with a diameter and a length for each step, from the tool up, e.g. D32 L50 D50 L30.")
                : ReferenceEquals(box, GaugeBox) ? T("The holder must be longer than its flange.")
                : ReferenceEquals(box, CornerBox) ? T("The corner radius must be above 0 and at most half the diameter.")
                : T("This value cannot be right: a size is a number above 0."));
            return;
        }
        _wrong.Remove(box);
        if (_wrong.Count == 0)
            ErrorText.Visibility = Visibility.Collapsed;
        Take(Known(tool), box);
    }

    private void Code_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading || _shown.GetValueOrDefault(CodeBox) == CodeBox.Text)
            return;
        _shown[CodeBox] = CodeBox.Text;
        if (SavedTool.Read(_use, CodeBox.Text, _inch) is not { } tool)
        {
            _wrong.Clear();
            _wrong.Add(CodeBox);
            ErrorText.Visibility = Visibility.Collapsed; // still being typed: told when it is to be used
            return;
        }
        _wrong.Clear();
        ErrorText.Visibility = Visibility.Collapsed;
        DropModel();
        Take(tool, CodeBox);
    }

    // ---------------------------------------------------------------- drawing

    /// <summary>The outlines of a tool as one small picture.</summary>
    private static Geometry PictureOf(ToolDefinition tool)
    {
        // Of a mill only the tool itself: with its holder it would be too small to tell.
        var drawing = ToolDrawing.Of(tool.Holder is null ? tool : tool with { FluteLength = tool.EffectiveFluteLength, StickOut = tool.EffectiveStickOut, Holder = null }, alone: true);
        var picture = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var context = picture.Open())
        {
            foreach (var shape in drawing.Shapes)
            {
                // Only what is in the frame: the shank goes on.
                var points = shape.Outline.Select(p => new Point(Math.Clamp(p.X, drawing.From.X, drawing.To.X), -Math.Clamp(p.Y, drawing.From.Y, drawing.To.Y))).ToList();
                if (points.Max(p => p.X) - points.Min(p => p.X) < 1e-9 || points.Max(p => p.Y) - points.Min(p => p.Y) < 1e-9)
                    continue;
                context.BeginFigure(points[0], isFilled: false, isClosed: true);
                context.PolyLineTo(points.Skip(1).ToList(), isStroked: true, isSmoothJoin: true);
            }
        }
        picture.Freeze();
        return picture;
    }

    private void Draw()
    {
        const double margin = 18;
        Drawing.Children.Clear();
        var drawing = ToolDrawing.Of(_tool);
        double width = Math.Max(drawing.To.X - drawing.From.X, 1e-3), height = Math.Max(drawing.To.Y - drawing.From.Y, 1e-3);
        double scale = Math.Min((Drawing.Width - 2 * margin) / width, (Drawing.Height - 2 * margin) / height);
        double left = Drawing.Width / 2 - scale * (drawing.From.X + drawing.To.X) / 2, bottom = Drawing.Height / 2 + scale * (drawing.From.Y + drawing.To.Y) / 2;
        Point At(double x, double y) => new(left + scale * x, bottom - scale * y);

        double step = new[] { 0.01, 0.02, 0.05, 0.1, 0.2, 0.5, 1, 2, 5, 10, 20, 50, 100 }.First(s => s * Unit * scale >= 12 || s >= 100);
        double grid = step * Unit * scale;
        bool ruled = grid >= 4; // not under a tool of a hundred metres, which someone may be typing
        for (double x = left % grid; ruled && x < Drawing.Width; x += grid)
            Line(new(x, 0), new(x, Drawing.Height), Grid, 1);
        for (double y = bottom % grid; ruled && y < Drawing.Height; y += grid)
            Line(new(0, y), new(Drawing.Width, y), Grid, 1);
        ScaleText.Text = T($"One square is {step} {(_inch ? "in" : "mm")}");

        var turning = _tool.Turning;
        foreach (var shape in drawing.Shapes)
        {
            Drawing.Children.Add(new System.Windows.Shapes.Polygon
            {
                Points = [.. shape.Outline.Select(p => At(p.X, p.Y))],
                Fill = shape.Part switch { ToolPart.Cutter => turning is null ? Mill : CutterFill, ToolPart.Shank => ShankFill, _ => HolderFill },
                Stroke = Edge, StrokeThickness = 1, StrokeLineJoin = PenLineJoin.Round,
            });
        }
        if (turning is not null)
        {
            // How steeply the contour can go down behind the nose, and the point that the program moves.
            int tip = turning.Tip ?? TurningOutline.DefaultTip(turning);
            if (TurningOutline.BackClearance(turning) is > 0 and < 90 and var down && tip is >= 1 and <= 4)
            {
                double along = tip is 2 or 3 ? 1 : -1, up = tip is 3 or 4 ? 1 : -1, reach = 2 * (width + height);
                Line(At(0, 0), At(along * reach * Math.Cos(down * Math.PI / 180), up * reach * Math.Sin(down * Math.PI / 180)), Way, 1.4, dashed: true);
            }
            var point = At(0, 0);
            Line(new(point.X - 6, point.Y), new(point.X + 6, point.Y), Mark, 1.4);
            Line(new(point.X, point.Y - 6), new(point.X, point.Y + 6), Mark, 1.4);
            DrawNose(turning, tip);
        }

        void Line(Point a, Point b, Brush brush, double thickness, bool dashed = false) => Drawing.Children.Add(new System.Windows.Shapes.Line
        {
            X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Stroke = brush, StrokeThickness = thickness, StrokeDashArray = dashed ? [5, 3] : null, IsHitTestVisible = false,
        });
    }

    /// <summary>The corner that cuts, much larger: its radius is hardly to be seen in the whole tool.</summary>
    private void DrawNose(TurningTool turning, int tip)
    {
        NoseDrawing.Children.Clear();
        double nose = Math.Max(turning.NoseRadius ?? 0, 0), size = NoseDrawing.Width;
        NoseText.Text = nose > 0 ? T($"Nose R{N(nose)}") : T("Nose, sharp");
        var (x, y) = tip switch { 1 => (-1, -1), 2 => (1, -1), 4 => (-1, 1), 5 => (-1, 0), 6 => (0, -1), 7 => (1, 0), 8 => (0, 1), 0 or 9 => (0, 0), _ => (1, 1) };
        double scale = nose > 0 ? 0.24 * size / nose : 4;
        Point At(double z, double r) => new(size / 2 + scale * (z - x * nose), size / 2 - scale * (r - y * nose));
        NoseDrawing.Children.Add(new System.Windows.Shapes.Polygon { Points = [.. TurningOutline.Insert(turning).Select(p => At(p.Z, p.R))], Fill = CutterFill });
        if (nose > 0)
        {
            var circle = new System.Windows.Shapes.Ellipse { Width = 2 * scale * nose, Height = 2 * scale * nose, Stroke = Edge, StrokeThickness = 1, StrokeDashArray = [3, 2] };
            Canvas.SetLeft(circle, size / 2 - scale * nose);
            Canvas.SetTop(circle, size / 2 - scale * nose);
            NoseDrawing.Children.Add(circle);
        }
    }

    // ---------------------------------------------------------------- what to do with it

    private int? Target => _programUse == ToolUse.Wire ? 0 : (TargetList.SelectedItem as Choice)?.Value as int?;

    private void Target_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading)
            ShowUsable();
    }

    /// <summary>A tool goes only into a program of its kind.</summary>
    private void ShowUsable()
    {
        bool fits = SavedTool.Fits(_tool, _use, _programUse), wire = _programUse == ToolUse.Wire;
        UseButton.IsEnabled = _open && fits && Target is not null;
        TargetList.Visibility = TargetLabel.Visibility = Shown(_open && fits && !wire);
        WriteCheck.Visibility = Shown(_open && fits && _programUse != ToolUse.Turning);
        NoteText.Text = !_open || (fits && Target is null) ? T("Open a program with tools to use it there.")
            : !fits ? T($"The open program is for {(_programUse switch { ToolUse.Wire => T("wire EDM"), ToolUse.Turning => T("turning"), _ => T("milling") })}: this tool cannot be used in it.")
            : _programUse == ToolUse.Turning ? T("It is written in the program, in a CUTSIGHT comment.")
            : wire || WriteCheck.IsChecked == true ? "" : _program.Any(t => t.Number == Target && t.OnlyInProgram) ? T("It is written in the program, in a CUTSIGHT comment.")
            : _program.Any(t => t.Number == Target && t.IsSaid)
                ? T("Kept for this program alone: its comment says what the tool is, and this one is used instead.")
            : T("Saved in the tool table by T number, for every program that does not say what its tool is.");
        NoteText.Visibility = Shown(NoteText.Text.Length > 0);
        var own = _use == _programUse ? _program.FirstOrDefault(t => t.Number == Target) : null;
        ResetButton.Visibility = Shown(own?.Reset is not null);
        ResetButton.Content = own?.Reset;
        ResetButton.ToolTip = own?.ResetTip;
    }

    /// <summary>Where Apply puts the values was changed.</summary>
    internal void ShowWrites() => ShowUsable();

    /// <summary>The tool as it stands in the card; null, with the reason shown, when something in it is wrong.</summary>
    private ToolDefinition? Good()
    {
        if (_wrong.Contains(CodeBox))
        {
            Fail(_use switch
            {
                ToolUse.Turning => T("Not read as a lathe tool. Write the code of its insert, or one of the examples with your sizes."),
                ToolUse.Wire => T("A wire is written with its diameter, and its gap if it is known: D0.25 G0.02."),
                _ => T("Not read as a mill or a drill. It needs its diameter: D10, D10 R1, D8.5 DRILL."),
            });
            return null;
        }
        return _wrong.Count > 0 ? null : Known(_tool);
    }

    internal void Use_Click(object sender, RoutedEventArgs e)
    {
        if (UseButton.IsEnabled && Target is int number && Good() is { } tool)
            Used?.Invoke(tool with { Number = number }, number);
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (Target is int number)
            Reset?.Invoke(number);
    }

    private void Name_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        Save_Click(sender, e);
    }

    internal void Save_Click(object sender, RoutedEventArgs e)
    {
        if (Good() is not { } tool)
            return;
        string text = SavedTool.Write(tool, _inch), name = NameBox.Text.Trim();
        if (name.Length == 0)
            NameBox.Text = name = text;
        ErrorText.Visibility = Visibility.Collapsed;
        Saved?.Invoke(new SavedTool(name, _use, text, _inch));
    }

    internal void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_item is not { } item)
            return;
        if (item.Saved is { } saved)
            Forgotten?.Invoke(saved);
        else if (item.InTable is int number)
            TableForgotten?.Invoke(number);
    }

    /// <summary>Says why something did not work.</summary>
    internal void Fail(string text)
    {
        ErrorText.Text = text;
        ErrorText.Visibility = Visibility.Visible;
    }
}
