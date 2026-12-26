using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace CutSight.Desktop;

/// <summary>Colours of a program in the text beside the 3D view: comments, G and M codes, tools, feeds, axes.</summary>
internal sealed class GCodeColours : DocumentColorizingTransformer
{
    private static readonly IBrush Comment = Brush("#7FA37F"), Motion = Brush("#8DB6FF"), Auxiliary = Brush("#FFC857"), Tool = Brush("#E59AE5"),
        Feed = Brush("#7FD6C8"), Number = Brush("#7E8796");

    protected override void ColorizeLine(DocumentLine line)
    {
        string text = CurrentContext.Document.GetText(line);
        for (int i = 0; i < text.Length;)
        {
            char c = char.ToUpperInvariant(text[i]);
            int end = i + 1;
            if (c is '(' or ';')
            {
                int close = c == ';' ? -1 : text.IndexOf(')', i);
                end = close < 0 ? text.Length : close + 1;
                Colour(Comment);
            }
            else if (char.IsLetter(c))
            {
                while (end < text.Length && (char.IsDigit(text[end]) || text[end] is '.' or '-' or '+'))
                    end++;
                if (end > i + 1 && c switch { 'G' => Motion, 'M' => Auxiliary, 'T' or 'D' or 'H' => Tool, 'F' or 'S' => Feed, 'N' or 'O' => Number, _ => null } is { } brush)
                    Colour(brush);
            }
            i = end;

            void Colour(IBrush brush) => ChangeLinePart(line.Offset + i, line.Offset + end, part => part.TextRunProperties.SetForegroundBrush(brush));
        }
    }

    private static IBrush Brush(string colour) => Avalonia.Media.Brush.Parse(colour).ToImmutable();
}
