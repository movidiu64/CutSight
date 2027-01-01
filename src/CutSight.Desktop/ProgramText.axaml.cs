using System.Globalization;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Rendering;
using CutSight.Core.Bridge;
using CutSight.Core.Editing;
using CutSight.Core.GCode;

namespace CutSight.Desktop;

/// <summary>
/// The editor of programs beside the 3D view, in the window of its own and while no Notepad++ is connected. It speaks with the viewer in
/// the messages of the link with Notepad++ (docs/bridge-protocol.md), so the viewer treats both alike; what more it shows of the program
/// comes with <see cref="Take(CodeFacts)"/> and <see cref="Take(IReadOnlyList{Diagnostic})"/>.
/// </summary>
internal sealed partial class ProgramText : UserControl
{
    private const double Smallest = 8, Largest = 40;

    private readonly DispatcherTimer _typed = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly CodePainter _painter = new();
    private readonly FoldingElementGenerator _folds = new();
    private readonly CodeMargin _margin;
    private ViewerSettings _settings = new() { Temporary = true };
    private long _revision;
    private int _line = -1, _first = -1, _last = -1;
    private bool _quiet;

    public ProgramText()
    {
        InitializeComponent();
        _margin = new CodeMargin(this);
        Strip.Of = this;
        var area = Editor.TextArea;
        Editor.Options.HighlightCurrentLine = true;
        Editor.Options.AllowToggleOverstrikeMode = true;
        Editor.Options.EnableHyperlinks = Editor.Options.EnableEmailHyperlinks = false;
        area.TextView.CurrentLineBorder = new Pen(Brushes.Transparent);
        (area.SelectionForeground, area.SelectionBorder, area.SelectionCornerRadius) = (null, null, 0);
        area.LeftMargins.Add(_margin);
        area.TextView.Margin = new Thickness(5, 0, 0, 0);
        area.TextView.ElementGenerators.Insert(0, _folds);
        area.TextView.LineTransformers.Add(_painter);
        area.TextView.BackgroundRenderers.Add(new CodeMarks(this));
        area.TextView.ScrollOffsetChanged += (_, _) =>
        {
            CloseTips();
            Strip.InvalidateVisual();
        };
        Editor.TextChanged += (_, _) =>
        {
            if (_quiet)
                return;
            _typed.Stop();
            _typed.Start();
            TextWasChanged();
        };
        _typed.Tick += (_, _) => Tell();
        area.Caret.PositionChanged += (_, _) => PlaceWasChanged();
        area.SelectionChanged += (_, _) => PlaceWasChanged();
        area.PropertyChanged += (_, e) =>
        {
            if (e.Property == AvaloniaEdit.Editing.TextArea.OverstrikeModeProperty)
                ShowStatus();
        };
        PlaceStatus.PointerPressed += (_, _) => OpenGoTo();
        foreach (RoutedEvent use in new RoutedEvent[] { KeyDownEvent, TextInputEvent, PointerPressedEvent, PointerWheelChangedEvent })
            AddHandler(use, new EventHandler<RoutedEventArgs>((_, _) => (_caretIsTaken, _lastUsed) = (true, Environment.TickCount64)), RoutingStrategies.Tunnel, handledEventsToo: true);
        SetUpKeys();
        SetUpFind();
        SetUpTips();
        SetUpMenus();
        SetUpTabs();
        Core.Languages.Language.Changed += ShowTexts;
        Show(NewTab());
        ShowSettings();
    }

    /// <summary>What Notepad++ would send: the document, the line of the caret, the lines selected.</summary>
    public event Action<BridgeMessage>? Sent;

    public event Action? UnsavedChanged;

    /// <summary>A tab came, went, or came in front.</summary>
    public event Action? TabsChanged;

    /// <summary>
    /// A program has another name now, its file; or none any more, when it was closed without one. The last: it is still there under the
    /// name before too. Comes before the viewer is told of the program.
    /// </summary>
    public event Action<string, string?, bool>? Renamed;

