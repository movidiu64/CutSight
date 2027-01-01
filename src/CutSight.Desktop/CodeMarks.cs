using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using CutSight.Core.Editing;
using CutSight.Core.GCode;

namespace CutSight.Desktop;

/// <summary>What lies behind the text: lines with a problem, the line of the tool, what was searched, and the word that is chosen wherever it stands again.</summary>
internal sealed class CodeMarks(ProgramText text) : IBackgroundRenderer
{
    private static readonly IBrush Error = PageParts.Brush("#2EFF5A5A"), Warning = PageParts.Brush("#1FFFC857"), Same = PageParts.Brush("#337BD88F");
    private static readonly IBrush Tool = PageParts.Brush("#3D4FC3F7");
    private static readonly Pen SameEdge = new(PageParts.Brush("#667BD88F")), ErrorLine = new(PageParts.Brush("#FF6B63"), 1.1), WarningLine = new(PageParts.Brush("#E0A92E"), 1.1);
    public static readonly IBrush Hit = PageParts.Brush("#66E6B800"), HitNow = PageParts.Brush("#B3FF9D2E");

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView view, DrawingContext context)
    {
        if (!view.VisualLinesValid || view.VisualLines.Count == 0 || text.Tab is not { } tab || view.Document != tab.Document)
            return;
        foreach (var visual in view.VisualLines)
        {
            var line = visual.FirstDocumentLine;
            if (text.ToolLine >= line.LineNumber && text.ToolLine <= visual.LastDocumentLine.LineNumber)
                context.FillRectangle(Tool, new Rect(0, visual.VisualTop - view.VerticalOffset, view.Bounds.Width, visual.Height));
            if (!tab.Problems.TryGetValue(line, out var problems) || line.IsDeleted)
                continue;
            bool error = problems[0].Severity == DiagnosticSeverity.Error;
            context.FillRectangle(error ? Error : Warning, new Rect(0, visual.VisualTop - view.VerticalOffset, view.Bounds.Width, visual.Height));
            Underline(view, context, tab.Document, line, error ? ErrorLine : WarningLine);
        }

        int first = view.VisualLines[0].FirstDocumentLine.Offset, last = view.VisualLines[^1].LastDocumentLine.EndOffset;
        if (text.ChosenWord is { } word)
        {
            foreach (var place in word.All(tab.Document.GetText(first, last - first)))
                Box(view, context, first + place.Start, place.Length, Same, SameEdge);
        }
        var found = text.Found;
        for (int i = text.FirstFoundFrom(first); i < found.Count && found[i].Start < last; i++)
            Box(view, context, found[i].Start, found[i].Length, i == text.FoundNow ? HitNow : Hit, null);
    }

    private static void Box(TextView view, DrawingContext context, int start, int length, IBrush fill, IPen? edge)
    {
        foreach (var box in BackgroundGeometryBuilder.GetRectsForSegment(view, new TextSegment { StartOffset = start, Length = length }))
            context.DrawRectangle(fill, edge, box.Inflate(new Thickness(0, -1)), 2, 2);
    }

    /// <summary>A wave under the words of the line, without its number and its comments.</summary>
    private static void Underline(TextView view, DrawingContext context, TextDocument document, DocumentLine line, IPen pen)
    {
        if (line.Length > 2000)
            return;
        var styles = CodeStyler.Style(document.GetText(line));
        string words = document.GetText(line);
        int from = Array.FindIndex(styles, s => s is not (CodeStyle.Default or CodeStyle.Comment or CodeStyle.LineNumber)), to = Array.FindLastIndex(styles, s => s is not (CodeStyle.Default or CodeStyle.Comment));
        if (from < 0 || to < from) // a comment only
            (from, to) = (words.Length - words.TrimStart().Length, words.TrimEnd().Length - 1);
        if (to < from)
            return;
        foreach (var box in BackgroundGeometryBuilder.GetRectsForSegment(view, new TextSegment { StartOffset = line.Offset + from, Length = to - from + 1 }))
        {
            var wave = new StreamGeometry();
            using (var draw = wave.Open())
            {
                double x = box.Left, y = box.Bottom - 2;
                draw.BeginFigure(new Point(x, y), false);
                for (bool up = true; x < box.Right; up = !up)
                    draw.LineTo(new Point(x += 2.5, up ? y - 2 : y));
                draw.EndFigure(false);
            }
            context.DrawGeometry(null, pen, wave);
        }
    }
}
