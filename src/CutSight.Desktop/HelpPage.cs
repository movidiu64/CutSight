using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls.Documents;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Help;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>What the help has to know of the program that is open.</summary>
/// <param name="Use">What it is for; null without a program.</param>
/// <param name="CanWrite">An example can be put into it.</param>
/// <param name="Own">The settings that it has in comments.</param>
internal sealed record HelpProgram(ToolUse? Use, Dialect Dialect, bool Inch, bool CanWrite, IReadOnlyList<SettingText> Own);

/// <summary>
/// The help: on the first page the CUTSIGHT comments for this kind of program, one line and one example each, and a chapter for each with all
/// it takes. The texts are those of the guide (<see cref="HelpBook"/>).
/// </summary>
internal sealed partial class HelpPage : SidePage
{
    private enum Chapter { First, Comments, Written, Keys }

    private static FontFamily Mono => PageParts.Mono;

    private readonly StackPanel _body;
    private HelpProgram _program = new(null, Dialect.Generic, false, false, []);
    private Chapter _chapter;
    private SettingsKind _kind;
    private ToolUse _use;

    public HelpPage()
    {
        _body = Scrolled();
        MainPressed += () =>
        {
            if (_chapter == Chapter.Comments)
                Opened?.Invoke(_kind);
            else if (_chapter == Chapter.Written)
                WritesAll?.Invoke();
            else
                Close();
        };
        SecondPressed += () => Web?.Invoke(_chapter == Chapter.Keys ? "use/view/" : "reference/settings-in-comments/");
    }

    /// <summary>A comment is to be copied; the answer says if it was.</summary>
    public event Func<string, Task<bool>>? Copied;

    /// <summary>An example is to be put into the program.</summary>
    public event Action<SettingText>? Put;

    /// <summary>The page or window where this is set without typing is to be opened.</summary>
    public event Action<SettingsKind>? Opened;

    /// <summary>All the settings in use are to be written into the program.</summary>
    public event Action? WritesAll;

    /// <summary>This page of the guide is to be opened in the browser.</summary>
    public event Action<string>? Web;

    public void Open(HelpProgram program)
    {
        (_program, _use, _chapter) = (program, program.Use ?? ToolUse.Milling, Chapter.First);
        Turn();
    }

    public void Follow(HelpProgram program)
    {
        if (program.Use is { } use && use != _program.Use && use != _use)
            (_use, _chapter) = (use, _chapter == Chapter.Comments ? Chapter.First : _chapter);
        _program = program;
        Rebuild();
    }

    /// <summary>From a chapter to the first page, and from there out.</summary>
    public override void GoBack()
    {
        if (_chapter == Chapter.First)
        {
            Close();
            return;
        }
        _chapter = Chapter.First;
        Turn();
    }

    public void Go(SettingsKind kind)
    {
        (_chapter, _kind) = (Chapter.Comments, kind);
        Turn();
    }

    /// <summary>The chapters that are not about one comment.</summary>
    public void ShowMore(bool written) => Go(written ? Chapter.Written : Chapter.Keys);

    private void Go(Chapter chapter)
    {
        _chapter = chapter;
        Turn();
    }

    /// <summary>Another page: from its top.</summary>
    private void Turn()
    {
        Rebuild();
        (_body.Parent as ScrollViewer)?.ScrollToHome();
    }

    public void Rebuild()
    {
        _body.Children.Clear();
        Fixed.Children.Clear();
        Main.IsEnabled = true;
        var book = HelpBook.In(Core.Languages.Language.Current);
        switch (_chapter)
        {
            case Chapter.Comments: ShowComments(book); break;
            case Chapter.Written: ShowWritten(book); break;
            case Chapter.Keys: ShowKeys(book); break;
            default: ShowFirst(book); break;
        }
    }

    private void ShowFirst(HelpBook book)
    {
        Title = T("Help");
        Buttons(T("Guide on the web"), T("Done"));
        Fixed.Children.Add(PageParts.Tip(T("Write these at the top of the program. CutSight reads them, the machine skips them.")));
        Fixed.Children.Add(PageParts.Choice(
            (T("Milling"), _use == ToolUse.Milling, () => Choose(ToolUse.Milling)),
            (T("Turning"), _use == ToolUse.Turning, () => Choose(ToolUse.Turning)),
            (T("Wire"), _use == ToolUse.Wire, () => Choose(ToolUse.Wire))));
        foreach (var comment in book.Quick(_use))
            _body.Children.Add(Quick(comment));
        _body.Children.Add(PageParts.Head(T("More")));
        _body.Children.Add(Topic(T("Let CutSight write them"), T("From its pages, all at once, or from a template"), Chapter.Written));
        _body.Children.Add(Topic(T("Mouse and keys"), T("Turn, zoom, play, measure"), Chapter.Keys));

        void Choose(ToolUse use)
        {
            _use = use;
            Turn();
        }
    }