    /// <summary>The file of a tab cannot be read any more, and why.</summary>
    public event Action<CodeTab, LocalText>? Unreadable;

    /// <summary>Another size, colour or way of showing was chosen: to be kept.</summary>
    public event Action? SettingsChanged;

    /// <summary>What the buttons and the menus here ask the viewer for.</summary>
    public event Action<TextWish>? Wished;

    internal void Wish(TextWish wish) => Wished?.Invoke(wish);

    public CodeColours Colours => _painter.Colours;

    /// <summary>The program in front.</summary>
    public CodeTab Tab { get; private set; } = null!;

    /// <summary>The file it came from, or null.</summary>
    public string? Path => Tab.Path;

    /// <summary>There are changes that are not in the file.</summary>
    public bool Unsaved => Tab.Unsaved;

    public string Text => Tab.Document.Text;

    public void FocusText() => Editor.TextArea.Focus();

    // ---------------------------------------------------------------- how it looks

    /// <summary>The size of the letters and the rest that is kept between runs.</summary>
    public void Use(ViewerSettings settings)
    {
        _settings = settings;
        ShowSettings();
    }

    public double LetterSize => double.IsFinite(_settings.TextSize) ? Math.Clamp(_settings.TextSize, Smallest, Largest) : 13;

    /// <summary>Also after another theme was chosen.</summary>
    public void ShowSettings()
    {
        (Editor.FontSize, Editor.WordWrap) = (LetterSize, _settings.TextWrap);
        Editor.Options.ShowSpaces = Editor.Options.ShowTabs = Editor.Options.ShowEndOfLine = _settings.TextSigns;
        var colours = _painter.Colours = Palette.White ? CodeColours.White : CodeColours.Dark;
        var area = Editor.TextArea;
        (Editor.Background, Editor.Foreground, area.SelectionBrush, area.CaretBrush) = (colours.Paper, colours.Ink, colours.Selected, colours.Ink);
        area.TextView.CurrentLineBackground = colours.CurrentLine;
        area.TextView.NonPrintableCharacterBrush = colours.Signs;
        WrapButton.Classes.Set("on", _settings.TextWrap);
        SignsButton.Classes.Set("on", _settings.TextSigns);
        area.TextView.Redraw();
        _margin.InvalidateMeasure();
        ShowMarks();
    }

    /// <summary>One of the settings of how it is shown is another one, from a button here or from the window of the settings.</summary>
    public void Change(Action setting)
    {
        setting();
        ShowSettings();
        SettingsChanged?.Invoke();
    }

    /// <summary>One of the colours of ProgramText.axaml, which goes along with the theme.</summary>
    private static T Painted<T>(T control, AvaloniaProperty property, string colour) where T : Control
    {
        control[!property] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(colour);
        return control;
    }

    /// <summary>In another language.</summary>
    private void ShowTexts()
    {
        foreach (var blank in _tabs.Where(t => t.IsBlank).ToList())
        {
            blank.Rename("");
            blank.Rename(NextName());
        }
        Tab.FindFolds();
        ShowHeads();
        ShowStatus();
        ShowList();
    }

    /// <summary>Something is marked otherwise: the margin, the text and the strip are drawn again.</summary>
    private void ShowMarks()
    {
        Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
        _margin.InvalidateVisual();
        Strip.InvalidateVisual();
    }

    private void ShowStatus()
    {
        var caret = Editor.TextArea.Caret;
        var place = new List<string> { T($"Ln {caret.Line}, Col {caret.Column}"), T($"{Tab.Document.LineCount} {Tab.Document.LineCount:line|lines}") };
        if (Editor.SelectionLength is > 0 and var chosen)
            place.Add(T($"{chosen} selected"));
        PlaceStatus.Text = string.Join("  ·  ", place);
        ControlStatus.Text = Tab.Facts?.Control ?? "";
        EncodingStatus.Text = Tab.EncodingName;
        EndStatus.Text = Tab.LineEnd switch { "\r\n" => "CR LF", "\n" => "LF", _ => "CR" };
        ModeStatus.Text = Editor.TextArea.OverstrikeMode ? "OVR" : "INS";
        (UndoButton.IsEnabled, RedoButton.IsEnabled) = (Tab.Document.UndoStack.CanUndo, Tab.Document.UndoStack.CanRedo);
        SaveButton.IsEnabled = Tab.Unsaved || Tab.Path is null;
        SaveAllButton.IsEnabled = Tabs.Any(t => t.Unsaved);
    }

