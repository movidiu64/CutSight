using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using CutSight.Core.Editing;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Setup;
using CutSight.Core.Toolpaths;

namespace CutSight.App;

/// <summary>Whether Apply writes into the program: as the person chose it, or the only way because of what stands there, or not possible.</summary>
internal enum WriteChoice
{
    Free,
    None,
    OverCam,
    OverComment,
}

internal enum SetupStep
{
    Stock,
    Fixture,
    Zero,
    Template,
}

/// <summary>What the setup page needs to know of the program and of the viewer.</summary>
/// <param name="Automatic">The automatic stock, without the comment of the program; true for the whole blank of it.</param>
/// <param name="AutomaticText">Where that stock comes from.</param>
/// <param name="Blank">The blank written in the program when it is far larger than the cuts, in words; or null.</param>
/// <param name="CamStock">The automatic stock is the one that CAM wrote beside the program.</param>
/// <param name="CamFixtures">The name of the CAM folder whose fixtures can hold the part, or null.</param>
/// <param name="Offsets">G54 to G59 as they are set, mm; X of a lathe as a radius.</param>
/// <param name="Used">The offsets that the program works in.</param>
internal sealed record SetupContext(Toolpath Path, Func<bool, StockBox?> Automatic, string AutomaticText, string? Blank, bool HasStl, bool HasFixture, bool CamStock, string? CamFixtures,
    IReadOnlyDictionary<int, Vec3> Offsets, IReadOnlyCollection<int> Used);

/// <summary>
/// The stock, what holds it and the zero points, in the panel on the right: three steps of one page, and the templates at its end. What is changed here is seen at once
/// in the drawing, in the 3D view and in the checks, and goes into the program with Apply.
/// </summary>
internal sealed class SetupPage : UserControl
{
    private readonly StackPanel _body = new(), _notes = new(), _view = new(), _code = new();
    private readonly ContentControl _steps = new() { Focusable = false };
    private readonly TextBlock _error = PageParts.Text("", 11.5);
    private readonly TextBlock _why = PageParts.Text("", 11);

    /// <summary>What has to be written again after each change, as long as the page keeps its form.</summary>
    private readonly List<Action> _follow = [];
    private readonly Dictionary<string, NumberBox> _numbers = [];

    private SetupContext? _context;
    private SetupReview? _review;
    private Geometry? _path;
    private string _form = "";
    private bool _corners, _more, _strapsOpen;
    private (double X, double Y) _anchor;
    private string _hot = "";

    public SetupPage()
    {
        Quality.Margin = new Thickness(0);
        WriteCheck.Content = PageParts.Text(T("Write it in the program"));
        ToolTipService.SetShowOnDisabled(WriteCheck, true);
        _error.Foreground = PageParts.Brush("#FF6B6B");
        _why.Foreground = PageParts.Brush("#FFC857");
        _error.Visibility = _why.Visibility = Visibility.Collapsed;
        _why.Margin = new Thickness(0, 0, 0, 6);
        CancelButton = PageParts.Button("", () => Cancelled?.Invoke());
        ApplyButton = new Button { Padding = new Thickness(14, 4, 14, 5), FontSize = 12 };
        ApplyButton.SetResourceReference(StyleProperty, "AccentButtonStyle");
        ApplyButton.Click += (_, _) => Applied?.Invoke();
        DockPanel.SetDock(CancelButton, Dock.Left);
        ApplyButton.HorizontalAlignment = HorizontalAlignment.Right;
        var foot = new Border
        {
            BorderBrush = PageParts.Brush("#24FFFFFF"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 8, 12, 3), Margin = new Thickness(0, 6, 0, 0),
            Child = new DockPanel { LastChildFill = true, Children = { CancelButton, ApplyButton } },
        };
        DockPanel.SetDock(foot, Dock.Bottom);
        _steps.Margin = new Thickness(12, 2, 12, 0);
        DockPanel.SetDock(_steps, Dock.Top);
        Opacity.ValueChanged += (_, _) => OpacityText.Text = FormattableString.Invariant($"{Opacity.Value:0} %");
        Templates.Closed += () => Cancelled?.Invoke();
        _draft = new DockPanel
        {
            Children =
            {
                foot,
                new ScrollViewer
                {
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = new StackPanel { Margin = new Thickness(12, 0, 12, 0), Children = { _why, _body, _error, _notes, _code, _view } },
                },
            },
        };
        Content = new DockPanel { Children = { _steps, new Grid { Children = { _draft, Templates } } } };
        (Foreground, FontSize) = (PageParts.Brush("#F2F2F2"), 12);
    }

    /// <summary>The last part, which has nothing to do with Apply: it has its own buttons.</summary>
    public TemplatePage Templates { get; } = new();

    /// <summary>The templates are to be shown with what holds for the program now.</summary>
    public event Action? TemplatesShown;

    private readonly DockPanel _draft;

    // The settings of the view and of Apply live as long as the page; the rest is made anew for each form of it.
    public ComboBox Quality { get; } = new() { FontSize = 12 };
    public new Slider Opacity { get; } = new() { Minimum = 10, Maximum = 100, SmallChange = 5, LargeChange = 10, TickFrequency = 5, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Value = 100, VerticalAlignment = VerticalAlignment.Center };
    public TextBlock OpacityText { get; } = new() { Width = 40, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Text = "100 %" };
    public CheckBox WriteCheck { get; } = new() { Margin = new Thickness(0, 8, 0, 0) };
    private string WriteTip { get; set; } = "";
    private Button CancelButton { get; }
    private Button ApplyButton { get; }

    public SetupStep Step { get; private set; }
    public SetupDraft? Draft { get; private set; }
    public Dictionary<int, Vec3> Offsets { get; private set; } = [];

    /// <summary>The blank as it is written, although it is far larger than the cuts.</summary>
    public bool WholeBlank { get; private set; }
    public string? StockStl { get; private set; }
    public string? FixtureStl { get; private set; }

    /// <summary>The clamp that is chosen; its arrows are in the view.</summary>
    public int Clamp { get; private set; }

    /// <summary>The next click on the edge of the stock puts a clamp there.</summary>
    public bool Adding { get; private set; }

    /// <summary>The size that is being written, for the view to show it too.</summary>
    public string Hot => _hot;

    /// <summary>The draft is another one; true when only the page itself changed.</summary>
    public event Action<bool>? Changed;
    public event Action? Applied;
    public event Action? Cancelled;

    /// <summary>A model (STL or STEP) is to be chosen: for the stock (true) or the fixture.</summary>
    public event Action<bool>? StlWanted;
    public event Action<int>? LineChosen;
    public event Action<SetupRepair>? RepairChosen;

    /// <summary>The comments that Apply would write.</summary>
    public Func<IReadOnlyList<string>>? Lines { get; set; }

    /// <summary>Apply writes what is on this step into the program, and the person can choose that.</summary>
    public Func<SetupStep, (bool On, WriteChoice Choice)>? Writes { get; set; }

    /// <summary>The chuck of the table that was set last, on any program: a new one begins with its sizes.</summary>
    public Chuck? UsualChuck { get; set; }

    /// <summary>What holds instead of what is set on a step, to be said there.</summary>
    public Func<SetupStep, string?>? HoldsInstead { get; set; }