    /// <summary>A comment on the first page: its name, an example and what the numbers are. A click opens its chapter.</summary>
    private Grid Quick(HelpComment comment)
    {
        string name = NameOf(comment.Key);
        var lines = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 26, 0) },
                CodeText(comment.Examples[0]),
                Rich(comment.Short, 11, 0.75),
            },
        };
        var copy = CopyLink("\uE8C8", comment.Examples[0]);
        (copy.FontFamily, copy.FontSize, copy.HorizontalAlignment, copy.VerticalAlignment) = (PageParts.Glyphs, 12, HorizontalAlignment.Right, VerticalAlignment.Top);
        copy.Margin = new Thickness(0, 4, 5, 0);
        ToolTip.SetTip(copy, T("Copy this comment"));
        AutomationProperties.SetName(copy, T("Copy this comment"));
        return new Grid { Children = { Row(lines, name, false, () => Go(SettingsComments.KindOf(comment.Key)), T("All that it takes")), copy } };
    }

    private ToggleButton Topic(string name, string detail, Chapter chapter) => Row(Lines(name, detail), name, false, () => Go(chapter));

    private void ShowComments(HelpBook book)
    {
        Title = _kind switch
        {
            SettingsKind.Machine => T("Machine and control"),
            SettingsKind.Stock => T("Stock"),
            SettingsKind.Fixture => T("What holds the part"),
            SettingsKind.Zeros => T("Zero points"),
            SettingsKind.Tools => T("Tools"),
            _ => T("Wire"),
        };
        Buttons(T("Guide on the web"), _kind switch
        {
            SettingsKind.Tools => T("Open Tools"),
            SettingsKind.Machine => T("Open Machines"),
            SettingsKind.Wire => T("Open Machine setup"),
            _ => T("Open Setup"),
        });
        Main.IsEnabled = _program.Use is not null;
        ToolTip.SetTip(Main, T("Set it there without typing: Apply writes the comment"));
        if (_program.Inch)
            _body.Children.Add(PageParts.Tip(T("The examples are in millimetres. This program is in inches: copied or put into it, they are converted.")));
        var told = new HashSet<string>();
        foreach (var comment in book.For(_use).Where(c => SettingsComments.KindOf(c.Key) == _kind))
        {
            foreach (string example in comment.Examples)
                _body.Children.Add(Example(example, told));
            var text = Rich(comment.Text, 12, 0.9);
            text.Margin = new Thickness(0, 4, 0, 12);
            _body.Children.Add(text);
        }
        _body.Children.Add(PageParts.Head(T("Good to know")));
        foreach (string rule in book.Rules)
            _body.Children.Add(Point(rule));
    }

    /// <summary>An example as it stands in the program, with what can be done with it.</summary>
    /// <param name="told">What the program has was said already, for these.</param>
    private Border Example(string example, HashSet<string> told)
    {
        string key = SettingsComments.KeyOf(example)!;
        var lines = new StackPanel { Children = { CodeText(SettingsComments.Comment(example, _program.Dialect)) } };
        var links = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
        links.Children.Add(CopyLink(T("Copy"), example));
        // Its sizes are only an example: they must not take the place of those that are there.
        var own = _program.Own.Where(s => s.Key == key || (key == SettingsComments.Fixture && SettingsComments.OfFixture.Contains(s.Key))).Select(s => s.Text).FirstOrDefault();
        if (_program.CanWrite && _program.Use == _use && own is null)
        {
            var put = PageParts.Link(T("Put into the program"), () => PutIn(example));
            put.Margin = new Thickness(14, 0, 0, 0);
            links.Children.Add(put);
        }
        lines.Children.Add(links);
        if (own is not null && _program.Use == _use && told.Add(key))
            lines.Children.Add(PageParts.Text(T($"The program has: {own}"), 11, 0.65));
        return new Border { Background = PageParts.Brush("#99101319"), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 5, 7, 5), Margin = new Thickness(0, 2, 0, 2), Child = lines };
    }

    /// <summary>Puts an example into the program, in its units.</summary>
    public void PutIn(string example) => Put?.Invoke(new SettingText(SettingsComments.KeyOf(example)!, InUnits(example)));

    private void ShowWritten(HelpBook book)
    {
        Title = T("Let CutSight write them");
        Buttons(T("Guide on the web"), T("Write them all"));
        Main.IsEnabled = _program.CanWrite;
        ToolTip.SetTip(Main, T("Stock, tools, machine: comments on top"));
        foreach (string point in book.Written)
            _body.Children.Add(Point(point));
    }

    private void ShowKeys(HelpBook book)
    {
        Title = T("Mouse and keys");
        Buttons(T("Guide on the web"), T("Done"));
        foreach (var (name, keys) in new[] { (T("Mouse"), book.Mouse), (T("Keys"), book.Keyboard) })
        {
            _body.Children.Add(PageParts.Head(name));
            foreach (var key in keys)
            {
                var (press, does) = (Rich(key.Press, 12, 1), Rich(key.Does, 12, 0.85));
                press.Margin = new Thickness(0, 0, 10, 0);
                Grid.SetColumn(does, 1);
                _body.Children.Add(new Grid
                {
                    Margin = new Thickness(0, 2, 0, 3),
                    ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(105) }, new ColumnDefinition() },
                    Children = { press, does },
                });
            }
        }
    }

    private Button CopyLink(string text, string example)
    {
        Button link = null!;
        link = PageParts.Link(text, async () =>
        {
            if (Copied is { } copy && await copy(SettingsComments.Comment(InUnits(example), _program.Dialect)))
                (link.Content, link.FontFamily) = (link.FontFamily == PageParts.Glyphs ? "\uE73E" : T("Copied"), link.FontFamily);
        });
        return link;
    }

    private string InUnits(string example) => SettingsComments.InUnits(example, _program.Dialect, _program.Inch);

    private static string NameOf(string key) => key switch
    {
        SettingsComments.Stock => T("Stock"),
        SettingsComments.Vise => T("Vise"),
        SettingsComments.Clamp => T("Clamp"),
        SettingsComments.Chuck => T("Chuck"),
        SettingsComments.SecondChuck => T("Chuck of the second spindle"),
        SettingsComments.Spindle => T("Second spindle"),
        SettingsComments.Tailstock => T("Tailstock"),
        SettingsComments.Polar => T("X with G12.1"),
        SettingsComments.Centres => T("Arc centres"),
        SettingsComments.Rotary => T("Rotary table"),
        SettingsComments.Axes => T("Rotary axes"),
        SettingsComments.Machine => T("Machine"),
        SettingsComments.Control => T("Control"),
        SettingsComments.Wire => T("Wire"),
        SettingsComments.Guides => T("Wire guides"),
        SettingsComments.Rate => T("Cutting speeds"),
        _ => key[0] == 'G' ? T("Zero point") : T("Tool"),
    };

    private static TextBlock CodeText(string text) =>
        new() { Text = text, FontFamily = Mono, FontSize = 11.5, Foreground = PageParts.Brush("#D7E9A8"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };

    private static Grid Point(string text)
    {
        var words = Rich(text, 12, 0.9);
        Grid.SetColumn(words, 1);
        return new Grid
        {
            Margin = new Thickness(0, 0, 0, 7),
            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(13) }, new ColumnDefinition() },
            Children = { new TextBlock { Text = "•", Opacity = 0.6 }, words },
        };
    }

    /// <summary>A text of the guide: `…` as code, **…** bold, *…* leaning.</summary>
    private static TextBlock Rich(string text, double size, double opacity)
    {
        var block = new TextBlock { FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Brush(Color.FromArgb((byte)(255 * opacity), 0xF2, 0xF2, 0xF2)) };
        foreach (string part in Marked().Split(text))
        {
            if (part.Length > 2 && part[0] == '`')
                block.Inlines!.Add(new Run(part[1..^1]) { FontFamily = Mono, Foreground = PageParts.Brush("#D7E9A8") });
            else if (part.Length > 4 && part.StartsWith("**", StringComparison.Ordinal))
                block.Inlines!.Add(new Run(part[2..^2]) { FontWeight = FontWeight.SemiBold });
            else if (part.Length > 2 && part[0] == '*')
                block.Inlines!.Add(new Run(part[1..^1]) { FontStyle = FontStyle.Italic });
            else if (part.Length > 0)
                block.Inlines!.Add(new Run(part));
        }
        return block;
    }

    [GeneratedRegex(@"(`[^`]+`|\*\*[^*]+\*\*|\*[^*]+\*)")]
    private static partial Regex Marked();
}