    // ---------------------------------------------------------------- to the viewer

    private void TextWasChanged()
    {
        CloseCard();
        TextWasSearched();
        ShowStatus();
        ShowMarks();
    }

    private void PlaceWasChanged()
    {
        if (_quiet)
            return;
        UnfoldCaret();
        CaretLeftTheList();
        ChooseWord();
        ShowStatus();
        ShowMarks();
        TellPlace();
    }

    /// <summary>Sends the text as it is now.</summary>
    public void Tell()
    {
        _typed.Stop();
        Tab.FindFolds();
        Sent?.Invoke(new DocumentMessage(Tab.Path ?? (Tab.IsBlank ? "" : Tab.Name), Tab.Document.Text, Revision: ++_revision));
        if (_line < 0)
            return;
        _line = Editor.TextArea.Caret.Line - 1; // lines may have come or gone above it
        Sent?.Invoke(new CaretMessage(_line));
    }

    /// <summary>What was typed a moment ago does not wait for the pause after it.</summary>
    public void TellTyped()
    {
        if (_typed.IsEnabled)
            Tell();
    }

    private void TellPlace()
    {
        var selection = Editor.TextArea.Selection;
        if (!selection.IsEmpty && selection.SurroundingSegment is { Length: > 0 } part)
        {
            int first = Editor.Document.GetLineByOffset(part.Offset).LineNumber - 1, last = Editor.Document.GetLineByOffset(part.EndOffset - 1).LineNumber - 1;
            if (last > first)
            {
                if ((first, last) == (_first, _last))
                    return;
                (_first, _last, _line) = (first, last, -1);
                Sent?.Invoke(new SelectionMessage(first, last));
                return;
            }
        }
        (_first, _last) = (-1, -1);
        int line = Editor.TextArea.Caret.Line - 1;
        if (line == _line)
            return;
        _line = line;
        Sent?.Invoke(new CaretMessage(line));
    }

    // ---------------------------------------------------------------- from the viewer

    /// <summary>Takes what the viewer sends to an editor. False when nothing was done.</summary>
    public bool Take(BridgeMessage message)
    {
        switch (message)
        {
            case GotoMessage { Follow: true } follow when _caretIsTaken:
                ShowToolLine(follow.Line);
                return true;
            case GotoMessage go:
                GoTo(go.Line);
                return true;
            case EditMessage edit:
                return Change(edit);
            default:
                return false; // the messages and the operation are taken as they are, below
        }
    }

    /// <summary>The program was read: its operations with their colours, and its control.</summary>
    public void Take(CodeFacts facts)
    {
        // Lines were written since: what is told is of another text, and the next one is on its way.
        if (_typed.IsEnabled)
            return;
        Tab.Take(facts);
        ShowStatus();
        ShowMarks();
        if (GoBar.IsVisible)
            ShowGoList();
    }

    public void Take(IReadOnlyList<Diagnostic> problems)
    {
        if (_typed.IsEnabled)
            return;
        Tab.Take(problems);
        ShowMarks();
    }

    /// <summary>Somebody works in the text since the simulation was started or moved: the caret and what is chosen are theirs.</summary>
    private bool _caretIsTaken;
    private long _lastUsed;
    private DocumentLine? _toolLine;

    /// <summary>The line of the tool (from 1) while the caret does not go along with it, or 0.</summary>
    public int ToolLine => _toolLine is { IsDeleted: false } line ? line.LineNumber : 0;

    /// <summary>The simulation was started or moved by hand: the caret goes with the tool, until the text is used again.</summary>
    public void LetCaretFollow() => _caretIsTaken = false;

