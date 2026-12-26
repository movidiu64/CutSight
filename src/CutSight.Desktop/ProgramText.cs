using System.Globalization;
using Avalonia.Media.TextFormatting;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.Search;
using CutSight.Core.Bridge;
using CutSight.Core.Editing;

namespace CutSight.Desktop;

/// <summary>
/// The text of the program beside the 3D view, in the window of its own and while no Notepad++ is connected. It speaks with the viewer in
/// the messages of the link with Notepad++ (docs/bridge-protocol.md), so the viewer treats both alike.
/// </summary>
internal sealed class ProgramText : Border
{
    private readonly TextEditor _text = new()
    {
        ShowLineNumbers = true, FontSize = 13, FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, Liberation Mono, monospace"),
        Background = PageParts.Brush("#161A21"), Foreground = PageParts.Brush("#E6E9EE"), LineNumbersForeground = PageParts.Brush("#5D6675"),
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(4, 0, 0, 0),
    };
    private readonly DispatcherTimer _typed = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly LineMarks _marks = new();
    private readonly OperationBar _bar;
    private ProgramFile _file = ProgramFile.Read([]);
    private long _revision;
    private int _line = -1, _first = -1, _last = -1;
    private bool _quiet;

    public ProgramText()
    {
        Child = _text;
        Background = _text.Background;
        _text.Options.HighlightCurrentLine = true;
        _text.TextArea.TextView.CurrentLineBackground = PageParts.Brush("#14FFFFFF");
        _text.TextArea.TextView.CurrentLineBorder = new Pen(Brushes.Transparent);
        (_text.TextArea.SelectionBrush, _text.TextArea.SelectionForeground, _text.TextArea.SelectionBorder) = (PageParts.Brush("#FF2F4A66"), null, null);
        _bar = new OperationBar(_marks);
        _text.TextArea.LeftMargins.Add(_bar);
        _text.TextArea.TextView.LineTransformers.Add(new GCodeColours());
        _text.TextArea.TextView.BackgroundRenderers.Add(_marks);
        SearchPanel.Install(_text);
        _text.TextChanged += (_, _) =>
        {
            if (_quiet)
                return;
            _typed.Stop();
            _typed.Start();
        };
        _typed.Tick += (_, _) => Tell();
        _text.TextArea.Caret.PositionChanged += (_, _) => TellPlace();
        _text.TextArea.SelectionChanged += (_, _) => TellPlace();
        _text.TextArea.TextView.PointerMoved += (_, e) => ShowTip(e.GetPosition(_text.TextArea.TextView));
        _text.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextEditor.IsModifiedProperty)
                UnsavedChanged?.Invoke();
        };
    }

    /// <summary>What Notepad++ would send: the document, the line of the caret, the lines selected.</summary>
    public event Action<BridgeMessage>? Sent;

    public event Action? UnsavedChanged;

    /// <summary>The file it came from, or null.</summary>
    public string? Path { get; private set; }

    /// <summary>There are changes that are not in the file.</summary>
    public bool Unsaved => _text.IsModified;

    public string Text => _text.Text;

    public void FocusText() => _text.TextArea.Focus();

    /// <summary>Puts a program here in place of the one before, which is not saved.</summary>
    public void Open(string? path, ProgramFile file)
    {
        (Path, _file) = (path, file);
        _quiet = true;
        _text.Document = new TextDocument(file.Text);
        _text.IsModified = false;
        _quiet = false;
        (_line, _first, _last) = (-1, -1, -1);
        _marks.Clear();
        Tell();
    }

    /// <summary>Takes what the viewer sends to an editor. False when nothing was done.</summary>
    public bool Take(BridgeMessage message)
    {
        switch (message)
        {
            case GotoMessage go:
                GoTo(go.Line);
                return true;
            case EditMessage edit:
                return Change(edit);
            case OperationMessage operation:
                _marks.Operation = (operation.First, operation.Last, new SolidColorBrush(Color.FromUInt32(0xFF000000 | (uint)operation.Colour)).ToImmutable());
                break;
            case DiagnosticsMessage messages:
                _marks.Problems = messages.Items.GroupBy(m => m.Line).ToDictionary(g => g.Key, g => (g.Any(m => m.Severity == "error"), string.Join(Environment.NewLine, g.Select(m => m.Message).Distinct())));
                break;
            default:
                return false;
        }
        _text.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
        _bar.InvalidateVisual();
        return true;
    }

    /// <summary>Writes the program into its file, as that file is written (encoding, line ends).</summary>
    /// <exception cref="IOException"/>
    /// <exception cref="UnauthorizedAccessException"/>
    public void Save(string path)
    {
        File.WriteAllBytes(path, _file.Write(_text.Text));
        bool other = path != Path;
        (Path, _file) = (path, _file with { Text = _text.Text });
        _text.IsModified = false;
        if (other)
            Tell();
    }

    /// <summary>The file still has what was read from it or written to it.</summary>
    public bool FileIsAsKnown() => Path is null || !File.Exists(Path) || ProgramFile.Read(File.ReadAllBytes(Path)).Text == _file.Text;

    /// <summary>The first letter that the encoding of the file has no place for, or null.</summary>
    public char? Unwritable()
    {
        if (_file.Encoding.CodePage != System.Text.Encoding.Latin1.CodePage)
            return null;
        foreach (char c in _text.Text)
        {
            if (c > 0xFF)
                return c;
        }
        return null;
    }

    /// <summary>From here on the file is written in UTF-8.</summary>
    public void UseUtf8() => _file = ProgramFile.Read([]) with { Text = _file.Text };

    // ---------------------------------------------------------------- to the viewer

    /// <summary>Sends the text as it is now.</summary>
    public void Tell()
    {
        _typed.Stop();
        Sent?.Invoke(new DocumentMessage(Path ?? "", _text.Text, Revision: ++_revision));
        if (_line < 0)
            return;
        _line = _text.TextArea.Caret.Line - 1; // lines may have come or gone above it
        Sent?.Invoke(new CaretMessage(_line));
    }

    private void TellPlace()
    {
        if (_quiet)
            return;
        var selection = _text.TextArea.Selection;
        if (!selection.IsEmpty && selection.SurroundingSegment is { Length: > 0 } part)
        {
            int first = _text.Document.GetLineByOffset(part.Offset).LineNumber - 1, last = _text.Document.GetLineByOffset(part.EndOffset - 1).LineNumber - 1;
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
        int line = _text.TextArea.Caret.Line - 1;
        if (line == _line)
            return;
        _line = line;
        Sent?.Invoke(new CaretMessage(line));
    }

    // ---------------------------------------------------------------- from the viewer

    private void GoTo(int line)
    {
        if (line < 0 || line >= _text.Document.LineCount)
            return;
        _quiet = true;
        (_line, _first, _last) = (line, -1, -1); // not told back to the viewer
        _text.TextArea.ClearSelection();
        _text.TextArea.Caret.Position = new TextViewPosition(line + 1, 1);
        _quiet = false;
        // Only as far as needed: a text that jumps with every step of the simulation cannot be read.
        var view = _text.TextArea.TextView;
        double top = view.GetVisualTopByDocumentLine(line + 1), height = view.DefaultLineHeight;
        if (top < view.VerticalOffset || top + height > view.VerticalOffset + view.Bounds.Height)
            ((IScrollable)view).Offset = new Vector(view.HorizontalOffset, Math.Max(0, top - view.Bounds.Height / 3)); // ScrollToVerticalOffset of the editor does nothing
    }

    /// <summary>Changes the lines as one step to undo. Not done when the text is another one than the viewer has read.</summary>
    private bool Change(EditMessage edit)
    {
        if (edit.Revision != _revision || _typed.IsEnabled)
            return false;
        var document = _text.Document;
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
        Tell();
        return true;
    }

    private void ShowTip(Point at)
    {
        var view = _text.TextArea.TextView;
        int line = view.GetPosition(at + view.ScrollOffset)?.Line - 1 ?? -1;
        string? tip = _marks.Problems.TryGetValue(line, out var problem) ? problem.Text : null;
        if (!Equals(ToolTip.GetTip(view), tip))
        {
            ToolTip.SetIsOpen(view, false);
            ToolTip.SetTip(view, tip);
        }
    }

    /// <summary>The bar beside the lines of the operation the tool is in, between the numbers of the lines and the text.</summary>
    private sealed class OperationBar(LineMarks marks) : AbstractMargin
    {
        protected override Size MeasureOverride(Size availableSize) => new(8, 0);

        protected override void OnTextViewVisualLinesChanged()
        {
            base.OnTextViewVisualLinesChanged();
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            if (TextView is not { VisualLinesValid: true } view)
                return;
            foreach (var visual in view.VisualLines)
            {
                int line = visual.FirstDocumentLine.LineNumber - 1;
                if (marks.Operation.First >= 0 && line >= marks.Operation.First && line <= marks.Operation.Last)
                    context.FillRectangle(marks.Operation.Brush, new Rect(2, visual.VisualTop - view.VerticalOffset, 2.5, visual.Height));
            }
        }
    }

    /// <summary>Lines with errors and warnings are underlaid; the lines of the operation are kept for the bar beside them.</summary>
    private sealed class LineMarks : IBackgroundRenderer
    {
        private static readonly IBrush Error = PageParts.Brush("#40FF5A5A"), Warning = PageParts.Brush("#30FFC857");

        public (int First, int Last, IBrush Brush) Operation { get; set; } = (-1, -1, Brushes.Transparent);

        public Dictionary<int, (bool IsError, string Text)> Problems { get; set; } = [];

        public KnownLayer Layer => KnownLayer.Background;

        public void Clear() => (Operation, Problems) = ((-1, -1, Brushes.Transparent), []);

        public void Draw(TextView view, DrawingContext context)
        {
            if (!view.VisualLinesValid)
                return;
            foreach (var visual in view.VisualLines)
            {
                int line = visual.FirstDocumentLine.LineNumber - 1;
                double top = visual.VisualTop - view.VerticalOffset;
                if (Problems.TryGetValue(line, out var problem))
                    context.FillRectangle(problem.IsError ? Error : Warning, new Rect(0, top, view.Bounds.Width, visual.Height));
            }
        }
    }
}
