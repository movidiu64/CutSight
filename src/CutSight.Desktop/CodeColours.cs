using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using CutSight.Core.Editing;

namespace CutSight.Desktop;

/// <summary>How one kind of word is written. <paramref name="Value"/>: its number in another colour than its letter.</summary>
internal sealed record CodeLook(IBrush Ink, bool Bold = false, bool Italic = false, IBrush? Value = null);

/// <summary>The colours of the text of a program and of what stands round it.</summary>
internal sealed record CodeColours(string Name, IBrush Paper, IBrush Ink, IBrush Side, IBrush SideInk, IBrush CurrentLine, IBrush Selected, IBrush Signs, IReadOnlyDictionary<CodeStyle, CodeLook> Looks)
{
    /// <summary>Those of CutSight.</summary>
    public static CodeColours Dark { get; } = OfDark();

    /// <summary>Black on white, with the colours of the language that the plugin brings to Notepad++.</summary>
    public static CodeColours White { get; } = OfWhite();

    private static CodeColours OfDark()
    {
        CodeLook motion = new(Brush("#8DB6FF")), auxiliary = new(Brush("#FFC857")), tool = new(Brush("#E59AE5")), feed = new(Brush("#7FD6C8")), number = new(Brush("#7E8796"));
        return new("CutSight", Brush("#161A21"), Brush("#E6E9EE"), Brush("#181C24"), Brush("#5D6675"), Brush("#14FFFFFF"), Brush("#FF2F4A66"), Brush("#66808B9B"),
            new Dictionary<CodeStyle, CodeLook>
            {
                [CodeStyle.Comment] = new(Brush("#7FA37F"), Italic: true),
                [CodeStyle.Rapid] = motion, [CodeStyle.Linear] = motion, [CodeStyle.Arc] = motion, [CodeStyle.Machine] = motion,
                [CodeStyle.Compensation] = auxiliary, [CodeStyle.Other] = auxiliary, [CodeStyle.Auxiliary] = auxiliary, [CodeStyle.Stop] = auxiliary,
                [CodeStyle.Tool] = tool, [CodeStyle.FeedSpeed] = feed, [CodeStyle.LineNumber] = number, [CodeStyle.Program] = number,
                [CodeStyle.Macro] = new(Brush("#C3B1F2")),
            });
    }

    private static CodeColours OfWhite()
    {
        IBrush black = Brush("#000000");
        CodeLook motion = new(Brush("#0000FF"), Bold: true), auxiliary = new(Brush("#008000"), Bold: true), axis = new(Brush("#FF0000"), Bold: true, Value: black), feed = new(Brush("#FF0000"), Bold: true);
        return new("Notepad++", Brush("#FFFFFF"), black, Brush("#E4E4E4"), Brush("#707070"), Brush("#E8E8FF"), Brush("#FFA9CCF5"), Brush("#80707070"),
            new Dictionary<CodeStyle, CodeLook>
            {
                [CodeStyle.Comment] = new(Brush("#7070B8"), Italic: true),
                [CodeStyle.Rapid] = motion, [CodeStyle.Linear] = motion, [CodeStyle.Arc] = motion, [CodeStyle.Machine] = new(Brush("#800000"), Bold: true),
                [CodeStyle.Compensation] = auxiliary, [CodeStyle.Other] = auxiliary, [CodeStyle.Auxiliary] = auxiliary, [CodeStyle.Stop] = auxiliary,
                [CodeStyle.Tool] = auxiliary, [CodeStyle.FeedSpeed] = feed, [CodeStyle.Axis] = axis, [CodeStyle.ArcCentre] = axis, [CodeStyle.Macro] = new(Brush("#7A3E9D")),
            });
    }

    private static IBrush Brush(string colour) => PageParts.Brush(colour);
}

/// <summary>Writes each word of a program in its colour (<see cref="CodeStyler"/>).</summary>
internal sealed class CodePainter : DocumentColorizingTransformer
{
    /// <summary>A line longer than this is not a program: it stays in one colour, so that the window does not stand still.</summary>
    private const int LongestLine = 4000;

    public CodeColours Colours { get; set; } = CodeColours.Dark;

    protected override void ColorizeLine(DocumentLine line)
    {
        if (line.Length > LongestLine)
            return;
        string text = CurrentContext.Document.GetText(line);
        var styles = CodeStyler.Style(text);
        for (int i = 0; i < styles.Length;)
        {
            int end = i + 1;
            while (end < styles.Length && styles[end] == styles[i])
                end++;
            if (Colours.Looks.TryGetValue(styles[i], out var look))
            {
                if (look.Value is null)
                    Paint(i, end, look);
                else
                    PaintLetters(i, end, look);
            }
            i = end;
        }

        void Paint(int from, int to, CodeLook look) => ChangeLinePart(line.Offset + from, line.Offset + to, part =>
        {
            part.TextRunProperties.SetForegroundBrush(look.Ink);
            if (look.Bold || look.Italic)
                part.TextRunProperties.SetTypeface(new Typeface(part.TextRunProperties.Typeface.FontFamily, look.Italic ? FontStyle.Italic : FontStyle.Normal, look.Bold ? FontWeight.Bold : FontWeight.Normal));
        });

        // X10.Y5.: only the letters.
        void PaintLetters(int from, int to, CodeLook look)
        {
            for (int k = from; k < to; k++)
            {
                if (char.IsAsciiLetter(text[k]))
                    Paint(k, k + 1, look);
            }
        }
    }
}