    public void LeaveToolLine()
    {
        if (_toolLine is null)
            return;
        _toolLine = null;
        ShowMarks();
    }

    /// <summary>Marks the line of the tool, and shows it unless the text was used in the last seconds or something is chosen in it.</summary>
    private void ShowToolLine(int line)
    {
        if (line < 0 || line >= Editor.Document.LineCount)
            return;
        _toolLine = Editor.Document.GetLineByNumber(line + 1);
        if (Editor.SelectionLength == 0 && Environment.TickCount64 - _lastUsed > 5000)
            ShowLine(line + 1);
        ShowMarks();
    }

    private void GoTo(int line)
    {
        _toolLine = null;
        if (line < 0 || line >= Editor.Document.LineCount)
            return;
        _quiet = true;
        (_line, _first, _last) = (line, -1, -1); // not told back to the viewer
        Editor.TextArea.ClearSelection();
        Editor.TextArea.Caret.Position = new TextViewPosition(line + 1, 1);
        UnfoldCaret();
        _quiet = false;
        CloseTips();
        ChooseWord();
        ShowLine(line + 1);
        ShowStatus();
        ShowMarks();
    }

    /// <summary>Scrolls to a line (from 1), only as far as needed: a text that jumps with every step of the simulation cannot be read.</summary>
    public void ShowLine(int line, bool middle = false)
    {
        var view = Editor.TextArea.TextView;
        line = Math.Clamp(line, 1, Editor.Document.LineCount);
        double top = view.GetVisualTopByDocumentLine(line), height = view.DefaultLineHeight, room = view.Bounds.Height;
        if (middle || top < view.VerticalOffset || top + height > view.VerticalOffset + room)
        {
            // ScrollToVerticalOffset of the editor does nothing.
            double most = Math.Max(0, view.DocumentHeight - room + (Editor.Options.AllowScrollBelowDocument ? room - height : 0));
            ((IScrollable)view).Offset = new Vector(view.HorizontalOffset, Math.Clamp(top - (middle ? room / 2 : room / 3), 0, most));
        }
    }

    /// <summary>Changes the lines as one step to undo. Not done when the text is another one than the viewer has read.</summary>
    private bool Change(EditMessage edit)
    {
        if (edit.Revision != _revision || _typed.IsEnabled)
            return false;
        var document = Editor.Document;
        string end = TextUtilities.GetNewLineFromDocument(document, 1);
        var changes = edit.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('\t', 2))
            .Select(p => (Line: int.Parse(p[0], CultureInfo.InvariantCulture), Text: p.Length > 1 ? p[1].Replace("\r", end) : null))
            .OrderByDescending(c => c.Line).ToList();
        if (changes.Exists(c => c.Line < 0 || c.Line >= document.LineCount))
            return false;
        _quiet = true;
        using (document.RunUpdate())
        {
            foreach (var (number, text) in changes) // from the last one up, so that the numbers above stay
            {
                var line = document.GetLineByNumber(number + 1);
                if (text is not null)
                    document.Replace(line.Offset, line.Length, text);
                else if (line.DelimiterLength > 0 || line.PreviousLine is null)
                    document.Remove(line.Offset, line.TotalLength);
                else
                    document.Remove(line.Offset - line.PreviousLine.DelimiterLength, line.Length + line.PreviousLine.DelimiterLength);
            }
        }
        _quiet = false;
        TextWasChanged();
        Tell();
        return true;
    }
}

/// <summary>What the text asks the viewer for.</summary>
internal abstract record TextWish
{
    public sealed record OpenFile : TextWish;

    /// <summary>The program that was closed last.</summary>
    public sealed record OpenClosed : TextWish;

    /// <summary>Null for all that have changes.</summary>
    public sealed record Save(CodeTab? Tab) : TextWish;

    public sealed record Close(CodeTab Tab) : TextWish;

    /// <summary>The simulation goes on from this line, from 0.</summary>
    public sealed record Run(int Line) : TextWish;

    public sealed record NextProblem : TextWish;
}
