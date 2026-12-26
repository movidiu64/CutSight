using CutSight.Core.GCode;

namespace CutSight.Desktop;

/// <summary>The whole program in a narrow strip: its operations, problems, bookmarks, what was found and the caret. A press goes there.</summary>
internal sealed class CodeStrip : Control
{
    private static readonly IBrush Error = PageParts.Brush("#FF6B63"), Warning = PageParts.Brush("#FFC857"), Hit = PageParts.Brush("#E6B800"), Seen = PageParts.Brush("#26808B9B");
    private bool _pressed;

    public CodeStrip() => (Width, Cursor) = (14, Cursors.Hand);

    public ProgramText? Of { get; set; }

    public override void Render(DrawingContext context)
    {
        if (Of is not { Tab: { } tab } text)
            return;
        context.FillRectangle(text.Colours.Side, new Rect(Bounds.Size));
        double height = Bounds.Height, lines = Math.Max(1, tab.Document.LineCount);
        // A short program does not fill the strip: its lines lie beside those of the text.
        double each = Math.Min(height / lines, text.Editor.TextArea.TextView.DefaultLineHeight);
        double At(int line) => (line - 1) * each;

        var view = text.Editor.TextArea.TextView;
        double all = view.DocumentHeight;
        if (all > view.Bounds.Height)
            context.FillRectangle(Seen, new Rect(0, view.VerticalOffset / all * lines * each, Bounds.Width, Math.Max(6, view.Bounds.Height / all * lines * each)));
        foreach (var (first, last, operation) in tab.Operations)
        {
            if (!first.IsDeleted && !last.IsDeleted)
                context.FillRectangle(operation.Brush, new Rect(0, At(first.LineNumber), 4, Math.Max(1, At(last.LineNumber + 1) - At(first.LineNumber))));
        }
        int before = -1; // many in one place are drawn once
        foreach (int line in text.FoundLines)
        {
            if ((int)At(line) == before)
                continue;
            before = (int)At(line);
            Mark(line, Hit, 5, 8, 2.5);
        }
        foreach (var (line, problems) in tab.Problems)
        {
            if (!line.IsDeleted)
                Mark(line.LineNumber, problems[0].Severity == DiagnosticSeverity.Error ? Error : Warning, 5, 9, 3);
        }
        foreach (int line in tab.BookmarkedLines())
            Mark(line, CodeMargin.Bookmark, 5, 9, 3);
        Mark(text.Editor.TextArea.Caret.Line, text.Colours.SideInk, 0, Bounds.Width, 1.5);

        void Mark(int line, IBrush brush, double x, double width, double thick) => context.FillRectangle(brush, new Rect(x, Math.Min(At(line), Math.Max(0, height - thick)), width, thick));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _pressed = true;
        e.Pointer.Capture(this);
        GoTo(e);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_pressed)
            GoTo(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _pressed = false;
        e.Pointer.Capture(null);
    }

    private void GoTo(PointerEventArgs e)
    {
        if (Of is not { Tab: { } tab } text)
            return;
        double each = Math.Min(Bounds.Height / Math.Max(1, tab.Document.LineCount), text.Editor.TextArea.TextView.DefaultLineHeight);
        text.ShowLine((int)(e.GetPosition(this).Y / each) + 1, middle: true);
    }
}