    private Toolpath Path => _context!.Path;
    private bool Lathe => Path.IsTurning;
    private double Unit => Path.InchUnits ? 25.4 : 1;
    private double Fine => Path.InchUnits ? 0.05 : 1;

    /// <summary>Opens the page on what holds for the program now.</summary>
    public void Open(SetupContext context, SetupDraft draft, bool wholeBlank, string? stockStl, string? fixtureStl, SetupStep step)
    {
        (_context, Draft, WholeBlank, StockStl, FixtureStl, Step, _review) = (context, draft, wholeBlank, stockStl, fixtureStl, step, null);
        Offsets = new(context.Offsets);
        Templates.Home();
        (Clamp, Adding, _more, _strapsOpen, _corners, _hot) = (0, false, false, draft.Clamps.Count > 0, false, "");
        _path = SetupSketch.Path(context.Path);
        _anchor = draft.Stock is { } stock ? StockEdit.NearestAnchor(stock) : (0, 0);
        Fail(null);
        Rebuild();
    }

    /// <summary>What holds now, instead of what is on the page.</summary>
    public void Take(SetupDraft draft, string? fixtureStl, bool wholeBlank, IReadOnlyDictionary<int, Vec3> offsets) =>
        (Draft, FixtureStl, WholeBlank, Offsets) = (draft, fixtureStl, wholeBlank, new(offsets));

    /// <summary>The program was read again while the page is open: what is changed here stays.</summary>
    public void Follow(SetupContext context)
    {
        _context = context;
        _path = SetupSketch.Path(context.Path);
        if (Draft?.Source == StockSource.Automatic)
            Draft = Draft.WithStock(StockSource.Automatic, context.Automatic(WholeBlank));
        if (Draft is { FromCam: true } && context.CamFixtures is null)
            Draft = Draft with { FromCam = false };
        Rebuild();
    }

    public void Show(SetupStep step)
    {
        (Step, Adding, _hot) = (step, false, "");
        Templates.Home();
        Fail(null);
        Rebuild();
        Changed?.Invoke(true);
    }

    /// <summary>Another draft: from a field here, an arrow in the view, or a repair.</summary>
    public void Use(SetupDraft draft)
    {
        if (draft == Draft)
            return;
        Draft = draft;
        _strapsOpen |= draft.Clamps.Count > 0;
        Clamp = Math.Clamp(Clamp, 0, Math.Max(0, draft.Clamps.Count - 1));
        Fail(null);
        Refresh();
        Changed?.Invoke(false);
    }

    public void UseStl(bool stock, string path, StockBox? shape)
    {
        if (!stock)
        {
            FixtureStl = path;
            Rebuild();
            Changed?.Invoke(false);
            return;
        }
        StockStl = path;
        Use(Draft!.WithStock(StockSource.Mesh, shape));
    }

    public void Choose(int clamp)
    {
        if (clamp == Clamp && Step == SetupStep.Fixture)
            return;
        Clamp = clamp;
        Rebuild();
        Changed?.Invoke(true);
    }

    public void AddClamp(double x, double y)
    {
        if (Draft is not { Stock: { } stock } draft)
            return;
        (Adding, Clamp) = (false, draft.Clamps.Count);
        var added = draft.Held(draft.Vise, [.. draft.Clamps, ClampItem.Of(StrapClamp.Near(stock, x, y), stock)]);
        Draft = added;
        Refresh();
        Changed?.Invoke(false);
    }

    /// <summary>Goes to the field of a size that was clicked in the view; false when it is not on the page.</summary>
    public bool Enter(string id)
    {
        if (!_numbers.TryGetValue(id, out var box))
            return false;
        box.Focus();
        return true;
    }

    public bool StopAdding()
    {
        if (!Adding)
            return false;
        Adding = false;
        Rebuild();
        Changed?.Invoke(true);
        return true;
    }

    public void Say(SetupReview review)
    {
        _review = review;
        ShowNotes();
        foreach (var follow in _follow)
            follow();
    }

