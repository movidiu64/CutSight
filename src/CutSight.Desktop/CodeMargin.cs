using System.Globalization;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Rendering;
using CutSight.Core.GCode;

namespace CutSight.Desktop;

/// <summary>
/// What stands at the left of each line: whether it was changed, a bookmark, its number, a problem, the arrow that folds the block of a
/// tool, and the colour of its operation. A press on a number chooses the line, on the place of the bookmark sets one.
/// </summary>
internal sealed class CodeMargin(ProgramText text) : AbstractMargin
{
    private const double ChangeAt = 0, MarkAt = 5, NumberAt = 19, ProblemWidth = 14, FoldWidth = 12, OperationWidth = 6;
    private static readonly IBrush Unsaved = PageParts.Brush("#FFA033"), Saved = PageParts.Brush("#5CC25C");
    private static readonly IBrush Error = PageParts.Brush("#FF6B63"), Warning = PageParts.Brush("#FFC857"), InSign = PageParts.Brush("#1B0B0A");
    public static readonly IBrush Bookmark = PageParts.Brush("#4FC3F7");

    private int _digits = 3;
    private double _digit = 8;
    private DocumentLine? _chosenFrom;

    private double NumbersEnd => NumberAt + _digits * _digit;
    private double FoldAt => NumbersEnd + ProblemWidth;
    private double OperationAt => FoldAt + FoldWidth;

    protected override Size MeasureOverride(Size availableSize)
    {
        _digits = Math.Max(3, (Document?.LineCount ?? 1).ToString(CultureInfo.InvariantCulture).Length);
        _digit = Written("0", Brushes.White).Width;
        return new Size(Math.Ceiling(OperationAt + OperationWidth), 0);
    }

    private FormattedText Written(string words, IBrush ink, double? size = null, bool bold = false) => new(words, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface(text.Editor.FontFamily, FontStyle.Normal, bold ? FontWeight.Bold : FontWeight.Normal), size ?? text.Editor.FontSize, ink);

    protected override void OnTextViewVisualLinesChanged()
    {
        // The numbers got a figure more, or their size is another one.
        if (Math.Max(3, (Document?.LineCount ?? 1).ToString(CultureInfo.InvariantCulture).Length) != _digits)
            InvalidateMeasure();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var colours = text.Colours;
        context.FillRectangle(colours.Side, new Rect(Bounds.Size));
        if (TextView is not { VisualLinesValid: true } view || text.Tab is not { } tab || view.Document != tab.Document)
            return;
        int caret = text.Editor.TextArea.Caret.Line;
        foreach (var visual in view.VisualLines)
        {
            var line = visual.FirstDocumentLine;
            double top = visual.VisualTop - view.VerticalOffset, height = visual.TextLines[0].Height, middle = top + height / 2;
            if (tab.ChangeOf(line) is { } saved)
                context.FillRectangle(saved ? Saved : Unsaved, new Rect(ChangeAt, top, 3.5, visual.Height));
            if (tab.Bookmarks.Contains(line))
                context.DrawEllipse(Bookmark, null, new Point(MarkAt + 6, middle), 4.5, 4.5);
            var number = Written(line.LineNumber.ToString(CultureInfo.InvariantCulture), line.LineNumber == caret ? colours.Ink : colours.SideInk);
            context.DrawText(number, new Point(NumbersEnd - number.Width, top + (height - number.Height) / 2));
            if (ProblemsOf(tab, visual) is { Count: > 0 } problems)
            {
                bool error = problems[0].Severity == DiagnosticSeverity.Error;
                var at = new Point(NumbersEnd + ProblemWidth / 2, middle);
                context.DrawEllipse(error ? Error : Warning, null, at, 5.5, 5.5);
                var sign = Written(error ? "×" : "!", InSign, 10, bold: true);
                context.DrawText(sign, new Point(at.X - sign.Width / 2, at.Y - sign.Height / 2));
            }
            if (FoldOf(line) is { } fold)
            {
                var arrow = new StreamGeometry();
                using (var draw = arrow.Open())
                {
                    double x = FoldAt + 2, y = middle;
                    draw.BeginFigure(fold.IsFolded ? new Point(x + 2, y - 4) : new Point(x, y - 2), false);
                    draw.LineTo(fold.IsFolded ? new Point(x + 6, y) : new Point(x + 4, y + 2));
                    draw.LineTo(fold.IsFolded ? new Point(x + 2, y + 4) : new Point(x + 8, y - 2));
                    draw.EndFigure(false);
                }
                context.DrawGeometry(null, new Pen(colours.SideInk, 1.4), arrow);
            }
            if (tab.OperationAt(line.LineNumber) is { } operation)
                context.FillRectangle(operation.Brush, new Rect(OperationAt, top, 3.5, visual.Height));
        }
    }

    /// <summary>What is wrong with the line, or with one that is folded into it.</summary>
    private static List<Diagnostic> ProblemsOf(CodeTab tab, VisualLine visual)
    {
        var found = new List<Diagnostic>();
        if (tab.Problems.Count == 0)
            return found;
        for (var line = visual.FirstDocumentLine; line is not null; line = line == visual.LastDocumentLine ? null : line.NextLine)
        {
            if (tab.Problems.TryGetValue(line, out var here))
                found.AddRange(here);
        }
        found.Sort((a, b) => b.Severity.CompareTo(a.Severity));
        return found;
    }

    private FoldingSection? FoldOf(DocumentLine line) => text.Tab?.Folds.GetFoldingsAt(line.EndOffset) is { Count: > 0 } folds ? folds[0] : null;

    private VisualLine? LineAt(PointerEventArgs e) => TextView is not { } view ? null
        : view.GetVisualLineFromVisualTop(Math.Clamp(e.GetPosition(view).Y, 0, view.Bounds.Height) + view.VerticalOffset);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Handled || LineAt(e) is not { } visual || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        e.Handled = true;
        double x = e.GetPosition(this).X;
        if (x < NumberAt)
        {
            text.ToggleBookmark(visual.FirstDocumentLine);
        }
        else if (x >= FoldAt && x < OperationAt && FoldOf(visual.FirstDocumentLine) is { } fold)
        {
            text.Turn(fold);
        }
        else
        {
            _chosenFrom = visual.FirstDocumentLine;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                _chosenFrom = Document.GetLineByOffset(text.Editor.TextArea.Selection is { IsEmpty: false } selection ? selection.SurroundingSegment.Offset : text.Editor.CaretOffset);
            Choose(visual);
            e.Pointer.Capture(this);
        }
        text.FocusText();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        double x = e.GetPosition(this).X;
        Cursor = x < NumberAt || (x >= FoldAt && x < OperationAt) ? Cursors.Hand : null;
        if (_chosenFrom is not null && LineAt(e) is { } visual)
            Choose(visual);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _chosenFrom = null;
        e.Pointer.Capture(null);
    }

    private void Choose(VisualLine to)
    {
        if (_chosenFrom is not { IsDeleted: false } from)
            return;
        var (first, last) = from.Offset <= to.FirstDocumentLine.Offset ? (from, to.LastDocumentLine) : (to.FirstDocumentLine, from);
        var area = text.Editor.TextArea;
        area.Selection = Selection.Create(area, first.Offset, last.Offset + last.TotalLength);
        area.Caret.Offset = to.FirstDocumentLine.Offset < from.Offset ? first.Offset : last.EndOffset;
        area.Caret.BringCaretToView();
    }
}