    public void Fail(string? text)
    {
        _error.Text = text ?? "";
        _error.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The page again: another form, or another language.</summary>
    public void Rebuild()
    {
        if (_context is null || Draft is null)
            return;
        _form = Form();
        _follow.Clear();
        _numbers.Clear();
        _body.Children.Clear();
        _steps.Content = Steps();
        bool templates = Step == SetupStep.Template;
        (_draft.Visibility, Templates.Visibility) = (templates ? Visibility.Collapsed : Visibility.Visible, templates ? Visibility.Visible : Visibility.Collapsed);
        if (templates)
        {
            TemplatesShown?.Invoke();
            return;
        }
        CancelButton.Content = T("Cancel");
        ApplyButton.Content = T("Apply");
        ((TextBlock)WriteCheck.Content).Text = T("Write it in the program");
        WriteTip = T("Apply puts the values in a CUTSIGHT comment at the top of the program, or changes the one that is there. After that a number can be changed right in the text. Undo in Notepad++ takes it back; without Notepad++ the file itself is changed. Off: the stock and what holds it are kept in the viewer for this program alone; work offsets and a chuck for every program without such a comment.");
        switch (Step)
        {
            case SetupStep.Stock when Lathe: BuildBar(); break;
            case SetupStep.Stock: BuildStock(); break;
            case SetupStep.Fixture when Lathe: BuildChuck(); break;
            case SetupStep.Fixture: BuildFixture(); break;
            default: BuildZero(); break;
        }
        BuildView();
        Refresh();
    }

    /// <summary>What the page is made of: another form of it is built anew, the same one only gets its numbers.</summary>
    private string Form() => string.Join('|', Step, Draft!.Source, Draft.Stock is null, _corners, _more, Draft.Vise is not null, Draft.FromCam, _context!.CamFixtures, Draft.Clamps.Count, Clamp,
        string.Concat(Draft.Clamps.Select(c => c.Strap is null ? 'b' : 's')), _strapsOpen, Adding, Draft.Chuck is not null, Draft.SecondChuck is not null, Draft.Tailstock is not null, FixtureStl, StockStl,
        Draft.Stock?.Bore > 0, Draft.Stock?.Shape == StockShape.Bar, string.Join(',', Offsets.Keys.Order()));

    public void Refresh()
    {
        if (_context is null || Draft is null)
            return;
        if (_form != Form())
        {
            Rebuild();
            return;
        }
        if (Step == SetupStep.Template)
            return;
        foreach (var follow in _follow)
            follow();
        ShowNotes();
        ShowLines();
    }

    public void ShowLines()
    {
        var keep = WriteCheck;
        string? instead = HoldsInstead?.Invoke(Step);
        (_why.Text, _why.Visibility) = (instead ?? "", instead is null ? Visibility.Collapsed : Visibility.Visible);
        if (Writes?.Invoke(Step) is { } writes)
        {
            (WriteCheck.IsChecked, WriteCheck.IsEnabled) = (writes.On, writes.Choice == WriteChoice.Free);
            WriteCheck.ToolTip = writes switch
            {
                (true, WriteChoice.OverCam) => T("A CAM folder beside the program wins over what is kept in the viewer: what differs from it can only stand in the program."),
                (true, WriteChoice.OverComment) => T("The program has these values in a CUTSIGHT comment, which wins over what is kept in the viewer: Apply changes them there."),
                _ => WriteTip,
            };
        }
        _code.Children.Clear();
        if (Lines?.Invoke() is { Count: > 0 } lines && WriteCheck.IsChecked == true)
            _code.Children.Add(PageParts.Code(lines));
        _code.Children.Add(keep);
    }

    private void ShowNotes()
    {
        _notes.Children.Clear();
        var notes = Step switch { SetupStep.Stock => _review?.StockNotes, SetupStep.Fixture => _review?.FixtureNotes, _ => ZeroNotes() };
        if (notes is not { Count: > 0 })
            return;
        _notes.Children.Add(PageParts.Head(Step == SetupStep.Zero ? T("Where they are") : T("Checked at once")));
        foreach (var note in notes)
        {
            var button = note.Repair is { } repair ? PageParts.Button(repair.Name.Local, () => RepairChosen?.Invoke(repair)) : null;
            _notes.Children.Add(PageParts.Note(note.State, note.Text.Local, note.Detail?.Local, button, note.Line >= 0 ? () => LineChosen?.Invoke(note.Line) : null));
        }
    }

    private Panel Steps()
    {
        string hold = Lathe ? T("Chuck") : T("Fixture");
        (string, bool, Action) Part(SetupStep step, string name) => (name, Step == step, () => Show(step));
        return _context!.HasFixture ? PageParts.Choice(Part(SetupStep.Stock, T("Stock")), Part(SetupStep.Fixture, hold), Part(SetupStep.Zero, T("Zero points")), Part(SetupStep.Template, T("Template")))
            : PageParts.Choice(Part(SetupStep.Stock, T("Stock")), Part(SetupStep.Zero, T("Zero points")), Part(SetupStep.Template, T("Template")));
    }

    // ---------------------------------------------------------------- parts that follow the draft

    /// <summary>A field for one number of the draft.</summary>
    private NumberBox Number(string name, string id, Func<double?> read, Func<double, SetupDraft> write, double step = 0, double? unit = null, double width = 62)
    {
        var box = new NumberBox(name, unit ?? Unit, step > 0 ? step : Fine, width);
        box.Changed += v => Use(write(v));
        box.Entered += on =>
        {
            string hot = on ? id : _hot == id ? "" : _hot;
            if (hot == _hot)
                return;
            _hot = hot;
            foreach (var follow in _follow)
                follow();
            Changed?.Invoke(true);
        };
        _follow.Add(() => box.Show(read()));
        _numbers[id] = box;
        return box;
    }

    private void Add(UIElement part) => _body.Children.Add(part);

    private void AddRow(string name, params UIElement[] fields) => Add(PageParts.Row(name, fields));

    private void AddSketch(double height, Action<SetupSketch, DrawingContext> draw, params FrameworkElement[] on)
    {
        var sketch = new SetupSketch(height, draw);
        foreach (var part in on)
            sketch.Children.Add(part);
        _follow.Add(sketch.InvalidateVisual);
        Add(sketch);
    }

    private void AddChips(IEnumerable<(string Text, Func<bool> On, Action Chosen)> chips)
    {
        Add(PageParts.Chips(chips.Select(c =>
        {
            var chip = PageParts.Chip(c.Text, c.On(), c.Chosen);
            _follow.Add(() => chip.IsChecked = c.On());
            return chip;
        })));
    }

    private static bool Same(double a, double b) => Math.Abs(a - b) < 1e-3;

    private string N(double mm) => (Math.Abs(mm) < 5e-5 ? 0 : mm / Unit).ToString(Path.InchUnits ? "0.####" : "0.###", System.Globalization.CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- 1, the stock

    private StockBox Stock => Draft!.Stock!;

    private void Source(StockSource source)
    {
        var draft = Draft!;
        var now = draft.Stock ?? _context!.Automatic(WholeBlank) ?? new StockBox(new Vec3(0, 0, -20), new Vec3(100, 100, 0));
        switch (source)
        {
            case StockSource.Automatic:
                Use(draft.WithStock(source, _context!.Automatic(WholeBlank)));
                break;
            case StockSource.Mesh:
                StlWanted?.Invoke(true);
                break;
            case StockSource.Round:
                Use(draft.WithStock(source, now.Shape == StockShape.Bar || TurnedTable is not null ? now.AsLyingBar(TurnedTable) : now.AsCylinder()));
                break;
            default:
                Use(draft.WithStock(source, Whole(StockEdit.AsBlock(now))));
                break;
        }
        if (Draft!.Stock is { } stock)
            _anchor = StockEdit.NearestAnchor(stock);
        Refresh();
    }

    // An automatic stock may have crooked numbers, which nobody saws.
    private StockBox Whole(StockBox stock)
    {
        if (stock.Shape != StockShape.Box)
            return stock;
        double step = Path.InchUnits ? 25.4 / 16 : 0.5;
        double Out(double v, int way) => Math.Round((way > 0 ? Math.Ceiling(v / step - 1e-6) : Math.Floor(v / step + 1e-6)) * step, 4);
        return stock with
        {
            Min = new Vec3(Out(stock.Min.X, -1), Out(stock.Min.Y, -1), Out(stock.Min.Z, -1)), Max = new Vec3(Out(stock.Max.X, 1), Out(stock.Max.Y, 1), Out(stock.Max.Z, 1)),
        };
    }

    private void BuildStock()
    {
        var source = Draft!.Source;
        var tiles = new List<ToggleButton>
        {
            _context!.CamStock ? PageParts.Tile("PartCam", T("From CAM"), source == StockSource.Automatic, () => Source(StockSource.Automatic), _context.AutomaticText)
                : PageParts.Tile("PartAuto", T("Automatic"), source == StockSource.Automatic, () => Source(StockSource.Automatic), _context.AutomaticText),
            PageParts.Tile("PartBlock", T("Block"), source == StockSource.Block, () => Source(StockSource.Block)),
            PageParts.Tile("PartRound", T("Round"), source == StockSource.Round, () => Source(StockSource.Round), T("A round bar, standing along Z or lying along X as a rotary table holds it")),
        };
        if (_context.HasStl || source == StockSource.Mesh)
            tiles.Add(PageParts.Tile("PartMesh", T("From a model"), source == StockSource.Mesh, () => Source(StockSource.Mesh), T("A casting, or the part from the operation before; in program coordinates. Its top, seen from above, is the material.")));
        Add(PageParts.Tiles([.. tiles]));

        if (source == StockSource.Automatic)
        {
            Add(PageParts.Tip(_context.AutomaticText));
            if (_context.Blank is { } blank)
            {
                Add(PageParts.Check(blank, WholeBlank, on =>
                {
                    WholeBlank = on;
                    Source(StockSource.Automatic);
                }, T("The blank in this program is far larger than what it cuts, so the stock goes around the cuts. On: the blank as written, for this file.")));
            }
        }
        if (source == StockSource.Mesh)
            Add(PageParts.Row(System.IO.Path.GetFileName(StockStl) ?? "", PageParts.Button(T("Another file…"), () => StlWanted?.Invoke(true))));
        if (Draft.Stock is null)
            return;
        if (source is StockSource.Automatic or StockSource.Mesh)
        {
            var size = PageParts.Text("");
            _follow.Add(() => size.Text = Stock.IsRound ? $"Ø{N(Stock.Diameter)} × {N(Stock.Length)}" : $"{N(Stock.Size.X)} × {N(Stock.Size.Y)} × {N(Stock.Size.Z)}");
            Add(PageParts.Row(T("Size"), size));
            AddSketch(222, (s, dc) => SetupSketch.DrawStock(s, dc, Stock, _path, new(null, null, null), []));
            if (source == StockSource.Automatic)
                Add(PageParts.Tip(T("Pull an arrow in the view and it becomes a block with that size.")));
            return;
        }

        bool round = source == StockSource.Round;
        if (!round)
            Add(PageParts.Choice((T("Size and zero"), !_corners, () => Corners(false)), (T("Corners X Y Z"), _corners, () => Corners(true))));
        else
            Add(PageParts.Choice((T("Along Z"), Stock.Shape != StockShape.Bar, () => Lay(false)), (T("Along X"), Stock.Shape == StockShape.Bar, () => Lay(true))));
        if (_corners && !round)
        {
            BuildCorners();
            return;
        }
        SetupDraft Size(int axis, double v, double anchor) => Draft!.WithStock(source, StockEdit.Resize(Stock, axis, v, anchor));
        if (Stock.Shape == StockShape.Bar)
        {
            BuildLyingBar();
            return;
        }
        double low() => Stock.Max.Z; // the top stays: it is what the zero was taken from
        var height = Number(T("Height, Z"), "z", () => Stock.Size.Z, v => Draft!.WithStock(source, StockEdit.MoveFace(Stock, 2, false, low() - v)));
        if (round)
        {
            var diameter = Number(T("Diameter"), "d", () => Stock.Diameter, v => Draft!.WithStock(source, StockEdit.WithDiameter(Stock, v)));
            AddSketch(222, (s, dc) => SetupSketch.DrawStock(s, dc, Stock, _path, new(diameter, null, height, _hot), []), diameter, height);
            AddRow(T("Middle"), PageParts.Text("X"), Number(T("Middle, X"), "cx", () => Stock.CentreX, v => Middle(v, Stock.CentreY)),
                PageParts.Text("Y"), Number(T("Middle, Y"), "cy", () => Stock.CentreY, v => Middle(Stock.CentreX, v)));
        }
        else
        {
            var wide = Number(T("Length, X"), "x", () => Stock.Size.X, v => Size(0, v, _anchor.X));
            var deep = Number(T("Width, Y"), "y", () => Stock.Size.Y, v => Size(1, v, _anchor.Y));
            var points = Enumerable.Range(0, 9).Select(i => ZeroPoint(i % 3 / 2.0, i / 3 / 2.0)).ToList();
            AddSketch(222, (s, dc) => SetupSketch.DrawStock(s, dc, Stock, _path, new(wide, deep, height, _hot), points), [.. points, wide, deep, height]);
            Add(PageParts.Tip(T("Click the point where you took the zero, or pull the arrows on the stock.")));
            AddRow(T("Zero, from that point"), PageParts.Text("X"), Number(T("Zero, X"), "ox", () => StockEdit.ZeroFrom(Stock, _anchor.X, _anchor.Y).X, v => Zero(v, StockEdit.ZeroFrom(Stock, _anchor.X, _anchor.Y).Y)),
                PageParts.Text("Y"), Number(T("Zero, Y"), "oy", () => StockEdit.ZeroFrom(Stock, _anchor.X, _anchor.Y).Y, v => Zero(StockEdit.ZeroFrom(Stock, _anchor.X, _anchor.Y).X, v)));
        }
        AddRow(T("Material above Z0"), Number(T("Material above Z0"), "top", () => Stock.Max.Z, v => Draft!.WithStock(source, StockEdit.MovedTo(Stock, Stock.Min with { Z = v - Stock.Size.Z }))));

        SetupDraft Middle(double x, double y) => Draft!.WithStock(source, StockBox.Cylinder(x, y, Stock.Diameter, Stock.Min.Z, Stock.Max.Z));
        SetupDraft Zero(double x, double y) => Draft!.WithStock(source, StockEdit.ZeroAt(Stock, _anchor.X, _anchor.Y, x, y));
    }

    /// <summary>The rotary table, when the program turns it.</summary>
    private RotaryTable? TurnedTable => Path.TurnedTable;

    private void Lay(bool along)
    {
        if (along == (Stock.Shape == StockShape.Bar))
            return;
        Use(Draft!.WithStock(StockSource.Round, along ? StockEdit.AsBlock(Stock).AsLyingBar(TurnedTable) : StockEdit.AsBlock(Stock).AsCylinder()));
        Refresh();
    }

    private void BuildLyingBar()
    {
        SetupDraft Round(StockBox bar) => Draft!.WithStock(StockSource.Round, bar);
        var length = Number(T("Length of the bar"), "x", () => Stock.Length, v => Round(StockEdit.Resize(Stock, 0, v, _anchor.X)));
        var diameter = Number(T("Diameter"), "d", () => Stock.Diameter, v => Round(StockEdit.WithDiameter(Stock, v)));
        AddSketch(222, (s, dc) => SetupSketch.DrawStock(s, dc, Stock, _path, new(length, diameter, null, _hot), []), length, diameter);
        AddRow(T("From X to X"), Number(T("From X"), "from", () => Stock.Min.X, v => Round(StockEdit.MoveFace(Stock, 0, false, v))), Number(T("To X"), "to", () => Stock.Max.X, v => Round(StockEdit.MoveFace(Stock, 0, true, v))));
        AddRow(T("Middle"), PageParts.Text("Y"), Number(T("Middle, Y"), "cy", () => Stock.CentreY, v => Middle(v, Stock.CentreZ)),
            PageParts.Text("Z"), Number(T("Middle, Z"), "cz", () => Stock.CentreZ, v => Middle(Stock.CentreY, v)));

        SetupDraft Middle(double y, double z) => Round(StockBox.Lying(y, z, Stock.Diameter, Stock.Min.X, Stock.Max.X) with { Bore = Stock.Bore });
    }

    private void Corners(bool on)
    {
        _corners = on;
        Refresh();
    }

    private ToggleButton ZeroPoint(double x, double y)
    {
        var dot = new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, StrokeThickness = 1.4 };
        var point = PageParts.Toggle("Tile", dot, false, () =>
        {
            _anchor = (x, y);
            Use(Draft!.WithStock(StockSource.Block, StockEdit.ZeroAt(Stock, x, y)));
            Refresh();
        }, T("The zero is at this point of the stock"), T("The zero is at this point of the stock"));
        point.Template = BarePoint;
        (point.Width, point.Height) = (20, 20);
        _follow.Add(() =>
        {
            bool on = _anchor == (x, y);
            dot.Fill = PageParts.Brush(on ? "#4FC3F7" : "#1B212B");
            dot.Stroke = PageParts.Brush(on ? "#FFFFFF" : "#C9D2DE");
            point.IsChecked = on;
        });
        return point;
    }

    private static readonly ControlTemplate BarePoint = Bare();

    private static ControlTemplate Bare()
    {
        var frame = new FrameworkElementFactory(typeof(Border));
        frame.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        frame.AppendChild(content);
        return new ControlTemplate(typeof(ToggleButton)) { VisualTree = frame };
    }

    private void BuildCorners()
    {
        var table = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        foreach (double width in new[] { 30.0, 1, 1 })
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = width > 1 ? new GridLength(width) : new GridLength(1, GridUnitType.Star) });
        void Put(UIElement part, int row, int column)
        {
            Grid.SetRow(part, row);
            Grid.SetColumn(part, column);
            table.Children.Add(part);
        }
        for (int row = 0; row < 4; row++)
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Put(PageParts.Text(T("from"), 11, 0.7), 0, 1);
        Put(PageParts.Text(T("to"), 11, 0.7), 0, 2);
        for (int k = 0; k < 3; k++)
        {
            int axis = k;
            string name = "XYZ"[k].ToString();
            var letter = PageParts.Text(name);
            letter.VerticalAlignment = VerticalAlignment.Center;
            Put(letter, k + 1, 0);
            foreach (bool upper in new[] { false, true })
            {
                var box = Number(name, name.ToLowerInvariant(), () => StockEdit.On(upper ? Stock.Max : Stock.Min, axis),
                    v => Draft!.WithStock(StockSource.Block, StockEdit.MoveFace(Stock, axis, upper, v)), width: 100);
                box.HorizontalAlignment = HorizontalAlignment.Left;
                box.Margin = new Thickness(0, 2, 0, 2);
                Put(box, k + 1, upper ? 2 : 1);
            }
        }
        Add(table);
        Add(PageParts.Tip(T("In program coordinates, as in the STOCK comment.")));
    }

    private static readonly double[] Bars = [6, 8, 10, 12, 14, 16, 18, 20, 22, 25, 28, 30, 32, 35, 38, 40, 42, 45, 50, 55, 60, 65, 70, 75, 80, 85, 90, 95, 100, 110, 120, 130, 140, 150, 160, 180, 200, 220, 250];

    private void BuildBar()
    {
        var source = Draft!.Source;
        bool set = source != StockSource.Automatic, tube = set && Draft.Stock?.Bore > 0;
        Add(PageParts.Tiles(
            PageParts.Tile("PartAuto", T("Automatic"), !set, () => Source(StockSource.Automatic), _context!.AutomaticText),
            PageParts.Tile("PartBar", T("Bar"), set && !tube, () => Bore(0)),
            PageParts.Tile("PartTube", T("Tube"), tube, () => Bore(Math.Round(Stock.Diameter / 2)), T("With a hole along the axis that is there before the program starts"))));
        if (!set)
            Add(PageParts.Tip(_context.AutomaticText));
        if (Draft.Stock is null)
            return;
        if (!set)
        {
            AddSketch(142, (s, dc) => SetupSketch.DrawBar(s, dc, Stock, _path, new(null, null, null)));
            return;
        }
        var length = Number(T("Length of the bar"), "z", () => Stock.Size.Z, v => Draft!.WithStock(StockSource.Round, StockEdit.MoveFace(Stock, 2, false, Stock.Max.Z - v)));
        var diameter = Number(T("Diameter"), "d", () => Stock.Diameter, v => Draft!.WithStock(StockSource.Round, StockEdit.WithDiameter(Stock, v)));
        var front = Number(T("Material in front of Z0"), "top", () => Stock.Max.Z, v => Draft!.WithStock(StockSource.Round, StockEdit.MoveFace(Stock, 2, true, v)));
        AddSketch(142, (s, dc) => SetupSketch.DrawBar(s, dc, Stock, _path, new(length, diameter, front, _hot)), length, diameter, front);
        if (!Path.InchUnits)
        {
            double least = _context.Automatic(false)?.Diameter ?? Stock.Diameter;
            Add(PageParts.Head(T("Usual diameters")));
            AddChips(Bars.SkipWhile(b => b < least - 3).Take(6).Select(b => ($"Ø{b:0.#}", (Func<bool>)(() => Same(Stock.Diameter, b)), (Action)(() => Use(Draft!.WithStock(StockSource.Round, StockEdit.WithDiameter(Stock, b)))))));
        }
        if (tube)
            AddRow(T("Hole Ø"), Number(T("Hole Ø"), "b", () => Stock.Bore, v => Draft!.WithStock(StockSource.Round, Stock with { Bore = Math.Clamp(v, 0.1, Stock.Diameter - StockEdit.Least) })));
        Add(PageParts.Tip(T("Pull the arrows on the bar, or write the number.")));

        void Bore(double bore)
        {
            var bar = Draft!.Stock ?? StockBox.Cylinder(0, 0, 50, -100, 1);
            Use(Draft.WithStock(StockSource.Round, bar with { Bore = bore }));
        }
    }

    // ---------------------------------------------------------------- 2, what holds it

    private void BuildFixture()
    {
        var draft = Draft!;
        bool stl = !string.IsNullOrEmpty(FixtureStl);
        var cam = _context!.CamFixtures;
        var tiles = new List<ToggleButton>
        {
            PageParts.Tile("PartNone", T("Without"), draft.Vise is null && draft.Chuck is null && !_strapsOpen && !stl && !draft.FromCam, () => Clear(Draft!.Held(null))),
            PageParts.Tile("PartVise", T("Vise"), draft.Vise is not null, () => Use(Draft!.Held(Draft!.Vise is null && Draft.Stock is { } s ? SetupDraft.NewVise(s) : null, Draft.Clamps))),
            PageParts.Tile("PartClamp", T("Clamps"), _strapsOpen, () =>
            {
                _strapsOpen = !_strapsOpen;
                Use(Draft!.Held(Draft!.Vise, _strapsOpen ? Draft.Clamps : []));
                Refresh();
            }),
        };
        // What turns with a table is held by its chuck; so is a bar that lies.
        if (draft.Chuck is not null || TurnedTable is not null || draft.Stock?.Shape == StockShape.Bar)
        {
            tiles.Insert(1, PageParts.Tile("PartChuck", T("Chuck"), draft.Chuck is not null, () =>
            {
                if (Draft!.Chuck is null && Draft.Stock is { } s)
                    Clear(Draft.HeldBy(SetupDraft.NewTableChuck(s, Path, UsualChuck)));
                else
                    Clear(Draft.Held(null));
            }, T("The chuck of the rotary table, which turns with the part")));
        }
        if (cam is not null) // a model has no place in the program, and what CAM wrote would win over it
            tiles.Insert(0, PageParts.Tile("PartCam", T("From CAM"), draft.FromCam, () => Clear(Draft!.HeldByCam()), T($"The fixtures from {cam}, which CAM wrote beside the program")));
        else
            tiles.Add(PageParts.Tile("PartMesh", T("From a model"), stl, () =>
            {
                if (!stl)
                {
                    StlWanted?.Invoke(false);
                    return;
                }
                FixtureStl = null;
                Rebuild();
                Changed?.Invoke(false);
            }, T("The fixture as a whole, in program coordinates")));
        Add(PageParts.Tiles([.. tiles]));
        if (stl)
        {
            Add(PageParts.Row(System.IO.Path.GetFileName(FixtureStl)!, PageParts.Button(T("Another file…"), () => StlWanted?.Invoke(false))));
            if (!draft.Fixture.IsEmpty)
                Add(PageParts.Tip(T("A model has no place in a comment: written in the program, the vise and the clamps hold instead of it.")));
        }
        if (draft.FromCam)
            Add(PageParts.Tip(T($"The fixtures from {cam}, which CAM wrote beside the program. They go with the sides of the stock.")));
        else if (cam is not null)
            Add(PageParts.Tip(T($"The fixtures from {cam} are left out. \"From CAM\" brings them back.")));
        if (draft.Stock is null)
        {
            Add(PageParts.Tip(T("The vise and the clamps are placed by the stock: choose it first.")));
            return;
        }
        if (draft.Vise is not null)
            BuildVise();
        if (draft.Chuck is not null)
            BuildTableChuck();
        if (_strapsOpen)
            BuildClamps();

        void Clear(SetupDraft held)
        {
            (_strapsOpen, FixtureStl, Adding) = (false, null, false);
            Use(held);
            Refresh();
        }
    }

    private void BuildVise()
    {
        Vise V() => Draft!.Vise!;
        var along = PageParts.Tiles(PageParts.Tile("PartAlongY", T("Presses along Y"), !V().AlongX, () => Along(false)), PageParts.Tile("PartAlongX", T("Presses along X"), V().AlongX, () => Along(true)));
        _follow.Add(() =>
        {
            ((ToggleButton)along.Children[0]).IsChecked = !V().AlongX;
            ((ToggleButton)along.Children[1]).IsChecked = V().AlongX;
        });
        Add(along);
        var grip = Number(T("How much it holds"), "grip", () => V().Top - Stock.Min.Z, v => Draft! with { Vise = V() with { Top = Stock.Min.Z + Math.Max(v, StockEdit.Least) } });
        double? deepest = Path.Bounds.IsEmpty ? null : Path.Bounds.Min.Z;
        AddSketch(116, (s, dc) => SetupSketch.DrawVise(s, dc, Stock, V(), _review?.FixtureNotes.Any(n => n.State == NoteState.Error && n.Repair?.Name.English == "Lower the jaws") == true, deepest, new(grip, null, null, _hot)), grip);
        Add(PageParts.Head(T("Width of the jaws")));
        if (!Path.InchUnits)
            AddChips(new double[] { 100, 125, 150, 160, 200 }.Select(w => ($"{w:0}", (Func<bool>)(() => Same(V().Width, w)), (Action)(() => Use(Draft! with { Vise = V() with { Width = w } })))));
        if (!_more && !Path.InchUnits)
        {
            Add(PageParts.Link(T("Other width, thickness and middle"), More));
            return;
        }
        AddRow(T("Width"), Number(T("Width"), "vw", () => V().Width, v => Draft! with { Vise = V() with { Width = Math.Max(v, 1) } }));
        AddRow(T("Thickness of a jaw"), Number(T("Thickness of a jaw"), "vt", () => V().Thickness, v => Draft! with { Vise = V() with { Thickness = Math.Max(v, 1) } }));
        AddRow(T("Middle of the jaws"), Number(T("Middle of the jaws"), "vm", () => V().Centre ?? (V().AlongX ? (Stock.Min.Y + Stock.Max.Y) / 2 : (Stock.Min.X + Stock.Max.X) / 2), v => Draft! with { Vise = V() with { Centre = v } }));

        void Along(bool x) => Use(Draft! with { Vise = V() with { AlongX = x, Centre = null } });
    }

    private void More()
    {
        _more = true;
        Refresh();
    }

    private void BuildClamps()
    {
        var clamps = Draft!.Clamps;
        Add(PageParts.Head(clamps.Count == 0 ? T("Clamps") : T($"Clamps ({clamps.Count})"), PageParts.Button(Adding ? T("Click the edge…") : T("+ Add"), () =>
        {
            Adding = !Adding;
            Refresh();
            Changed?.Invoke(true);
        }, T("Then click the edge of the stock in the view, where the clamp stands"))));
        if (clamps.Count == 0)
        {
            Add(PageParts.Tip(T("Put them with one click, then pull them to their place:")));
            Add(PageParts.Chips([
                PageParts.Chip(T("Left and right"), false, () => Use(Draft!.WithClamps(ClampSide.Left, ClampSide.Right))),
                PageParts.Chip(T("Front and back"), false, () => Use(Draft!.WithClamps(ClampSide.Front, ClampSide.Back))),
                PageParts.Chip(T("Four"), false, () => Use(Draft!.WithClamps(ClampSide.Left, ClampSide.Right, ClampSide.Front, ClampSide.Back))),
            ]));
            return;
        }
        for (int k = 0; k < clamps.Count; k++)
        {
            int index = k;
            var state = new TextBlock { FontSize = 11, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis };
            var sign = new TextBlock { Width = 18, VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { Text = T($"Clamp {k + 1}"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var row = PageParts.Toggle("RowTab", new DockPanel { Children = { sign, name, state } }, index == Clamp, () => Choose(index), null, name.Text);
            _follow.Add(() =>
            {
                if (index >= Draft!.Clamps.Count)
                    return;
                int? hit = _review?.ClampHits.ElementAtOrDefault(index);
                (sign.Text, sign.Foreground) = hit is null ? ("✓", PageParts.Brush("#81C784")) : ("⛔", PageParts.Brush("#FF6B6B"));
                state.Text = hit is int tool ? T($"in the way of T{tool}") : Side(Draft.Clamps[index]);
            });
            Add(row);
        }
        var item = clamps[Clamp];
        if (item.Strap is not null)
            BuildStrap();
        else
            BuildLoose();

        static string Side(ClampItem item) => item.Strap?.Side switch
        {
            ClampSide.Left => T("on the left"),
            ClampSide.Right => T("on the right"),
            ClampSide.Front => T("in front"),
            ClampSide.Back => T("at the back"),
            _ => T("a block of its own"),
        };
    }

    private void BuildStrap()
    {
        int at = Clamp;
        StrapClamp C() => Draft!.Clamps[at].Strap!;
        SetupDraft With(StrapClamp clamp) => Draft!.WithStrap(at, clamp);
        var over = Number(T("How far it reaches over the part"), "over", () => C().Over, v => With(C() with { Over = Math.Max(v, 0.5), Length = Math.Max(C().Length, Math.Max(v, 0.5) + 30) }));
        var height = Number(T("Thickness of the clamp"), "height", () => C().Height, v => With(C() with { Height = Math.Max(v, 1) }));
        AddSketch(122, (s, dc) => SetupSketch.DrawClamp(s, dc, C(), _review?.ClampHits.ElementAtOrDefault(at) is not null, new(over, height, null, _hot)), over, height);
        AddRow(C().AlongX ? T("Place along the edge, Y") : T("Place along the edge, X"), Number(T("Place along the edge"), "at", () => C().At, v => With(C() with { At = v })));
        Add(PageParts.Buttons(
            PageParts.Button(T("One more"), () => AddItem(ClampItem.Of(C() with { At = C().Within(Stock, C().At + C().Width + 10) }, Stock))),
            PageParts.Button(T("Also on the other side"), () => AddItem(ClampItem.Of(C().Mirrored(Stock), Stock))),
            PageParts.Button(T("Remove"), Remove)));
        if (!_more)
        {
            Add(PageParts.Link(T("Width and length"), More));
            return;
        }
        AddRow(T("Width"), Number(T("Width"), "cw", () => C().Width, v => With(C() with { Width = Math.Max(v, 1) })));
        AddRow(T("Length"), Number(T("Length"), "cl", () => C().Length, v => With(C() with { Length = v })));
        AddRow(T("Bolt Ø"), Number(T("Bolt Ø"), "cb", () => C().Bolt, v => With(C() with { Bolt = Math.Max(v, 1) })));
    }

    /// <summary>A block or a bolt from a comment that is no strap clamp: its corners.</summary>
    private void BuildLoose()
    {
        int at = Clamp;
        StockBox P() => Draft!.Clamps[at].Pieces[0];
        for (int k = 0; k < 3; k++)
        {
            int axis = k;
            string name = "XYZ"[k].ToString();
            AddRow(name, Number(name, name, () => StockEdit.On(P().Min, axis), v => With(StockEdit.MoveFace(P(), axis, false, v)), width: 76), PageParts.Text(T("to")),
                Number(name, name, () => StockEdit.On(P().Max, axis), v => With(StockEdit.MoveFace(P(), axis, true, v)), width: 76));
        }
        Add(PageParts.Buttons(PageParts.Button(T("Remove"), Remove)));

        SetupDraft With(StockBox piece) => Draft!.WithClamp(at, new ClampItem(null, [piece]));
    }

    private void AddItem(ClampItem item)
    {
        Clamp = Draft!.Clamps.Count;
        Draft = Draft with { Clamps = [.. Draft.Clamps, item] };
        Refresh();
        Changed?.Invoke(false);
    }

    private void Remove() => Use(Draft! with { Clamps = [.. Draft!.Clamps.Where((_, i) => i != Clamp)] });

    /// <summary>The chuck of a rotary table: how much of the bar it holds, at which end, and its sizes.</summary>
    private void BuildTableChuck()
    {
        Chuck C() => Draft!.Chuck!;
        double End() => C().AtRight ? Stock.Max.X : Stock.Min.X;
        int In() => C().AtRight ? -1 : 1; // from the end of the bar into it
        var stands = Number(T("How far the bar stands out"), "out", () => TableChuck.StandsOut(C(), Stock), v => Draft! with { Chuck = C() with { Face = C().AtRight ? Stock.Min.X + v : Stock.Max.X - v } });
        AddSketch(150, (s, dc) => SetupSketch.DrawTableChuck(s, dc, Stock, C(), _review?.FixtureNotes.Any(n => n.State == NoteState.Error && n.Repair?.Name.English == "Pull the bar out") == true, _path, new(stands, null, null, _hot)), stands);
        AddRow(T("How much it holds"), Number(T("How much it holds"), "ch", () => (C().Face - End()) * In(), v => Draft! with { Chuck = C() with { Face = End() + In() * Math.Max(v, StockEdit.Least) } }));
        Add(PageParts.Choice(
            (T("At the left"), !C().AtRight, () => Turn(false)),
            (T("At the right"), C().AtRight, () => Turn(true))));
        BuildChuckSizes();

        void Turn(bool right)
        {
            if (C().AtRight != right)
                Use(Draft! with { Chuck = C() with { AtRight = right, Face = Stock.Min.X + Stock.Max.X - C().Face } });
            Rebuild();
        }
    }

    /// <summary>The sizes that the chucks of a lathe and of a table have.</summary>
    private void BuildChuckSizes()
    {
        Chuck C() => Draft!.Chuck!;
        Add(PageParts.Head(T("Chuck")));
        if (!Path.InchUnits)
            AddChips(new double[] { 125, 160, 200, 250 }.Select(d => ($"Ø{d:0}", (Func<bool>)(() => Same(C().Diameter, d)), (Action)(() => Use(Draft! with { Chuck = C() with { Diameter = d } })))));
        AddRow(T("Chuck Ø"), Number(T("Chuck Ø"), "cd", () => C().Diameter, v => Draft! with { Chuck = C() with { Diameter = Math.Max(v, 1) } }));
        AddRow(T("Thickness of its body"), Number(T("Thickness of its body"), "cw", () => C().Body ?? Chuck.UsualBody, v => Draft! with { Chuck = C() with { Body = Math.Max(v, 1) } }));
        AddRow(T("Jaws stand out"), Number(T("Jaws stand out"), "cl", () => C().JawLength, v => Draft! with { Chuck = C() with { JawLength = Math.Max(v, 1), JawDiameter = C().JawDiameter ?? C().Diameter } }));
        AddRow(T("Diameter over the jaws"), Number(T("Diameter over the jaws"), "cj", () => C().JawDiameter, v => Draft! with { Chuck = C() with { JawDiameter = Math.Max(v, 1), JawLength = C().JawLength ?? 30 } }));
    }

    private void BuildChuck()
    {
        var tiles = new List<ToggleButton>
        {
            PageParts.Tile("PartChuck", T("Chuck"), Draft!.Chuck is not null, () => Use(Draft! with { Chuck = Draft!.Chuck is null ? SetupDraft.NewChuck(Draft.Stock ?? StockBox.Cylinder(0, 0, 50, -100, 0)) : null })),
            PageParts.Tile("PartTail", T("Tailstock"), Draft.Tailstock is not null, () => Use(Draft! with { Tailstock = Draft!.Tailstock is null ? SetupDraft.NewTailstock() : null })),
        };
        // Only for a program that uses it, so that nobody has to wonder on a lathe without one.
        if (Path.Stages.Count > 0 || Draft.SecondChuck is not null)
        {
            tiles.Insert(1, PageParts.Tile("PartChuck2", T("Second spindle"), Draft.SecondChuck is not null, () => Use(Draft! with
            {
                SecondChuck = Draft!.SecondChuck is null ? SetupDraft.NewSecondChuck(Draft.Stock ?? StockBox.Cylinder(0, 0, 50, -100, 0), Path, Draft.Chuck) : null,
            })));
        }
        Add(PageParts.Tiles([.. tiles]));
        if (Draft.Stock is null)
            return;
        Chuck C() => Draft!.Chuck!;
        Tailstock Tail() => Draft!.Tailstock!;
        bool Hit(string repair) => _review?.FixtureNotes.Any(n => n.State == NoteState.Error && n.Repair?.Name.English == repair) == true;
        if (Draft.Chuck is not null || Draft.Tailstock is not null || Draft.SecondChuck is not null)
        {
            var stands = Draft.Chuck is null ? null : Number(T("How far the bar stands out"), "out", () => Stock.Max.Z - C().Face, v => Draft! with { Chuck = C() with { Face = Stock.Max.Z - v } });
            AddSketch(150, (s, dc) => SetupSketch.DrawChuck(s, dc, Stock, Draft!.Chuck, Draft.Tailstock, Draft.Fixture.On(Path, Stock).SecondChuck, Hit("Pull the bar out"), Hit("Without the tailstock"), Hit("Hold less of the part"), _path, new(stands, null, null, _hot)),
                stands is null ? [] : [stands]);
        }
        if (Draft.Chuck is not null)
            BuildChuckSizes();
        if (Draft.SecondChuck is not null)
        {
            Chuck S() => Draft!.SecondChuck!;
            Add(PageParts.Head(T("Second spindle")));
            AddRow(T("Its jaws reach to Z"), Number(T("Its jaws reach to Z"), "hz", () => S().Face, v => Draft! with { SecondChuck = S() with { Face = v } }));
            AddRow(T("Chuck Ø"), Number(T("Chuck Ø"), "hd", () => S().Diameter, v => Draft! with { SecondChuck = S() with { Diameter = Math.Max(v, 1) } }));
            AddRow(T("Thickness of its body"), Number(T("Thickness of its body"), "hw", () => S().Body ?? Chuck.UsualBody, v => Draft! with { SecondChuck = S() with { Body = Math.Max(v, 1) } }));
            AddRow(T("Jaws stand out"), Number(T("Jaws stand out"), "hl", () => S().JawLength, v => Draft! with { SecondChuck = S() with { JawLength = Math.Max(v, 1), JawDiameter = S().JawDiameter ?? S().Diameter } }));
            AddRow(T("Diameter over the jaws"), Number(T("Diameter over the jaws"), "hj", () => S().JawDiameter, v => Draft! with { SecondChuck = S() with { JawDiameter = Math.Max(v, 1), JawLength = S().JawLength ?? 30 } }));
        }
        if (Draft.Tailstock is not null)
        {
            Add(PageParts.Head(T("Tailstock")));
            AddRow(T("Face of the part, Z"), Number(T("Face of the part, Z"), "tz", () => Tail().Rest, v => Draft! with { Tailstock = Tail() with { Rest = v } }));
            AddRow(T("Body Ø"), Number(T("Body Ø"), "td", () => Tail().Diameter, v => Draft! with { Tailstock = Tail() with { Diameter = Math.Max(v, 1) } }));
            AddRow(T("Face to body"), Number(T("Face to body"), "tl", () => Tail().Length, v => Draft! with { Tailstock = Tail() with { Length = Math.Max(v, 1) } }));
        }
    }

    // ---------------------------------------------------------------- 3, the zero points

    private void BuildZero()
    {
        int columns = Lathe ? 2 : 3;
        var table = new Grid { Margin = new Thickness(0, 0, 0, 2) };
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        for (int k = 0; k < columns; k++)
            table.ColumnDefinitions.Add(new ColumnDefinition());
        void Put(UIElement part, int row, int column, int span = 1)
        {
            Grid.SetRow(part, row);
            Grid.SetColumn(part, column);
            Grid.SetColumnSpan(part, span);
            table.Children.Add(part);
        }
        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        int[] axes = Lathe ? [0, 2] : [0, 1, 2];
        for (int k = 0; k < columns; k++)
            Put(PageParts.Text(axes[k] == 0 && Lathe ? "X Ø" : "XYZ"[axes[k]].ToString(), 11, 0.7), 0, k + 1);
        for (int code = 54; code <= 59; code++)
        {
            int own = code, row = code - 53;
            table.RowDefinitions.Add(new RowDefinition { MinHeight = 28 });
            var name = PageParts.Text($"G{code}");
            name.VerticalAlignment = VerticalAlignment.Center;
            if (_context!.Used.Contains(code))
                (name.Foreground, name.FontWeight, name.ToolTip) = (PageParts.Brush("#9FCFFF"), FontWeights.SemiBold, T("The program works in it"));
            Put(name, row, 0);
            if (!Offsets.ContainsKey(code))
            {
                var add = PageParts.Link(T("Add"), () => Offset(own, Offsets.Count > 0 ? Offsets.OrderBy(o => o.Key).Last().Value : default));
                add.VerticalAlignment = VerticalAlignment.Center;
                add.Margin = new Thickness(4, 0, 0, 0);
                Put(add, row, 1, columns);
                continue;
            }
            for (int k = 0; k < columns; k++)
            {
                int axis = axes[k];
                var box = new NumberBox($"G{code} {"XYZ"[axis]}", axis == 0 && Lathe ? Unit / 2 : Unit, Fine, 78) { HorizontalAlignment = HorizontalAlignment.Left };
                box.Changed += v => Offset(own, StockEdit.With(Offsets[own], axis, v));
                _follow.Add(() => box.Show(StockEdit.On(Offsets[own], axis)));
                Put(box, row, k + 1);
            }
        }
        Add(table);
        Add(PageParts.Tip(T("As on the machine, in machine coordinates. In the view every zero stands at its place, with the stock on it.")));
        if (Offsets.Count > 0)
            Add(PageParts.Link(T("Clear them"), () =>
            {
                Offsets.Clear();
                Refresh();
                Changed?.Invoke(true);
            }));

        void Offset(int code, Vec3 at)
        {
            Offsets[code] = at;
            Refresh();
            Changed?.Invoke(true);
        }
    }

    private List<SetupNote> ZeroNotes()
    {
        var notes = new List<SetupNote>();
        foreach (int code in _context!.Used.Where(c => c is >= 54 and <= 59 && !Offsets.ContainsKey(c)).Order())
        {
            if (Offsets.Count > 0 || _context.Used.Count > 1)
                notes.Add(new(NoteState.Warning, $"G{code} is used and not given", _context.Used.Count > 1 ? "Without it, its cuts are drawn at the first one." : null));
        }
        if (Offsets.Count > 1)
        {
            var (first, from) = Offsets.OrderBy(o => o.Key).First();
            foreach (var (code, at) in Offsets.OrderBy(o => o.Key).Skip(1))
            {
                var way = at - from;
                LocalText text = Lathe ? (LocalText)$"G{code} is at X{N(2 * way.X)} Z{N(way.Z)} from G{first}" : $"G{code} is at X{N(way.X)} Y{N(way.Y)} Z{N(way.Z)} from G{first}";
                notes.Add(new(NoteState.Info, text, _context.Used.Contains(code) ? null : "The program does not use it."));
            }
        }
        return notes;
    }

    // ---------------------------------------------------------------- how it is shown

    private void BuildView()
    {
        foreach (var kept in new FrameworkElement[] { Quality, Opacity, OpacityText })
            (kept.Parent as Panel)?.Children.Remove(kept);
        _view.Children.Clear();
        if (Step != SetupStep.Stock)
            return;
        _view.Children.Add(PageParts.Head(T("In the view")));
        DockPanel.SetDock(OpacityText, Dock.Right);
        var name = PageParts.Text(T("Opacity"));
        (name.Width, name.VerticalAlignment) = (84, VerticalAlignment.Center);
        _view.Children.Add(new DockPanel { Children = { name, OpacityText, Opacity }, ToolTip = T("Lower it to see the path and the tool inside the stock. Applies at once.") });
        if (Lathe)
            return;
        var quality = PageParts.Text(T("Quality"));
        (quality.Width, quality.VerticalAlignment) = (84, VerticalAlignment.Center);
        _view.Children.Add(new DockPanel { Margin = new Thickness(0, 6, 0, 4), Children = { quality, Quality }, ToolTip = T("How fine the stock is cut: the size of its cells. Automatic takes it from the thinnest tool or the wire. Finer shows small details better but takes more memory and time.") });
    }
}
